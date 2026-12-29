using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;

namespace Nmea.Diagnostics;

internal sealed record BenchCheck(int Step,int Instance,int EndMs,string Check,double? Expected,double? Observed,
    string Unit,string Outcome,string Channel,long? SourcePacket=null,long? TargetPacket=null,
    int Samples=0,double? MaxError=null,int? DelayMs=null,DateTime? ObservedUtc=null,string? Network=null);
internal sealed record BenchTrace(MarinePacket[] Tape,BenchCheck[] Checks,int OutputFrames,double AveragePercent,
    double PeakPercent,int[] Pgns,int PeerFrames)
{
    internal const string Bus="Virtual CAN",Bridge="Simulated gateway";
    internal static readonly DateTime Epoch=new(2026,1,1,0,0,0,DateTimeKind.Utc);
    internal static BenchTrace Simulate(BenchPlan plan,CancellationToken cancel)
    {
        var spec=plan.Spec;
        bool discovery=spec.Mode=="discovery";
        var node=new BenchNode(200,BenchNode.VirtualName,"Marine test bench",!discovery&&spec.Mode!="signals");
        var peer=new BenchNode(82,BenchNode.VirtualName+1,"Simulated display",false);
        var decoder=new SentenceDecoder();
        List<MarinePacket> tape=[];
        List<BenchCheck> checks=[];
        List<(int Ms,int Step,int Engine,double Expected,double Value,long Sent,long Received)> readings=[];
        long can=0,bridge=0;
        int peerFrames=0;
        long Add(BenchBurst burst)
        {
            foreach(var part in burst.Parts)
            {
                if(burst.Address==peer.Address)peerFrames++;
                tape.Add(new(Bus,"nmea2000",++can,Epoch.AddMilliseconds(burst.Ms),part){CanId=burst.Id});
            }
            return can;
        }
        Add(node.Claim(0));Add(peer.Claim(0));
        for(int at=250;at<plan.DurationMs+500;at+=60000)
        {
            if(node.Heartbeat(at) is {} beat)Add(beat);
            if(peer.Heartbeat(at) is {} other)Add(other);
        }
        // Exercise both halves of discovery. The peer sends actual requests and
        // replies, so protocol traces are available in Marine, including fast packets.
        foreach(var (from,to) in discovery?new[]{(peer,node),(node,peer)}:new[]{(peer,node)})
        {
            int at=from==peer?300:1800;
            foreach(int pgn in new[]{60928,126996,126464})
            {
                var query=from.Request(at,to.Address,pgn);
                long sent=Add(query);
                var replies=to.Receive(at+25,query.Id,query.Parts[0]);
                foreach(var reply in replies)Add(reply);
                if(from==node)
                    checks.Add(new(1,0,at+25,"PGN "+pgn,null,null,"",replies.Any(r=>r.Pgn==pgn)?"Pass":"Inconclusive",
                        "Simulated peer",sent,can,replies.Length,DelayMs:25));
                at+=500;
            }
        }
        foreach(var message in plan.Messages)
        {
            cancel.ThrowIfCancellationRequested();
            int ms=message.Ms+500;
            var burst=node.Telemetry(ms,message);
            long sent=Add(burst);
            if(spec.Target!="gateway" || message.Pgn!=127488)continue;
            // Decode the serialized wire data on a distinct simulated receiving channel.
            var raw=burst.Parts[0];
            int encoded=BenchMessage.Read(raw,1);
            if(encoded>=65533)continue;
            double reported=Math.Max(0,encoded*.25+spec.GatewayOffset);
            string body=FormattableString.Invariant($"ERRPM,E,{raw[0]+1},{reported:0.##},0,A");
            var observation=new MarinePacket(Bridge,"nmea0183",++bridge,Epoch.AddMilliseconds(ms+spec.DelayMs),
                Encoding.ASCII.GetBytes("$"+body+"*"+SentenceDecoder.Checksum(body)));
            tape.Add(observation);
            var decoded=decoder.Decode(observation);
            if(!decoded.Rejected && decoded.Signals.SingleOrDefault()?.Value is double value)
                readings.Add((message.Ms,message.Step,message.Instance,
                    spec.Steps[message.Step].ExpectedRpm??message.Rpm!.Value,value,sent,bridge));
        }
        int start=0;
        for(int i=0;!discovery && spec.Mode!="signals" && i<spec.Steps.Length;i++)
        {
            var step=spec.Steps[i];
            int end=start+step.Seconds*1000;
            foreach(int instance in spec.Engine=="both"?new[]{0,1}:new[]{spec.Engine=="port"?0:1})
            {
                var rpm=plan.Messages.Where(m=>m.Step==i && m.Instance==instance && m.Pgn==127488).ToArray();
                var last=rpm.LastOrDefault();
                var valid=readings.Where(r=>r.Step==i&&r.Engine==instance&&r.Ms>=start+spec.SettleMs &&
                    r.Ms+spec.DelayMs<end).ToArray();
                bool panel=spec.Target=="panel";
                double? worst=valid.Length==0?null:valid.Max(r=>Math.Abs(r.Expected-r.Value));
                var point=valid.LastOrDefault();
                bool missing=last?.Rpm==null || end-last.Ms>1000 ||
                    rpm.Any(m=>m.Ms>=start+spec.SettleMs && m.Rpm==null) ||
                    rpm.Zip(rpm.Skip(1),(a,b)=>b.Ms-a.Ms).Any(gap=>gap>1000) ||
                    rpm.FirstOrDefault()?.Ms-start>1000 || (plan.Incomplete>0 && plan.Spec.Mode is "recorded" or "hybrid");
                string outcome=missing?"Inconclusive":panel?"Awaiting visual check":
                    worst==null||end-point.Ms>1000?"Inconclusive":worst>spec.Tolerance?"Fail":"Pass";
                checks.Add(new(i+1,instance,end+500,step.Gap?"Telemetry gap":step.Unavailable?"RPM unavailable":"Engine speed",
                    panel||valid.Length==0?step.ExpectedRpm??last?.Rpm:point.Expected,
                    valid.Length==0?null:point.Value,"rpm",outcome,panel?"Panel":Bridge,
                    valid.Length==0?null:point.Sent,valid.Length==0?null:point.Received,
                    valid.Length,worst,valid.Length==0?null:spec.DelayMs));
            }
            start=end;
        }
        if(spec.Mode=="signals" && !spec.Channels!.Any(c=>c.Format=="n2k"))
        {tape.Clear();can=0;peerFrames=0;}
        BenchChannels.Render(plan,tape,checks,cancel);
        if(tape.Count==0)throw new ArgumentException("The selected intervals contain no messages.");
        // Number packets after time sorting. Preserve each reference even when
        // discovery responses and engine traffic interleave.
        var ordered=tape.OrderBy(p=>p.Utc).ToArray();
        Dictionary<long,long> map=[];
        Dictionary<string,long> sequences=[];
        for(int i=0;i<ordered.Length;i++)
        {
            var p=ordered[i];
            if(p.Network==Bridge)continue;
            long sequence=sequences.GetValueOrDefault(p.Network)+1;
            sequences[p.Network]=map[p.Sequence]=sequence;
            ordered[i]=p with {Sequence=sequence};
        }
        var result=checks.Select(c=>c with{
            SourcePacket=c.SourcePacket is long s?map[s]:null,
            TargetPacket=discovery&&c.TargetPacket is long t?map[t]:c.TargetPacket}).ToArray();
        var frames=ordered.Where(p=>p.CanId!=null).ToArray();
        // Conservative bound for stuffed classic extended frames, per rolling 100 ms.
        int peak=0,first=0;
        for(int i=0;i<frames.Length;i++)
        {
            while((frames[i].Utc-frames[first].Utc).TotalMilliseconds>=100)first++;
            peak=Math.Max(peak,i-first+1);
        }
        return new(ordered,result,frames.Length-peerFrames,Math.Round(frames.Length*160.0/(plan.DurationMs+500)/250*100,3),
            peak*160.0/250,frames.Where(p=>p.Protocol!="raw").Select(p=>Header.Decode(p.CanId!.Value,true)!.Pgn)
                .Distinct().Order().ToArray(),peerFrames);
    }
}
