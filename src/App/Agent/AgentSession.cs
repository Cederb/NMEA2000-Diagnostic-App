using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Nmea.Diagnostics;

internal sealed record SharedConnection(string Network,string Protocol,string Health,bool Polling,long Count,long Rejected);
internal sealed record SharedCanInput(string Network,AdapterFeatures Features,CanBus Bus,bool Stopped);

internal sealed partial class AgentSession
{
    readonly AgentOptions options;
    readonly bool desktop,control;
    readonly Action? refresh;
    internal MarineRun Run {get;private set;}
    internal FleetReplay? Replay {get;private set;}
    internal string RunId {get;private set;}=Guid.NewGuid().ToString("N");
    internal string Source {get;set;}="empty";
    internal bool Playing {get;set;}
    internal bool Private=>options.Private;
    internal bool CanControl=>control;
    internal double PlaybackRate {get;set;}=1;
    internal string? Page {get;set;}
    internal Func<object?>? SharedRecording {get;init;}
    internal Func<IncidentSnapshot?>? SharedMonitor {get;init;}
    internal Action<WorkshopCheck>? SharedCheck {get;init;}
    internal Func<bool>? IsCurrent {get;set;}
    internal Func<SharedConnection[]>? SharedConnections {get;init;}
    internal Func<SharedCanInput[]>? SharedAdapters {get;init;}
    readonly byte[] key=RandomNumberGenerator.GetBytes(32);
    readonly Dictionary<(string,string),string> aliases=[];
    string Alias(string type,string local)
    {
        if(aliases.TryGetValue((type,local),out var alias))return alias;
        alias=type+"_"+Convert.ToHexString(HMACSHA256.HashData(key,Encoding.UTF8.GetBytes(RunId+type+local)).AsSpan(0,10));
        if(aliases.Count<65536)aliases.Add((type,local),alias);
        return alias;
    }
    string Network(string name)=>Alias("net",name);
    string Signal(string id)=>Alias("sig",id);
    internal AgentSession(AgentOptions options,MarineRun? shared=null,FleetReplay? cursor=null,bool control=false,Action? refresh=null)
    {
        this.options=options;desktop=shared!=null;this.control=!desktop||control;
        this.refresh=refresh;Run=shared??new();Replay=cursor;
    }

    internal static AgentReply WrongRun()=>AgentReply.Error("stale_run","Run replaced. Use marine_status and obtain new references.");
    internal static AgentReply Denied()=>AgentReply.Error("permission","The operator has not enabled this action.");
    internal static AgentReply Missing()=>AgentReply.Error("missing_reference","Reference expired, unavailable or outside this scope. Refresh marine_status and request fresh signal, equipment or finding references.");
    internal static AgentReply Gone()=>AgentReply.Error("packet_evicted","No such packet in the retained window. Replay a recording closer to its observation.");
    internal AgentReply Result(object data)=>AgentReply.Done(new {runId=RunId,source=Source,observedUtc=Run.Now==default?(DateTime?)null:Run.Now,
        elapsedSeconds=Replay==null?null:(double?)(Run.Now-Replay.Start).TotalSeconds,privacy=options.Private?"private":"minimized",data});

    AgentReply? Validate(AgentCall call,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var tool=AgentTools.Find(call.Name,desktop);
        if(tool==null)return AgentReply.Error("invalid_arguments","Unknown tool for this session. Check tools/list.");
        if(tool.Problem(call.Arguments) is string problem)return AgentReply.Error("invalid_arguments",problem);
        if(tool.Changes && !control)return Denied();
        if(call.Get("runId") is string expected && expected!=RunId)return WrongRun();
        return null;
    }

    internal AgentReply Execute(AgentCall call,CancellationToken cancel,Func<AgentCall,AgentReply>? drive=null)
    {
        if(IsMediaTool(call.Name))
            return ExecuteMediaAsync(call,cancel,background:false).GetAwaiter().GetResult();
        if(call.Name is "marine_test_evaluate" or "marine_test_log")
            return CheckResponses(call,cancel,false).GetAwaiter().GetResult();
        if(IsProcedureTool(call.Name))return Procedure(call,cancel,false).GetAwaiter().GetResult();
        if(IsStudyTool(call.Name))
            return Investigate(call,cancel,false).GetAwaiter().GetResult();
        if(Validate(call,cancel) is {} problem)return problem;
        if(call.Name.StartsWith("marine_output_",StringComparison.Ordinal))return ExchangeCommand(call);
        if(call.Name.StartsWith("bench_",StringComparison.Ordinal))return BenchCommand(call,cancel);
        if(call.Get("network") is string n && !Run.Inputs.Any(i=>Network(i.Network)==n))return Missing();
        if(desktop && call.Name is "marine_show" or "marine_seek" or "marine_playback")return drive?.Invoke(call)??Denied();
        return call.Name switch
        {
            "marine_status"=>Status(call),
            "marine_investigation_log"=>LogAction(call),
            "marine_triage"=>Triage(call),
            "marine_scan"=>Scan(call,cancel),
            "marine_equipment"=>Equipment(call),
            "marine_candidates"=>Candidates(call),
            "marine_evidence"=>Evidence(call),
            "marine_open"=>Open(call,cancel),
            "marine_seek"=>Seek(call.Number("seconds"),cancel),
            "marine_compare"=>Compare(call),
            "marine_unlink"=>Unlink(call),
            "marine_traffic"=>Traffic(call),
            "marine_signals"=>Signals(call),
            "marine_findings"=>Findings(call),
            "marine_gateways"=>Gateways(call),
            "marine_history"=>History(call),
            "marine_packet"=>Packet(call),
            "marine_energy"=>Energy(call),
            "marine_switches"=>Switches(call),
            "marine_catalog"=>Catalog(call),
            "marine_summary"=>Summary(),
            "marine_test_results"=>Paged(call,loggedChecks.AsEnumerable().Reverse(),new{total=loggedChecks.Count}),
            "marine_report"=>Report(cancel),
            _=>Denied()
        };
    }

    AgentReply Status(AgentCall? call=null)=>Result(new
    {
        mode=desktop?"desktop":"offline",canControl=control,canSaveReport=!desktop && options.Reports!=null,canSaveInvestigation=!desktop && options.InvestigationDirectory!=null,
        startupCaptures=options.Captures.Length,canOpen=!desktop,playing=Playing,page=Page,
        playbackRate=desktop&&Replay!=null?(double?)PlaybackRate:null,
        permissions=new{canSeek=control&&Replay!=null,canNavigate=desktop&&control,canCompare=control,
            canReadRaw=Private,canScan=!desktop&&Replay!=null,canPrepareVirtual=control,canConnect=false,
            canReadMedia=MediaPermission()!=null},
        retention=Retention(Run),visibleSignals=Run.Signals.Count(Visible),withheldSignals=Run.Signals.Count(v=>!Visible(v)),
        startUtc=Run.Start==default?(DateTime?)null:Run.Start,endUtc=Replay?.End,
        durationSeconds=Replay==null?null:(double?)(Replay.End-Replay.Start).TotalSeconds,
        recording=SharedRecording?.Invoke(),
        incidentMonitor=SharedMonitor?.Invoke(),
        baselineAvailable=ReferenceBaseline!=null,
        conditions=options.Conditions?.Names.Select(name=>new{condition=Alias("condition",name),
            label=Private||OperatingLibrary.Presets.Contains(name)?name:null}),
        output=OutputStatus(call),
        connections=SharedConnections?.Invoke().Select(c=>new {network=Network(c.Network),c.Protocol,c.Health,c.Polling,c.Count,c.Rejected}).ToArray(),
        adapters=SharedAdapters?.Invoke().Select(a=>new {network=Network(a.Network),capabilityScope="driver",capabilities=a.Features,
            nominalKbps=a.Bus.Kbps,dataKbps=a.Bus.DataKbps,requestedMode=a.Features.ListenOnly?"Silent":null,modeVerified=false,stopped=a.Stopped}).ToArray(),
        inputs=Run.Inputs.Select(i=>new {network=Network(i.Network),name=options.Private?i.Network:null,i.Protocol,
            packets=i.Count,i.Rejected,lastUtc=i.Last,ageSeconds=Math.Max(0,(Run.Now-i.Last).TotalSeconds)}),
        signals=Run.Signals.Length,comparisons=Run.Diagnostics.Links.Count(),
        next=Source=="empty"&&!desktop?"Call marine_open with source demo, serial or approved captures.":
            "Call marine_triage for active problems. Use marine_equipment to explore sources and marine_evidence for supporting packets."
    });

    AgentReply Open(AgentCall call,CancellationToken cancel)
    {
        bool demo=call.Get("source")=="demo",align=call.Flag("alignStarts");
        if(Bench.Running)return AgentReply.Error("bench_busy","Stop the bench before changing source.");
        bool bench=call.Get("source")=="bench",serial=call.Get("source")=="serial";
        if(bench && (align || Bench.Physical || Bench.Status().State!="Completed"))
            return AgentReply.Error("bench_missing","Complete a virtual run and omit alignment.");
        if(!demo && !serial && !bench && options.Captures.Length==0)return AgentReply.Error("no_captures","Configure --capture PATH at launch or open the demo.");
        if((demo || serial) && align)return AgentReply.Error("alignment","Demo already uses aligned starts. Omit alignStarts.");
        if(call.Get("source")=="history")
        {
            if(align||options.Captures.Any(path=>!path.EndsWith(".marine",StringComparison.OrdinalIgnoreCase)))
                return InvalidStudy("History requires .marine recordings in original UTC.");
            ReplaceMedia(false,default,cancel);
            Run=new();Replay=null;RunId=Guid.NewGuid().ToString("N");aliases.Clear();
            Bench.Reset();recording=null;scan=null;loggedChecks.Clear();checkReceipts.Clear();
            ResetCases();ClearHistoryJob();Source="indexed history";
            return Status();
        }
        bool text=options.Captures.Any(p=>Path.GetExtension(p).ToLowerInvariant() is ".txt" or ".log" or ".nmea");
        var cursor=bench||serial||demo?new FleetReplay(bench?Bench.Tape():serial?SerialWorkshop.Create():MarineExample.Create(cancel)):
            FleetReplay.Open(options.Captures,align,cancel,anonymizeNames:true);
        cancel.ThrowIfCancellationRequested();
        var next=new MarineRun();
        if(serial)SerialWorkshop.Open(next,cursor,cancel);
        else if(demo)
        {
            cursor.Advance(next,cursor.Start.AddSeconds(3),token:cancel);
            var original=next.Signals.First(v=>v.Network=="Engines"&&v.Address==0&&v.Metric=="engine.rpm");
            var target=next.Signals.First(v=>v.Network=="Bridge"&&v.Metric=="engine.rpm");
            next.Diagnostics.Link(new(original.Id,target.Id,50,1.2));
            cursor.Advance(next,cursor.Start.AddSeconds(17),token:cancel);
        }
        else cursor.Advance(next,cursor.Start,token:cancel);
        cancel.ThrowIfCancellationRequested();
        ReplaceMedia(!bench&&!serial&&!demo&&!align,cursor.Start,cancel);
        Run=next;Replay=cursor;RunId=Guid.NewGuid().ToString("N");aliases.Clear();
        if(!bench)Bench.Reset();
        recording=null;scan=null;loggedChecks.Clear();checkReceipts.Clear();
        ResetCases();ClearHistoryJob();
        Source=bench?"virtual bench":serial?"simulation · serial workshop":demo?"simulation · aligned starts":(align?"recording · aligned starts":"recording · UTC")+
            (text?" · estimated text cadence":"");
        return Status();
    }

    AgentReply Seek(double seconds,CancellationToken cancel)
    {
        if(Replay==null||!InRange(seconds))return BadTime();
        // Keep the active cursor intact if cancellation arrives halfway through a large rebuild.
        var next=Run.ForReplay();
        var cursor=Replay.Fork();
        cursor.Advance(next,AtSeconds(Replay.Start,seconds),token:cancel);
        cancel.ThrowIfCancellationRequested();
        Replay=cursor;Run=next;
        return Status();
    }
    internal void Rebind(MarineRun run,FleetReplay replay){Run=run;Replay=replay;}
    // AddSeconds truncates the fractional part separately. At exact packet boundaries
    // such as 4.8 seconds that can select the previous audio block by a single tick.
    internal static DateTime AtSeconds(DateTime start,double seconds)=>
        start.AddTicks(Math.Min(DateTime.MaxValue.Ticks-start.Ticks,(long)Math.Round(seconds*TimeSpan.TicksPerSecond)));
    internal bool InRange(double seconds)=>Replay!=null && seconds>=0 && seconds<=(Replay.End-Replay.Start).TotalSeconds;
    internal static AgentReply BadTime()=>AgentReply.Error("invalid_time","Choose an elapsed time within the replay bounds reported by marine_status.");

    AgentReply Compare(AgentCall call)
    {
        var a=FindSignal(call.Get("original"));var b=FindSignal(call.Get("translated"));
        if(a==null||b==null)return Missing();
        var pair=new GatewayPair(a.Id,b.Id,call.Number("tolerance"),call.Number("maxOffset"));
        var result=Run.Diagnostics.Compare(pair,Index());
        if(result.State is "Incompatible" or "Insufficient" or "Missing")
            return AgentReply.Error("incompatible","Choose two different, fresh, verified numeric signals with matching units, metric and reference.");
        Run.Diagnostics.Link(pair);scan=null;
        Run.Diagnostics.Update(Run.Now,Run.Signals);
        refresh?.Invoke();
        return Result(Gateway(pair,result,a,b));
    }
    AgentReply Unlink(AgentCall call)
    {
        var index=Index();
        var link=Run.Diagnostics.Links.FirstOrDefault(l=>Signal(l.Translated)==call.Get("translated"));
        if(link==null || !index.TryGetValue(link.Original,out var a) || !Visible(a) ||
            !index.TryGetValue(link.Translated,out var b) || !Visible(b))return Missing();
        Run.Diagnostics.Unlink(link.Translated);scan=null;
        Run.Diagnostics.Update(Run.Now,Run.Signals);
        refresh?.Invoke();
        return Result(new{removed=true});
    }

    AgentReply Report(CancellationToken cancel)
    {
        if(options.Reports==null||desktop)return Denied();
        if(Replay==null)return AgentReply.Error("no_run","Call marine_open before creating a report.");
        string html=ServiceReport.Render(new ServiceJob("Offline review"),Run,Source);
        if(loggedChecks.Count>0)html=WorkshopReport.AppendChecks(html,loggedChecks);
        html=AppendInvestigations(html);
        string name="Marine-"+Guid.NewGuid().ToString("N")+".html";
        cancel.ThrowIfCancellationRequested();
        using(var stream=new FileStream(Path.Combine(options.Reports,name),FileMode.CreateNew,FileAccess.Write,FileShare.None))
        using(var writer=new StreamWriter(stream))writer.Write(html);
        return Result(new{file=name,redacted=true,manualChecks="Pending"});
    }
    AgentReply Summary()=>Result(new
    {
        visibleSignals=Run.Signals.Count(Visible),withheldSignals=Run.Signals.Count(v=>!Visible(v)),
        packets=Run.Inputs.Sum(i=>i.Count),rejected=Run.Inputs.Sum(i=>i.Rejected),
        systems=Run.Signals.GroupBy(v=>v.System).Select(g=>new{system=g.Key.ToString(),signals=g.Count(),
            stale=g.Count(v=>v.Stale),unverified=g.Count(v=>v.Tentative),alerts=g.Count(v=>v.Alarm&&!v.Stale)}),
        incidents=Run.Diagnostics.History.Select(f=>f.State).Concat(Run.Findings.Select(f=>f.Finding.State.ToString()))
            .GroupBy(s=>s).ToDictionary(g=>g.Key,g=>g.Count()),
        gatewayPairs=Run.Diagnostics.Links.Count(),energyMeters=Run.Flows.Length,
        caveats="Sampled and bounded. Verify time alignment and reference instruments. Gaps interrupt continuity. No manual checks or hardware validation."
    });
}
