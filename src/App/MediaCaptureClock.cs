using System;
using System.IO;

namespace Nmea.Diagnostics;

// Both sources share this UTC anchor. Estimate elapsed time from the monotonic
// counter, re-anchoring only when the system UTC clock has moved materially.
internal sealed class MediaClock
{
    readonly TimeProvider time;
    readonly object gate=new();
    long origin;
    DateTime utc;
    int revision;

    internal MediaClock():this(TimeProvider.System) { }
    internal MediaClock(TimeProvider time)
    {
        this.time=time;
        origin=time.GetTimestamp();
        utc=time.GetUtcNow().UtcDateTime;
    }

    internal DateTime UtcNow=>Read().Utc;

    internal (DateTime Utc,int Revision) Read()
    {
        lock(gate)
        {
            long now=time.GetTimestamp();
            DateTime estimated=utc+time.GetElapsedTime(origin,now);
            DateTime actual=time.GetUtcNow().UtcDateTime;
            if(Math.Abs((actual-estimated).TotalMilliseconds)>250)
            {
                origin=now;
                estimated=utc=actual;
                revision++;
            }
            return (estimated,revision);
        }
    }
}

internal sealed class MediaTimeline(MediaKind kind,int videoDurationMs=100)
{
    long sequence;
    DateTime lastArrival,lastStamp;
    int lastRevision;
    bool skipped;

    internal MediaSample? Stamp(DateTime arrival,int revision,byte[] data)
    {
        int duration=kind==MediaKind.Video?videoDurationMs:100;
        bool first=sequence==0;
        if(!first && arrival<lastArrival)
            throw new InvalidDataException("The computer clock moved backwards. Restart capture after correcting the clock.");
        bool gap=!first && (revision!=lastRevision || (arrival-lastArrival).TotalMilliseconds>(kind==MediaKind.Video?2*duration:250) || skipped);
        DateTime stamp=arrival;
        if(kind==MediaKind.Audio)
        {
            // Count samples between anchors so normal scheduling jitter never
            // stretches or compresses audio. Re-anchor after loss or clock drift.
            DateTime observed=arrival.AddMilliseconds(-duration);
            DateTime expected=first?observed:lastStamp.AddMilliseconds(duration);
            // A whole missing PCM block must not shift all later evidence.
            if((observed-expected).TotalMilliseconds>90)gap=true;
            if(expected>arrival)
            {
                // Discard queued blocks which would create future timestamps or
                // overlap published evidence. Mark the next accepted block.
                skipped=true;
                return null;
            }
            stamp=gap && observed>expected ? observed : expected;
        }
        else if(!first && stamp<=lastStamp)
        {
            skipped=true;
            return null;
        }
        skipped=false;
        lastArrival=arrival;
        lastRevision=revision;
        lastStamp=stamp;
        return new(kind,++sequence,stamp,duration,data,gap);
    }
}
