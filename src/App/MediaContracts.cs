using System;

namespace Nmea.Diagnostics;

internal enum MediaKind : byte { Video=1, Audio=2 }

// Immutable after publication. Timestamps refer to the first audio sample or frame.
// Discontinuity denotes loss or clock change before this sample, never after it.
internal sealed record MediaSample(MediaKind Kind,long Sequence,DateTime Utc,int DurationMs,byte[] Data,bool Discontinuity=false);
internal sealed record MediaTrack(long FirstSequence,long LastSequence,DateTime Start,DateTime End,long Count,long Dropped,bool Incomplete,long Gaps=0);
internal interface IMediaSource
{
    // Null for a missing track. End is the timestamp of the last sample start.
    MediaTrack? Track(MediaKind kind);
    // Latest at or before utc, subject to caller's gap/age check.
    MediaSample? At(MediaKind kind,DateTime utc);
    // Earliest retained sample strictly after the cursor. Sequence starts at 1.
    MediaSample? Next(MediaKind kind,long afterSequence);
}

internal sealed record MediaAccess(string StreamId,IMediaSource Source,bool Live,DateTime Start,bool Video,bool Audio,DateTime? Cursor,Func<bool> Valid,int VideoDelayMs=0,int AudioDelayMs=0);
