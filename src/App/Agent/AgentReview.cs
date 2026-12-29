using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Nmea.Diagnostics;

internal sealed partial class AgentSession
{
    static object Retention(MarineRun run)
    {
        var packets=run.Traffic.ToArray();
        return new{retained=packets.Length,limit=4096,oldestUtc=packets.LastOrDefault()?.Packet.Utc,
            newestUtc=packets.FirstOrDefault()?.Packet.Utc,gaps=packets.Count(w=>w.Packet.Gap!=null),
            rejected=packets.Count(w=>w.Rejected),maxSamplesPerSignal=240};
    }
    object Point(MarineValue v)=>new
    {
        network=Network(v.Network),signal=Signal(v.Id),metric=Clip(v.Metric),unit=Clip(v.Unit,25),
        value=v.Value is double n&&double.IsFinite(n)?(double?)n:null,
        v.Sequence,v.Utc,v.Pgn,v.Spn,v.Instance,v.Stale,v.Alarm,v.Tentative,validity=v.Validity.ToString()
    };
    MarineValue[] Samples(MarineValue v)=>Run.Diagnostics.Samples(v.Id)
        .Where(x=>Visible(x)&&x.Unit==v.Unit&&x.Metric==v.Metric&&x.Value is double n&&double.IsFinite(n)).ToArray();
    object Trend(MarineValue v,MarineValue[] samples)
    {
        var first=samples.FirstOrDefault();
        var last=samples.LastOrDefault();
        double? delta=first!=null && last!=null && samples.Length>1?MarineDiagnostics.Difference(first,last):null;
        return new{signal=Signal(v.Id),metric=Clip(v.Metric),unit=Clip(v.Unit,25),retained=samples.Length,
            firstUtc=first?.Utc,lastUtc=last?.Utc,first=first?.Value,last=last?.Value,
            minimum=samples.Min(x=>x.Value),maximum=samples.Max(x=>x.Value),
            change=delta.HasValue&&double.IsFinite(delta.Value)?delta:null,
            scope="Retained valid numeric samples only. Change is last minus first with direction and time wrap where applicable."};
    }
    internal bool HasVisiblePair(MarineValue translated)=>Run.Diagnostics.Links.Any(p=>p.Translated==translated.Id &&
        Run.Signals.Any(v=>v.Id==p.Original&&Visible(v)));
    string EquipmentRef(MarineValue v)=>Alias("eq",v.Network+"\0"+(string.IsNullOrEmpty(v.EquipmentId)?v.Source:v.EquipmentId));
    internal MarineValue? FindEquipment(string id)=>Run.Signals.FirstOrDefault(v=>Visible(v)&&EquipmentRef(v)==id);
    AgentReply Equipment(AgentCall c)
    {
        var groups=Run.Signals.Where(v=>Visible(v)&&Within(c,v.Network) &&
            (c.Get("protocol") is not string protocol || protocol==v.Protocol))
            .GroupBy(EquipmentRef).OrderBy(g=>Network(g.First().Network)).ThenBy(g=>g.Key);
        IEnumerable<object> Rows()
        {
            foreach(var group in groups)
            {
                var latest=group.MaxBy(v=>v.Utc)!;
                var metrics=group.Select(v=>v.Metric).Distinct().Order().ToArray();
                var systems=group.Select(v=>v.System.ToString()).Distinct().Order().ToArray();
                if(!Match(c,latest.Protocol+" "+string.Join(" ",systems)+" "+string.Join(" ",metrics)+
                    (Private?" "+latest.Source+" "+latest.Network:"")))continue;
                yield return new{equipment=group.Key,network=Network(latest.Network),
                    latest.Protocol,systems,signals=group.Count(),lastUtc=latest.Utc,stale=group.Count(v=>v.Stale),
                    alerts=group.Count(v=>v.Alarm&&!v.Stale),unverified=group.Count(v=>v.Tentative),
                    metrics=metrics.Take(10).Select(m=>Clip(m,64)),metricCount=metrics.Length,
                    source=Private?Clip(latest.Source):null};
            }
        }
        return Paged(c,Rows(),new{scope="Visible readings grouped by observed equipment identity. A group need not be a unique physical device."});
    }

    AgentReply Candidates(AgentCall c)
    {
        var a=FindSignal(c.Get("signal"));
        if(a==null)return Missing();
        var index=Index();
        IEnumerable<object> Rows()
        {
            foreach(var b in index.Values.Where(v=>Visible(v)&&Within(c,v.Network)&&MarineDiagnostics.Compatible(a,v))
                .OrderBy(v=>v.Network==a.Network).ThenBy(v=>Math.Abs((v.Utc-a.Utc).TotalSeconds)))
            {
                var result=Run.Diagnostics.Compare(new(a.Id,b.Id,0,1),index);
                if(result.Difference is not double difference || !double.IsFinite(difference))continue;
                yield return new{candidate=Point(b),difference,result.SkewSeconds,sameNetwork=a.Network==b.Network,
                    alreadyLinked=Run.Diagnostics.Links.Any(p=>p.Original==a.Id&&p.Translated==b.Id)};
            }
        }
        return Paged(c,Rows(),new{original=Point(a),reference=MarineDiagnostics.ComparisonKey(a).Reference,
            next="Confirm these measure the same physical quantity. Only then use marine_compare with explicit tolerance and maxOffset."});
    }

    // One identity and one projection for triage, a recording scan, evidence and desktop selection.
    sealed record Issue(string Key,string Check,Severity Level,string State,string Confidence,DateTime First,DateTime Last,
        string Next,string? Cause,MarineValue[] Readings,NetworkIssue? NetworkIssue=null);
    static IEnumerable<Issue> Issues(MarineRun run)
    {
        foreach(var f in run.Diagnostics.History)
            yield return new(f.Id+f.Started.Ticks,f.Check,f.Severity,f.State,f.Confidence,f.Started,f.Last,
                f.Action,f.Cause,f.Evidence);
        foreach(var entry in run.Findings)
        {
            var f=entry.Finding;
            yield return new(entry.Network+f.Id,f.Code,f.Severity,f.State.ToString(),"Network",
                f.FirstUtc,f.LastUtc,f.NextCheck,f.Reason,[],entry);
        }
    }
    string IssueRef(Issue i)=>Alias("issue",(i.NetworkIssue!=null?"network/":"rule/")+i.Key+"/"+i.First.Ticks);
    Issue? FindIssue(string id)=>Issues(Run).FirstOrDefault(i=>IssueRef(i)==id);
    internal string? FindingKey(string id)=>FindIssue(id)?.Key;
    double? Seconds(DateTime utc)=>Replay==null?null:Math.Clamp((utc-Replay.Start).TotalSeconds,0,(Replay.End-Replay.Start).TotalSeconds);
    object Describe(Issue i,bool brief=false)
    {
        var evidence=i.Readings.Where(Visible).ToArray();
        var issue=i.NetworkIssue;
        var stream=issue?.Finding.Stream;
        return new{finding=IssueRef(i),i.Check,severity=i.Level.ToString(),i.State,i.Confidence,
            firstUtc=i.First,lastUtc=i.Last,firstSeconds=Seconds(i.First),lastSeconds=Seconds(i.Last),
            seconds=(i.Last-i.First).TotalSeconds,network=issue!=null?Network(issue.Network):null,pgn=stream?.Pgn,
            firstSequence=issue?.Finding.FirstSequence,lastSequence=issue?.Finding.LastSequence,
            cause=Private?Clip(i.Cause,260):null,
            nextCheck=Private||issue==null?Clip(i.Next,260):"Inspect the source packets and stream timing.",
            evidence=evidence.Take(brief?2:4).Select(v=>brief?Point(v):Reading(v)),
            visibleEvidence=evidence.Length,withheld=i.Readings.Length-evidence.Length};
    }
    IEnumerable<Issue> FilterIssues(IEnumerable<Issue> source,AgentCall c)
    {
        foreach(var i in source)
        {
            if(c.Flag("activeOnly")&&i.State!="Active")continue;
            if(c.Get("finding") is string id && IssueRef(i)!=id)continue;
            if(c.Get("network")!=null && !(i.NetworkIssue!=null?Within(c,i.NetworkIssue.Network):
                i.Readings.Any(v=>Within(c,v.Network))))continue;
            if(!Match(c,$"{i.Check} {i.Level} {i.State} {i.Confidence} {i.NetworkIssue?.Finding.Stream?.Pgn} "+
                string.Join(" ",i.Readings.Where(Visible).Select(v=>$"{v.Metric} {v.Pgn} {v.Spn}"))))continue;
            yield return i;
        }
    }
    AgentReply Findings(AgentCall c)
    {
        if(c.Get("finding") is string id && FindIssue(id)==null)return Missing();
        return Paged(c,FilterIssues(Issues(Run),c).Select(i=>Describe(i)));
    }
    // Paging and filtering a large recording must not rebuild it for every request.
    // Keep only the bounded retained incidents. Source and comparison changes invalidate the cache.
    sealed record ScanSummary(DateTime ThroughUtc,int Packets,Issue[] Issues);
    ScanSummary? scan;
    AgentReply Scan(AgentCall c,CancellationToken cancel)
    {
        if(Replay==null)return AgentReply.Error("no_run","Call marine_open before scanning a recording.");
        double through=c.Arguments.TryGetProperty("throughSeconds",out _)?c.Number("throughSeconds"):(Replay.End-Replay.Start).TotalSeconds;
        if(!InRange(through))return BadTime();
        var target=AtSeconds(Replay.Start,through);
        if(scan?.ThroughUtc!=target)
        {
            var fork=Replay.Fork();
            var snapshot=Run.ForReplay();
            fork.Advance(snapshot,target,token:cancel);
            cancel.ThrowIfCancellationRequested();
            scan=new(snapshot.Now,fork.Consumed,Issues(snapshot).OrderBy(i=>i.First).ToArray());
        }
        var matches=FilterIssues(scan.Issues,c).ToArray();
        return Paged(c,matches.Select(i=>Describe(i,true)),new{throughSeconds=through,scan.ThroughUtc,
            scan.Packets,matched=matches.Length,active=matches.Count(i=>i.State=="Active"),
            next="Cursor unchanged. Use marine_seek near firstSeconds, then refresh marine_findings before resolving evidence.",
            scope="Retained incidents at scan end, ordered by onset. Sampling and bounded history can omit short or early events."});
    }
    AgentReply Triage(AgentCall c)
    {
        int count=c.Int("limit",5);
        var issues=Issues(Run).Where(i=>i.State=="Active").OrderByDescending(i=>i.Level).ThenByDescending(i=>i.First).ToArray();
        var index=Index();
        var gaps=Run.Traffic.Where(w=>w.Packet.Gap!=null).Take(count).Select(PacketInfo);
        int missing=Run.Diagnostics.Links.Count(p=>!index.ContainsKey(p.Original)||!index.ContainsKey(p.Translated));
        var links=Run.Diagnostics.Links.Where(p=>index.TryGetValue(p.Original,out var a)&&Visible(a)&&
            index.TryGetValue(p.Translated,out var b)&&Visible(b)).Select(p=>(pair:p,result:Run.Diagnostics.Compare(p,index)))
            .OrderBy(x=>x.result.State=="Matched").ToArray();
        var visible=Run.Signals.Where(Visible).ToArray();
        return Result(new{packets=Run.Inputs.Sum(i=>i.Count),rejected=Run.Inputs.Sum(i=>i.Rejected),
            retention=Retention(Run),recentGaps=gaps,signals=visible.Length,withheld=Run.Signals.Length-visible.Length,
            alerts=visible.Count(v=>v.Alarm&&!v.Stale),stale=visible.Count(v=>v.Stale),unverified=visible.Count(v=>v.Tentative),
            active=issues.Length,findings=issues.Take(count).Select(i=>Describe(i,true)),
            comparisons=Run.Diagnostics.Links.Count(),missingEndpoints=missing,withheldComparisons=Run.Diagnostics.Links.Count()-missing-links.Length,
            gateways=links.Take(count).Select(x=>Gateway(x.pair,x.result,index[x.pair.Original],index[x.pair.Translated])),
            inputs=Run.Inputs.Select(i=>new{network=Network(i.Network),i.Protocol,packets=i.Count,i.Rejected,
                ageSeconds=Math.Max(0,(Run.Now-i.Last).TotalSeconds)}),
            connections=SharedConnections?.Invoke().Select(r=>new{network=Network(r.Network),r.Protocol,r.Health,r.Polling}),
            next=Run.Inputs.Length==0?desktop?"Wait for an observation or check marine_status.":"Use marine_open with demo, serial or approved captures.":
                missing>0&&issues.Length==0?"Check source availability and timestamps. Some comparisons lack one or both signals.":
                issues.Length>0?"Use marine_evidence with a finding. Review gaps, stale data and time offsets before inferring a cause.":
                "No active findings at this point. Check coverage and earlier events before drawing conclusions."});
    }
}
