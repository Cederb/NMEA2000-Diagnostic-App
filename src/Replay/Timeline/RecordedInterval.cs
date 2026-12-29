using System;
using System.Collections.Generic;
using System.Threading;

namespace Nmea.Diagnostics;

public sealed record RecordedSample(long Ticks, DateTime Utc, long Sequence, FieldValue Field, bool BreakBefore);

// Rebuild the prefix on a separate reader so address epochs, reassembly and
// overrides exactly follow replay, even across a seek or equal timestamps.
public sealed record RecordedInterval(long Start, long End, IReadOnlyList<RecordedSample> Samples,
    int Gaps, int Omitted)
{
    public const int Limit = 20000;

    public static RecordedInterval Read(LogInfo info, AnalysisOptions options, StreamKey key, string field,
        long center, CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        center=Math.Clamp(center,info.FirstTicks,info.Duration);
        long from=Math.Max(info.FirstTicks,center-15*TimeSpan.TicksPerSecond);
        long to=Math.Min(info.Duration,center+15*TimeSpan.TicksPerSecond);
        var samples=new List<RecordedSample>();
        bool broken=false;
        int gaps=0,omitted=0;
        using var pass=new ReplayTimeline(info,clock=>
        {
            var analysis=new NetworkAnalysis(clock,options);
            analysis.InputGap+=at=>{
                if(at<from) return;
                gaps++;
                broken=true;
            };
            analysis.Decoded+=(stream,fields,frame,deadline)=>{
                if(stream!=key || frame.Ticks<from) return;
                foreach(var value in fields)
                {
                    if(value.Key!=field) continue;
                    if(samples.Count>=Limit) { omitted++; break; }
                    bool late=samples.Count>0 && (frame.Ticks-samples[^1].Ticks)/(double)TimeSpan.TicksPerMillisecond
                        >= Math.Min(options.InactiveAfterMs,deadline??double.PositiveInfinity);
                    samples.Add(new(frame.Ticks,frame.Utc,frame.Sequence,value,broken||late));
                    broken=value.Validity!=FieldValidity.Valid || !value.Value.HasValue;
                    return;
                }
                broken=true; // optional field or satellite absent in this message
            };
            return analysis;
        });
        pass.Advance(to,token:token);
        return new(from,to,samples,gaps,omitted);
    }
}
