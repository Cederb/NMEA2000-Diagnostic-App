using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Nmea.Diagnostics;

internal sealed record VesselPoint(MarineValue Signal,IReadOnlyList<Frame> Evidence)
{
    internal static VesselPoint Read(MarineValue v,IReadOnlyDictionary<long,Frame> raw) =>
        new(v,v.Frames.Where(raw.ContainsKey).Select(id=>raw[id]).ToArray());
}

// History captures dashboard samples. It is not a second recording or a source of extrema.
internal sealed class VesselHistory
{
    const int MaxSignals=512,MaxPoints=240;
    sealed class Series
    {
        internal readonly Queue<VesselPoint> Points=new();
        internal long? Last;
    }
    readonly Dictionary<string,Series> tracked=[];
    (long? Sequence,long Ticks,long CanGaps) boundary;
    internal void Clear()
    {
        tracked.Clear();
        boundary=default;
    }

    internal void Accept(IReadOnlyList<MarineValue> signals,AnalysisSnapshot data)
    {
        var gap=data.Events.FirstOrDefault(x=>x.IsGap);
        var next=(gap?.Sequence,gap?.Ticks??0,data.Can?.Gaps??0);
        if(next!=boundary) tracked.Clear();
        boundary=next;
        if(tracked.Count>0)
        {
            var active=signals.Select(v=>v.Id).ToHashSet();
            foreach(string id in tracked.Keys.Where(k=>!active.Contains(k)).ToArray()) tracked.Remove(id);
        }
        Dictionary<long,Frame>? frames=null;
        foreach(var v in signals)
        {
            if(!tracked.TryGetValue(v.Id,out var s))
            {
                if(tracked.Count>=MaxSignals) continue;
                tracked.Add(v.Id,s=new());
            }
            if(s.Last==v.Sequence) continue;
            s.Last=v.Sequence;
            frames??=data.RawFrames.ToDictionary(f=>f.Sequence);
            s.Points.Enqueue(VesselPoint.Read(v,frames));
            if(s.Points.Count>MaxPoints) s.Points.Dequeue();
        }
    }

    internal VesselPoint[] For(MarineValue v,AnalysisSnapshot snapshot)
    {
        if(!tracked.TryGetValue(v.Id,out var s) || s.Last!=v.Sequence)
            return [VesselPoint.Read(v,snapshot.RawFrames.ToDictionary(f=>f.Sequence))];
        var points=s.Points.ToArray();
        // Keep the frame bytes saved when the reading arrived, even after raw buffer rollover.
        points[^1]=points[^1] with {Signal=v};
        return points;
    }

    internal static VesselPoint[] Sample(ReplayTimeline original,Playback cursor,VesselPoint last,CancellationToken token)
    {
        using var fork=original.Fork();
        var history=new VesselHistory();
        long step=TimeSpan.TicksPerSecond/4;
        long start=Math.Max(0,cursor.Ticks-TimeSpan.TicksPerMinute);
        // Use the host's exact final snapshot. Advancing a second reader to the cursor
        // time would leak later frames when stepping through tied timestamps.
        for(long tick=start;tick<cursor.Ticks;tick+=step)
        {
            token.ThrowIfCancellationRequested();
            var data=fork.Advance(tick,token:token).Analysis;
            var signal=MarineMeasurements.Project(data,last.Signal.Protocol).FirstOrDefault(v=>v.Id==last.Signal.Id);
            history.Accept(signal==null ? [] : [signal],data);
        }
        history.Accept([last.Signal],cursor.Analysis);
        var result=history.For(last.Signal,cursor.Analysis);
        if(last.Evidence.Count>result[^1].Evidence.Count) result[^1]=last;
        var missing=result.SelectMany(p=>p.Signal.Frames.Except(p.Evidence.Select(f=>f.Sequence))).ToHashSet();
        if(missing.Count>0)
        {
            var recovered=new Dictionary<long,Frame>();
            foreach(var row in TrafficLog.Read(original.Info.Path,cursor.SessionId,token).TakeWhile(r=>r.Ticks<=cursor.Ticks))
            {
                if(row.Frame is Frame f && missing.Remove(f.Sequence)) recovered[f.Sequence]=f;
                if(missing.Count==0) break;
            }
            result=result.Select(p=>p with {Evidence=p.Evidence.Concat(p.Signal.Frames.Where(recovered.ContainsKey)
                .Select(id=>recovered[id])).OrderBy(f=>f.Sequence).ToArray()}).ToArray();
        }
        return result;
    }
}
