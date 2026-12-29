using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class CanForm
{
    readonly string enginePathJson;
    string engineWarning="";
    EngineDatabase engineDb=EngineDatabase.Default;
    Dictionary<int,string> bindings=[];

    void OpenEngineDatabase()
    {
        if(!Marine || live!=null || busy || playing) return;
        using var dialog=new EngineDatabaseDialog(engineDb,bindings,Controller?.Address??0,style,engineWarning);
        if(dialog.ShowDialog(this)!=DialogResult.OK) return;
        Run(()=>ApplyEngineDatabase(dialog.Candidate,dialog.Assignments));
    }

    internal async Task ApplyEngineDatabase(EngineDatabase next,Dictionary<int,string> selected)
    {
        if(!Marine || live!=null || playing) throw new InvalidOperationException("Pause playback or disconnect before applying.");
        if(timeline!=null) await Rebuild(timeline.Info,cursor,next,selected);
        else if(next!=engineDb) next.Save(enginePathJson);
        if(next!=engineDb) engineWarning="";
        engineDb=next;
        bindings=new(selected);
        if(timeline==null) data=AnalysisSnapshot.Empty;
        note=$"Applied {next.LocalCount:N0} local signals · {bindings.Count} manual profiles for this session";
        if(section==4) library.SelectedIndex=4;
        SetSection(section);
        Present();
        UpdateControls();
    }
}

internal sealed class EngineDatabaseDialog : Form
{
    readonly EngineDatabase original;
    internal EngineDatabase Candidate { get; private set; }
    internal Dictionary<int,string> Assignments { get; }
    readonly ComboBox make,source,assigned;
    readonly TextBox model,review;
    readonly Button apply,open;
    readonly Label summary;
    bool importing,updating;
    readonly List<string> changes=[];

    internal EngineDatabaseDialog(EngineDatabase current,Dictionary<int,string> bindings,int address,ViewStyle style,string warning="")
    {
        original=Candidate=current;
        Assignments=new(bindings);
        Name="engineDatabaseDialog";
        Text="J1939 engine database";
        StartPosition=FormStartPosition.CenterParent;
        AutoScaleMode=AutoScaleMode.Dpi;
        Font=new Font("Segoe UI",9.5f);
        BackColor=style.Background;
        ForeColor=style.Ink;
        var area=Screen.FromControl(this).WorkingArea;
        ClientSize=new(Math.Min(this.Px(815),area.Width-80),Math.Min(this.Px(576),area.Height-100));
        MinimumSize=new(Math.Min(this.Px(715),area.Width-35),Math.Min(this.Px(475),area.Height-55));
        var root=new TableLayoutPanel { Dock=DockStyle.Fill,ColumnCount=1,RowCount=8,Padding=new(15,12,15,12) };
        root.ColumnStyles.Add(new(SizeType.Percent,100));
        for(int i=0;i<8;i++) root.RowStyles.Add(i==4?new(SizeType.Percent,100):new(SizeType.AutoSize));
        Controls.Add(root);
        Label Heading(string text)=>new() {AutoSize=true,Text=text,UseMnemonic=false,ForeColor=style.Accent,
            Font=new Font(Font,FontStyle.Bold),Margin=new Padding(0,5,0,7)};
        root.Controls.Add(Heading("Local definitions    /    J1939 DBC, Digital Annex XLSX or CSV, version 1 JSON"),0,0);
        root.Controls.Add(new Label {AutoSize=true,Text="Choose scope before opening DBC or Annex files. Private PGNs need a make. JSON carries its own scope.",
            Margin=new(0,0,0,8)},0,1);
        string[] names=J1939Catalog.Makes.Select(m=>m.Make).ToArray();
        make=ViewUi.Choice("importMake",166,["All makes",..names]);
        make.DropDownStyle=ComboBoxStyle.DropDown;
        model=ViewUi.Entry("importModel","Any model",132);
        var tools=ViewUi.Tools("engineImportTools");
        tools.Controls.AddRange([ViewUi.Caption("Make"),make,ViewUi.Caption("Model"),model,
            open=ViewUi.Button("engineImport","Add file…",Pick),
            ViewUi.Button("engineClear","Built-ins only",()=>{
                if(importing) return;
                Candidate=EngineDatabase.Default;
                changes.Clear();
                changes.Add("Pending removal of all local definitions. The original source files are preserved.");
                RefreshPreview();
            })]);
        ViewUi.StyleTools(tools,style);
        root.Controls.Add(tools,0,2);
        summary=Heading("");
        root.Controls.Add(summary,0,3);
        review=new() {Name="engineReview",AccessibleName="Proposed database and skipped signals",Multiline=true,
            ReadOnly=true,ScrollBars=ScrollBars.Both,WordWrap=false,Dock=DockStyle.Fill,
            BackColor=style.Surface,ForeColor=style.Ink,Margin=new(0,3,0,6)};
        root.Controls.Add(review,0,4);
        root.Controls.Add(Heading("Manual source profiles    /    Current recording or next connection only"),0,5);
        var manual=ViewUi.Tools("engineBindingTools");
        source=ViewUi.Choice("bindingAddress",86,Enumerable.Range(0,254).Select(i=>$"0x{i:X2}").ToArray());
        source.SelectedIndex=address;
        assigned=ViewUi.Choice("bindingMake",185,"Automatic");
        manual.Controls.AddRange([ViewUi.Caption("Source"),source,ViewUi.Caption("Profile"),assigned,
            ViewUi.Caption("MTU requires Smart Connect. Check the ECU first.")]);
        ViewUi.StyleTools(manual,style);
        root.Controls.Add(manual,0,6);
        var actions=ViewUi.Tools("databaseFooter");
        actions.Padding=new(0,8,0,0);
        apply=ViewUi.Button("engineApply","Apply",()=>DialogResult=DialogResult.OK);
        var cancel=ViewUi.Button("engineCancel","Cancel",()=>DialogResult=DialogResult.Cancel);
        var export=ViewUi.Button("engineExport","Export JSON…",()=>{
            if(importing) return;
            using var save=new SaveFileDialog { Filter="J1939 database|*.json",FileName="j1939-local.json" };
            if(save.ShowDialog(this)!=DialogResult.OK) return;
            try
            {
                if(string.Equals(save.FileName,EngineDatabase.DefaultPath,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Choose a separate export location.");
                Candidate.Save(save.FileName);
            }
            catch(Exception e) { review.Text=e.Message; }
        });
        actions.Controls.AddRange([apply,cancel,export,ViewUi.Caption("Apply saves definitions locally and rebuilds paused replay.")]);
        ViewUi.StyleTools(actions,style);
        style.StyleButton(apply,true);
        root.Controls.Add(actions,0,7);
        CancelButton=cancel;
        source.SelectedIndexChanged+=(_,_)=>RefreshAssignments();
        assigned.SelectedIndexChanged+=(_,_)=>{
            if(updating) return;
            if(assigned.SelectedIndex<=0) Assignments.Remove(source.SelectedIndex);
            else Assignments[source.SelectedIndex]=assigned.Text;
            RefreshPreview();
        };
        if(warning!="") changes.Add(warning);
        RefreshPreview();
    }

    void RefreshAssignments()
    {
        updating=true;
        var choices=Candidate.Definitions.Select(m=>m.Make).OfType<string>()
            .Concat(MarineExtensions.Coverage.Select(m=>m.Make)).Concat(Assignments.Values)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order().ToArray();
        assigned.Items.Clear();
        assigned.Items.Add("Automatic");
        assigned.Items.AddRange(choices);
        assigned.SelectedIndex=1+Array.IndexOf(choices,Assignments.GetValueOrDefault(source.SelectedIndex));
        updating=false;
    }

    void RefreshPreview()
    {
        RefreshAssignments();
        summary.Text=$"{original.LocalCount:N0} active local fields    →    {Candidate.LocalCount:N0} after Apply    ·    {Assignments.Count} manual profiles";
        var lines=Assignments.OrderBy(p=>p.Key).Select(p=>$"Source 0x{p.Key:X2}    {p.Value} (manual)")
            .Concat(changes.AsEnumerable().Reverse()).ToList();
        if(Candidate.LocalCount==0 && changes.Count==0)
            lines.Add("No local files loaded. Built-in extensions are listed under Reference → Extension fields.");
        var preview=Candidate.Local.SelectMany(m=>
            m.Signals.Select(f=>$"{m.Make??"All"} {m.Model}    PGN {m.Pgn}    {f.Name}    {f.Start}|{f.Bits} {(f.Motorola?"BE":"LE")} {(f.Signed?"signed":"unsigned")}    × {f.Factor:G8} + {f.Offset:G8} {f.Unit}    {m.Reference}"));
        lines.AddRange(preview.Take(150));
        if(Candidate.LocalCount>150) lines.Add("Showing the first 150 fields. Search all fields in Reference after applying.");
        review.Text=string.Join(Environment.NewLine,lines);
    }

    async void Pick()
    {
        using var picker=new OpenFileDialog {Filter="Engine definitions|*.dbc;*.xlsx;*.csv;*.json|All files|*.*"};
        if(picker.ShowDialog(this)==DialogResult.OK) await Stage(picker.FileName);
    }

    internal async Task Stage(string path)
    {
        if(importing) return;
        importing=true;
        open.Enabled=apply.Enabled=make.Enabled=model.Enabled=source.Enabled=assigned.Enabled=false;
        string? scope=make.Text=="All makes"?null:make.Text;
        string filter=model.Text;
        summary.Text="Reading and validating local definitions…";
        try
        {
            EngineImport result=await Task.Run(()=>Candidate.Import(path,scope,filter));
            if(IsDisposed) return;
            Candidate=result.Database;
            changes.Add($"{Path.GetFileName(path)}    +{result.Added:N0} fields    ·    {result.Skipped:N0} skipped"+
                (result.Notes.Count==0?"":Environment.NewLine+string.Join(Environment.NewLine,result.Notes)));
        }
        catch(Exception ex)
        {
            if(!IsDisposed) changes.Add($"File rejected    {ex.Message}");
        }
        finally
        {
            importing=false;
            if(!IsDisposed)
            {
                open.Enabled=apply.Enabled=make.Enabled=model.Enabled=source.Enabled=assigned.Enabled=true;
                RefreshPreview();
            }
        }
    }
}
