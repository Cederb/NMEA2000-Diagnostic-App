using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static Nmea.Diagnostics.MediaArchiveFormat;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    WeakReference<MediaRing>? flightPreview;
    internal int IncidentMediaMask=>feed?.Active??0;
    int WatchingMedia=>incident is {Armed:true} watch&&feed!=null&&
        flightPreview?.TryGetTarget(out var selected)==true&&ReferenceEquals(selected,feed.Preview)?
        watch.Settings.MediaMask&feed.Active:0;
    internal FlightMedia? IncidentMedia(IncidentSettings settings)
    {
        flightPreview=null;
        if(settings.MediaMask==0)return null;
        if(feed==null||(IncidentMediaMask&settings.MediaMask)!=settings.MediaMask)
            throw new InvalidOperationException("Start preview for the chosen camera or microphone before arming.");
        // Bind to this preview only. Replacing the feed cannot extend this grant.
        flightPreview=new(feed.Preview);
        return new(feed.Preview,settings.MediaMask,DateTime.UtcNow,feed.VideoDelayMs,feed.AudioDelayMs);
    }
}

// One consumer samples the live ring. Skip both pre-existing sequences and
// samples that belong to a prior time after applying the device delay.
internal sealed class FlightMedia
{
    IMediaSource? source;
    readonly int mask;
    readonly DateTime from;
    readonly long[] after=new long[3];
    readonly Queue<MediaSample>[] buffers=[new(),new(),new()];
    const int Capacity=64*1024*1024;
    int bytes;
    internal int VideoDelayMs {get;}
    internal int AudioDelayMs {get;}
    internal int Mask=>mask;
    internal FlightMedia(IMediaSource source,int mask,DateTime from,int videoDelayMs=0,int audioDelayMs=0)
    {
        this.source=source;this.mask=mask;this.from=from;
        VideoDelayMs=videoDelayMs;AudioDelayMs=audioDelayMs;
        for(int i=1;i<=2;i++)
            if((mask&i)!=0)after[i]=source.Track((MediaKind)i)?.LastSequence??0;
    }
    static int Cost(MediaSample s)=>s.Data.Length+128;
    internal void Drain(DateTime now,int seconds,Action<MediaSample> receive)
    {
        var preview=source;
        if(preview==null)return;
        var cutoff=now.AddSeconds(-seconds);
        for(int i=1;i<=2;i++)
            while(buffers[i].TryPeek(out var old)&&old.Utc<cutoff)bytes-=Cost(buffers[i].Dequeue());
        // Merge the already corrected sample times rather than assuming
        // the camera and microphone share a sequence counter.
        MediaSample? Next(int i)=>(mask&i)==0?null:preview.Next((MediaKind)i,after[i]);
        var video=Next(1);var audio=Next(2);
        for(int n=0;n<160;n++)
        {
            var s=video==null||audio!=null&&audio.Utc<video.Utc?audio:video;
            if(s==null||s.Utc>now)break;
            int lane=(int)s.Kind;
            long previous=after[lane];
            after[lane]=s.Sequence;
            if(lane==1)video=Next(1);else audio=Next(2);
            // Delay correction can put a newly arrived sample behind the
            // rolling pre-window while its incident is still collecting.
            if(s.Utc<from||!Valid(s))continue;
            if(previous!=0&&s.Sequence!=previous+1)s=s with {Discontinuity=true};
            buffers[lane].Enqueue(s);bytes+=Cost(s);
            while(bytes>Capacity)
            {
                var old=buffers[1].Count==0||buffers[2].Count>0&&buffers[2].Peek().Utc<buffers[1].Peek().Utc?buffers[2]:buffers[1];
                bytes-=Cost(old.Dequeue());
            }
            receive(s);
        }
    }
    internal MediaSample[] Snapshot(DateTime start,DateTime end)=>buffers[1].Concat(buffers[2])
        .Where(s=>s.Utc>=start&&s.Utc<=end).OrderBy(s=>s.Utc).ToArray();
    internal void Clear(){buffers[1].Clear();buffers[2].Clear();bytes=0;source=null;}
}

// The incident worker can write a pre-roll larger than the live writer's queue.
// Use the identical checksum/index format directly on this one background writer.
internal sealed class FlightCompanion : IDisposable
{
    readonly MediaIndex video=new(),audio=new();
    readonly byte[] scratch=new byte[MaxVideo+RecordOverhead];
    readonly Guid id;
    readonly FileStream file;
    internal long Bytes=>file.Position+(video.Rows.Count+audio.Rows.Count)*RowSize+FooterSize;
    internal FlightCompanion(string path,Guid runId,int videoDelay,int audioDelay)
    {
        id=runId;
        file=new FileStream(Companion(path,id),FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.SequentialScan);
        try{WriteHeader(file,id,videoDelay,audioDelay);file.Flush();}
        catch{file.Dispose();throw;}
    }
    internal static int Cost(MediaSample s)=>s.Data.Length+RecordOverhead+RowSize;
    internal void Write(MediaSample s)
    {
        var index=s.Kind==MediaKind.Video?video:audio;
        if(!Valid(s)||Bytes+Cost(s)>MaxBytes||video.Rows.Count+audio.Rows.Count>=MaxSamples)
            throw new InvalidDataException("Invalid incident media sample or size.");
        if(index.Rows.Count!=0)
        {
            var last=index.Rows[^1];
            if(s.Sequence!=last.Sequence+1||s.Utc.Ticks-last.Ticks>2L*s.DurationMs*TimeSpan.TicksPerMillisecond)
                s=s with {Discontinuity=true};
        }
        index.Add(new(s,file.Position));
        WriteRecord(file,s,scratch);
        file.Flush();
    }
    internal bool Short(int mask,DateTime start,DateTime end)
    {
        bool Missing(MediaIndex idx)=>idx.Rows.Count==0||idx.Gaps>0||idx.Rows[0].Ticks-start.Ticks>TimeSpan.TicksPerMillisecond*250||
            end.Ticks-idx.Rows[^1].Ticks>TimeSpan.TicksPerMillisecond*250;
        return (mask&1)!=0&&Missing(video)||(mask&2)!=0&&Missing(audio);
    }
    internal void Complete()
    {
        video.Dropped=video.Missing;audio.Dropped=audio.Missing;
        Seal(file,id,video,audio);
        file.Flush(true);
    }
    public void Dispose(){file.Dispose();Array.Clear(scratch);}
}
