using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class FlightStorageTests
{
    static readonly DateTime Start=new(2026,1,1,12,0,0,DateTimeKind.Utc);
    static DateTime At(int ms)=>Start.AddMilliseconds(ms);
    static string Create(string name)=>Directory.CreateDirectory(Path.Combine(Runner.OutputDirectory,"flight-store",name)).FullName;
    static long Space()=>8L*1024*1024*1024;
    static MarinePacket Row(int ms)=>new("A","nmea0183",ms+1,At(ms),"sample"u8.ToArray());
    static byte[] Frame()
    {
        using var bitmap=new Bitmap(320,180);
        using(var g=Graphics.FromImage(bitmap))g.Clear(Color.DarkBlue);
        using var output=new MemoryStream();
        bitmap.Save(output,ImageFormat.Jpeg);
        return output.ToArray();
    }
    static void CheckMedia(string folder,string name,int mask,bool recovered=false)
    {
        string path=Path.Combine(folder,name);
        var index=MarineArchive.Inspect(path);
        Check(index.Complete&&index.MediaMask==mask,"Incorrect tracks or incomplete index");
        using var archive=MediaArchive.Open(path,index.RunId);
        Check(archive!=null&&archive.VideoDelayMs==45&&archive.AudioDelayMs==15,"Missing calibration");
        var samples=archive!.Track(MediaKind.Audio);
        Check(samples?.FirstSequence==3&&samples.Start==Start&&samples.Count>=(recovered?19:21),"Consent boundary or missing audio");
        Check(archive.At(MediaKind.Audio,At(1000))?.Sequence==13,"Alignment");
        if(mask==3)Check(archive.At(MediaKind.Video,At(1000))?.Sequence==13,"Video alignment");
        else Check(archive.Track(MediaKind.Video)==null,"Unapproved camera evidence");
    }
    static void Media(int mask)
    {
        string folder=Create("media-"+mask);
        var settings=new IncidentSettings(BeforeSeconds:1,AfterSeconds:1,MediaMask:mask);
        var ring=new MediaRing();
        byte[] image=Frame();
        void Push(int i)
        {
            ring.Push(new(MediaKind.Audio,i+3,At(i*100),100,new byte[3200]));
            ring.Push(new(MediaKind.Video,i+3,At(i*100),100,image));
        }
        Push(-2);
        var grant=new FlightMedia(ring,mask,Start,45,15);
        Push(-1); // Published after approval, earlier than the consent UTC.
        using var storage=new FlightStorage(folder,settings,Space,grant);
        int n=0;
        for(int i=0;i<=20;i++)
        {
            Push(i);
            storage.DrainMedia(At(i*100),sample=>{
                Check(((int)sample.Kind&mask)!=0&&sample.Utc>=Start,"Pre-consent or unapproved trigger");
                n++;
            });
            if(i==10)storage.Start(At(1000),"Manual",[Row(0),Row(1000)],1);
            if(i>10)storage.Append(Row(i*100));
        }
        Check(n==(mask==3?42:21),"Media delivery");
        var result=storage.Finish(false);
        Check(result.Rows==12&&!result.Shortened&&result.Bytes==storage.Bytes,"Missing row or window shortening");
        CheckMedia(folder,result.File!,mask);
        if(mask!=3)return;
        // Recreate a power interruption from a generated recording with a torn
        // final media seek table and an unclosed packet manifest.
        string path=Path.Combine(folder,result.File!);
        var manifest=MarineManifest.Load(path);
        manifest.ClosedUtc=null;manifest.Parts[0].Digest=null;manifest.Save(path);
        using(var cut=File.Open(path+".media",FileMode.Open,FileAccess.Write,FileShare.None))cut.SetLength(cut.Length-188);
        File.WriteAllText(path+".pending.json",JsonSerializer.Serialize(new{Version=1,TriggerUtc=At(1000),Reason="Manual",
            FromUtc=Start,UntilUtc=At(2000),MediaMask=mask}));
        string status=FlightStorage.Recover(folder);
        string copy=Directory.GetFiles(folder,"Recovered-*.marine").Single();
        Check(status.Contains("Partial")&&MarineManifest.Load(copy).Recovered&&MarineArchive.Inspect(copy).Gaps>0,"Recovery status");
        CheckMedia(folder,Path.GetFileName(copy),mask,true);
        Check(!MarineArchive.Inspect(path).Complete&&File.Exists(path+".pending.json"),"Recovery changed original");
    }
    static void Retain()
    {
        string folder=Create("retain");
        File.WriteAllText(Path.Combine(folder,"unrelated.marine"),"keep");
        using var storage=new FlightStorage(folder,new(KeepEvents:1),Space);
        storage.Start(Start,"Manual",[Row(0)],1);
        var first=storage.Finish(false);
        storage.Start(At(1000),"Manual",[Row(1000)],2);
        var second=storage.Finish(false);
        Check(storage.Bytes==second.Bytes&&storage.ExpiredFiles.SequenceEqual(new[]{first.File})&&
            !File.Exists(Path.Combine(folder,first.File!))&&File.ReadAllText(Path.Combine(folder,"unrelated.marine"))=="keep","Retention scope");
        string changed=Path.Combine(folder,second.File!);
        File.WriteAllText(changed,"replacement");
        storage.Start(At(2000),"Manual",[Row(2000)],3);
        try{storage.Finish(false);throw new Exception("Retained file modification ignored");}
        catch(IOException){Check(File.ReadAllText(changed)=="replacement","Changed file removed");}
    }
    static void DelayedAudio()
    {
        string folder=Create("corrected");
        var ring=new MediaRing();
        var grant=new FlightMedia(ring,2,Start,0,5000);
        using var store=new FlightStorage(folder,new(BeforeSeconds:1,AfterSeconds:1,MediaMask:2),Space,grant);
        store.Start(At(1000),"Manual",[Row(0),Row(1000),Row(2000)],1);
        for(int i=0;i<=20;i++)
        {
            ring.Push(new(MediaKind.Audio,i+1,At(i*100),100,new byte[3200]));
            store.DrainMedia(At(i*100+5000));
        }
        var saved=store.Finish(false);
        Check(!saved.Shortened,"Late but covered microphone track");
        var info=MarineArchive.Inspect(Path.Combine(folder,saved.File!));
        using var archive=MediaArchive.Open(info.Path,info.RunId);
        Check(archive?.Track(MediaKind.Audio)?.Count==21,"Delayed post-trigger evidence missing");
    }
    static void Pending()
    {
        string folder=Create("pending");
        using var storage=new FlightStorage(folder,new(),Space);
        storage.Start(Start,"Manual",[Row(0)],1);
        storage.Append(Row(1000));
        Check(SpinWait.SpinUntil(()=>Directory.EnumerateFiles(folder,"*.marine").Any(p=>new FileInfo(p).Length>0),5000),"No flushed packets while collecting");
        try {FlightStorage.Recover(folder);throw new Exception("Recovered a live event");}
        catch(IOException){ }
        var e=storage.Finish(true);
        Check(e.Shortened&&e.Rows==2&&!Directory.EnumerateFiles(folder,"*.pending.json").Any(),"Closed event");
        Check(FlightStorage.Recover(folder).Contains("inventory"),"Rebuild inventory");
    }
    internal static void Run()
    {
        Media(2);Media(3);Retain();Pending();DelayedAudio();
    }
}
