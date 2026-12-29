using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class FlightRecorderTests
{
    static string DirectoryPath=>Path.Combine(Runner.OutputDirectory,"flight-recorder");
    static readonly DateTime Start=new(2026,1,1,0,0,0,DateTimeKind.Utc);
    static MarinePacket Heading(string name,int seq,double degrees)
    {
        int raw=(int)Math.Round(degrees*Math.PI*10000/180);
        return new(name,"nmea2000",seq,Start.AddMilliseconds(seq),
            [(byte)seq,(byte)raw,(byte)(raw>>8),255,127,255,127,252]) {CanId=0x09F11228};
    }
    static void CheckProjection()
    {
        var probe=new MarineRun();
        for(int i=1;i<=12;i++)
        {
            var p=Heading(i%2==0?"Port":"Starboard",i,i*15);
            var wire=probe.AcceptFresh(p,out var fresh);
            var value=fresh.Single(v=>v.Metric=="navigation.heading");
            probe.Publish(p.Utc);
            var expected=probe.Signals.Single(v=>v.Metric==value.Metric&&v.Network==p.Network);
            Check(!wire.Rejected&&value.Id==expected.Id&&value.Unit==expected.Unit&&value.Sequence==i&&
                value.Value==expected.Value&&Math.Abs(value.Value!.Value-15*i)<.01,"Packet probe did not match published heading.");
        }
        var inbox=new FlightInbox(2);
        inbox.Post(Heading("A",1,0));inbox.Post(Heading("B",1,0));
        inbox.Post(Heading("A",2,3));inbox.Post(Heading("A",3,6));inbox.Post(Heading("B",2,1));
        inbox.Close();
        Check(inbox.Lost==3&&inbox.Pending==4,"Independent ingress bounds.");
        Check(inbox.TryRead(out var a)&&a.Network=="A"&&inbox.TryRead(out var b)&&b.Network=="B","Packet order changed.");
        Check(inbox.TryRead(out var x)&&x.Network=="A"&&x.Sequence==2&&x.Gap?.Contains("2 rows")==true&&
            inbox.TryRead(out var y)&&y.Network=="B"&&y.Sequence==2&&y.Gap!=null&&inbox.Drained,"Last gap in a lane lost.");
        try
        {
            new IncidentSettings(Rule:new("any",[new("tone",Limit:.5)])).Validate();
            throw new Exception("Tone trigger accepted without microphone permission");
        }
        catch(ArgumentException){}
    }
    static async Task Until(Func<bool> done,string reason)
    {
        var timer=Stopwatch.StartNew();
        while(!done()&&timer.Elapsed.TotalSeconds<25)await Task.Delay(20);
        Check(done(),reason);
    }
    static async Task Producer()
    {
        // The display intentionally never drains. One outlier after the display
        // queue fills must still reach a rolling event and continuous recording.
        using var source=new ScriptedSource();
        var input=new LiveConnection(new("Heading input","nmea2000","Waveshare","COM38",0,2000000));
        string all=Path.Combine(DirectoryPath,"all.marine");
        using var continuous=new MarineWriter(all);
        input.Start(false,_=>source,recorder:continuous);
        var config=new IncidentSettings(BeforeSeconds:60,AfterSeconds:1,Silence:false,SourceLoss:false,
            Threshold:new("navigation.heading","°",false,80));
        var monitor=new IncidentMonitor([input],config,DirectoryPath,DateTime.UtcNow,new MarineRun(),null);
        try
        {
            static byte[] Frame(int angle)=>[0xAA,0xE8,0x28,0x12,0xF1,9,..Heading("Input",1,angle).Data,0x55];
            var normal=Frame(20);
            source.Feed([..Enumerable.Range(0,8300).SelectMany(_=>normal),..Frame(90),..normal]);
            await Until(()=>monitor.Snapshot().Captures>0||monitor.Error!=null,"Missing pre-display event");
            Check(monitor.Error==null,monitor.Error??"Recording stopped");
            Check(input.Lost>0&&input.Count==0&&monitor.Snapshot() is
                {Inputs:1,Packets:8302,LostPackets:0,Triggers:1,LastTrigger:"Signal limit"},"Display loss affected recording.");
            var saved=monitor.Events.Single();
            var records=FleetReplay.Open([Path.Combine(monitor.Folder,saved.File!)],false,default).Rows().ToArray();
            Check(records.Length==8302&&records.All(p=>p.Gap==null)&&records[8300].Data.SequenceEqual(Heading("Input",1,90).Data),
                "One-packet heading excursion or its surrounding samples missing.");
        }
        finally
        {
            await monitor.StopAsync(DateTime.UtcNow);
            await input.Stop(_=>{});
            await continuous.FinishAsync();
        }
        Check(MarineArchive.Inspect(all) is {Complete:true,Packets:8302},"Flight monitor interrupted continuous recording.");
    }
    static async Task Pair()
    {
        using var sender=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        static LiveConnection Open(string network)
        {
            int port;
            using(var reservation=new UdpClient(new IPEndPoint(IPAddress.Loopback,0)))
                port=((IPEndPoint)reservation.Client.LocalEndPoint!).Port;
            var input=new LiveConnection(new(network,"nmea0183","UDP","127.0.0.1",port,0));
            input.Start(false);
            return input;
        }
        async Task Send(LiveConnection target,int angle)
        {
            var body="IIHDT,"+angle+",T";
            await sender.SendAsync(Encoding.ASCII.GetBytes("$"+body+"*"+SentenceDecoder.Checksum(body)),new IPEndPoint(IPAddress.Loopback,target.Options.Port));
        }
        var a=Open("Compass");
        var b=Open("Gateway");
        IncidentMonitor? monitor=null;
        try
        {
            await Until(()=>a.Status.Contains("UDP listening")&&b.Status.Contains("UDP listening"),"Loopback not ready.");
            var config=new IncidentSettings(AfterSeconds:5,Silence:false,Reconnect:true,
                Rule:new("all",[new("difference","Compass","navigation.heading","°",5,Peer:"Gateway",FreshMs:20000)]));
            monitor=new([a,b],config,DirectoryPath,DateTime.UtcNow,new MarineRun(),null);
            await Send(a,20);
            await Until(()=>monitor.Snapshot().Packets==1,"First lane did not reach flight recorder.");
            await Send(b,22);await Send(b,30);await Send(b,22);
            await Until(()=>monitor.Snapshot().Packets==4,"Second lane did not reach flight recorder.");
            Check(monitor.Snapshot() is {Inputs:2,Triggers:1,LastTrigger:"Advanced rule",Collecting:true,Sources:2},
                "Disagreement spanning two inputs missed.");
            await Send(a,22);
            await Until(()=>monitor.Snapshot().Packets==5,"Missing return to normal.");
            await monitor.StopAsync(DateTime.UtcNow);
            var result=monitor.Events.Single();
            Check(result.Shortened&&result.Rows==5&&monitor.SummaryError==null,"Stop did not drain or mark partial event.");
            var saved=FleetReplay.Open([Path.Combine(monitor.Folder,result.File!)],false,default).Rows().ToArray();
            Check(saved.Count(p=>p.Network=="Compass")==2&&saved.Count(p=>p.Network=="Gateway")==3,
                "Combined replay missing an input.");
            Check(a.Open&&b.Open&&a.Count==0&&b.Count==0,"Monitor must not close or consume display inputs.");
        }
        finally
        {
            if(monitor!=null)await monitor.StopAsync(DateTime.UtcNow);
            await a.Stop(_=>{});await b.Stop(_=>{});
        }
    }
    static async Task MediaOnly()
    {
        var lane=new LiveConnection(new("Compass","nmea0183","UDP","127.0.0.1",15402,0));
        var options=new IncidentSettings(BeforeSeconds:1,AfterSeconds:1,Silence:false,MediaMask:2,
            Rule:new("any",[new("tone",Limit:.5)]));
        var ring=new MediaRing();
        var monitor=new IncidentMonitor([lane],options,DirectoryPath,Start,null,new FlightMedia(ring,2,Start));
        for(int i=0;i<30;i++)
        {
            var stamp=Start.AddMilliseconds(100*i);
            var audio=new byte[3200];
            if(i==10)audio[1]=100;
            ring.Push(new(MediaKind.Audio,i+1,stamp,100,audio));
            monitor.Tick(stamp,[]);
        }
        await monitor.StopAsync(Start.AddSeconds(3));
        var evt=monitor.Events.Single();
        Check(evt.TriggerUtc==Start.AddSeconds(1)&&evt.Shortened&&evt.Reason=="Advanced rule","Audio trigger time.");
        var path=Path.Combine(monitor.Folder,evt.File!);
        var index=MarineArchive.Inspect(path);
        Check(index.Complete&&index.Packets==0&&index.Gaps==2&&index.End-index.Start==TimeSpan.FromSeconds(2),
            "Silent bus should have a replay interval and no invented observations.");
        using var archive=MediaArchive.Open(path,index.RunId);
        Check(archive?.At(MediaKind.Audio,evt.TriggerUtc)?.Sequence==11&&archive.Track(MediaKind.Video)==null,
            "Microphone-only consent or alignment.");
    }
    internal static void Run()
    {
        Directory.CreateDirectory(DirectoryPath);
        CheckProjection();
        Task.Run(Producer).GetAwaiter().GetResult();
        Task.Run(Pair).GetAwaiter().GetResult();
        Task.Run(MediaOnly).GetAwaiter().GetResult();
    }
}
