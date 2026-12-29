using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Nmea.Diagnostics;

// Row number disambiguates timestamp ties. Multiple rules can also fire on one row.
public sealed record ReplayMarker(long Ticks, long Rows, long Id, string Code, StreamKey? Stream, long? Sequence)
{
    public bool Gap => Code == "CaptureGap";
    public bool Matches(Playback cursor) =>
        cursor.Ticks == Ticks && cursor.ConsumedRows == Rows &&
        cursor.Analysis.Findings.Any(f => f.Id == Id && f.FirstUtc == cursor.Utc &&
            f.Code == Code && f.Stream == Stream && f.FirstSequence == Sequence);
}

public sealed record ReplayIndex(IReadOnlyList<ReplayMarker> Markers, long Total, long Gaps)
{
    const int Limit = 16384;
    // A user may select Health before indexing is complete, or after the marker cap.
    // Reconstruct just that prefix without enlarging the retained index.
    public static ReplayMarker Resolve(LogInfo info,AnalysisOptions options,Finding target,CancellationToken token)
    {
        using var pass=new ReplayTimeline(info,c=>new NetworkAnalysis(c,options));
        long ticks=(target.FirstUtc-info.StartUtc).Ticks;
        ReplayMarker? result=null;
        pass.FindingOpened+=(f,rows)=>
        {
            if (f.Id==target.Id && f.FirstUtc==target.FirstUtc && f.Code==target.Code &&
                f.Stream==target.Stream && f.FirstSequence==target.FirstSequence)
                result=new(ticks,rows,f.Id,f.Code,f.Stream,f.FirstSequence);
        };
        pass.Advance(ticks,token:token);
        return result??throw new InvalidOperationException("The selected finding could not be verified in this recording.");
    }

    public static ReplayIndex Build(LogInfo info, AnalysisOptions options, CancellationToken token)
    {
        using var pass = new ReplayTimeline(info,c => new NetworkAnalysis(c,options));
        var markers = new List<ReplayMarker>();
        long total=0, gaps=0;
        pass.FindingOpened += (f,rows) =>
        {
            total++;
            if (f.Code=="CaptureGap") gaps++;
            if (markers.Count<Limit)
                markers.Add(new((f.FirstUtc-info.StartUtc).Ticks,rows,f.Id,f.Code,f.Stream,f.FirstSequence));
        };
        pass.Advance(info.Duration,token:token);
        return new(markers,total,gaps);
    }

    public int Find(Playback cursor,int current,bool forward,bool gapsOnly=false)
    {
        var step=forward?1:-1;
        bool selected=current>=0 && current<Markers.Count && Markers[current].Matches(cursor);
        for (int i=selected ? current+step : forward ? 0 : Markers.Count-1;
            i>=0 && i<Markers.Count; i+=step)
        {
            var m=Markers[i];
            if (gapsOnly && !m.Gap) continue;
            int order=(m.Ticks,m.Rows).CompareTo((cursor.Ticks,cursor.ConsumedRows));
            if (forward ? order>=0 : order<=0) return i;
        }
        // Wrap at the boundary, which also makes every gap accessible from EOF.
        for(int i=forward?0:Markers.Count-1;i>=0 && i<Markers.Count;i+=step)
            if (!gapsOnly || Markers[i].Gap) return i;
        return -1;
    }
}
