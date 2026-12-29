using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using static Nmea.Diagnostics.MediaArchiveFormat;

namespace Nmea.Diagnostics;

// Receiver and display threads never write files. Only one event can be active.
// Its finite pre-roll and post-roll refer to immutable packets/samples.
internal sealed partial class FlightStorage : IDisposable
{
    const long MiB=1024*1024,Reserve=512*MiB,Metadata=MiB;
    readonly string folder;
    readonly IncidentSettings settings;
    readonly Func<long> free;
    readonly FlightMedia? media;
    readonly Queue<Retained> kept=[];
    readonly List<string> expired=[];
    readonly object gate=new();
    long bytes;
    Batch? current;
    Task checkpoint=Task.CompletedTask;
    byte[]? lastSummary;
    internal long Bytes=>Interlocked.Read(ref bytes);
    internal string[] ExpiredFiles {get{lock(expired)return expired.ToArray();}}

    sealed class Batch(DateTime when,string reason,int number,long remaining,int before,int after)
    {
        internal readonly DateTime When=when,From=when.AddSeconds(-before),Until=when.AddSeconds(after);
        internal readonly string Reason=reason,Name=FormattableString.Invariant($"Event-{number:D4}-{when:yyyyMMdd-HHmmss-fff}.marine");
        internal readonly long Remaining=remaining;
        internal readonly Channel<object> Queue=Channel.CreateBounded<object>(new BoundedChannelOptions(131072){SingleReader=true});
        internal Task<IncidentEvent> Worker=null!;
        internal bool Partial;
        internal long MediaPending;
    }

    internal FlightStorage(string folder,IncidentSettings settings,Func<long> free,FlightMedia? media=null)
    {
        this.folder=Folder(folder);this.settings=settings;this.free=free;this.media=media;
        if((media?.Mask??0)!=settings.MediaMask)throw new ArgumentException("Verify incident media consent and the running preview.");
        if(settings.MediaMask is <0 or >3||settings.KeepEvents is <0 or >512)throw new ArgumentException("Check track and retention settings.");
    }
    static string Folder(string path)
    {
        var dir=new DirectoryInfo(path);
        if(!Path.IsPathFullyQualified(path)||!dir.Exists||dir.Root.FullName.StartsWith(@"\\",StringComparison.Ordinal)||
            new DriveInfo(dir.Root.FullName).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException("Choose a local incident folder.");
        for(var next=dir;next!=null;next=next.Parent)
            if((next.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("The incident folder cannot use a link.");
        return dir.FullName;
    }
    void Require(long request,long remaining)
    {
        if(request>remaining)throw new IOException("Session disk budget reached.");
        if(free()<Reserve+request)throw new IOException("Disk reserve reached. Leave 512 MiB free.");
        Folder(folder);
    }
    internal void DrainMedia(DateTime now,Action<MediaSample>? onSample=null)
    {
        media?.Drain(now,settings.BeforeSeconds,s=>{
            lock(gate)
            {
                if(current is {} b&&s.Utc>=b.From&&s.Utc<=b.Until)
                {
                    if(Interlocked.Add(ref b.MediaPending,s.Data.Length)>64*MiB||!b.Queue.Writer.TryWrite(s))
                    {
                        Interlocked.Add(ref b.MediaPending,-s.Data.Length);
                        b.Partial=true;
                    }
                }
            }
            onSample?.Invoke(s);
        });
    }
    internal void Start(DateTime when,string reason,IReadOnlyList<MarinePacket> history,int number,long remaining=long.MaxValue)
    {
        lock(gate)
        {
            if(current!=null)throw new InvalidOperationException("Finish the previous incident first.");
            var b=new Batch(when,reason,number,Math.Min(remaining,settings.BudgetMiB*MiB-Bytes),settings.BeforeSeconds,settings.AfterSeconds);
            var prior=history.ToArray();
            var frames=media?.Snapshot(b.From,b.Until)??[];
            current=b;
            b.Worker=Task.Run(()=>Write(b,prior,frames));
        }
    }
    internal void Append(MarinePacket packet)
    {
        lock(gate)if(current is {} b&&!b.Queue.Writer.TryWrite(packet))b.Partial=true;
    }
    internal IncidentEvent Finish(bool partial)
    {
        Batch b;
        lock(gate)
        {
            b=current??throw new InvalidOperationException("No incident is pending.");
            current=null;b.Partial|=partial;b.Queue.Writer.TryComplete();
        }
        return b.Worker.GetAwaiter().GetResult();
    }

    static int PacketSize(MarinePacket p)
    {
        int n=JsonSerializer.SerializeToUtf8Bytes(p).Length;
        if(n>16384)throw new InvalidDataException("A packet exceeds the archive format limit.");
        return n+1;
    }
    sealed record Pending(int Version,DateTime TriggerUtc,string Reason,DateTime FromUtc,DateTime UntilUtc,int MediaMask);
    async Task<IncidentEvent> Write(Batch b,MarinePacket[] prior,MediaSample[] frames)
    {
        long packetBytes=prior.Sum(p=>(long)PacketSize(p));
        // Reserve budget for all pre-trigger packets before allocating space to media.
        Require(packetBytes+Metadata,b.Remaining);
        var path=Path.Combine(folder,b.Name);
        var pending=path+".pending.json";
        bool partial=false;
        int rows=0;
        MarineWriter? bus=null;
        FlightCompanion? companion=null;
        long probe=0,lastProbe=Environment.TickCount64;
        void EnsureWriter()
        {
            if(bus!=null)return;
            bus=new MarineWriter(path);
            if(media!=null)bus.ExpectMedia(media.Mask);
        }
        void Space(long cost)
        {
            if(cost+Metadata>b.Remaining)throw new IOException("Session disk budget reached while writing an event.");
            if(cost-probe<MiB&&Environment.TickCount64-lastProbe<1000)return;
            Require(cost-probe+Metadata,b.Remaining);
            probe=cost;lastProbe=Environment.TickCount64;
        }
        void Frame(MediaSample sample)
        {
            long cost=packetBytes+(companion?.Bytes??HeaderSize+FooterSize)+FlightCompanion.Cost(sample);
            if(cost+Metadata>b.Remaining){partial=true;return;}
            Space(cost);
            EnsureWriter();
            companion??=new(path,bus!.RunId,media!.VideoDelayMs,media.AudioDelayMs);
            companion.Write(sample);
        }
        // Keep this handle exclusively open until commit. Recovery refuses
        // live sessions and reconstructs names from validated filenames only.
        using(var journal=new FileStream(pending,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            JsonSerializer.Serialize(journal,new Pending(1,b.When,b.Reason,b.From,b.Until,settings.MediaMask));
            journal.Flush(true);
            try
            {
                if(prior.Length>0)EnsureWriter();
                foreach(var p in prior){bus!.Append(p);rows++;}
                foreach(var sample in frames)Frame(sample);
                prior=[];frames=[];
                await foreach(var item in b.Queue.Reader.ReadAllAsync().ConfigureAwait(false))
                {
                    if(item is MarinePacket packet)
                    {
                        packetBytes+=PacketSize(packet);
                        Space(packetBytes+(companion?.Bytes??0));
                        EnsureWriter();
                        bus!.Append(packet);
                        rows++;
                    }
                    else if(item is MediaSample sample)
                    {
                        Interlocked.Add(ref b.MediaPending,-sample.Data.Length);
                        Frame(sample);
                    }
                }
                partial|=b.Partial;
                if(media!=null)partial|=companion==null||companion.Short(media.Mask,b.From,b.Until);
                companion?.Complete();
                if(bus!=null)await bus.FinishAsync().ConfigureAwait(false);
            }
            catch
            {
                bus?.LeaveIncomplete();
                throw;
            }
            finally{companion?.Dispose();}
        }
        if(rows==0&&bus==null)
        {
            File.Delete(pending);
            return new(b.When,b.Reason,null,0,0,true,"No packets");
        }
        var info=MarineArchive.Inspect(path);
        if(!info.Complete||info.Bytes!=packetBytes)throw new IOException("Incident verification failed.");
        var files=Enumerable.Range(1,info.Parts).Select(n=>MarineManifest.Name(path,n)).Append(path+MarineManifest.Suffix).ToList();
        if(companion!=null)files.Add(path+".media");
        long used=files.Sum(x=>MarineManifest.LocalFile(x).Length);
        Interlocked.Add(ref bytes,used);
        if(settings.KeepEvents>0)Retain(b.Name,files,used);
        File.Delete(pending);
        return new(b.When,b.Reason,b.Name,rows,used,partial,"Saved");
    }

    // Only files committed by this live session can expire. Never traverse
    // the watch folder for deletion or trust a path from a persisted document.
    sealed record Retained(string Name,(string Path,byte[] Digest)[] Files,long Bytes);
    static byte[] Fingerprint(string path)
    {
        using var input=MarineManifest.LocalFile(path).OpenRead();
        return SHA256.HashData(input);
    }
    void Retain(string name,List<string> files,long used)
    {
        kept.Enqueue(new(name,files.Select(x=>(x,Fingerprint(x))).ToArray(),used));
        while(kept.Count>settings.KeepEvents)
        {
            var old=kept.Peek();
            Folder(folder);
            if(old.Files.Any(f=>!Fingerprint(f.Path).SequenceEqual(f.Digest)))
                throw new IOException("A retained incident changed. Retention stopped to protect the files.");
            foreach(var file in old.Files)File.Delete(file.Path);
            kept.Dequeue();
            lock(expired)expired.Add(old.Name);
            Interlocked.Add(ref bytes,-old.Bytes);
        }
    }

    internal void Checkpoint(IncidentSnapshot snapshot,IReadOnlyList<IncidentEvent> events)
    {
        var rows=events.ToArray();
        var pruned=ExpiredFiles;
        var previous=checkpoint;
        checkpoint=Task.Run(async()=>{
            try {await previous.ConfigureAwait(false);}catch(Exception){/* The latest snapshot supersedes the earlier one. */}
            var data=JsonSerializer.SerializeToUtf8Bytes(new{Version=2,Summary=snapshot,Settings=settings,Events=rows,ExpiredFiles=pruned});
            if(data.Length>Metadata/3)throw new IOException("Incident summary is too large.");
            Require(data.Length,settings.BudgetMiB*MiB-Bytes);
            var path=Path.Combine(folder,"summary.json");
            var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {output.Write(data);output.Flush(true);}
            try
            {
                if(lastSummary!=null&&!Fingerprint(path).SequenceEqual(lastSummary))
                    throw new IOException("The session summary changed externally. A new copy cannot replace it.");
                File.Move(temp,path,lastSummary!=null);
                lastSummary=SHA256.HashData(data);
            }
            finally {if(File.Exists(temp))File.Delete(temp);}
        });
    }
    public void Dispose()
    {
        try{if(current!=null)Finish(true);}
        finally
        {
            media?.Clear();
            checkpoint.GetAwaiter().GetResult();
        }
    }
}
