using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Nmea.Diagnostics;

internal readonly record struct TimelinePoint(DateTime Utc,double Value,long Sequence,bool Break);
internal sealed class TimelineTrack(MarineValue reading)
{
    internal MarineValue Signal {get;}=reading;
    internal List<TimelinePoint> Points {get;}=[];
    internal bool Interrupted;
    internal void Add(MarineValue value,double stale)
    {
        if(value.Stale || value.Tentative || value.Validity!=FieldValidity.Valid || value.Value is not double n || !double.IsFinite(n))
        {Interrupted=true;return;}
        bool split=Interrupted;
        if(Points.Count>0)
        {
            var last=Points[^1];
            if(value.Sequence<=last.Sequence||value.Utc<last.Utc)return;
            split|=(value.Utc-last.Utc).TotalSeconds>=stale ||
                (Math.Abs(n-last.Value)>180 && Signal.Unit=="°" &&
                 Signal.Metric is "navigation.heading" or "navigation.magneticHeading" or "navigation.cog" or "navigation.longitude" or "wind.angle" or "ais.cog");
        }
        Points.Add(new(value.Utc,n,value.Sequence,split));
        Interrupted=false;
    }
    public override string ToString()=>$"{Signal.Label} {Signal.Unit}   ·   {Signal.Network}   ·   {Signal.Source}   ·   {Signal.Metric}";
}

internal sealed record TimelineEvent(DateTime Utc,string Text,Severity Level=Severity.Info)
{
    public override string ToString()=>$"{Utc:HH:mm:ss.fff}   {Text}";
}

// One independent reader, one pass. Keep the desktop's replay clock, diagnostics,
// media permissions and current traffic window completely separate from this index.
internal sealed class DiagnosticTimeline(DateTime start,DateTime end)
{
    internal const int Bins=1024, MaxTracks=256, MaxEvents=4096, MaxSamples=2048;
    internal DateTime Start=>start;
    internal DateTime End=>end;
    internal readonly long[] Traffic=new long[Bins];
    internal readonly Dictionary<string,TimelineTrack> Tracks=[];
    internal readonly List<TimelineEvent> Events=[];
    internal bool Limited {get;private set;}
    internal double[] Audio {get;private set;}=[];
    internal string? AudioError {get;private set;}
    internal long Count {get;private set;}
    internal double Duration=>(end-start).TotalSeconds;
    internal DateTime Time(double fraction)=>start.AddTicks((long)Math.Round((end-start).Ticks*Math.Clamp(fraction,0,1)));
    internal double Fraction(DateTime utc)=>Math.Clamp((utc-start).Ticks/(double)Math.Max(1,(end-start).Ticks),0,1);
    internal static DiagnosticTimeline Read(FleetReplay replay,MarineRun isolated,IMediaSource? media,CancellationToken cancel)
    {
        var index=new DiagnosticTimeline(replay.Start,replay.End);
        var seen=new HashSet<(string Key,DateTime Utc)>();
        void Mark(string key,DateTime utc,string text,Severity level)
        {
            if(utc<index.Start||utc>index.End)return;
            if(index.Events.Count>=MaxEvents){index.Limited=true;return;}
            if(seen.Add((key,utc)))index.Events.Add(new(utc,text,level));
        }
        void Publish(DateTime utc)
        {
            isolated.Publish(utc);
            foreach(var value in isolated.Signals)
            {
                if(!index.Tracks.TryGetValue(value.Id,out var lane))
                {
                    if(value.Value==null||value.Tentative||value.Stale||value.Validity!=FieldValidity.Valid)continue;
                    if(index.Tracks.Count>=MaxTracks){index.Limited=true;continue;}
                    index.Tracks.Add(value.Id,lane=new TimelineTrack(value));
                }
                lane.Add(value,isolated.Diagnostics.Rules.StaleSeconds);
            }
            foreach(var issue in isolated.Findings)
            {
                var f=issue.Finding;
                Mark($"network:{issue.Network}:{f.Id}",f.FirstUtc,$"{f.Code} · {issue.Network}",f.Severity);
            }
            foreach(var incident in isolated.Diagnostics.History)
            {
                if(incident.Last!=utc&&incident.Started!=utc)continue;
                string detail=incident.Check+" · "+incident.Evidence.FirstOrDefault()?.Network;
                Mark(incident.Id,incident.Started,detail,incident.Severity);
                if(incident.State!="Active")Mark(incident.Id+incident.State,incident.Last,incident.State+" · "+detail,Severity.Info);
            }
        }
        // Time buckets cap the number of decoded snapshots even in multi-day files.
        // Packet counts and explicit recording gaps are measured on every input row.
        int last=-1;
        DateTime previous=index.Start;
        foreach(var p in replay.Rows())
        {
            cancel.ThrowIfCancellationRequested();
            double fraction=index.Fraction(p.Utc);
            int bucket=Math.Min(MaxSamples-1,(int)(fraction*MaxSamples));
            if(last>=0&&bucket!=last)Publish(previous);
            var wire=isolated.AcceptPacket(p);
            if(p.Gap!=null)
            {
                Mark("gap:"+p.Network,p.Utc,$"{p.Network} · {p.Gap}",Severity.Warning);
                foreach(var lane in index.Tracks.Values)
                    if(lane.Signal.Network==p.Network)lane.Interrupted=true;
            }
            else
            {
                index.Traffic[Math.Min(Bins-1,(int)(fraction*Bins))]++;
                index.Count++;
                if(wire.Rejected)Mark("rejected:"+p.Network,p.Utc,$"Rejected · {p.Network} · {wire.Detail}",Severity.Warning);
            }
            previous=p.Utc;last=bucket;
        }
        if(last>=0)Publish(previous);
        index.Events.Sort((a,b)=>a.Utc.CompareTo(b.Utc));
        if(media!=null)
        {
            try {index.Audio=index.Envelope(media,cancel);}
            catch(Exception e) when(e is not OperationCanceledException)
            {index.AudioError="Waveform unavailable · "+e.GetBaseException().Message;}
        }
        cancel.ThrowIfCancellationRequested();
        return index;
    }

    // Sample one verified PCM block per bin at most. A gap stays blank. Short
    // recordings use sub-block peaks so brief sounds remain visible on the plot.
    double[] Envelope(IMediaSource source,CancellationToken cancel)
    {
        if(source.Track(MediaKind.Audio)==null)return [];
        var peaks=new double[Bins];
        MediaSample? block=null;
        for(int i=0;i<peaks.Length;i++)
        {
            cancel.ThrowIfCancellationRequested();
            DateTime stamp=Time((i+.5)/Bins);
            if(block==null || (stamp-block.Utc).TotalMilliseconds>=block.DurationMs)
                block=MediaReview.Current(source,MediaKind.Audio,stamp,false);
            if(block==null){peaks[i]=double.NaN;continue;}
            int first=Math.Clamp((int)Math.Floor((Time(i/(double)Bins)-block.Utc).TotalSeconds*16000),0,1599);
            int last=Math.Clamp((int)Math.Ceiling((Time((i+1d)/Bins)-block.Utc).TotalSeconds*16000),first+1,1600);
            int peak=0;
            for(int j=first;j<last;j++)
                peak=Math.Max(peak,Math.Abs((int)BitConverter.ToInt16(block.Data,j*2)));
            peaks[i]=peak/32768d;
        }
        return peaks;
    }
}
