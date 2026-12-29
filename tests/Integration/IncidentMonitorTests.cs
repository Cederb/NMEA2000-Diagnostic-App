using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class IncidentMonitorTests
{
    static readonly DateTime Epoch=new(2026,3,10,1,0,0,DateTimeKind.Utc);
    static string Destination=>Path.Combine(Runner.OutputDirectory,"watch59");
    static readonly InputOptions options=new("Bench","nmea0183","UDP","127.0.0.1",15402,0);
    static DateTime At(double seconds)=>Epoch.AddSeconds(seconds);
    static MarinePacket Row(long seq,double seconds)=>new(options.Network,options.Protocol,seq,At(seconds),"sample"u8.ToArray());
    static MarineValue Voltage(double n)=>new("S",VesselSystem.Batteries,"battery.voltage","Voltage","Test ID","Private","nmea0183","V",
        n,null,null,null,0,false,FieldValidity.Valid,false,At(2),3){Network=options.Network};

    static async Task Core()
    {
        Directory.CreateDirectory(Destination);
        var config=new IncidentSettings(BeforeSeconds:2,AfterSeconds:2,CooldownSeconds:3,Silence:false,SourceLoss:false,
            Threshold:new("battery.voltage","V",true,11.8));
        var test=new IncidentMonitor(new(options),config,Destination,Epoch);
        test.Offer(Row(1,0));test.Offer(Row(2,1.2));test.Offer(Row(3,2));
        test.Tick(At(2),[Voltage(11) with {Tentative=true},Voltage(11) with {Stale=true},Voltage(11) with {Unit="mV"},Voltage(12.1)]);
        Check(test.Snapshot().Triggers==0,"Invalid values triggered monitor");
        test.Tick(At(2.5),[Voltage(11)]);
        test.Tick(At(3),[Voltage(11)]);
        test.Offer(Row(4,3.8));
        test.Offer(Row(5,5));
        Check(!test.Trigger(At(6))&&test.Snapshot() is {Triggers:2,Suppressed:1},"Threshold latch or cooldown");
        await test.StopAsync(At(6.5));
        var saved=test.Events.Single();
        Check(saved.Result=="Saved"&&!saved.Shortened&&saved.Rows==3,"Pre/post window");
        string file=Path.Combine(test.Folder,saved.File!);
        var rows=FleetReplay.Open([file],false,default).Rows().ToArray();
        Check(rows.Select(p=>p.Sequence).SequenceEqual(new long[]{2,3,4})&&MarineArchive.Inspect(file).MediaMask==0,"Original timeline or no media");
        Check(File.Exists(Path.Combine(test.Folder,"summary.json"))&&test.SummaryError==null,"Missing overnight summary");
        var metadata=JsonSerializer.Serialize(test.Snapshot());
        Check(!metadata.Contains("Test ID")&&!metadata.Contains("Bench")&&!metadata.Contains("Private")&&!metadata.Contains("Watch-"),"Snapshot leaked a local label");

        var timeout=new IncidentMonitor(new(options),config with {Silence=true,TimeoutSeconds=2},Destination,Epoch);
        timeout.Tick(At(2.1),[]);timeout.Tick(At(2.5),[]);
        await timeout.StopAsync(At(3));
        Check(timeout.Snapshot() is {Triggers:1,LastTrigger:"No messages",Empty:1}&&!Directory.EnumerateFiles(timeout.Folder,"*.marine").Any(),"Fabricated packets in quiet watch");

        var source=new IncidentMonitor(new(options),config with {SourceLoss=true,TimeoutSeconds=2,Threshold=null},Destination,Epoch);
        source.Offer(Row(3,2));source.Tick(At(2),[Voltage(12)]);
        source.Offer(Row(4,4));source.Tick(At(4.1),[Voltage(12),Voltage(12) with {EquipmentId="Other",Sequence=4,Utc=At(4)}]);
        await source.StopAsync(At(5));
        Check(source.Snapshot() is {Sources:2,QuietSources:1,Triggers:1,LastTrigger:"Source missing",Partial:1},"Source expiry or early finalize");

        var gap=new IncidentMonitor(new(options),config,Destination,Epoch);
        gap.Offer(Row(1,1) with {Gap="Wire disconnected",Data=[]});
        gap.Offer(Row(2,2) with {Gap=MarinePacket.OperatorStop,Data=[]});
        await gap.StopAsync(At(2));
        Check(gap.Snapshot() is {Interruptions:1,Triggers:1,Captures:1,Partial:1},"Lost interruption or operator stop caused trigger");

        var low=new IncidentMonitor(new(options),config,Destination,Epoch,()=>lowSpace);
        lowSpace=512L*1024*1024;
        low.Offer(Row(1,1));low.Trigger(At(2));await low.StopAsync(At(5));
        Check(low.Snapshot() is {Failed:1,StorageHalted:true}&&!Directory.EnumerateFiles(low.Folder).Any(),"Reserve violated");
        string sentinel=Path.Combine(Destination,"keep.txt");
        File.WriteAllText(sentinel,"unchanged");
        var limited=new IncidentMonitor(new(options),config with {BudgetMiB=8},Destination,Epoch);
        var payload=new byte[4096];
        for(int i=1;i<=2000;i++)limited.Offer(Row(i,1) with {Data=payload});
        limited.Trigger(At(2));await limited.StopAsync(At(4));
        Check(limited.Snapshot().StorageHalted&&File.ReadAllText(sentinel)=="unchanged"&&!Directory.EnumerateFiles(limited.Folder,"*.marine").Any(),"Budget gate");
        var watch=new IncidentMonitor(new(options),config with {Reconnect=true},Destination,Epoch);
        for(int i=1;i<=IncidentMonitor.MaxRows+50;i++)watch.Offer(Row(i,1));
        var ring=watch.Snapshot();
        Check(ring.TrimmedRows>=50&&ring.BufferedRows<=IncidentMonitor.MaxRows&&ring.TrimmedRows+ring.BufferedRows==IncidentMonitor.MaxRows+50,
            "Ring capacity");
        Check(!IncidentMonitor.CanRetry(new("Meter","modbus","TCP","127.0.0.1",502,0,Register:new(1,0,"battery.voltage",.1))),"Polling retry");
        int due=1;
        foreach(int delay in new[]{2,5,15})
        {
            Check(!watch.RetryDue(At(due),true)&&!watch.RetryDue(At(due+delay-.1),true),"Early retry");
            due+=delay;Check(watch.RetryDue(At(due),true),"Late retry");watch.Retrying();
        }
        Check(!watch.RetryDue(At(80),true),"Retry count");
        await watch.StopAsync(At(81));
        Check(!watch.RetryDue(At(90),true)&&!watch.Trigger(At(100)),"Disarm failed");
    }
    static long lowSpace=1024L*1024*1024;

    internal static void Run()
    {
        Task.Run(Core).GetAwaiter().GetResult();
        using var form=MarineCentre.Desktop(false);
        form.ShowInTaskbar=false;form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-27000,-27000);
        Exception? error=null;
        form.Shown+=(_,_)=>form.BeginInvoke(new Action(async()=>{
            try {await Loopback(form);}
            catch(Exception e){error=e;}
            finally {form.Close();}
        }));
        Application.Run(form);
        if(error!=null)throw new Exception("Incident monitor loopback",error);
    }

    static async Task Loopback(MarineCentre form)
    {
        static T Find<T>(Control parent,string name) where T:Control=>(T)parent.Controls.Find(name,true).Single();
        async Task Until(Func<bool> done,string reason)
        {
            var watch=Stopwatch.StartNew();
            while(!done()&&watch.Elapsed.TotalSeconds<12)await Task.Delay(35);
            Check(done(),reason+" · "+Find<Label>(form,"fleetStatus").Text);
        }
        int port;
        using(var lease=new UdpClient(new IPEndPoint(IPAddress.Loopback,0)))port=((IPEndPoint)lease.Client.LocalEndPoint!).Port;
        var file=Path.Combine(Destination,"continuous.marine");
        form.StartSingle(options with {Port=port},file);
        var input=form.Connections.Single();
        await Until(()=>input.Status.Contains("UDP listening"),"Loopback input unavailable");
        form.OpenIncidentMonitor();
        var dialog=form.OwnedForms.Single(f=>f.Name=="incidentMonitor");dialog.Location=new(-26000,-26000);
        VesselWorkspaceTests.Render(dialog,"preview59-monitor");
        Find<TextBox>(dialog,"watchFolder").Text=Destination;
        Find<NumericUpDown>(dialog,"watchPost").Value=1;
        Find<CheckBox>(dialog,"watchRetry").Checked=true;
        Find<Button>(dialog,"watchArm").PerformClick();
        Check(form.IncidentSummary() is {Armed:true},"Cannot arm");
        using var sender=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        async Task Heading(string angle)
        {
            string body="IIHDT,"+angle+",T";
            await sender.SendAsync(Encoding.ASCII.GetBytes("$"+body+"*"+SentenceDecoder.Checksum(body)),new IPEndPoint(IPAddress.Loopback,port));
        }
        await Heading("20.5");
        await Until(()=>form.IncidentSummary()?.Packets==1,"No pre-trigger packet");
        Find<Button>(dialog,"watchTrigger").PerformClick();
        await Heading("21.0");
        await Until(()=>form.IncidentSummary() is {Captures:1,Packets:2},"No event file");
        await form.StopConnection(input);
        Check(form.IncidentSummary() is {Armed:false,ReconnectAttempts:0}&&!input.Open,"Manual disconnect resumed input");
        Check(MarineArchive.Inspect(file) is {Complete:true,Packets:2},"Continuous capture interrupted");
        dialog.Close();
    }
}
