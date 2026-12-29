using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Channels;
using System.Threading.Tasks;
using static Nmea.Diagnostics.MediaArchiveFormat;

namespace Nmea.Diagnostics;

internal sealed record MediaWriterProgress(long Saved,long Dropped,long Bytes,string? Fault,long Gaps=0);

// Keep packet capture independent of media pressure and all disk I/O. Only
// the worker mutates file state and the seek table, including during close.
internal sealed class MediaWriter : IDisposable
{
    const long Reserve=512L*1024*1024,QueueBudget=8L*1024*1024;
    sealed class Lane
    {
        internal readonly MediaIndex Index=new();
        internal long LastSequence,LastTicks,Lost;
        internal bool Gap;
    }

    readonly Lane video=new(),audio=new();
    readonly object gate=new();
    readonly Channel<MediaSample> queue=Channel.CreateBounded<MediaSample>(new BoundedChannelOptions(512){SingleReader=true});
    readonly Guid runId;
    readonly FileStream stream;
    readonly Task worker;
    readonly Func<long> freeSpace;
    readonly Action? beforeWrite;
    readonly Stopwatch sinceProbe=new();
    long allowance,probeOffset,queuedBytes,pending,saved,bytes,gaps;
    bool closing;
    string? fault;
    MediaWriterProgress snapshot=new(0,0,0,null);

    internal MediaWriterProgress Progress
    {
        get
        {
            lock(gate)
            {
                long lost=video.Lost+audio.Lost+(fault==null?0:pending);
                if(snapshot.Saved!=saved || snapshot.Dropped!=lost || snapshot.Bytes!=bytes || snapshot.Fault!=fault)
                    snapshot=new(saved,lost,bytes,fault,gaps);
                return snapshot;
            }
        }
    }

    internal MediaWriter(string path,Guid runId,int videoDelayMs=0,int audioDelayMs=0)
        :this(path,runId,null,null,videoDelayMs,audioDelayMs) { }
    internal MediaWriter(string path,Guid runId,Func<long>? freeSpace,Action? beforeWrite,int videoDelayMs=0,int audioDelayMs=0)
    {
        if(videoDelayMs is <0 or >5000 || audioDelayMs is <0 or >5000)
            throw new ArgumentOutOfRangeException(nameof(videoDelayMs),"Media delay must be between 0 and 5,000 ms.");
        string file=Companion(path,runId);
        this.runId=runId;
        this.beforeWrite=beforeWrite;
        var drive=new DriveInfo(Path.GetPathRoot(file)!);
        this.freeSpace=freeSpace??(()=>drive.AvailableFreeSpace);
        CheckSpace(0,0,HeaderSize);
        stream=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.SequentialScan);
        try
        {
            WriteHeader(stream,runId,videoDelayMs,audioDelayMs);
            stream.Flush();
            bytes=stream.Position;
            worker=Task.Run(Write);
        }
        catch {stream.Dispose();throw;}
    }

    internal void Offer(MediaSample sample)
    {
        bool valid=Valid(sample);
        lock(gate)
        {
            if(closing)return;
            var lane=sample.Kind==MediaKind.Video?video:audio;
            long previous=lane.LastSequence;
            if(sample.Sequence>previous)
            {
                if(previous!=0 && sample.Sequence-previous>1)
                {
                    lane.Lost+=sample.Sequence-previous-1;
                    lane.Gap=true;
                }
                lane.LastSequence=sample.Sequence;
            }
            long cost=sample.Data.Length+RecordOverhead;
            bool gap=lane.Gap || (lane.LastTicks!=0 && sample.Utc.Ticks-lane.LastTicks>2L*sample.DurationMs*TimeSpan.TicksPerMillisecond);
            if(!valid || sample.Sequence<=previous || sample.Utc.Ticks<lane.LastTicks || queuedBytes+cost>QueueBudget ||
                !queue.Writer.TryWrite(gap?sample with {Discontinuity=true}:sample))
            {
                lane.Lost++;lane.Gap=true;
                return;
            }
            lane.Gap=false;
            lane.LastTicks=sample.Utc.Ticks;
            pending++;
            queuedBytes+=cost;
        }
    }

    void CheckSpace(long offset,int count,int next)
    {
        long remaining=next+(long)count*RowSize+FooterSize;
        if(count>MaxSamples || offset+remaining>MaxBytes)
            throw new IOException("Media limit reached. Start another recording to continue.");
        if(!sinceProbe.IsRunning || sinceProbe.ElapsedMilliseconds>=1000 || offset-probeOffset>=4*1024*1024)
        {
            allowance=freeSpace()-Reserve;
            probeOffset=offset;
            sinceProbe.Restart();
        }
        if(offset-probeOffset+remaining>allowance)
            throw new IOException("Media stopped to reserve 512 MiB for bus recording.");
    }

    async Task Write()
    {
        var buffer=new byte[MaxVideo+RecordOverhead];
        int count=0;
        try
        {
            using(stream)
            {
                while(await queue.Reader.WaitToReadAsync().ConfigureAwait(false))
                {
                    while(queue.Reader.TryRead(out var s))
                    {
                        beforeWrite?.Invoke();
                        int cost=s.Data.Length+RecordOverhead;
                        long offset=stream.Position;
                        CheckSpace(offset,++count,cost);
                        WriteRecord(stream,s,buffer);
                        stream.Flush();
                        var lane=s.Kind==MediaKind.Video?video:audio;
                        lane.Index.Add(new(s,offset));
                        lock(gate)
                        {
                            if(s.Discontinuity)gaps++;
                            saved++;pending--;queuedBytes-=cost;bytes=stream.Position;
                        }
                    }
                }
                CheckSpace(stream.Position,count,0);
                lock(gate)
                {
                    video.Index.Dropped=video.Lost;
                    audio.Index.Dropped=audio.Lost;
                }
                Seal(stream,runId,video.Index,audio.Index);
                stream.Flush(true);
                lock(gate)bytes=stream.Position;
            }
        }
        catch(Exception ex)
        {
            lock(gate)
            {
                fault=ex.GetBaseException().Message;
                closing=true;
                queue.Writer.TryComplete();
            }
            while(queue.Reader.TryRead(out _)) { }
        }
        finally {video.Index.Clear();audio.Index.Clear();Array.Clear(buffer);}
    }

    internal async Task FinishAsync()
    {
        lock(gate)
        {
            closing=true;
            queue.Writer.TryComplete();
        }
        await worker.ConfigureAwait(false);
        if(fault!=null)throw new IOException(fault);
    }

    public void Dispose()=>FinishAsync().GetAwaiter().GetResult();
}
