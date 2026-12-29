using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed class ProfileDialog : Form
{
    readonly TextBox title = new() { Width=230, MaxLength=100 };
    static NumericUpDown Number(int min,int max) => new() { Minimum=min,Maximum=max,Width=130,ThousandsSeparator=true };
    readonly NumericUpDown inactive=Number(1,3600), raw=Number(100,20000), high=Number(1,100),
        heading=Number(1,180), recovery=Number(100,60000), segment=Number(0,1440), pre=Number(0,120), budget=Number(1,100000);
    readonly CheckBox utc=new() { Text="Use UTC for timestamps",AutoSize=true };
    readonly CheckBox dark=new() { Text="Dark display",AutoSize=true }, units=new() { Text="Nautical units",AutoSize=true },
        auto=new() { Text="Learn update intervals",AutoSize=true };
    readonly DataGridView pgns=Grid("PGN","Timeout (ms)"), aliases=Grid("NAME (0x…)","Vessel label");
    readonly AnalysisSnapshot data;
    public VesselProfile Result { get; private set; }

    public ProfileDialog(VesselProfile profile,AnalysisSnapshot data)
    {
        Result=profile;
        this.data=data;
        Text="Vessel profile";
        AutoScaleMode=AutoScaleMode.Dpi;
        Font=new Font("Segoe UI",10);
        ClientSize=new Size(Math.Max(620,this.Px(490)),Math.Max(520,this.Px(386)));
        StartPosition=FormStartPosition.CenterParent;
        MinimizeBox=false;
        MaximizeBox=false;
        FormBorderStyle=FormBorderStyle.FixedDialog;
        Padding=new Padding(16);
        BackColor=Color.White;
        var tabs=new TabControl { Dock=DockStyle.Fill };
        var settings=Page("Monitoring");
        var alerts=Page("Alerts");
        var storage=Page("Archive");
        var sense=Page("Expected streams");
        var names=Page("Device labels");
        var layout=Fields(settings);
        Add(layout,"Profile name",title);
        Add(layout,"Inactive after (seconds)",inactive);
        Add(layout,"Raw frames retained",raw);

        Add(layout,"Display",dark);
        Add(layout,"Measurements",units);
        Add(layout,"Timing",auto);
        Add(layout,"Time zone",utc);
        Hint(settings,"Timing, history and archive changes apply on the next session. Save locally or export a separate profile.");
        layout=Fields(alerts);
        Add(layout,"High load (%)",high);
        Add(layout,"Heading difference (degrees)",heading);
        Add(layout,"Recovery interval (ms)",recovery);
        Hint(alerts,"Heading comparison requires two recent sources using the same north reference. A difference must persist for one second. Recovery waits for fresh traffic.",110);
        layout=Fields(storage);
        Add(layout,"Rotate every (minutes)",segment);
        Add(layout,"Before and after a fault (seconds)",pre);
        Add(layout,"Maximum archive size (MiB)",budget);
        Hint(storage,"Start Archive from Tools after connecting. With a fault window, save only incident windows. Set it to zero for continuous segments. A zero rotation interval disables splitting. Files are never deleted automatically.",135);
        sense.Controls.Add(pgns);
        Hint(sense,"Apply one timeout to each matching stream. Delete an entry to remove it. Enter 127250 and 500 to flag a heading stream after 500 ms.");
        names.Controls.Add(aliases);
        Hint(names,"Labels follow a device NAME across address changes. Blank labels use the reported product details.");
        TabPage Page(string caption)
        {
            var p=new TabPage(caption) { BackColor=Color.White,Padding=new Padding(12) };
            tabs.TabPages.Add(p);
            return p;
        }
        var actions=new FlowLayoutPanel { Dock=DockStyle.Bottom,AutoSize=true,Padding=new Padding(0,12,0,0) };
        Button Button(string label,Action action)
        {
            var b=ViewUi.Button("profile"+label,label,()=>{});
            b.MinimumSize=new Size(this.Px(77),this.Px(28));
            b.Click+=(_,_)=> { try { action(); } catch(Exception e) { MessageBox.Show(this,e.Message,"Profile",MessageBoxButtons.OK,MessageBoxIcon.Warning); } };
            actions.Controls.Add(b);
            return b;
        }
        Button("Import…",()=> {
            using var open=new OpenFileDialog{ Filter="Vessel profile|*.json" };
            if (open.ShowDialog(this)==DialogResult.OK) Populate(VesselProfile.Load(open.FileName));
        });
        Button("Export…",()=> {
            using var save=new SaveFileDialog { Filter="Vessel profile|*.json",FileName="vessel-profile.json",DefaultExt="json" };
            if (save.ShowDialog(this)==DialogResult.OK) Read().Save(save.FileName);
        });
        var cancel=Button("Cancel",Close);
        var apply=Button("Apply",()=>{ Result=Read(); DialogResult=DialogResult.OK; });
        Button("Save locally",()=>{ var p=Read(); p.Save(VesselProfile.DefaultPath); Result=p; DialogResult=DialogResult.OK; });
        apply.BackColor=Color.FromArgb(8,127,131);
        apply.ForeColor=Color.White;
        CancelButton=cancel;
        Controls.Add(tabs);
        Controls.Add(actions);
        Populate(profile);
    }
    static TableLayoutPanel Fields(Control page)
    {
        var table=new TableLayoutPanel { ColumnCount=2, Dock=DockStyle.Fill, AutoScroll=true };
        table.ColumnStyles.Add(new(SizeType.Percent,54));
        table.ColumnStyles.Add(new(SizeType.Percent,46));
        page.Controls.Add(table);
        return table;
    }
    static void Add(TableLayoutPanel table,string name,Control field)
    {
        table.RowStyles.Add(new(SizeType.Absolute,39));
        table.Controls.Add(new Label{Text=name,AutoSize=true,Anchor=AnchorStyles.Left});
        field.Anchor=AnchorStyles.Left;
        table.Controls.Add(field);
    }
    static DataGridView Grid(string a,string b)
    {
        var grid=new DataGridView{Dock=DockStyle.Fill,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,BackgroundColor=Color.White};
        grid.Columns.Add("key",a);
        grid.Columns.Add("value",b);
        return grid;
    }
    static void Hint(Control page,string text,int height=75) =>
        page.Controls.Add(new Label { Text=text,Dock=DockStyle.Bottom,Height=height,Padding=new Padding(3,10,3,0),ForeColor=Color.FromArgb(65,92,115) });
    void Populate(VesselProfile p)
    {
        Result=p;
        title.Text=p.Name; utc.Checked=p.UseUtc; dark.Checked=p.Dark; units.Checked=p.Nautical; auto.Checked=p.LearnCadence;
        inactive.Value=p.InactiveSeconds; raw.Value=p.RawCapacity; high.Value=p.HighLoad;
        heading.Value=p.HeadingDifferenceDegrees; recovery.Value=p.RecoveryMs;
        segment.Value=p.SegmentMinutes; pre.Value=p.PreEventSeconds; budget.Value=p.RecordingBudgetMb;
        pgns.Rows.Clear(); aliases.Rows.Clear();
        foreach(var pair in p.Deadlines) pgns.Rows.Add(pair.Key,pair.Value);
        foreach(var id in p.Aliases.Keys.Concat(data.Devices.Select(x=>x.NameHex).Where(k=>k.Length==18)).Distinct())
            aliases.Rows.Add(id,p.Aliases.GetValueOrDefault(id,""));
    }
    VesselProfile Read()
    {
        var deadlines=new Dictionary<int,int>();
        var labels=new Dictionary<string,string>();
        foreach(DataGridViewRow r in pgns.Rows)
            if (!r.IsNewRow) deadlines.Add(int.Parse(r.Cells[0].Value?.ToString()??""),int.Parse(r.Cells[1].Value?.ToString()??""));
        foreach(DataGridViewRow r in aliases.Rows)
            if (!r.IsNewRow && !string.IsNullOrWhiteSpace(r.Cells[1].Value?.ToString()))
                labels.Add($"0x{Convert.ToUInt64(r.Cells[0].Value?.ToString()??"",16):X16}",r.Cells[1].Value!.ToString()!.Trim());
        var p=Result with { Name=title.Text.Trim(),UseUtc=utc.Checked,Dark=dark.Checked,Nautical=units.Checked,LearnCadence=auto.Checked,
            InactiveSeconds=(int)inactive.Value,RawCapacity=(int)raw.Value,HighLoad=(int)high.Value,Deadlines=deadlines,Aliases=labels,
            HeadingDifferenceDegrees=(int)heading.Value,RecoveryMs=(int)recovery.Value,
            SegmentMinutes=(int)segment.Value,PreEventSeconds=(int)pre.Value,RecordingBudgetMb=(int)budget.Value };
        p.Check();
        return p;
    }
}
