using System;
using System.Collections.Generic;
using System.Linq;

namespace Nmea.Diagnostics;

// Collect only the already-running local preview and only for requested
// intervals. This object stays private to one passive observation.
internal sealed class ProcedureMediaBuffer(IMediaSource source,DateTime start,ProcedureCheck[] checks):IMediaSource
{
    sealed class Lane
    {
        internal readonly List<MediaSample> Samples=[];
        internal long Cursor;
    }
    readonly Lane video=new(),audio=new();
    long bytes;
    bool limited;
    Lane Select(MediaKind kind)=>kind==MediaKind.Video?video:audio;
    internal void Collect()
    {
        void Read(MediaKind kind,string type)
        {
            if(limited||!checks.Any(c=>c.Kind==type))return;
            var lane=Select(kind);
            for(int i=0;i<100&&source.Next(kind,lane.Cursor) is {} sample;i++)
            {
                if(sample.Sequence<=lane.Cursor||sample.Kind!=kind)throw new InvalidOperationException("Unexpected preview sequence.");
                lane.Cursor=sample.Sequence;
                double ms=(sample.Utc-start).TotalMilliseconds;
                if(!checks.Any(c=>c.Kind==type&&ms>=c.StartMs&&ms<c.EndMs))continue;
                bytes+=sample.Data.Length;
                if(bytes>64L*1024*1024){limited=true;return;}
                lane.Samples.Add(sample);
            }
        }
        Read(MediaKind.Video,"visual");Read(MediaKind.Audio,"audio");
    }
    public MediaTrack? Track(MediaKind kind)
    {
        var samples=Select(kind).Samples;
        return samples.Count==0?null:new(samples[0].Sequence,samples[^1].Sequence,samples[0].Utc,samples[^1].Utc,
            samples.Count,0,limited);
    }
    public MediaSample? At(MediaKind kind,DateTime utc)=>Select(kind).Samples.LastOrDefault(s=>s.Utc<=utc);
    public MediaSample? Next(MediaKind kind,long after)=>Select(kind).Samples.FirstOrDefault(s=>s.Sequence>after);
}
