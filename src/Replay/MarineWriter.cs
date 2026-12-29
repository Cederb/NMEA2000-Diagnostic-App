using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

public sealed record MarineProgress(long Accepted,long Saved,long Pending,long Gaps,long Dropped,long Bytes,
    long? FreeBytes,int Part,DateTime? LastFlushUtc,TimeSpan? Remaining,TimeSpan Elapsed,string? Fault,bool Complete)
{
    public long Unconfirmed=>Fault!=null?Math.Max(0,Accepted-Saved):0;
}

// Producers only enqueue. A single worker owns validation, serialization,
// physical writes, rollover and the last confirmed progress snapshot.
public sealed class MarineWriter : IDisposable
{
    readonly string path;
    readonly int records;
    readonly long bytes;
    readonly Action? beforeFlush;
    readonly MarineManifest manifest=new(){Version=1,RunId=Guid.NewGuid(),CreatedUtc=DateTime.UtcNow};
    readonly MarineOrder order=new();
    readonly Stopwatch clock=Stopwatch.StartNew();
    readonly object gate=new();
    readonly Channel<MarinePacket?> queue;
    readonly Dictionary<string,(MarinePacket First,long Packets,long Markers)> overflow=[];
    readonly Task worker;
    readonly IncrementalHash digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    FileStream stream;
    MarinePart Part=>manifest.Parts[^1];
    bool finishing;
    int expectedMedia;
    volatile bool abandoned;
    long accepted,dropped,packets,gaps,totalBytes;
    long? free;
    TimeSpan? remaining;
    TimeSpan lastProbe,lastIndex;
    long probeBytes;
    double rate;
    MarineProgress snapshot=new(0,0,0,0,0,0,null,1,null,null,TimeSpan.Zero,null,false);
    public long Written=>Volatile.Read(ref snapshot).Saved;
    public Guid RunId=>manifest.RunId;
    public MarineProgress Progress
    {
        get
        {
            lock(gate)
            {
                var s=Volatile.Read(ref snapshot);
                return s with {Accepted=accepted,Pending=s.Fault==null?Math.Max(0,accepted-s.Saved):0,Dropped=dropped,Elapsed=clock.Elapsed};
            }
        }
    }

    public MarineWriter(string path):this(path,MarineTape.Limit,255L*1024*1024) { }
    internal MarineWriter(string path,int recordLimit,long byteLimit,int capacity=16384,Action? beforeFlush=null,bool recovered=false)
    {
        if(recordLimit is <1 or >MarineTape.Limit || byteLimit is <1 or >255L*1024*1024)
            throw new ArgumentOutOfRangeException(nameof(recordLimit));
        records=recordLimit;bytes=byteLimit;this.beforeFlush=beforeFlush;
        this.path=Path.GetFullPath(path);
        if(this.path.EndsWith(MarineManifest.Suffix,StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a data file, not an index.");
        if(File.Exists(this.path+MarineManifest.Suffix))
            throw new IOException("An index already exists for this name. Choose a new recording file.");
        queue=Channel.CreateBounded<MarinePacket?>(new BoundedChannelOptions(capacity){SingleReader=true});
        manifest.Recovered=recovered;
        stream=NewPart();
        try {manifest.Save(this.path,true);}
        catch {stream.Dispose();digest.Dispose();throw;}
        worker=Task.Run(Write);
    }

    // The writer is the sole owner of the manifest. Wake it on a silent bus so
    // that attaching a companion mid-run also persists the expectation.
    public void ExpectMedia(int mask)
    {
        if(mask is <1 or >3)throw new ArgumentOutOfRangeException(nameof(mask));
        lock(gate)
        {
            if(finishing || Volatile.Read(ref snapshot).Fault!=null)throw new IOException("The recording has closed.");
            if((expectedMedia&mask)==mask)return;
            Volatile.Write(ref expectedMedia,expectedMedia|mask);
            if(!queue.Reader.TryPeek(out _))queue.Writer.TryWrite(null);
        }
    }

    FileStream NewPart()
    {
        if(manifest.Parts.Count>=MarineManifest.MaxParts)throw new IOException("Recording part count limit reached.");
        var file=MarineManifest.Name(path,manifest.Parts.Count+1);
        var opened=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.Read,65536,FileOptions.SequentialScan);
        manifest.Parts.Add(new(){File=Path.GetFileName(file)});
        return opened;
    }

    static MarinePacket Notice((MarinePacket First,long Packets,long Markers) lost)
    {
        var p=lost.First;
        return new(p.Network,p.Protocol,p.Sequence,p.Utc,[])
        {
            Can=p.Can,Register=p.Register,
            Gap=$"Recording queue full · {lost.Packets} packet{(lost.Packets==1?"":"s")} and {lost.Markers} event{(lost.Markers==1?"":"s")} lost"
        };
    }

    // Only the live receiver calls Offer. A full queue records an interruption
    // independently for each input, even if the input stops before it can retry.
    public void Offer(MarinePacket p)
    {
        lock(gate)
        {
            if(finishing || Volatile.Read(ref snapshot).Fault!=null)return;
            if(overflow.TryGetValue(p.Network,out var lost) && queue.Writer.TryWrite(Notice(lost)))
                overflow.Remove(p.Network);
            if(!overflow.TryGetValue(p.Network,out lost) && queue.Writer.TryWrite(p))
            {
                if(p.Gap==null)accepted++;
                return;
            }
            if(p.Gap==null)dropped++;
            overflow[p.Network]=(lost.First??p,lost.Packets+(p.Gap==null?1:0),lost.Markers+(p.Gap!=null?1:0));
        }
    }

    // Finite exports and recovery prefer backpressure over dropping evidence.
    // They never share a writer with live producers.
    public void Append(MarinePacket packet)
    {
        MarineTape.Validate(packet);
        if(!queue.Writer.TryWrite(packet))
        {
            try {queue.Writer.WriteAsync(packet).AsTask().GetAwaiter().GetResult();}
            catch(ChannelClosedException)
            {
                throw new IOException(Volatile.Read(ref snapshot).Fault??"The recording has closed.");
            }
        }
        if(packet.Gap==null)lock(gate)accepted++;
    }

    void UpdateSpace()
    {
        var elapsed=clock.Elapsed;
        if(lastProbe!=default && elapsed-lastProbe<TimeSpan.FromSeconds(1))return;
        try {free=new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace;}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {free=null;}
        if(elapsed-lastProbe>=TimeSpan.FromMilliseconds(500))
        {
            double sample=(totalBytes-probeBytes)/(elapsed-lastProbe).TotalSeconds;
            rate=rate==0?sample:.2*sample+.8*rate;
            double seconds=free.GetValueOrDefault()/rate;
            remaining=free.HasValue && rate>0 && seconds<TimeSpan.MaxValue.TotalSeconds-1
                ?TimeSpan.FromSeconds(seconds):null;
        }
        lastProbe=elapsed;probeBytes=totalBytes;
    }
    void Flush(bool durable=false)
    {
        beforeFlush?.Invoke();
        stream.Flush(durable);
        UpdateSpace();
        Volatile.Write(ref snapshot,new(0,packets,0,gaps,0,totalBytes,free,manifest.Parts.Count,
            DateTime.UtcNow,remaining,clock.Elapsed,null,false));
        int mask=Volatile.Read(ref expectedMedia);
        bool changed=mask!=manifest.MediaMask;
        manifest.MediaMask=mask;
        if(!durable && (changed || clock.Elapsed-lastIndex>=TimeSpan.FromSeconds(5)))
        {
            manifest.Save(path);
            lastIndex=clock.Elapsed;
        }
    }
    void Seal()
    {
        Flush(true);
        stream.Dispose();
        Part.Digest=Convert.ToHexString(digest.GetHashAndReset());
    }
    void Row(MarinePacket p)
    {
        order.Accept(p);
        var row=JsonSerializer.SerializeToUtf8Bytes(p);
        int length=row.Length+1;
        if(row.Length>16384 || length>bytes)throw new IOException("The next packet exceeds the recording row or part limit.");
        if(Part.Rows>=records || Part.Bytes+length>bytes)
        {
            Seal();
            stream=NewPart();
            manifest.Save(path);
        }
        stream.Write(row);stream.WriteByte(10);
        digest.AppendData(row);digest.AppendData("\n"u8);
        Part.Add(p,length);
        totalBytes+=length;
        if(p.Gap==null)packets++;
        else if(p.Gap!=MarinePacket.OperatorStop)gaps++;
    }
    async Task Write()
    {
        try
        {
            UpdateSpace();
            Volatile.Write(ref snapshot,snapshot with {FreeBytes=free});
            while(await queue.Reader.WaitToReadAsync().ConfigureAwait(false))
            {
                int count=0;
                while(count<256 && queue.Reader.TryRead(out var p)){if(p!=null)Row(p);count++;}
                Flush();
            }
            // FinishAsync closes the channel under the same producer lock.
            foreach(var lost in overflow.Values)Row(Notice(lost));
            Seal();
            if(!abandoned)manifest.ClosedUtc=DateTime.UtcNow;
            manifest.Save(path);
            clock.Stop();
            Volatile.Write(ref snapshot,snapshot with {Complete=!abandoned,Elapsed=clock.Elapsed,
                Fault=abandoned?"Copy interrupted":null});
        }
        catch(Exception ex)
        {
            clock.Stop();
            Volatile.Write(ref snapshot,snapshot with {Fault=ex.GetBaseException().Message,Elapsed=clock.Elapsed});
            queue.Writer.TryComplete(ex);
            try {stream.Dispose();}catch { /* The original I/O error is authoritative. */ }
            while(queue.Reader.TryRead(out _)) { }
        }
        finally {digest.Dispose();}
    }

    // Export and recovery may fail while reading the source, independently of
    // disk health. Flush any accepted prefix but never mark it finalized.
    internal void LeaveIncomplete()
    {
        lock(gate)
        {
            if(!finishing)abandoned=true;
            finishing=true;
            queue.Writer.TryComplete();
        }
        worker.GetAwaiter().GetResult();
    }

    public async Task FinishAsync()
    {
        lock(gate)
        {
            finishing=true;
            queue.Writer.TryComplete();
        }
        await worker.ConfigureAwait(false);
        if(Volatile.Read(ref snapshot).Fault is {} fault)throw new IOException(fault);
    }
    public void Dispose()=>FinishAsync().GetAwaiter().GetResult();
}
