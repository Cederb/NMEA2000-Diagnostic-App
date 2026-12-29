using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

internal static class MediaAudio
{
    internal static (double Rms,double Peak,int Clipped) Level(byte[] pcm)
    {
        double sum=0;
        int peak=0,clipped=0;
        for(int i=0;i+1<pcm.Length;i+=2)
        {
            int value=(short)(pcm[i]|pcm[i+1]<<8);
            int magnitude=Math.Abs(value);
            peak=Math.Max(peak,magnitude);
            if(value is short.MinValue or short.MaxValue)clipped++;
            sum+=(double)value*value;
        }
        return (Math.Sqrt(sum/Math.Max(1,pcm.Length/2))/32768,peak/32768d,clipped);
    }
    internal static byte[] Wav(byte[] pcm)
    {
        using var buffer=new MemoryStream(pcm.Length+44);
        using var w=new BinaryWriter(buffer);
        w.Write("RIFF"u8);w.Write(pcm.Length+36);w.Write("WAVEfmt "u8);
        w.Write(16);w.Write((short)1);w.Write((short)1);w.Write(16000);
        w.Write(32000);w.Write((short)2);w.Write((short)16);
        w.Write("data"u8);w.Write(pcm.Length);w.Write(pcm);
        return buffer.ToArray();
    }
}

// One ring for local preview and another, initially empty, for the current share.
// The buffers are immutable, so the two rings can safely point at the same sample.
internal sealed class MediaRing : IMediaSource
{
    sealed class Lane(int capacity)
    {
        readonly Queue<MediaSample> samples=new();
        long gaps;
        internal void Push(MediaSample sample)
        {
            lock(samples)
            {
                if(samples.Count==capacity)samples.Dequeue();
                if(sample.Discontinuity)gaps++;
                samples.Enqueue(sample);
            }
        }
        internal MediaTrack? Track()
        {
            lock(samples)
            {
                if(!samples.TryPeek(out var first))return null;
                var last=samples.Last();
                return new(first.Sequence,last.Sequence,first.Utc,last.Utc,samples.Count,0,false,gaps);
            }
        }
        internal MediaSample? At(DateTime utc){lock(samples)return samples.LastOrDefault(s=>s.Utc<=utc);}
        internal MediaSample? Next(long after){lock(samples)return samples.FirstOrDefault(s=>s.Sequence>after);}
    }
    readonly Lane video=new(32),audio=new(100);
    Lane Select(MediaKind kind)=>kind==MediaKind.Video?video:kind==MediaKind.Audio?audio:throw new ArgumentOutOfRangeException(nameof(kind));
    internal void Push(MediaSample sample)=>Select(sample.Kind).Push(sample);
    public MediaTrack? Track(MediaKind kind)=>Select(kind).Track();
    public MediaSample? At(MediaKind kind,DateTime utc)=>Select(kind).At(utc);
    public MediaSample? Next(MediaKind kind,long afterSequence)=>Select(kind).Next(afterSequence);
}

internal sealed class MediaFeed
{
    readonly object gate=new();
    readonly CancellationTokenSource stop=new();
    readonly Task[] workers;
    readonly MediaClock clock=new();
    int online;
    readonly List<string> errors=[];
    MediaWriter? file;
    MediaRing? outgoing;
    DateTime recordingFrom,grantedFrom;
    int granted;
    bool closed;
    internal int VideoDelayMs {get;}
    internal int AudioDelayMs {get;}
    internal MediaRing Preview {get;}=new();
    internal int Active {get{lock(gate)return online;}}
    internal string Error {get{lock(gate)return string.Join(" · ",errors);}}
    // Polling the status strip must never delay publication or run analysis on the UI.
    // Scope this cache to the local preview. MCP uses a separate ring from consent.
    long nextHealthCheck;
    volatile string healthWarning="";
    internal string HealthWarning
    {
        get
        {
            long now=Environment.TickCount64,due=Interlocked.Read(ref nextHealthCheck);
            if(now>=due&&Interlocked.CompareExchange(ref nextHealthCheck,long.MaxValue,due)==due)
            {
                var active=Active;
                var access=new MediaAccess("",Preview,true,DateTime.MinValue,(active&1)!=0,(active&2)!=0,null,()=>true,VideoDelayMs,AudioDelayMs);
                _=Task.Run(()=>{
                    try
                    {
                        var result=MediaHealth.Analyze(access,DateTime.UtcNow);
                        healthWarning=result.Warnings.FirstOrDefault()??"";
                    }
                    catch(Exception){healthWarning="Check media health";}
                    finally{Interlocked.Exchange(ref nextHealthCheck,Environment.TickCount64+500);}
                });
            }
            return healthWarning;
        }
    }
    internal MediaFeed(MediaDevice[] devices,int cameraDelay,int microphoneDelay,
        Func<MediaDevice,MediaClock,Action<MediaSample>,CancellationToken,Task> run)
    {
        if(devices.Length is <1 or >2 || devices.Select(d=>d.Kind).Distinct().Count()!=devices.Length ||
           devices.Any(d=>d.Kind is not (MediaKind.Video or MediaKind.Audio)) ||
           cameraDelay is <0 or >5000 || microphoneDelay is <0 or >5000)
            throw new ArgumentException("Choose a camera, microphone or both and check device delays.");
        VideoDelayMs=cameraDelay;AudioDelayMs=microphoneDelay;
        online=devices.Sum(d=>(int)d.Kind);
        workers=devices.Select(d=>Task.Run(async()=>{
            int delay=d.Kind==MediaKind.Video?cameraDelay:microphoneDelay;
            string name=d.Kind==MediaKind.Video?"Camera":"Microphone";
            string error="Feed ended";
            try {await run(d,clock,s=>Publish(delay==0?s:s with {Utc=s.Utc.AddMilliseconds(-delay)}),stop.Token).ConfigureAwait(false);}
            catch(OperationCanceledException) when(stop.IsCancellationRequested){}
            catch(Exception e){error=e.GetBaseException().Message;}
            finally
            {
                lock(gate)
                {
                    online&=~(int)d.Kind;
                    if(!closed)errors.Add(name+" stopped · "+error);
                }
            }
        })).ToArray();
    }
    void Publish(MediaSample sample)
    {
        lock(gate)
        {
            if(closed)return;
            Preview.Push(sample);
            if((granted&(int)sample.Kind)!=0 && sample.Utc>=grantedFrom)outgoing?.Push(sample);
            if(sample.Utc>=recordingFrom)file?.Offer(sample);
        }
    }
    internal void Bind(MediaWriter sink)
    {
        lock(gate){recordingFrom=clock.UtcNow;file=sink;}
    }
    internal MediaRing Grant(int mask,out DateTime from)
    {
        lock(gate)
        {
            from=grantedFrom=clock.UtcNow;granted=mask;
            return outgoing=new();
        }
    }
    internal void Revoke(){lock(gate){outgoing=null;granted=0;}}
    internal async Task StopAsync()
    {
        lock(gate)
        {
            if(closed)return;
            closed=true;file=null;outgoing=null;
        }
        await stop.CancelAsync().ConfigureAwait(false);
        try {await Task.WhenAll(workers).ConfigureAwait(false);}
        finally {stop.Dispose();}
    }
}
