using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

internal sealed partial class AgentSession
{
    internal Func<IncidentEvent[]>? SharedEvents {get;init;}
    internal Func<VesselBaseline?>? SharedBaseline {get;init;}
    VesselBaseline? ReferenceBaseline=>desktop?SharedBaseline?.Invoke():options.Baseline;
    internal FlightRule? ProposedRule {get;private set;}
    sealed record Clue(string Id,StudyFinding Item);
    sealed record ReviewScan(string Id,string? Client,object Coverage,Clue[] Faults,Clue[]? Changes,
        Dictionary<(string,long),MarineValue[]> Samples,VesselTopology Map);
    sealed record Assessment(Clue Row,string State);
    sealed class ReviewCase(string id,string? client)
    {
        internal readonly string Id=id;
        internal readonly string? Client=client;
        internal readonly List<Assessment> Items=[];
        internal readonly List<Measurement> Measurements=[];
        internal bool Submitted;
    }
    readonly List<ReviewCase> casebook=[];
    ReviewScan? latestReview;
    bool reviewing;
    internal static bool IsStudyTool(string name)=>name is "marine_monitor_status" or "marine_correlate" or "marine_baseline_compare"
        or "marine_incidents" or "marine_incident_evidence" or "marine_investigation" or "marine_report_prepare" or "marine_trigger_prepare" or "marine_search_history" or "marine_recurring" or "marine_topology";
    void ResetCases(){ResetProcedures();latestReview=null;casebook.Clear();measurements.Clear();ProposedRule=null;}
    static string KeyFor(string category)=>category+"_"+Guid.NewGuid().ToString("N");
    static AgentReply InvalidStudy(string detail)=>AgentReply.Error("invalid_arguments",detail);

    internal async Task<AgentReply> Investigate(AgentCall call,CancellationToken cancel,bool background)
    {
        if(Validate(call,cancel) is {} problem)return problem;
        if(call.Name is "marine_search_history" or "marine_recurring")return await SearchHistory(call,cancel);
        if(call.Name=="marine_monitor_status")
        {
            var watch=SharedMonitor?.Invoke();
            return Result(new{available=watch!=null,watch,backgroundWatch=WatchHealth(),canArm=false,proposal=ProposedRule!=null,
                baselineAvailable=ReferenceBaseline!=null,scan=latestReview?.Client==call.Instance?latestReview?.Id:null,
                note="The operator selects inputs, storage and media. Open a saved event locally to share its packets."});
        }
        if(call.Name=="marine_trigger_prepare")return Propose(call);
        if(call.Name=="marine_incidents"&&call.Get("source")=="monitor")
        {
            if(call.Get("scanId")!=null)return InvalidStudy("Use either monitor or scanId.");
            var rows=SharedEvents?.Invoke()??[];
            return Paged(call,rows.Reverse().Select(e=>new{e.TriggerUtc,e.Reason,e.Rows,e.Bytes,e.Shortened,e.Result}),
                new{available=SharedMonitor?.Invoke()!=null,scope="Current watch metadata only. Ask the operator to open an event for analysis."});
        }
        if(call.Name=="marine_correlate")
        {
            if(reviewing)return AgentReply.Error("busy","A scan is running.");
            if(Replay==null&&!Run.Traffic.Any())return AgentReply.Error("no_run","Load a recording or wait for traffic.");
            DateTime? Offset(string field)=>call.Arguments.TryGetProperty(field,out var t)&&InRange(t.GetDouble())?AtSeconds(Replay!.Start,t.GetDouble()):null;
            bool fromSet=call.Arguments.TryGetProperty("fromSeconds",out _),endSet=call.Arguments.TryGetProperty("throughSeconds",out _);
            if((fromSet||endSet)&&Replay==null)return InvalidStudy("Choose offsets only for a replay.");
            var from=Offset("fromSeconds");var through=Offset("throughSeconds");
            if(fromSet&&from==null||endSet&&through==null||from>through)return BadTime();
            var owner=Run;var source=StudySource.Capture(Run,Replay);
            var baseline=ReferenceBaseline;
            var condition=call.Get("condition");
            var mode=condition==null?null:options.Conditions?.Names.FirstOrDefault(n=>Alias("condition",n)==condition);
            if(condition!=null&&mode==null)return Missing();
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(desktop?4:15));
            reviewing=true;
            try
            {
                ReviewScan Compute()
                {
                    var token=timeout.Token;
                    var slice=source.Scan(token,from,through);
                    static Clue[] Tag(StudyFinding[] items)=>items.Select(x=>new Clue(KeyFor("incident"),x)).ToArray();
                    var faults=Tag(FaultCorrelation.Analyze(slice,token));
                    var selected=mode==null?baseline:options.Conditions!.Load(mode);
                    var changes=selected==null?null:Tag(selected.Compare(slice,token));
                    var refs=faults.Concat(changes??[]).SelectMany(r=>r.Item.Evidence).Select(e=>(e.Network,e.Sequence)).ToHashSet();
                    var samples=new Dictionary<(string,long),MarineValue[]>();
                    foreach(var f in slice.Frames)
                    {
                        var key=(f.Packet.Network,f.Packet.Sequence);
                        if(refs.Contains(key))samples[key]=f.Values.Where(Visible).Take(12).ToArray();
                    }
                    var coverage=new{slice.Start,slice.End,slice.Live,slice.Truncated,slice.Gaps,slice.Rejected,slice.Uncertain,
                        inputs=slice.Run.Inputs.Length,packets=slice.Frames.Length,condition,baselineAvailable=changes!=null,
                        note="One independent scan. Check gaps, timing and operating conditions. Observations do not prove causation."};
                    return new(KeyFor("scan"),call.Instance,coverage,faults,changes,samples,VesselTopology.Build(slice,token));
                }
                var review=background?await Task.Run(Compute,timeout.Token):Compute();
                timeout.Token.ThrowIfCancellationRequested();
                if(Run!=owner||IsCurrent?.Invoke()==false||ReferenceBaseline!=baseline)return WrongRun();
                latestReview=review;
                return FindingsPage(call,review,false);
            }
            catch(OperationCanceledException) when(!cancel.IsCancellationRequested)
            {return AgentReply.Error("scan_timeout","Choose a shorter replay interval.");}
            catch(Exception e) when(e is IOException or InvalidDataException or ArgumentException or InvalidOperationException or UnauthorizedAccessException)
            {return AgentReply.Error("incomplete_scan","No usable evidence in this interval. Verify recording coverage and choose a different time range.");}
            finally{reviewing=false;}
        }
        if(call.Name is "marine_investigation" or "marine_report_prepare")return ReviewAction(call);
        var scan=FindScan(call);
        if(scan==null)return AgentReply.Error("stale_scan","Call marine_correlate and use its current data.context.scanId.");
        if(call.Name=="marine_topology")return ShowTopology(call,scan);
        if(call.Name=="marine_incident_evidence")
        {
            if(FindClue(scan,call.Get("incident")) is not {} row)return Missing();
            var f=row.Item;
            return Result(new{scanId=scan.Id,incident=row.Id,f.Title,f.Confidence,f.Kind,
                observation=Private?Clip(f.Observation,640):null,f.Alternative,f.Next,scan.Coverage,
                evidence=f.Evidence.Select(e=>new{network=Network(e.Network),e.Sequence,e.Utc,detail=Private?Clip(e.Detail):null,
                    readings=scan.Samples.GetValueOrDefault((e.Network,e.Sequence),[]).Select(v=>new{metric=Clip(v.Metric),unit=Clip(v.Unit,25),
                        value=v.Value is double n&&double.IsFinite(n)?(double?)n:null,v.Utc,v.Sequence,v.Stale,v.Alarm,v.Tentative,validity=v.Validity.ToString()})})});
        }
        return FindingsPage(call,scan,call.Name=="marine_baseline_compare");
    }
    ReviewScan? FindScan(AgentCall call)=>latestReview is {} s&&s.Client==call.Instance&&
        (call.Get("scanId")==s.Id||call.Name=="marine_incidents"&&call.Get("scanId")==null)?s:null;
    static Clue? FindClue(ReviewScan scan,string? reference)=>scan.Faults.Concat(scan.Changes??[]).FirstOrDefault(f=>f.Id==reference);
    object DescribeClue(Clue row)
    {
        var f=row.Item;
        var first=f.Evidence.FirstOrDefault();
        return new{incident=row.Id,f.Kind,f.Title,f.Confidence,firstUtc=first?.Utc,network=first==null?null:Network(first.Network),
            sequence=first?.Sequence,observations=f.Evidence.Length,observation=Private?Clip(f.Observation,400):null};
    }
    AgentReply FindingsPage(AgentCall call,ReviewScan scan,bool comparison)
    {
        var rows=comparison?scan.Changes:scan.Faults;
        return Paged(call,(rows??[]).Select(DescribeClue),new{scanId=scan.Id,scan.Coverage,total=rows?.Length??0,available=rows!=null,
            next=rows==null?"Select a local baseline or start with --baseline, then repeat marine_correlate.":
                "Use marine_incident_evidence with scanId and incident. Save observations before the next scan."});
    }

    AgentReply Propose(AgentCall call)
    {
        try
        {
            string LocalNetwork(string? id)
            {
                if(id==null)return "";
                return Run.Inputs.FirstOrDefault(i=>Network(i.Network)==id)?.Network??throw new ArgumentException("Choose a network from marine_status.");
            }
            var conditions=new List<FlightCondition>();
            bool scoped=false;
            foreach(var item in call.Arguments.GetProperty("conditions").EnumerateArray())
            {
                var c=new AgentCall("condition",item);
                double N(string key)=>item.TryGetProperty(key,out var v)?v.GetDouble():0;
                var a=c.Get("signal") is {} one?FindSignal(one)??throw new ArgumentException("Refresh the signal reference."):null;
                var b=c.Get("peerSignal") is {} two?FindSignal(two)??throw new ArgumentException("Refresh the peer reference."):null;
                string net=LocalNetwork(c.Get("network")),peer=LocalNetwork(c.Get("peer"));
                string metric=c.Get("metric")??a?.Metric??b?.Metric??"",unit=c.Get("unit")??a?.Unit??b?.Unit??"";
                if(a!=null&&(net!=""&&net!=a.Network||metric!=a.Metric||unit!=a.Unit)||
                    b!=null&&(peer!=""&&peer!=b.Network||metric!=b.Metric||unit!=b.Unit))
                    return InvalidStudy("Check that sources use the selected networks, metric and unit.");
                if(metric!=""&&!Private&&(!allowed.Contains(metric)||!units.Contains(unit)))return Denied();
                var condition=new FlightCondition(c.Get("kind")!,a?.Network??net,metric,unit,N("limit"),c.Int("windowMs",1000),
                    c.Int("holdMs"),N("hysteresis"),b?.Network??peer,c.Int("pgn"),item.TryGetProperty("address",out _)?c.Int("address"):null,
                    c.Int("frequencyHz"),a?.Id??"",b?.Id??"",c.Int("freshMs",2000));
                if(condition.Numeric&&!item.TryGetProperty("limit",out _))return InvalidStudy("Supply a numeric limit.");
                scoped|=condition.Network!=""||condition.Peer!="";
                conditions.Add(condition);
            }
            var rule=new FlightRule(call.Get("join")!,conditions.ToArray(),call.Int("sequenceMs",2000),call.Int("cooldownMs"));
            rule.Validate();
            ProposedRule=rule;
            return Result(new{valid=true,armed=false,staged=desktop,requiresLocalReview=true,rule.NeedsAudio,rule.NeedsVideo,
                conditions=conditions.Count,rule.Join,document=Private||!scoped?rule.ToJson():null,
                next=desktop?"The operator can review the proposal in Incident monitor. Arming and media selection remain local.":
                    scoped&&!Private?"Scoped network labels are withheld. Prepare on the shared desktop to review locally.":"Save document as JSON for local review in the trigger editor."});
        }
        catch(ArgumentException e){return InvalidStudy(e.Message);}
    }
}
