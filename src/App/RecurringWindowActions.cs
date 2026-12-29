using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class RecurringWindow
{
    RecurringReport? patterns;
    OperatingReport? report;
    string? compared;
    void ChooseFolder()
    {
        using var pick=new FolderBrowserDialog{Description="Choose a local folder for this vessel’s operating conditions",
            UseDescriptionForTitle=true,ShowNewFolderButton=true};
        if(pick.ShowDialog(this)==DialogResult.OK)Work=OpenLibrary(pick.SelectedPath);
    }
    internal Task OpenLibrary(string folder)=>Run("Reading library…",async token=>{
        var result=await Task.Run(()=>new OperatingLibrary(folder),token);
        token.ThrowIfCancellationRequested();
        UseLibrary(result,result.Names.FirstOrDefault()??OperatingLibrary.Presets[0]);
    });
    void UseLibrary(OperatingLibrary chosen,string name)
    {
        library=chosen;
        mode.BeginUpdate();mode.Items.Clear();
        mode.Items.AddRange(chosen.Names.Concat(OperatingLibrary.Presets).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        mode.Text=name;mode.EndUpdate();ResetResults();
    }
    void ConfirmSave()
    {
        if(Selected==null||library==null)return;
        string time=interval.Checked?$"{from.Value:yyyy-MM-dd HH:mm:ss} – {through.Value:yyyy-MM-dd HH:mm:ss} UTC":"Full recording";
        if(MessageBox.Show(this,$"Save this interval as a healthy reference for “{mode.Text}”?\n\n{Path.GetFileName(Selected.Path)}\n{time}\n\n"+
            "Choose a known healthy period in this condition. The app does not infer vessel state. This private file includes equipment identifiers and observed ranges.\n\n"+
            library.Folder,"Save operating reference",MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)
            ==DialogResult.OK)Work=SaveReference();
    }
    internal Task SaveReference()=>Run("Checking reference…",async token=>{
        var chosen=library??throw new InvalidOperationException("Choose a local library.");
        var file=Selected??throw new ArgumentException("Select one recording.");
        var selected=Options();var name=mode.Text;
        var result=await Task.Run(()=>{
            var baseline=VesselBaseline.Create(OperatingReport.Read(index,file,selected.From,selected.Through,token),token);
            token.ThrowIfCancellationRequested();
            return (Library:chosen.Save(name,baseline),Baseline:baseline);
        },token);
        if(IsDisposed||Disposing)return;
        UseLibrary(result.Library,name);
        Status($"Saved {name}   ·   {result.Baseline.Summary}",result.Baseline.ClockUncertain);
    });
    RecurringOptions Options()
    {
        DateTime Utc(DateTimePicker picker)=>new(picker.Value.Ticks/TimeSpan.TicksPerSecond*TimeSpan.TicksPerSecond,DateTimeKind.Utc);
        if(!interval.Checked)return new(Selected?.Id,Minimum:(int)minimum.Value);
        var start=Utc(from);var end=Utc(through).AddTicks(TimeSpan.TicksPerSecond-1);
        if(start>end)throw new ArgumentException("Choose a start before the end of the UTC interval.");
        return new(Selected?.Id,start,end,(int)minimum.Value);
    }
    async Task Run(string message,Func<CancellationToken,Task> run)
    {
        if(active!=null)return;
        using var stop=active=new CancellationTokenSource();
        Status(message);UpdateActions();
        try{await run(stop.Token);}
        catch(Exception e)
        {
            if(!IsDisposed&&!Disposing)Status(e is OperationCanceledException?"Canceled.":e.Message,true);
        }
        finally
        {
            active=null;
            if(!IsDisposed&&!Disposing)UpdateActions();
        }
    }
    internal Task Analyze()
    {
        ResetResults();
        return Run(comparing?"Comparing operating conditions…":"Looking for patterns…",async token=>{
            var options=Options();
            if(comparing)
            {
                var chosen=library??throw new InvalidOperationException("Choose a local library.");
                var file=Selected??throw new ArgumentException("Select one recording.");
                var name=mode.Text;
                var result=await Task.Run(()=>OperatingReport.Compare(chosen.Load(name),
                    OperatingReport.Read(index,file,options.From,options.Through,token),token),token);
                token.ThrowIfCancellationRequested();
                report=result;compared=file.Id;
            }
            else
            {
                var progress=new Progress<HistoryProgress>(p=>{
                    if(!IsDisposed&&active?.Token==token)Status($"{p.Phase}   ·   {p.Recording:N0} / {p.Recordings:N0} recordings   ·   {p.Rows:N0} rows");
                });
                var result=await Task.Run(()=>RecurringFaults.Analyze(index,options,token,progress),token);
                token.ThrowIfCancellationRequested();
                patterns=result;
            }
            RenderResults();
        });
    }
    internal Task OpenPacket()=>Run("Checking original packet…",async token=>{
        var selected=(Packet?)evidence.SelectedItem??throw new InvalidOperationException("Choose a packet.");
        var id=compared;
        var hit=await Task.Run(()=>{
            var found=selected.Hit??index.Locate(id!,selected.Point!,token)??throw new IOException("Packet unavailable. Rebuild the history.");
            index.Resolve(found,token);
            return found;
        },token);
        token.ThrowIfCancellationRequested();
        locate(hit);DialogResult=DialogResult.OK;
    });
    void ResetResults()
    {
        patterns=null;report=null;compared=null;
        if(signals.Checked)signals.Checked=false;
        RenderResults();UpdateActions();
    }
    void RenderResults()
    {
        refreshing=true;
        table.SuspendLayout();
        try
        {
            table.Rows.Clear();table.Columns.Clear();
            void Column(string title,int width)
            {
                int i=table.Columns.Add(title,title);table.Columns[i].FillWeight=width;
                table.Columns[i].SortMode=DataGridViewColumnSortMode.NotSortable;
            }
            string text=filter.Text.Trim();
            bool Match(string value)=>text.Length==0||ViewUi.Match(value,text);
            bool matched=comparing&&signals.Checked;
            Column(matched?"Signal":"Finding",comparing?238:271);
            if(!matched)Column("Confidence",96);
            if(comparing)
            {
                Column("Observation",matched?742:645);
                if(report==null){Status(Selected==null?"Select one recording to compare or save.":library==null?"Start with a vessel library.":"Choose a condition and interval.");return;}
                var results=signals.Checked?report.Signals:report.Changes;
                foreach(var f in results)
                    if(Match(f.Title)||Match(f.Observation)||f.Evidence.Any(e=>Match(e.Network)))
                        table.Rows[matched?table.Rows.Add(f.Title,f.Observation):table.Rows.Add(f.Title,f.Confidence,f.Observation)].Tag=f;
                string result=$"{table.Rows.Count:N0} / {results.Length:N0} "+(matched?"matched signals":$"changes   ·   {report.Signals.Length:N0} matched signals");
                var old=report.Reference;var now=report.Current;
                string warning=(old.Partial||now.Partial?"   ·   Limited coverage":"")+(old.ClockUncertain||now.ClockUncertain?"   ·   Check timing":"");
                Status($"{result}{warning}   ·   Reference {old.Start:yyyy-MM-dd} ({(old.End-old.Start).TotalSeconds:N0} s)   ·   Selected {now.Start:yyyy-MM-dd} ({(now.End-now.Start).TotalSeconds:N0} s)",
                    warning.Length>0||report.Signals.Length==0);
            }
            else
            {
                Column("Events",60);Column("Files",45);Column("First evidence",220);Column("First UTC",158);Column("Last UTC",158);
                if(patterns==null){Status("Choose a recording or search across the full index.");return;}
                foreach(var p in patterns.Patterns)
                {
                    if(!(Match(p.Title)||Match(p.Observation)||p.Events.Any(e=>Match(e.Detail)||e.Evidence.Any(h=>Match(h.Network)||Match(h.Key)))))continue;
                    var first=p.Events.FirstOrDefault()?.Evidence.FirstOrDefault();
                    string origin=first==null?"—":$"{first.Network} · {first.Key.Replace("metric:","",StringComparison.Ordinal)}";
                    table.Rows[table.Rows.Add(p.Title,p.Confidence,p.Count.ToString("N0"),p.Recordings.ToString("N0"),origin,
                        p.First.ToString("yyyy-MM-dd HH:mm:ss"),p.Last.ToString("yyyy-MM-dd HH:mm:ss"))].Tag=p;
                }
                Status($"{table.Rows.Count:N0} / {patterns.Patterns.Length:N0} patterns   ·   {patterns.Rows:N0} rows   ·   {patterns.Gaps:N0} gaps   ·   "+
                    $"{patterns.Uncertain:N0} uncertain timestamps   ·   {patterns.Rejected:N0} rejected"+(patterns.Limited?"   ·   Limited coverage":""),
                    patterns.Gaps>0||patterns.Uncertain>0||patterns.Rejected>0||patterns.Limited);
            }
        }
        finally
        {
            table.ResumeLayout();refreshing=false;ShowResult();
        }
    }
    sealed record Example(RecurringEvent Event,string Name)
    {
        public override string ToString()=>$"{Event.Utc:yyyy-MM-dd HH:mm:ss.fff} UTC   ·   {Name}"+(Event.Uncertain?"   ·   Check timing":"");
    }
    sealed record Packet(HistoryHit? Hit,StudyEvidence? Point)
    {
        public override string ToString()=>Hit is {} h?$"{h.Utc:HH:mm:ss.fff} UTC   ·   {h.Network}   ·   #{h.Sequence}   ·   {h.Key}":
            $"{Point!.Utc:HH:mm:ss.fff} UTC   ·   {Point.Network}   ·   #{Point.Sequence}   ·   {Point.Detail}";
    }
    void ShowResult()
    {
        examples.Items.Clear();
        if(table.CurrentRow?.Tag is RecurringPattern pattern)
        {
            foreach(var e in pattern.Events)
            {
                string name=Path.GetFileName(index.Recordings.First(r=>r.Id==e.Recording).Path);
                examples.Items.Add(new Example(e,name));
            }
        }
        examples.Enabled=examples.Items.Count>0;
        if(examples.Enabled)examples.SelectedIndex=0;
        else ShowEvidence();
    }
    void ShowEvidence()
    {
        evidence.Items.Clear();inspect.Enabled=false;
        string Detail(string observed,string alternative,string next)=>$"{observed}\r\nOther explanations   ·   {alternative}\r\nNext check   ·   {next}";
        if(table.CurrentRow?.Tag is RecurringPattern pattern&&examples.SelectedItem is Example example)
        {
            var e=example.Event;
            string note=e.Detail+(e.Uncertain?"   ·   Check clock alignment.":"");
            if(pattern.Recordings>1)note+="\r\nVerify shared labels and source addresses before identifying the same device across recordings.";
            explanation.Text=Detail(note,pattern.Alternative,pattern.Next);
            foreach(var h in e.Evidence)evidence.Items.Add(new Packet(h,null));
        }
        else if(table.CurrentRow?.Tag is StudyFinding finding)
        {
            explanation.Text=Detail(finding.Observation,finding.Alternative,finding.Next);
            foreach(var point in finding.Evidence)evidence.Items.Add(new Packet(null,point));
        }
        else explanation.Text=patterns==null&&report==null?"":filter.Text.Trim().Length>0?"No matching rows. Clear the result filter to see all findings.":
            comparing?report?.Signals.Length==0?"No matching numeric signals. Check the network names, source addresses, protocols and time range.":
            "No changes met the comparison criteria. Select Matched signals to inspect observed ranges.":
            "No patterns met the minimum count. Try 1 to review individual events or widen the UTC interval.";
        evidence.Enabled=evidence.Items.Count>0;
        if(evidence.Enabled)evidence.SelectedIndex=0;
    }
}
