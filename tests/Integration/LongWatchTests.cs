using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class LongWatchTests
{
    static readonly DateTime Epoch=new(2026,1,1,12,0,0,DateTimeKind.Utc);
    static string Destination=>Path.Combine(Runner.OutputDirectory,"watch67");
    static InputOptions Udp(int port)=>new("North","nmea0183","UDP","127.0.0.1",port,0);
    static InputOptions Tcp(int port)=>new("South","nmea0183","TCP","127.0.0.1",port,0);
    static readonly WatchProfile Settings=new("Test bench",[Udp(4741)],Destination,SegmentMinutes:1,SegmentMiB:1,
        BudgetMiB:8,QuietSeconds:1);
    static byte[] Heading(int value)
    {
        string body="IIHDT,"+value+".0,T";
        return Encoding.ASCII.GetBytes("$"+body+"*"+SentenceDecoder.Checksum(body)+"\r\n");
    }
    static MarinePacket Row(int i,int bytes=0)=>new("North","nmea0183",i,Epoch.AddMilliseconds(i),bytes==0?Heading(45):new byte[bytes]);
    static void Reject<T>(Action action) where T:Exception
    {
        try{action();}catch(T){return;}
        throw new Exception($"Expected {typeof(T).Name}");
    }
    internal static void Run()
    {
        Directory.CreateDirectory(Destination);
        LongWatch.Validate(Settings);
        Check(LongWatch.Supports(new("Bridge","nmea2000","CANable","COM3",0,115200)),"Silent CAN mode unavailable");
        var polling=new InputOptions("Meter","modbus","TCP","127.0.0.1",502,0,Register:new(1,0,"battery.voltage",.1));
        Check(!LongWatch.Supports(polling),"Active polling allowed");
        Reject<ArgumentException>(()=>LongWatch.Validate(Settings with {Inputs=[polling]}));
        Reject<ArgumentException>(()=>LongWatch.Validate(Settings with {Inputs=[Udp(1234),Udp(1234) with {Network="Duplicated endpoint"}]}));
        Reject<ArgumentException>(()=>LongWatch.Validate(Settings with {SegmentMinutes=0}));
        Reject<ArgumentException>(()=>LongWatch.Validate(Settings with {RetryLimit=-1}));
        Storage();
        Task.Run(Loopback).GetAwaiter().GetResult();
        Task.Run(StopDuringRetry).GetAwaiter().GetResult();
    }

    static void Storage()
    {
        long now=0;
        using(var storage=new WatchStorage(Settings with {KeepSegments=1},Epoch,elapsed:()=>now))
        {
            string sentinel=Path.Combine(storage.Folder,"outside.marine");
            File.WriteAllText(sentinel,"keep");
            storage.Accept(Row(1));
            now=1000;storage.Tick();
            Check(storage.Remaining==null,"Finite forecast for sustainable retention");
            now=60001;storage.Tick();
            string first=LongWatch.ListSegments(storage.Folder).Single().Path;
            storage.Accept(Row(2));
            Check(File.Exists(first),"Deleted prior segment before commit");
            storage.Finish();
            var active=LongWatch.ListSegments(storage.Folder).Single();
            Check(storage is {Saved:2,Expired:1,Segments:2}&&!File.Exists(first)&&File.ReadAllText(sentinel)=="keep","Retention scope");
            Check(FleetReplay.Open([active.Path],false,default).Rows().Single().Sequence==2,"Segment replay order");
            File.WriteAllText(active.Path,"replacement");
            storage.Accept(Row(3));
            Reject<IOException>(()=>storage.Finish());
            Check(File.ReadAllText(active.Path)=="replacement","Changed file removed");
        }
        now=0;
        using(var storage=new WatchStorage(Settings,Epoch,elapsed:()=>now))
        {
            for(int i=1;i<=240;i++)storage.Accept(Row(i,4096));
            now=2000;storage.Tick();
            Check(storage.Segments==1&&storage.Remaining is {} forecast&&forecast.TotalSeconds>0,"Size rotation and disk estimate");
            int next=241;
            Reject<IOException>(()=>{while(next<2000)storage.Accept(Row(next++,4096));});
            storage.Finish();
            Check(storage.Bytes<8*1024*1024&&LongWatch.ListSegments(storage.Folder).All(s=>s.Complete&&s.Bytes<=1024*1024),"Budget overrun");
        }
        long free=600L*1024*1024;
        now=0;
        using(var low=new WatchStorage(Settings,Epoch,()=>free,()=>now))
        {
            low.Accept(Row(1));
            free=512L*1024*1024;
            now=2000;Reject<IOException>(low.Tick);
            low.Finish();
            Check(low.Saved==1,"Lost healthy prefix at disk reserve");
        }
        Reject<IOException>(()=>new WatchStorage(Settings,Epoch,()=>free));
        string interrupted;
        using(var partial=new WatchStorage(Settings,Epoch))
        {
            interrupted=partial.Folder;
            partial.Accept(Row(1));partial.Accept(Row(2));
            Reject<IOException>(()=>LongWatch.Recover(interrupted));
            Check(LongWatch.ListSegments(interrupted).Length==0,"Live segment exposed as complete");
        }
        string original=Directory.GetFiles(interrupted,"Segment-*.marine").Single();
        Check(!MarineArchive.Inspect(original).Complete&&LongWatch.Recover(interrupted).Contains("Recovered"),"Crash recovery");
        var copy=LongWatch.ListSegments(interrupted).Single();
        Check(copy is {Complete:true,Packets:2,Gaps:1}&&!MarineArchive.Inspect(original).Complete&&copy.Path!=original,"Recovery lost rows or changed source");
    }

    static async Task Until(LongWatch watch,Func<WatchSnapshot,bool> condition,string why)
    {
        var clock=Stopwatch.StartNew();
        while(clock.Elapsed.TotalSeconds<10)
        {
            var snapshot=watch.Snapshot();
            if(condition(snapshot))return;
            if(watch.Completion.IsCompleted)break;
            await Task.Delay(25);
        }
        throw new Exception(why+" · "+JsonSerializer.Serialize(watch.Snapshot()));
    }
    static async Task<TcpClient> Accept(TcpListener server)
    {
        using var limit=new CancellationTokenSource(10000);
        return await server.AcceptTcpClientAsync(limit.Token);
    }
    static async Task Loopback()
    {
        int port;
        using(var lease=new UdpClient(new IPEndPoint(IPAddress.Loopback,0)))port=((IPEndPoint)lease.Client.LocalEndPoint!).Port;
        using var server=new TcpListener(IPAddress.Loopback,0);
        server.Start();
        using var udp=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        var settings=Settings with {Inputs=[Udp(port),Tcp(((IPEndPoint)server.LocalEndpoint).Port)],RetryLimit=2,RetrySeconds=1};
        var watch=new LongWatch(settings);
        try
        {
            using var first=await Accept(server);
            await Until(watch,s=>s.Inputs.All(x=>x.State!="Opening"),"Inputs failed to open");
            await udp.SendAsync(Heading(90),new IPEndPoint(IPAddress.Loopback,port));
            await first.GetStream().WriteAsync(Heading(91));
            await Until(watch,s=>s.Packets==2&&s.Saved==2,"No recording progress");
            await Until(watch,s=>s.Inputs.Any(x=>x.Quiet),"Silent source unavailable");
            Check(first.Available==0&&!watch.Snapshot().Awake&&watch.Snapshot().Inputs.All(i=>i.Retries==0),"Polling, sleep or quiet reconnect");
            first.Close();
            using var second=await Accept(server);
            await second.GetStream().WriteAsync(Heading(92));
            await udp.SendAsync(Heading(93),new IPEndPoint(IPAddress.Loopback,port));
            await Until(watch,s=>s.Packets==4&&s.Inputs[1].Retries==1&&s.Gaps>=1,"Reconnect attempt or gap missing");
            await watch.StopAsync();
            Check(!server.Pending(),"Retry after stop");
        }
        finally{await watch.StopAsync();}
        var status=watch.Snapshot();
        Check(status is {Running:false,Error:null,Packets:4,Saved:4,Segments:1,Dropped:0}&&status.Intervals.Any(i=>i.EndUtc!=null&&i.Reason=="Disconnected"),
            "Missing healthy handoff or final state");
        var segment=LongWatch.ListSegments(watch.DirectoryPath).Single();
        var rows=FleetReplay.Open([segment.Path],false,default).Rows().ToArray();
        Check(segment.Networks.Length==2&&segment.Gaps>=1&&rows.Count(p=>p.Gap==null)==4,"Lost packets across retry");
        using var summary=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(watch.DirectoryPath,"summary.json")));
        Check(!summary.RootElement.GetProperty("State").GetProperty("Running").GetBoolean()&&
              LongWatch.Recover(watch.DirectoryPath).Contains("already finalized"),"Missing stop journal");
    }
    static async Task StopDuringRetry()
    {
        using var server=new TcpListener(IPAddress.Loopback,0);
        server.Start();
        var watch=new LongWatch(Settings with {Inputs=[Tcp(((IPEndPoint)server.LocalEndpoint).Port)],RetryLimit=2,RetrySeconds=2});
        try
        {
            using var first=await Accept(server);
            first.Close();
            await Until(watch,s=>s.Inputs.Single().RetryUtc.HasValue,"Retry not scheduled");
            await watch.StopAsync();
            Check(!server.Pending()&&watch.Snapshot().Inputs.Single() is {Retries:0,RetryUtc:null},"Operator stop resumed input");
        }
        finally{await watch.StopAsync();}
    }
}
