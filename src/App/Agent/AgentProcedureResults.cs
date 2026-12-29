using System;
using System.Linq;
using System.Threading;

namespace Nmea.Diagnostics;

internal sealed partial class AgentSession
{
    // This is a read of the operator's immutable rows. Never synthesize a
    // replacement message, acquire an output channel or submit a command.
    static object MatchRows(OutputPlan approved,ProcedureTrace trace,int offset,CancellationToken cancel)
    {
        var proposal=Procedures.BuildOutput(trace,approved.Target,cancel);
        bool can=OutputRegistry.CanFrames(approved.Target);
        bool Same(MarinePacket a,MarinePacket b)=>can?
            a.CanId==b.CanId&&a.Extended==b.Extended&&a.Flags==b.Flags&&a.RemoteDlc==b.RemoteDlc&&a.Data.AsSpan().SequenceEqual(b.Data):
            StreamOutput.Encode(approved.Target,a).AsSpan().SequenceEqual(StreamOutput.Encode(approved.Target,b));
        int total=proposal.Steps.Count;
        var items=proposal.Steps.Skip(offset).Take(16).Select((s,index)=>{
            cancel.ThrowIfCancellationRequested();
            int? row=approved.Steps.Select((r,i)=>Same(r.Packet,s.Packet)?(int?)(i+1):null).FirstOrDefault(n=>n.HasValue);
            return new{step=index+offset,s.AtMs,row};
        }).ToArray();
        return new{offset,total,items,proposal.Skipped,proposal.Stretched,
            nextOffset=offset+items.Length<total?(int?)(offset+items.Length):null,
            note="Row is the first identical approved message. Null means no match. Check grant status, remaining budget and timing before each separate marine_output_send. No automatic scheduling."};
    }

    object DescribeCheck(ProcedureCheck c)=>new{c.Kind,c.StartMs,c.EndMs,c.Rule,
        metric=c.Metric.Length==0?null:Clip(c.Metric),unit=Clip(c.Unit,25),
        network=c.Network.Length==0?null:Network(c.Network),signal=c.Signal.Length==0?null:Signal(c.Signal),
        expected=c.Rule=="value"?(double?)c.Expected:null,tolerance=c.Rule=="value"?(double?)c.Tolerance:null,
        region=c.Region,frequencyHz=c.FrequencyHz,threshold=c.Kind=="audio"?(double?)c.Threshold:null};
    AgentReply RememberProcedure(ProcedureOwner client,PreparedTest plan,ProcedureReport report,bool simulated,
        MediaAccess? grant,object? matches)
    {
        string id=KeyFor("result");
        bool video=false,audio=false;
        var checks=report.Results.Select((result,index)=>{
            var c=result.Check;
            var v=result.Verdict;
            video|=c.Kind=="visual";audio|=c.Kind=="audio";
            DateTime from=report.Start.AddMilliseconds(c.StartMs),until=report.Start.AddMilliseconds(c.EndMs);
            string metric=c.Kind=="visual"?c.Region!.Kind:c.Kind=="audio"?"sound":c.Metric;
            string target=c.Rule=="value"?$"{c.Expected:G6} ± {c.Tolerance:G6} {c.Unit}":c.Rule;
            string value=v.Observed.HasValue?$" Measured {v.Observed:G6} {c.Unit}.":"";
            string where=v.ObservedUtc is {} utc?$" {utc:HH:mm:ss.fff} UTC #{v.Sequence}.":"";
            string evidence=$"{from:HH:mm:ss.fff}–{until:HH:mm:ss.fff} UTC. {v.Reason}{value}{where}";
            return new WorkshopCheck($"Procedure {index+1} · {Clip(metric,80)} · {target}",v.Outcome,evidence,
                v.ObservedUtc??until,simulated);
        }).ToArray();
        var rows=report.Results.Select((result,index)=>{
            var v=result.Verdict;
            return new{index,check=DescribeCheck(result.Check),v.Outcome,v.Reason,v.Samples,v.Observed,v.ObservedUtc,v.Sequence,
                offsetMs=(v.ObservedUtc-report.Start)?.TotalMilliseconds,
                network=simulated||string.IsNullOrEmpty(result.Network)?null:Network(result.Network),
                signal=simulated||string.IsNullOrEmpty(result.Signal)?null:Signal(result.Signal)};
        }).ToArray();
        var reply=Result(new{procedureId=plan.Id,resultId=id,simulated,report.Outcome,startUtc=report.Start,
            report.DurationMs,results=rows,approvedRows=matches,sent=false,deliveryVerified=false,
            scope=simulated?"Virtual observations only. No equipment response verified.":
                "Captured evidence only. A matching signal may be an echo or unrelated to the test. Verify sources and alignment.",
            next="Link resultId to an investigation before replacing the run. Review inconclusive checks and evidence independently."});
        while(procedureCitations.Count>=32)procedureCitations.Dequeue();
        procedureCitations.Enqueue(new(id,RunId,client,grant?.StreamId,video,audio,report.Start,checks));
        return reply;
    }
}
