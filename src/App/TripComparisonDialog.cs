using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MainForm
{
    void InitComparison()
    {
        var baseline=new ToolStripMenuItem("Compare with saved baseline…");
        var save=new ToolStripMenuItem("Use this CSV as vessel baseline…");
        var clearBaseline=new ToolStripMenuItem("Forget saved baseline…");
        menu.Items.Insert(menu.Items.IndexOf(compare)+1,baseline);
        menu.Items.Insert(menu.Items.IndexOf(baseline)+1,save);
        menu.Items.Insert(menu.Items.IndexOf(save)+1,clearBaseline);
        menu.Opening+=(_,_) =>
        {
            bool exists=profile.BaselinePath.Length>0;
            save.Visible=baseline.Visible=timeline!=null;
            clearBaseline.Visible=exists;
            save.Enabled=!busy && timeline?.Info.Count>0;
            baseline.Enabled=!busy && exists;
            clearBaseline.Enabled=!busy;
            baseline.ToolTipText=exists?profile.BaselinePath:"Choose a known-good recording first.";
        };
        baseline.Click+=(_,_)=>Run(()=>CompareTo(profile.BaselinePath));
        save.Click+=(_,_)=>Run(()=>ChangeBaseline(timeline?.Info.Path??""));
        clearBaseline.Click+=(_,_)=>Run(()=>ChangeBaseline(""));
    }

    async Task ChangeBaseline(string path)
    {
        bool clearPath=path.Length==0;
        var prompt=clearPath?$"Forget the baseline for {profile.Name}? The CSV will be kept.":
            $"Use this recording as the known-good trip for {profile.Name}?\n\n{path}\n\n"+
            "This stores its path in the vessel profile. The file stays in place and is read when you request a comparison.";
        if (!clearPath && (timeline?.Info.WarningCount>0 || replayArchive?.Blocked==true))
            prompt+="\n\nThis recording has warnings. It may be unsuitable as a baseline.";
        if (MessageBox.Show(this,prompt+"\n\nSave the current profile and layout with this change?",
            "Vessel baseline",MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.OK) return;
        var updated=CurrentProfile() with { BaselinePath=path };
        await Task.Run(()=>updated.Save(VesselProfile.DefaultPath));
        profile=updated;
        if (sessionProfile!=null) sessionProfile=sessionProfile with { BaselinePath=path };
        Message(clearPath?"Baseline forgotten.":"Baseline saved for "+profile.Name+".");
    }

    void ProtectBaseline(string path)
    {
        if (profile.BaselinePath.Length>0 && string.Equals(Path.GetFullPath(profile.BaselinePath),
            Path.GetFullPath(path),StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a different file to preserve your vessel baseline.");
    }

    async Task Compare()
    {
        if (timeline==null) return;
        using var file=new OpenFileDialog{Title="Choose a reference trip to compare with the current recording",Filter="Traffic log|*.csv"};
        if (file.ShowDialog(this)==DialogResult.OK) await CompareTo(file.FileName);
    }

    async Task CompareTo(string path)
    {
        if (timeline==null || path.Length==0) return;
        var current=timeline.Info;
        if (string.Equals(current.Path,Path.GetFullPath(path),StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The selected reference is the open recording. Open another trip to compare.");
        var options=(sessionProfile??profile).Options();
        bool strict=strictImport.Checked;
        differences=null;
        await Work("Comparing elapsed times",async token=>
        {
            var result=await Task.Run(()=>LogTools.CompareTrips(TrafficLog.Inspect(path,token,strict),current,options,token));
            token.ThrowIfCancellationRequested();
            string pair=$"A · {Path.GetFileName(path)}   →   B · {Path.GetFileName(current.Path)} (open recording)";
            differences=[pair,..result.Lines()];
            Message("Comparison added to the private report.");
            using var dialog=ComparisonDialog(pair,result);
            dialog.ShowDialog(this);
        });
    }

    Form EvidenceDialog(string title,int width,int height)
    {
        var area=Screen.FromControl(this).WorkingArea;
        return new Form
        {
            Text=title,StartPosition=FormStartPosition.CenterParent,Font=Font,AutoScaleMode=AutoScaleMode.None,
            Padding=new Padding(this.Px(10)),BackColor=style.Background,ForeColor=style.Ink,
            ClientSize=new Size(Math.Min(this.Px(width),area.Width-this.Px(35)),Math.Min(this.Px(height),area.Height-this.Px(68))),
            MinimumSize=new Size(this.Px(420),this.Px(270)),MinimizeBox=false,ShowInTaskbar=false
        };
    }

    internal Form ComparisonDialog(string pair,TripComparison result)
    {
        var dialog=EvidenceDialog("Compare trips · reference A → current B",980,540);
        var title=new Label { Text=pair+Environment.NewLine+result.Summary,Dock=DockStyle.Top,AutoEllipsis=true,
            Height=this.Px(46),UseMnemonic=false };
        var grid=new DataGridView
        {
            Name="tripComparison",AccessibleName="Device and stream differences",Dock=DockStyle.Fill,
            AllowUserToAddRows=false,AllowUserToDeleteRows=false,AllowUserToResizeRows=false,ReadOnly=true,
            SelectionMode=DataGridViewSelectionMode.FullRowSelect,RowHeadersVisible=false,
            BackgroundColor=style.Surface,GridColor=style.Line,EnableHeadersVisualStyles=false,
            ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.AutoSize,
            ColumnHeadersDefaultCellStyle=new DataGridViewCellStyle { BackColor=style.Line,ForeColor=style.Ink },
            DefaultCellStyle=new DataGridViewCellStyle { BackColor=style.Surface,ForeColor=style.Ink,
                SelectionBackColor=style.Tint,SelectionForeColor=style.Ink,NullValue="—" }
        };
        grid.RowTemplate.Height=this.Px(25);
        void Column(string label,int width,bool number=false)
        {
            var c=new DataGridViewTextBoxColumn { HeaderText=label,Width=this.Px(width),SortMode=DataGridViewColumnSortMode.Automatic };
            if (number)
            {
                c.ValueType=typeof(double);
                c.DefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleRight;
                c.DefaultCellStyle.Format="G4";
            }
            grid.Columns.Add(c);
        }
        Column("Change",82);
        Column("NAME",150);
        Column("Address",77);
        Column("PGN / Instance / Reference / Target",255);
        Column("A Hz",67,true);
        Column("B Hz",67,true);
        Column("Δ Hz",67,true);
        Column("Confidence",152);
        foreach (var c in result.Changes)
            grid.Rows.Add(c.Status,c.Name,c.Addresses,c.Stream.Length==0?"Device":c.Stream,c.Before!,c.After!,c.Delta!,c.Confidence);
        string info=result.Changes.Count==0 && !result.Summary.StartsWith("Uncertain")?
            "No differences observed in matched devices or stream rates."+Environment.NewLine:"";
        var notes=new TextBox { ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,Dock=DockStyle.Bottom,
            BackColor=style.Background,ForeColor=style.Ink,Height=this.Px(92),Text=info+string.Join(Environment.NewLine,result.Notes) };
        dialog.Controls.AddRange([grid,title,notes]);
        return dialog;
    }
}
