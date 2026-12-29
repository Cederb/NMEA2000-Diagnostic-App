using System;
using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static Nmea.Diagnostics.MediaArchiveFormat;

namespace Nmea.Diagnostics;

internal static class MediaStorageTests
{
    static readonly DateTime Start=new(2026,1,1,12,30,0,DateTimeKind.Utc);
    static void Check(bool ok,string issue)
    {
        if(!ok)throw new InvalidOperationException(issue);
    }

    static void Reject<T>(Action action) where T:Exception
    {
        try {action();}
        catch(T){return;}
        throw new InvalidOperationException("Expected "+typeof(T).Name);
    }

    static byte[] Frame(int width=640)
    {
        using var bitmap=new Bitmap(width,360);
        using(var g=Graphics.FromImage(bitmap))g.Clear(Color.DarkBlue);
        using var output=new MemoryStream();
        bitmap.Save(output,ImageFormat.Jpeg);
        return output.ToArray();
    }

    static MediaSample Audio(int n)=>new(MediaKind.Audio,20+n,Start.AddMilliseconds(100*n),100,new byte[AudioBytes]);

    static void Mixed(string path)
    {
        var image=Frame();
        using var bus=new MarineWriter(path,2,900_000);
        Guid id=bus.RunId;
        var packets=MarineExample.Create().Take(5).ToArray();
        bus.Offer(packets[0]);
        Check(SpinWait.SpinUntil(()=>bus.Written==1,5000),"No first bus packet.");
        bus.ExpectMedia(1);
        bus.ExpectMedia(2);
        Reject<ArgumentOutOfRangeException>(()=>bus.ExpectMedia(4));
        Check(MediaArchive.Open(path,id)==null,"A missing companion was not reported.");
        using var writer=new MediaWriter(path,id,114,31);
        writer.Offer(new(MediaKind.Video,90,Start.AddMilliseconds(15),100,image));
        writer.Offer(Audio(0));
        writer.Offer(new(MediaKind.Video,92,Start.AddMilliseconds(215),100,image));
        for(int i=1;i<140;i++)writer.Offer(Audio(i) with {Discontinuity=i==2});
        foreach(var p in packets.Skip(1))bus.Offer(p);
        bus.FinishAsync().GetAwaiter().GetResult();
        writer.FinishAsync().GetAwaiter().GetResult();
        var info=MarineArchive.Inspect(path);
        Check(info.RunId==id && info is {Complete:true,MediaMask:3,Packets:5,Parts:3,Gaps:0},"Media changed the bus archive.");
        Check(writer.Progress is {Saved:142,Dropped:1,Gaps:2,Fault:null} && writer.Progress.Bytes==new FileInfo(path+".media").Length,
            "Bad writer progress or missing sequence loss.");
        writer.Offer(Audio(140));
        Reject<IOException>(()=>new MediaWriter(path,id));
        Reject<InvalidDataException>(()=>MediaArchive.Open(path,Guid.NewGuid()));
        Reject<InvalidDataException>(()=>MediaArchive.Open(path+":stream.marine",id));
        Reject<OperationCanceledException>(()=>MediaArchive.Open(path,id,new CancellationToken(true)));
        using var archive=MediaArchive.Open(path+MarineManifest.Suffix,id)!;
        Check(archive is {Incomplete:false,VideoDelayMs:114,AudioDelayMs:31} &&
            archive.Track(MediaKind.Audio) is {FirstSequence:20,LastSequence:159,Count:140,Dropped:0,Gaps:1} &&
            archive.Track(MediaKind.Video) is {FirstSequence:90,LastSequence:92,Count:2,Dropped:1,Gaps:1},"Wrong media track summary.");
        Check(archive.At(MediaKind.Video,Start)==null && archive.Next(MediaKind.Video,0)!.Data.SequenceEqual(image) &&
            archive.Next(MediaKind.Video,90) is {Sequence:92,Discontinuity:true} && archive.Next(MediaKind.Video,92)==null &&
            archive.At(MediaKind.Audio,Start.AddMilliseconds(201)) is {Sequence:22,Discontinuity:true},"Lost frame, cursor or gap.");
        Parallel.For(0,420,n=>
        {
            int i=(n*43)%140;
            var sample=archive.At(MediaKind.Audio,Start.AddMilliseconds(i*100+99));
            Check(sample?.Sequence==20+i && sample.Utc==Audio(i).Utc && archive.Next(MediaKind.Audio,19+i)?.Sequence==20+i,
                "Concurrent backward or forward seek failed.");
        });
        var copy=MarineArchive.Export(path,path+".copy.marine");
        Check(copy.MediaMask==0 && copy.RunId!=id && !File.Exists(copy.Path+".media"),"Bus export included private media.");
        archive.Dispose();
        Reject<ObjectDisposedException>(()=>archive.Next(MediaKind.Audio,1));
    }

    static void Damage(string path)
    {
        Guid id=Guid.NewGuid();
        string file=path+".media";
        using(var writer=new MediaWriter(path,id))
        {
            writer.Offer(Audio(0));writer.Offer(Audio(1));writer.Offer(Audio(2));
        }
        var original=File.ReadAllBytes(file);
        int second=HeaderSize+RecordOverhead+AudioBytes;
        File.WriteAllBytes(file,original[..(second+700)]);
        using(var partial=MediaArchive.Open(path,id)!)
            Check(partial.Incomplete && partial.Track(MediaKind.Audio) is {Count:1,Incomplete:true} &&
                partial.Next(MediaKind.Audio,20)==null && partial.Track(MediaKind.Video)==null,"Recovered beyond a torn record.");
        File.WriteAllBytes(file,original[..^1]);
        using(var torn=MediaArchive.Open(path,id)!)
            Check(torn.Incomplete && torn.Track(MediaKind.Audio)?.Count==3,"Torn footer discarded valid media.");
        var badIndex=original.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(badIndex.AsSpan(badIndex.Length-FooterSize+24),int.MaxValue);
        File.WriteAllBytes(file,badIndex);
        using(var oversized=MediaArchive.Open(path,id)!)
            Check(oversized.Incomplete && oversized.Track(MediaKind.Audio)?.Count==3,"Unbounded or trusted corrupt index.");
        foreach(int position in new[]{second+4,second+12,second+24,second+70})
        {
            var damaged=original.ToArray();
            damaged[position]^=0x40;
            File.WriteAllBytes(file,damaged);
            using var archive=MediaArchive.Open(path,id)!;
            Reject<InvalidDataException>(()=>archive.Next(MediaKind.Audio,20));
            Check(archive.Incomplete && archive.Track(MediaKind.Audio)?.Count==1 && archive.Next(MediaKind.Audio,20)==null,
                "Read past a damaged sample.");
        }
        var broken=original.ToArray();
        broken[second+50]^=4;
        File.WriteAllBytes(file,broken[..^1]);
        using(var prefix=MediaArchive.Open(path,id)!)
            Check(prefix.Track(MediaKind.Audio)?.Count==1,"Resynchronized beyond a bad checksum.");
        broken[0]^=1;
        File.WriteAllBytes(file,broken);
        Reject<InvalidDataException>(()=>MediaArchive.Open(path,id));
    }

    static void Pressure(string path)
    {
        var id=Guid.NewGuid();
        Reject<IOException>(()=>new MediaWriter(path,id,()=>512L*1024*1024,null));
        Check(!File.Exists(path+".media"),"Low disk created an empty companion.");
        using var blocked=new ManualResetEventSlim();
        using var release=new ManualResetEventSlim();
        using var writer=new MediaWriter(path,id,null,()=>
        {
            blocked.Set();
            if(!release.Wait(10000))throw new TimeoutException();
        });
        writer.Offer(Audio(0));
        try
        {
            Check(blocked.Wait(5000),"Did not block storage.");
            for(int i=1;i<600;i++)writer.Offer(Audio(i));
            Check(writer.Progress is {Saved:0,Dropped:87},"Queue failed to shed load without backpressure.");
        }
        finally {release.Set();}
        Check(SpinWait.SpinUntil(()=>writer.Progress.Saved==513,5000),"Queue did not drain.");
        writer.Offer(Audio(600));
        writer.Offer(Audio(601) with {Data=[1]});
        writer.Offer(new(MediaKind.Video,1,Start,100,Frame(641)));
        writer.FinishAsync().GetAwaiter().GetResult();
        using var archive=MediaArchive.Open(path,id)!;
        Check(writer.Progress is {Saved:514,Dropped:89,Gaps:1} && archive.Track(MediaKind.Audio) is {Dropped:88,Count:514,Gaps:1} &&
            archive.Next(MediaKind.Audio,532) is {Sequence:620,Discontinuity:true} && archive.Track(MediaKind.Video)==null,
            "Dropped samples, including tail loss, or frame validation were not preserved.");
    }

    static void DiskFault(string path)
    {
        using var bus=new MarineWriter(path);
        int writes=0;
        var writer=new MediaWriter(path,bus.RunId,null,()=>
        {
            if(++writes==2)throw new IOException("Synthetic disk failure");
        });
        bus.ExpectMedia(2);
        writer.Offer(Audio(0));writer.Offer(Audio(1));
        Reject<IOException>(()=>writer.FinishAsync().GetAwaiter().GetResult());
        bus.Offer(MarineExample.Create().First());
        bus.FinishAsync().GetAwaiter().GetResult();
        using var archive=MediaArchive.Open(path,bus.RunId)!;
        Check(writer.Progress is {Saved:1,Dropped:1,Fault:"Synthetic disk failure"} && archive.Incomplete &&
            archive.Track(MediaKind.Audio)?.Count==1 && MarineArchive.Inspect(path) is {Packets:1,Complete:true,MediaMask:2},
            "Disk fault compromised the bus recording or lost the verified prefix.");
    }

    static void CameraBudget(string path)
    {
        // A legal large JPEG using comment segments. The byte limit must take
        // effect well before the count limit for a high-detail camera.
        var image=Frame();
        using var buffer=new MemoryStream();
        buffer.Write(image,0,2);
        for(int i=0;i<6;i++)
        {
            buffer.Write([0xff,0xfe,0xea,0x62]);
            buffer.Write(new byte[60000]);
        }
        buffer.Write(image,2,image.Length-2);
        var large=buffer.ToArray();
        using var release=new ManualResetEventSlim();
        using var writer=new MediaWriter(path,Guid.NewGuid(),null,()=>
        {
            if(!release.Wait(10000))throw new TimeoutException();
        });
        try
        {
            for(int i=1;i<=50;i++)writer.Offer(new(MediaKind.Video,i,Start.AddMilliseconds(i*100),100,large));
            int capacity=8*1024*1024/(large.Length+RecordOverhead);
            Check(writer.Progress.Dropped==50-capacity,"The camera exceeded the media byte budget.");
        }
        finally {release.Set();}
    }

    internal static void Run()
    {
        string dir=Directory.CreateDirectory(Path.Combine(Runner.OutputDirectory,"media-"+Guid.NewGuid())).FullName;
        string PathFor(string stem)=>Path.Combine(dir,stem+".marine");
        Mixed(PathFor("mixed"));
        Damage(PathFor("damage"));
        Pressure(PathFor("pressure"));
        CameraBudget(PathFor("budget"));
        DiskFault(PathFor("failure"));
        string silent=PathFor("silent");
        using(var bus=new MarineWriter(silent))bus.ExpectMedia(1);
        Check(MarineArchive.Inspect(silent) is {MediaMask:1,Packets:0},"A silent bus lost the media expectation.");
    }
}
