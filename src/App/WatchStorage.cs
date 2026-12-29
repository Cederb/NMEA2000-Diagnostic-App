using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nmea.Diagnostics;

// One worker owns all state. Each rotation is a complete, independently
// replayable file with an ordinary Marine manifest and its own run identity.
internal sealed class WatchStorage : IDisposable
{
    const long MiB=1024L*1024,Reserve=512*MiB,Metadata=MiB;
    readonly WatchProfile profile;
    readonly Func<long> clock,available;
    readonly FileStream log;
    readonly Queue<Committed> retention=[];
    sealed record Committed(string Path,long Size,byte[] IndexDigest,string Digest);
    MarineWriter? output;
    string? path;
    long kept,received,confirmed,openBytes,openAt,probeAt,probeBytes,logAt;
    int rows;
    byte[]? lastSummary;
    double rate;
    bool halted;
    internal string Folder {get;}
    internal long Saved=>confirmed+(output?.Written??0);
    internal long Bytes=>kept+(output?.Progress.Bytes??0);
    internal long FreeBytes {get;private set;}
    internal int Segments {get;private set;}
    internal int Expired {get;private set;}
    internal TimeSpan? Remaining
    {
        get
        {
            if(rate<=0)return null;
            long left=Math.Min(FreeBytes-Reserve-Metadata,profile.BudgetMiB*MiB-kept-openBytes-Metadata);
            // Once the configured rolling set can fit plus the following
            // segment, this rate no longer predicts a finite end time.
            if(profile.KeepSegments>0&&left>=(profile.KeepSegments-retention.Count+1L)*(profile.SegmentMiB*MiB+65536))
                return null;
            return TimeSpan.FromSeconds(Math.Clamp(left/rate,0,315360000));
        }
    }

    internal static string CheckFolder(string path)
    {
        if(string.IsNullOrWhiteSpace(path)||!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\",StringComparison.Ordinal)||
           path.StartsWith("//",StringComparison.Ordinal)||path.AsSpan(2).Contains(':'))
            throw new ArgumentException("Choose an existing local folder.");
        var directory=new DirectoryInfo(path);
        if(!directory.Exists||new DriveInfo(directory.Root.FullName).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException("Choose an existing folder on a local disk.");
        for(var part=directory;part!=null;part=part.Parent)
            if((part.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Choose a local folder without redirected directories.");
        return directory.FullName;
    }

    internal WatchStorage(WatchProfile profile,DateTime now,Func<long>? free=null,Func<long>? elapsed=null)
    {
        this.profile=profile;
        var parent=CheckFolder(profile.Folder);
        var drive=new DriveInfo(Path.GetPathRoot(parent)!);
        available=free??(()=>drive.AvailableFreeSpace);
        clock=elapsed??(()=>Environment.TickCount64);
        FreeBytes=available();
        if(FreeBytes<Reserve+Metadata+16385)throw new IOException("Leave at least 514 MiB free before starting.");
        string name=FormattableString.Invariant($"LongWatch-{now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        Folder=Directory.CreateDirectory(Path.Combine(parent,name)).FullName;
        CheckFolder(Folder);
        log=new FileStream(Path.Combine(Folder,"health.jsonl"),FileMode.CreateNew,FileAccess.Write,FileShare.Read);
        probeAt=clock();
        try{Journal("begin");}
        catch{log.Dispose();throw;}
    }

    void Journal(string operation,WatchSnapshot? status=null)
    {
        // A single open handle anchors the recovery lease. Bound the activity
        // history independently of the data retention policy.
        var data=JsonSerializer.SerializeToUtf8Bytes(new{Version=1,Operation=operation,Utc=DateTime.UtcNow,
            Segment=path==null?null:Path.GetFileName(path),Segments,Expired,Saved,Bytes,FreeBytes,
            status?.Packets,status?.Gaps,status?.Dropped,Quiet=status?.Inputs.Count(i=>i.Quiet)});
        if(log.Length+data.Length+1>384*1024){log.SetLength(0);log.Position=0;}
        log.Write(data);log.WriteByte(10);log.Flush(true);logAt=clock();
    }
    void Probe(long now)
    {
        CheckFolder(Folder);
        // A producer can be ahead of the flushed byte count by a full queue.
        // Reserve that amount before budgeting the next batch.
        long pending=Math.Max(0,openBytes-(output?.Progress.Bytes??0));
        FreeBytes=Math.Max(0,available()-pending);
        if(FreeBytes<Reserve+Metadata)throw new IOException("Recording stopped at the 512 MiB disk reserve.");
        double period=(now-probeAt)/1000d;
        if(period>0&&received>probeBytes)
        {
            double sample=(received-probeBytes)/period;
            rate=rate<=0?sample:.8*rate+.2*sample;
        }
        probeAt=now;probeBytes=received;
    }
    void Check(long now)
    {
        if(halted)throw new IOException("Storage is stopped.");
        if(now-probeAt>=1000||received-probeBytes>=MiB)Probe(now);
        if(output?.Progress.Fault is {} fault)throw new IOException(fault);
        if(output!=null&&now-openAt>=profile.SegmentMinutes*60000L)Seal();
    }
    internal void Tick()
    {
        try{Check(clock());}
        catch{halted=true;throw;}
    }

    internal void Accept(MarinePacket packet)
    {
        if(halted)throw new IOException("Storage is stopped.");
        try
        {
            int length=JsonSerializer.SerializeToUtf8Bytes(packet).Length+1;
            if(length>16385)throw new InvalidDataException("A packet exceeds the recording row limit.");
            long now=clock();
            Check(now);
            if(output!=null&&(openBytes+length>profile.SegmentMiB*MiB||rows>=MarineTape.Limit))Seal();
            if(kept+openBytes+length+Metadata>profile.BudgetMiB*MiB)
                throw new IOException("The recording budget was reached. Review saved segments and increase storage or shorten retention.");
            if(FreeBytes-Reserve-Metadata<received-probeBytes+length)
            {
                Probe(now);
                if(FreeBytes<Reserve+Metadata+length)throw new IOException("Recording stopped at the 512 MiB disk reserve.");
            }
            if(output==null)
            {
                CheckFolder(Folder);
                path=Path.Combine(Folder,FormattableString.Invariant($"Segment-{Segments+1:D8}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.marine"));
                output=new(path);
                openAt=now;
                Journal("open");
            }
            output.Append(packet);
            received+=length;openBytes+=length;rows++;
        }
        catch{halted=true;throw;}
    }
    void Seal()
    {
        if(output==null||path==null)return;
        var closing=output;
        output=null;
        closing.FinishAsync().GetAwaiter().GetResult();
        var info=MarineArchive.Inspect(path);
        if(!info.Complete||info.Bytes!=openBytes||info.Parts!=1||info.Packets!=closing.Written)
            throw new IOException("The completed segment could not be verified.");
        string index=path+MarineManifest.Suffix;
        long cost=info.Bytes+MarineManifest.LocalFile(index).Length;
        kept+=cost;confirmed+=info.Packets;Segments++;
        rows=0;openBytes=0;
        Journal("commit");
        if(profile.KeepSegments>0)
        {
            var manifest=MarineManifest.Load(path);
            retention.Enqueue(new(path,cost,Hash(index),manifest.Parts[0].Digest!));
            while(retention.Count>profile.KeepSegments)
            {
                // Prune only after a newer file commits, and only entries from
                // this process. A changed or replaced pair stops retirement.
                var old=retention.Peek();
                CheckFolder(Folder);
                if(MarineManifest.LocalFile(old.Path).Length+MarineManifest.LocalFile(old.Path+MarineManifest.Suffix).Length!=old.Size||
                   !Hash(old.Path+MarineManifest.Suffix).SequenceEqual(old.IndexDigest)||
                   Convert.ToHexString(Hash(old.Path))!=old.Digest)
                    throw new IOException("A closed segment changed. Retention stopped to protect the files.");
                File.Delete(old.Path);
                File.Delete(old.Path+MarineManifest.Suffix);
                retention.Dequeue();kept-=old.Size;Expired++;
            }
        }
        path=null;
    }
    static byte[] Hash(string name)
    {
        using var stream=MarineManifest.LocalFile(name).OpenRead();
        return SHA256.HashData(stream);
    }
    internal void Finish()=>Seal();

    internal void Checkpoint(WatchSnapshot state)
    {
        CheckFolder(Folder);
        var data=JsonSerializer.SerializeToUtf8Bytes(new{Version=1,UpdatedUtc=DateTime.UtcNow,
            profile.SegmentMinutes,profile.SegmentMiB,profile.BudgetMiB,profile.KeepSegments,profile.RetryLimit,profile.RetrySeconds,
            profile.QuietSeconds,profile.PreventSleep,ActiveFile=path==null?null:Path.GetFileName(path),State=state});
        if(data.Length>240*1024||available()<Reserve+data.Length+8192)throw new IOException("Insufficient space for the watch summary.");
        string summary=Path.Combine(Folder,"summary.json");
        string temp=summary+"."+Guid.NewGuid().ToString("N")+".tmp";
        using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {file.Write(data);file.Flush(true);}
        try
        {
            if(lastSummary!=null&&(MarineManifest.LocalFile(summary).Length>240*1024||!Hash(summary).SequenceEqual(lastSummary)))
                throw new IOException("The watch summary changed outside the application.");
            File.Move(temp,summary,lastSummary!=null);
            lastSummary=SHA256.HashData(data);
        }
        finally {if(File.Exists(temp))File.Delete(temp);}
        if(!state.Running||clock()-logAt>=60000)Journal(state.Running?"health":"stop",state);
    }

    public void Dispose()
    {
        try{output?.LeaveIncomplete();}
        finally{output=null;log.Dispose();}
    }

    static bool Name(string path)=>Regex.IsMatch(Path.GetFileName(path),
        @"^(Segment-[0-9]{8}-[0-9]{8}-[0-9]{6}|Recovered-[0-9a-f]{32})\.marine$",RegexOptions.CultureInvariant);
    static IEnumerable<string> Paths(string folder)=>Directory.EnumerateFiles(folder,"*.marine").Where(Name);

    internal static MarineArchiveInfo[] List(string sessionFolder)
    {
        var items=new List<MarineArchiveInfo>();
        foreach(var file in Paths(CheckFolder(sessionFolder)))
        {
            try
            {
                if(!File.Exists(file+MarineManifest.Suffix))continue;
                var info=MarineArchive.Inspect(file);
                if(info.Complete&&info.Parts==1)items.Add(info);
            }
            catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
            { /* Unreadable and unfinished segments stay outside the completed list. */ }
        }
        return items.OrderByDescending(x=>x.End).ThenByDescending(x=>x.Path,StringComparer.Ordinal).Take(4096).ToArray();
    }
    internal static string Recover(string sessionFolder)
    {
        var directory=CheckFolder(sessionFolder);
        var journal=MarineManifest.LocalFile(Path.Combine(directory,"health.jsonl"));
        using var lease=journal.Open(FileMode.Open,FileAccess.Read,FileShare.None);
        var candidates=Paths(directory).Where(p=>Path.GetFileName(p).StartsWith("Segment-",StringComparison.Ordinal))
            .OrderByDescending(Path.GetFileName,StringComparer.Ordinal).Take(1).ToArray();
        if(candidates.Length==0)return "This session has no recorded packets.";
        var path=candidates[0];
        var first=MarineManifest.LocalFile(path);
        if(first.Length==0)return "No packet data reached the interrupted segment.";
        if(File.Exists(path+MarineManifest.Suffix))
        {
            var info=MarineArchive.Inspect(path);
            if(info.Parts!=1)throw new InvalidDataException("Expected a single watch segment.");
            if(info.Complete)return "The last segment was already finalized. No recovery required.";
        }
        if(first.Length>240*MiB)throw new InvalidDataException("Unexpected watch segment size.");
        var drive=new DriveInfo(Path.GetPathRoot(directory)!);
        if(drive.AvailableFreeSpace<Reserve+2*first.Length+Metadata)throw new IOException("Insufficient space for a recovery copy.");
        var recovered=MarineArchive.Recover(path,Path.Combine(directory,$"Recovered-{Guid.NewGuid():N}.marine"));
        return $"Recovered {recovered.Packets:N0} packets in {Path.GetFileName(recovered.Path)}. Check the interruption boundaries.";
    }
}
