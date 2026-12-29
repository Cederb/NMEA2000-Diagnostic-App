using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Nmea.Diagnostics;

internal static partial class Procedures
{
    internal static ProcedureReport Simulate(ProcedureTrace trace,CancellationToken cancel=default)=>
        Evaluate(trace,trace.Tape,trace.Start,trace.Start.AddMilliseconds(trace.DurationMs),true,cancel,null,null);

    internal static ProcedureReport Observe(ProcedureTrace trace,IEnumerable<MarinePacket> rows,DateTime start,DateTime end,
        CancellationToken cancel=default,Func<ProcedureCheck,DateTime,DateTime,EquipmentVerdict>? media=null,
        Func<MarineValue,bool>? visible=null)=>
        Evaluate(trace,rows,start,end,false,cancel,media,visible);

    static bool Selects(ProcedureCheck check,MarineValue value)=>
        (check.Network==""||check.Network==value.Network)&&(check.Signal==""||check.Signal==value.Id)&&
        (check.Metric==""||check.Metric==value.Metric)&&(check.Unit==""||check.Unit==value.Unit);

    // Check windows use [start,end) to keep samples on adjacent boundaries
    // unambiguous. Never infer delivery of a stimulus from a response alone.
    static ProcedureReport Evaluate(ProcedureTrace trace,IEnumerable<MarinePacket> rows,DateTime start,DateTime end,
        bool simulated,CancellationToken cancel,Func<ProcedureCheck,DateTime,DateTime,EquipmentVerdict>? media,
        Func<MarineValue,bool>? visible)
    {
        Verify(trace,cancel);
        if(start.Kind!=DateTimeKind.Utc||end.Kind!=DateTimeKind.Utc||end<start)
            throw new ArgumentException("Supply an ordered UTC observation interval.");
        var checks=trace.Plan.Checks;
        var bus=checks.Where(c=>c.Kind=="signal").ToArray();
        var metrics=bus.Select(c=>c.Metric).Where(x=>x!="").ToHashSet();
        var ids=bus.Select(c=>c.Signal).Where(x=>x!="").ToHashSet();
        var names=bus.Select(c=>c.Network).ToHashSet();
        var last=new Dictionary<string,(long Sequence,DateTime Time)>();
        var validThrough=new Dictionary<string,DateTime>();
        List<(string Network,DateTime From,DateTime Through)> breaks=[];
        List<MarineValue> samples=[];
        if(bus.Length!=0)
        {
            var run=new MarineRun();
            var until=start.AddMilliseconds(trace.DurationMs);
            var preRoll=start.AddTicks(-Math.Min(start.Ticks,5*TimeSpan.TicksPerSecond));
            int count=0;
            DateTime previous=default;
            foreach(var p in rows)
            {
                cancel.ThrowIfCancellationRequested();
                if(p.Utc<previous)throw new InvalidDataException("Choose a UTC-ordered response stream.");
                previous=p.Utc;
                if(p.Utc>end||p.Utc>until)break;
                if(p.Utc<preRoll||!names.Contains("")&&!names.Contains(p.Network))continue;
                if(++count>120000)throw new ArgumentException("Select a shorter interval or a specific response input (120,000 packets).");
                if(!simulated&&last.TryGetValue(p.Network,out var prior)&&p.Sequence!=prior.Sequence+1)
                    breaks.Add((p.Network,prior.Time,p.Utc));
                last[p.Network]=(p.Sequence,p.Utc);
                var wire=run.AcceptFresh(p,out var fresh);
                if(p.Gap!=null||wire.Rejected||!simulated&&(p.ClockNote!=null||p.ArrivalUtc is {} arrival&&arrival!=p.Utc))
                {
                    breaks.Add((p.Network,p.Utc,p.Utc));
                    continue;
                }
                validThrough[p.Network]=p.Utc;
                foreach(var value in fresh)
                {
                    if(!metrics.Contains(value.Metric)&&!ids.Contains(value.Id)||visible?.Invoke(value)==false)continue;
                    if(samples.Count>=300000)throw new ArgumentException("Select fewer readings. A run supports 300,000 response measurements.");
                    samples.Add(value);
                }
            }
        }
        static EquipmentVerdict Unknown(string reason)=>new("Inconclusive",reason,null,null,null,0);
        var results=new List<ProcedureResult>();
        foreach(var c in checks)
        {
            cancel.ThrowIfCancellationRequested();
            var from=start.AddMilliseconds(c.StartMs);
            var through=start.AddMilliseconds(c.EndMs).AddTicks(-1);
            if(c.Kind!="signal")
            {
                var response=end<=through?Unknown("Evidence ends before the media deadline."):
                    media?.Invoke(c,from,through)??Unknown("Media requires authorized observations.");
                results.Add(new(c,response,"",""));
                continue;
            }

            var matches=samples.Where(v=>Selects(c,v)).ToArray();
            var window=matches.Where(v=>v.Utc>=from&&v.Utc<=through).ToArray();
            var chosen=window.FirstOrDefault()??matches.LastOrDefault(v=>v.Utc<from);
            string network=chosen?.Network??c.Network;
            string signal=chosen?.Id??c.Signal;
            bool lost=breaks.Any(b=>(network==""||b.Network==network)&&b.From<=through&&b.Through>=from);
            bool covered=end>through;
            if(c.Rule=="silence"&&window.Length==0&&(!simulated||trace.Plan.Replay!=null))
            {
                // A missing recording or selector cannot establish silence.
                // Require a previously observed signal and a continuing input.
                covered&=chosen!=null&&matches.Where(v=>v.Utc<from).Select(v=>(v.Network,v.Id)).Distinct().Take(2).Count()==1&&
                    validThrough.GetValueOrDefault(network)>=through&&
                    !breaks.Any(b=>b.Network==network&&b.Through>=chosen.Utc&&b.From<=through);
            }
            var verdict=c.Rule=="manual"?Unknown("Inspect this observation manually."):
                EquipmentTest.Evaluate(window,from,through,c.Rule,c.Expected,c.Tolerance,covered,lost);
            if(lost&&c.Rule!="manual")verdict=verdict with {Reason="Gap, rejected packet or uncertain timestamp in the response window."};
            if(window.Any(v=>v.Id!=signal||v.Network!=network)){signal="";network="";}
            results.Add(new(c,verdict,network,signal));
        }
        cancel.ThrowIfCancellationRequested();
        return new(trace.Id,start,trace.DurationMs,simulated,results.ToArray());
    }
}
