using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nmea.Diagnostics;

internal static partial class AgentTools
{
    static Tool LogTool()=>new("marine_investigation_log",
        "Maintain a client investigation across runs. Append one case, recurring pattern, procedure result or coverage snapshot. Explicit save creates a private immutable checkpoint. Export writes a separate redacted report. No devices or permissions are restored.",true,[
        run,Text("action","Create, inspect, append evidence, save a checkpoint, resume a copy or export a report.",true,
            "create","review","append","save","resume","export"),
        Text("objective","For create. A short private troubleshooting objective without identifiers."),
        Text("log","Log reference, required after create or resume."),
        Text("checkpoint","For resume. Opaque checkpoint returned by save, in the operator-selected local folder."),
        Text("investigation","A reviewed current marine_investigation case."),
        Text("pattern","A current marine_recurring reference."),
        Text("resultId","A current procedure result."),
        new("coverage","boolean","Append current watch or replay coverage."),
        Text("assessment","Assessment of this check, independent of automatic observations.",false,"pending","consistent","uncertain","ruled_out","retest"),
        ..page]);
}

// Saved entries are historical observations. No capability handle, local path,
// raw frame, image, precise position, audio block or transport configuration is stored.
internal sealed record InvestigationLog(int Version,string Objective,InvestigationLog.Entry[] Entries)
{
    internal sealed record Point(string Input,long Sequence,DateTime Utc);
    internal sealed record Entry(string Type,string Assessment,bool Simulation,int Observations,int Passed,int Failed,
        int Inconclusive,long Gaps,bool Limited,int Measurements,Point[] Evidence,string[] Findings);
    static readonly JsonSerializerOptions format=new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,AllowDuplicateProperties=false,MaxDepth=12,WriteIndented=true
    };
    internal static void CheckFolder(string folder)
    {
        var path=new DirectoryInfo(folder);
        if(!Path.IsPathFullyQualified(folder)||folder.StartsWith('\\')||folder.StartsWith('/')||
            new DriveInfo(path.Root.FullName).DriveType is not (DriveType.Fixed or DriveType.Removable))throw new IOException();
        for(var part=path;part!=null;part=part.Parent)
            if(!part.Exists||part.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException();
    }
    static bool Clean(string? value)=>!string.IsNullOrWhiteSpace(value)&&value.Length<=128&&!value.Any(char.IsControl);
    internal void Validate()
    {
        if(Version!=1||!Clean(Objective)||Entries is not {Length:<=64})throw new InvalidDataException();
        foreach(var e in Entries)
            if(e==null||e.Type is not ("case" or "pattern" or "procedure" or "coverage")||
                e.Assessment is not ("pending" or "consistent" or "uncertain" or "ruled_out" or "retest")||
                e.Observations<0||e.Gaps<0||e.Passed<0||e.Failed<0||e.Inconclusive<0||e.Measurements<0||
                e.Evidence is not {Length:<=8}||e.Findings is not {Length:<=16}||e.Findings.Any(v=>!Clean(v))||
                e.Evidence.Any(p=>p==null||!Clean(p.Input)||p.Sequence<0||p.Utc.Kind!=DateTimeKind.Utc))
                throw new InvalidDataException();
    }
    internal string Save(string folder)
    {
        CheckFolder(folder);Validate();
        var id=Guid.NewGuid().ToString("N");string path=Path.Combine(folder,"Investigation-"+id+".json");
        var data=JsonSerializer.SerializeToUtf8Bytes(this,format);
        if(data.Length>1024*1024)throw new IOException();
        using(var file=new FileStream(path+".tmp",FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {file.Write(data);file.Flush(true);}
        File.Move(path+".tmp",path);
        return id;
    }
    internal static InvestigationLog Read(string folder,string id)
    {
        if(!Guid.TryParseExact(id,"N",out var token))throw new InvalidDataException();
        CheckFolder(folder);
        var info=new FileInfo(Path.Combine(folder,"Investigation-"+token.ToString("N")+".json"));
        if(!info.Exists||info.Attributes.HasFlag(FileAttributes.ReparsePoint)||info.Length>1024*1024)throw new InvalidDataException();
        using var stream=info.OpenRead();
        var log=JsonSerializer.Deserialize<InvestigationLog>(stream,format)??throw new InvalidDataException();
        log.Validate();return log;
    }
    internal string Export(string folder)
    {
        CheckFolder(folder);Validate();
        var html=new StringBuilder("""
            <!doctype html><html lang="en"><meta charset="utf-8"><title>Marine investigation</title>
            <style>body{font:16px/1.5 Segoe UI,sans-serif;max-width:64em;margin:4%;color:#18314a}table{border-collapse:collapse;width:100%}td,th{padding:.5em;border-bottom:1px solid #acbfcb;text-align:left}th{background:#edf4f6}</style>
            <h1>Marine investigation</h1><p>Redacted review in the order evidence was attached. Assessments are interpretations. The objective, network names, times, readings and media are withheld.</p>
            <table><tr><th>Evidence</th><th>Assessment</th><th>Observations</th><th>Coverage</th><th>Procedure checks</th></tr>
            """);
        foreach(var e in Entries)
        {
            string note=e.Limited?"Limited":"Review source";
            string tests=e.Type=="procedure"?$"{e.Passed} passed, {e.Failed} failed, {e.Inconclusive} inconclusive":"—";
            html.Append($"<tr><td>{WebUtility.HtmlEncode(e.Type)}{(e.Simulation?" (simulation)":" (source unverified)")}</td><td>{WebUtility.HtmlEncode(e.Assessment)}</td><td>{e.Observations}</td><td>{note} · {e.Gaps} known gaps</td><td>{tests}</td></tr>");
        }
        html.Append("</table><h2>Findings and next checks</h2><ul>");
        foreach(var group in Entries.SelectMany(e=>e.Findings).GroupBy(k=>k))
        {
            // Render only known descriptions, including when a checkpoint was edited.
            string description=group.Key switch
            {
                "voltage_drop" or "supply_disturbance"=>"Supply voltage dropped. Check whether affected devices share a supply and compare with an independent voltage recording.",
                "repeated_claim" or "address_conflict"=>"Address claim activity. Check for discovery requests and changed device identities before attributing a restart.",
                "gateway_loss" or "gateway_offset" or "skew" or "link"=>"Possible gateway timing or forwarding change. Compare both sides with matching units and reference frames.",
                "heading_pause" or "source_silence" or "stream_pause" or "unobserved"=>"Updates were interrupted or missing. Check receiver health and the reporting interval.",
                "sensor_drift" or "range" or "implausible_value"=>"Sensor readings diverged or exceeded their previous range. Verify calibration and units.",
                "alarm" or "alarm_recovery"=>"An alert changed. Confirm the condition and compare the panel indication with the source.",
                "firmware" or "identity" or "additional"=>"Reported equipment configuration changed. Compare with installation records.",
                "bus_load" or "timing_jitter" or "cadence" or "jitter"=>"Traffic timing changed. Check nominal bus rate and receiver buffering.",
                "startup_events"=>"A change accompanied an engine speed increase. Compare against a healthy start.",
                "watch" or "history" or "snapshot"=>"Coverage was sampled. Review gaps and source availability.",
                _=>"Review the corresponding evidence in the private investigation."
            };
            html.Append("<li>").Append(description).Append(" Entries with this observation · ").Append(group.Count()).Append("</li>");
        }
        if(!Entries.Any(e=>e.Findings.Length>0))html.Append("<li>Review the procedure checks against the equipment specification.</li>");
        html.Append("</ul><h2>Verification</h2><p>Compare like operating conditions. Check time uncertainty and missing evidence before attributing a fault. Simulated responses do not verify installed equipment.</p></html>");
        string name="Investigation-"+Guid.NewGuid().ToString("N")+".html";
        using(var output=new FileStream(Path.Combine(folder,name),FileMode.CreateNew,FileAccess.Write,FileShare.None))
        using(var writer=new StreamWriter(output))writer.Write(html);
        return name;
    }
}

internal sealed partial class AgentSession
{
    // One session may inspect multiple recordings sequentially. Run-scoped
    // references are resolved at append time and cannot be reused after open.
    sealed class Journal(string? client,InvestigationLog data)
    {
        internal readonly string? Client=client;
        internal InvestigationLog Data=data;
        internal readonly HashSet<string> Attached=[];
    }
    readonly Dictionary<string,Journal> journals=[];
    AgentReply LogAction(AgentCall call)
    {
        if(IsCurrent?.Invoke()==false)return WrongRun();
        var action=call.Get("action");string? id=call.Get("log");
        bool simulated=Source.Contains("simulation")||Source.Contains("virtual");
        try
        {
            if(action is "create" or "resume")
            {
                if(id!=null||journals.Count>=16)return InvalidStudy("Omit log for create or resume. Limit 16 logs per session.");
                InvestigationLog log;
                if(action=="resume")
                {
                    if(desktop||options.InvestigationDirectory==null)return Denied();
                    if(call.Get("checkpoint") is not string checkpoint)return InvalidStudy("Supply the saved checkpoint reference.");
                    log=InvestigationLog.Read(options.InvestigationDirectory,checkpoint);
                }
                else
                {
                    if(call.Get("objective") is not string text||string.IsNullOrWhiteSpace(text)||text.Any(char.IsControl))
                        return InvalidStudy("Specify a short investigation objective without identifiers.");
                    log=new(1,text.Trim(),[]);
                }
                id=KeyFor("log");journals.Add(id,new(call.Instance,log));
                return Result(new{log=id,entries=log.Entries.Length,objective=log.Objective,
                    next="Check monitor coverage, investigate evidence and append one reference at a time. A resumed log does not restore access."});
            }
            if(id==null||!journals.TryGetValue(id,out var journal)||journal.Client!=call.Instance)return Missing();
            var data=journal.Data;
            if(action=="review")
                return Paged(call,data.Entries,new{log=id,objective=data.Objective,entries=data.Entries.Length,
                    scope="Historical observations. Reconfirm current permissions and verify packet references independently.",
                    canSave=!desktop&&options.InvestigationDirectory!=null,canExport=!desktop&&options.Reports!=null});
            if(action=="save")
            {
                if(desktop||options.InvestigationDirectory==null)return Denied();
                return Result(new{log=id,checkpoint=data.Save(options.InvestigationDirectory),entries=data.Entries.Length});
            }
            if(action=="export")
            {
                if(desktop||options.Reports==null)return Denied();
                if(data.Entries.Length==0)return InvalidStudy("Attach evidence before exporting.");
                return Result(new{log=id,file=data.Export(options.Reports),entries=data.Entries.Length,redacted=true});
            }
            var caseId=call.Get("investigation");var pattern=call.Get("pattern");var result=call.Get("resultId");
            if((caseId==null?0:1)+(pattern==null?0:1)+(result==null?0:1)+(call.Flag("coverage")?1:0)!=1)
                return InvalidStudy("Append exactly one investigation, pattern, resultId or coverage snapshot.");
            string state=call.Get("assessment")??"pending";
            string? reference=caseId??pattern??result;
            if(data.Entries.Length>=64)return InvalidStudy("This log has 64 entries. Start a new investigation log.");
            InvestigationLog.Entry entry;
            if(caseId!=null)
            {
                var review=casebook.FirstOrDefault(c=>c.Id==caseId&&c.Client==call.Instance);
                if(review==null)return Missing();
                if(review.Measurements.Any(m=>!StillGranted(m)))return Denied();
                var points=review.Items.SelectMany(i=>i.Row.Item.Evidence).Distinct().Take(8)
                    .Select(p=>new InvestigationLog.Point(Network(p.Network),p.Sequence,p.Utc)).ToArray();
                entry=new("case",state,simulated,review.Items.Count,0,0,0,0,true,review.Measurements.Count,points,
                    review.Items.Select(r=>r.Row.Item.Kind).ToArray());
            }
            else if(pattern!=null)
            {
                var job=historyJob;
                if(job?.Client!=call.Instance||job?.Analysis is not {IsCompletedSuccessfully:true} task)return Missing();
                var report=task.Result;
                var item=report.Patterns.Select((p,i)=>(p,i)).FirstOrDefault(t=>Alias("pattern",job.ReportId+"|"+t.i)==pattern).p;
                if(item==null)return Missing();
                var points=item.Events.SelectMany(e=>e.Evidence).Where(p=>VisibleKey(p.Key,p.Unit)).Take(8)
                    .Select(p=>new InvestigationLog.Point(Alias("archive",p.Recording)+"."+Network(p.Network),p.Sequence,p.Utc)).ToArray();
                entry=new("pattern",state,false,item.Count,0,0,0,report.Gaps,report.Limited||report.Uncertain>0||report.Rejected>0,0,points,[item.Kind]);
            }
            else if(result!=null)
            {
                if(!TryProcedureEvidence(call,result,out var checks))return Missing();
                int passed=checks.Count(c=>c.Outcome=="Pass"),failed=checks.Count(c=>c.Outcome=="Fail");
                entry=new("procedure",state,checks.Any(c=>c.Simulated),checks.Length,passed,failed,
                    checks.Length-passed-failed,0,checks.Length!=passed+failed,0,[],[]);
            }
            else
            {
                if(SharedWatch?.Invoke() is {} watch)
                    entry=new("coverage",state,false,watch.Inputs.Length,0,0,0,watch.Gaps,watch.Dropped>0||watch.Error!=null||watch.Intervals.Length>0,0,[],["watch"]);
                else if(historyJob?.Client==call.Instance&&historyJob?.Building is {IsCompletedSuccessfully:true} task)
                {
                    var history=task.Result;
                    entry=new("coverage",state,false,history.Recordings.Length,0,0,0,history.Gaps,history.Limited||history.Uncertain>0||history.Rejected>0,0,[],["history"]);
                }
                else if(Replay!=null||Run.Inputs.Length>0)
                    entry=new("coverage",state,simulated,Run.Inputs.Length,0,0,0,0,true,0,[],["snapshot"]);
                else return Missing();
            }
            if(reference!=null&&!journal.Attached.Add(reference+"|"+state+"|"+entry.Observations+"|"+entry.Measurements))
                return Result(new{log=id,entries=data.Entries.Length,duplicate=true});
            journal.Data=data with{Entries=[..data.Entries,entry]};
            return Result(new{log=id,entries=journal.Data.Entries.Length,duplicate=false,entry.Type,entry.Limited});
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or JsonException)
        {return AgentReply.Error("log_unavailable","Check the local investigation folder, checkpoint reference and output space.");}
    }
}
