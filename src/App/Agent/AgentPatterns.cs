using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

internal sealed partial class AgentSession
{
    AgentReply ShowTopology(AgentCall call,ReviewScan scan)
    {
        var map=scan.Map;
        string Node(string id)=>Alias("node",scan.Id+"|"+id);
        var selected=call.Get("device");
        bool Include(string id)=>selected==null||Node(id)==selected;
        if(!map.Devices.Any(d=>Include(d.Id))&&selected!=null)return Missing();
        object Evidence(StudyEvidence mark)=>new{network=Network(mark.Network),mark.Sequence,mark.Utc};
        var context=new{scanId=scan.Id,map.Start,map.End,map.Partial,map.ClockUncertain,
            devices=map.Devices.Length,links=map.Links.Length,changes=map.Changes.Length,
            scope="Observed traffic and configured comparisons. Verify identities, consumers and wiring independently."};
        switch(call.Get("view"))
        {
            case "devices":return Paged(call,map.Devices.Where(d=>Include(d.Id)).Select(d=>new{
                device=Node(d.Id),network=Network(d.Network),d.Protocol,d.Count,
                model=Private?Clip(d.Model):null,firmware=Private?Clip(d.Firmware):null,source=Private?Clip(d.Source):null,
                signals=d.Signals.Where(m=>Private||allowed.Contains(m)).Take(12).Select(m=>Clip(m,64)),
                first=Evidence(d.First),last=Evidence(d.Last)}),context);
            case "links":return Paged(call,map.Links.Where(l=>Include(l.From)||Include(l.To)).Select(l=>new{
                from=Node(l.From),to=Node(l.To),l.Kind,l.Evidence,l.Count,l.OffsetMs,
                metric=Private||allowed.Contains(l.Metric)?Clip(l.Metric):null,
                points=l.Points.Take(4).Select(Evidence)}),context);
            default:return Paged(call,map.Changes.Where(c=>Include(c.DeviceId)).Select(c=>new{
                device=Node(c.DeviceId),c.Kind,detail=Private?Clip(c.Detail):null,points=c.Points.Take(4).Select(Evidence)}),context);
        }
    }

    async Task<AgentReply> Patterns(AgentCall call,HistoryIndex index,IndexWork job,CancellationToken cancel)
    {
        var origin=index.Recordings.Min(r=>r.Start);
        var duration=(index.Recordings.Max(r=>r.End)-origin).TotalSeconds;
        bool occurrences=call.Get("action")=="occurrences";
        if(!occurrences)
        {
            double? Number(string name)=>call.Arguments.TryGetProperty(name,out var p)?p.GetDouble():null;
            var from=Number("fromSeconds");var through=Number("throughSeconds");
            if(from>through||from>duration||through>duration)return BadTime();
            var options=new RecurringOptions(From:from.HasValue?AtSeconds(origin,from.Value):null,
                Through:through.HasValue?AtSeconds(origin,through.Value):null,Minimum:call.Int("minimum",2));
            if(job.Options!=options)
            {
                if(job.Analysis is {IsCompleted:false})return AgentReply.Error("busy","Cancel or complete the pending pattern scan.");
                var token=job.Stop.Token;
                job.Options=options;job.ReportId=KeyFor("patterns");
                job.Analysis=Task.Run(()=>RecurringFaults.Analyze(index,options,token,job),token);
            }
        }
        var task=job.Analysis;
        if(task==null)return Missing();
        if(!task.IsCompleted)await Task.WhenAny(task,Task.Delay(1200,cancel));
        cancel.ThrowIfCancellationRequested();
        if(job!=historyJob||IsCurrent?.Invoke()==false||job.Analysis!=task)return WrongRun();
        if(!task.IsCompleted)return Result(new{state="analyzing",rows=job.Progress?.Rows,total=job.Progress?.Total});
        var report=await task;
        var context=new{report.Rows,report.Gaps,report.Uncertain,report.Rejected,report.Limited,
            minimum=job.Options!.Minimum,patterns=report.Patterns.Length,note="Events are associations. Check independent references, missing traffic and condition changes."};
        var rows=report.Patterns.Select((p,i)=>(Item:p,Id:Alias("pattern",job.ReportId+"|"+i)));
        if(!occurrences)return Paged(call,rows.Select(row=>new{
            pattern=row.Id,row.Item.Kind,row.Item.Title,row.Item.Confidence,row.Item.Count,row.Item.Recordings,
            row.Item.First,row.Item.Last,row.Item.Alternative,row.Item.Next,
            observation=Private?Clip(row.Item.Observation,400):null,retained=row.Item.Events.Length}),context);
        var pattern=rows.FirstOrDefault(r=>r.Id==call.Get("pattern")).Item;
        if(pattern==null)return Missing();
        return Paged(call,pattern.Events.Select(e=>new{
            recording=Alias("archive",e.Recording),e.Utc,e.Uncertain,detail=Private?Clip(e.Detail):null,
            evidence=e.Evidence.Where(h=>VisibleKey(h.Key,h.Unit)).Take(6).Select(h=>new{recording=Alias("archive",h.Recording),
                network=Network(h.Network),h.Sequence,h.Utc,h.Uncertain,key=Clip(h.Key,128),h.Value,unit=Clip(h.Unit,32)})}),context);
    }
}
