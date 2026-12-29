using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class ActiveOutputTests
{
    sealed class Fake(bool fail=false) : IOutputPort
    {
        public readonly List<MarinePacket> Sent=[];
        public int Closed,Opens;
        public void Open(InputOptions target,CancellationToken cancel){Opens++;}
        public void Send(MarinePacket packet,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if(fail)throw new IOException("Driver rejected message");
            Sent.Add(packet);
        }
        public void Dispose()=>Closed++;
    }
    static void Reject(Action action)
    {
        try{action();}catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException or FormatException or NotSupportedException){return;}
        throw new Exception("Invalid output plan accepted");
    }
    static readonly InputOptions target=new("Lab","nmea2000","Waveshare","COM38",0,2000000);
    static void Plans()
    {
        int profilePairs=0;
        foreach(string driver in CanAdapters.Drivers)
        {
            var features=CanAdapters.Features(driver);
            Check(features.LocalOutputSupported&&!features.CanTransmit&&features.LocalFdOutput==CanAdapters.HasFd(driver),"Separate output capability for "+driver);
            string channel=driver switch
            {
                WavePort.Classic=>"CAN-B 0:1",WavePort.Fd=>"FD-B 0:1",
                WaveNetwork.Driver=>"TCP 127.0.0.1:20001",WaveNetwork.FdDriver=>"TCP-FD 127.0.0.1:502",
                "PCAN"=>"PCAN USB1","Kvaser"=>"Kvaser 12A9C42B","UCAN"=>"UCAN 123ABC",_=>"COM42"
            };
            var bus=new InputOptions("Lab","nmea2000",driver,channel,0,CanAdapters.Serial(driver)?MarineEditor.DefaultBaud("nmea2000",driver):0);
            var profiles=CanProfiles.All.Select(p=>bus with {Protocol=p.Key,
                Can=new(p.Defaults,p.Key,p.RequiresAddress?0x123u:null)}).Prepend(bus);
            foreach(var input in profiles)
            {
                string sample=input.Can?.Bus.Extended==false?"s:123 01 02":"x:09F2002A 00 C0 1C FF FF FF FF FF";
                var sequence=OutputPlan.Build(input,OutputPlan.Manual(input,sample,20));
                Check(sequence.Steps.Count==1&&sequence.Summary.Contains(input.Protocol),"No review for "+driver+" / "+input.Protocol);
                if(FramedCanOutput.Supports(driver))Check(FramedCanOutput.Encode(driver,sequence.Steps[0].Packet).Length>0,"No wire format");
                using var unopened=OutputRegistry.Create(input);
                profilePairs++;
            }
        }
        Console.WriteLine($"Reviewed {profilePairs} CAN protocol / driver combinations without opening a channel.");
        Check(CanAdapters.Drivers.Length==11,"Check new driver coverage");
        var nav=BenchTrace.Simulate(BenchPlan.Compile(new([new(5)],"signals",Channels:BenchChannels.Preset(0))),default);
        var virtualBus=nav.Tape.Where(p=>p.Network==BenchTrace.Bus).ToArray();
        var wind=OutputPlan.Build(target,virtualBus,filter:"pgn=130306 !src=82");
        Check(wind.Steps.Count>1&&wind.Steps.All(s=>Header.Decode(s.Packet.CanId!.Value,true)!.Pgn==130306),
            "Wind-only scenario handoff");
        var file=Path.Combine(Runner.OutputDirectory,"wind-for-output.marine");
        MarineArchive.ExportRows(virtualBus,file,default);
        var recorded=FleetReplay.Open([file],false);
        var replayed=OutputPlan.Build(target,recorded.Rows(),filter:"pgn=130306 !src=82",speed:2);
        Check(replayed.Steps.Select(s=>OutputPlan.Text(s.Packet)).SequenceEqual(wind.Steps.Select(s=>OutputPlan.Text(s.Packet)))&&
            Math.Abs(replayed.Duration*2-wind.Duration)<wind.Steps.Count,"Wind file round trip or replay speed changed");
        var heading=OutputPlan.Build(target,virtualBus,filter:"pgn=127250");
        Check(heading.Duration>3000&&heading.Steps.Count>20,"Heading timing");
        var engine=BenchTrace.Simulate(BenchPlan.Compile(BenchSpec.Example()),default);
        var oneSide=OutputPlan.Build(target,engine.Tape.Where(p=>p.Network==BenchTrace.Bus),filter:"!src=82");
        Check(oneSide.Skipped==engine.PeerFrames&&oneSide.Steps.All(s=>(s.Packet.CanId&255)!=82),"Disallowed simulated peer");
        var packet=OutputPlan.CanMessage(target,"x:09F2002A 00 C0 1C FF FF FF FF FF");
        var rejected=packet with {CanId=0x9F20052,Sequence=2};
        var original=packet.Data.ToArray();
        var plan=OutputPlan.Build(target,[packet,rejected,packet with {Gap="Lost"}],2,10,"pgn=127488 !src=82",201);
        Check(plan.Skipped==2&&plan.Steps.Count==2&&plan.Steps[0].Packet.CanId==0x9F200C9&&plan.Steps[1].AtMs==10,"PGN filter, exclusion or remap");
        packet.Data[0]=255;
        Check(plan.Steps[0].Packet.Data.SequenceEqual(original),"Changed after review");
        Reject(()=>OutputPlan.Build(target,[packet with {Extended=false}]));
        Reject(()=>OutputPlan.Build(target,[packet with {Flags=CanFrameFlags.Fd}]));
        Reject(()=>OutputPlan.Build(target,[packet with {Flags=CanFrameFlags.ErrorStateIndicator}]));
        Reject(()=>OutputPlan.Build(target,[packet with {Data=new byte[9]}]));
        Reject(()=>OutputPlan.Build(target,[packet],500,1000));
        Reject(()=>OutputPlan.Build(target,[packet],filter:"unknown=20"));
        Reject(()=>OutputPlan.Build(target,[packet],filter:"pgn=0"));
        Reject(()=>OutputPlan.Build(target,[packet],address:254));
        Reject(()=>new OutputApproval(plan,"COM37",true));
        Reject(()=>new OutputApproval(plan,plan.Endpoint,false));
        var raw=new InputOptions("CAN FD","raw","CANable","COM12",0,115200,new(new CanBus(500,false){DataKbps=2000},"raw"));
        var fdPlan=OutputPlan.Build(raw,OutputPlan.Manual(raw,"@0 s:123 01 02\n@0 bs:456 00 01 02 03 04 05 06 07 08 09 0A 0B\n@110 x:00112233 FF",50));
        Check(fdPlan.Stretched==1&&fdPlan.Steps[1].AtMs>0&&fdPlan.Steps[1].Packet.Flags==(CanFrameFlags.Fd|CanFrameFlags.BitRateSwitch),"Pacing or FD");
        var fake=new Fake();
        using var run=new OutputExecution(_=>fake);
        var grant=new OutputApproval(plan,plan.Endpoint,true);
        var result=run.Start(grant).GetAwaiter().GetResult();
        Check(fake.Opens==1&&fake.Sent.Count==2&&fake.Closed==1&&result.Submitted==2&&result.Fault==null,"Single-owner sequence");
        Reject(()=>grant.Take());
        var failed=new Fake(true);
        using var crash=new OutputExecution(_=>failed);
        var fault=crash.Start(new(plan,plan.Endpoint,true)).GetAwaiter().GetResult();
        Check(fault.Fault!=null&&fault.Submitted==0&&failed.Closed==1,"Driver failure invisible or handle leaked");
        var longPlan=OutputPlan.Build(target,[packet],2,10000);
        using var stopped=new OutputExecution(_=>new Fake());
        var running=stopped.Start(new(longPlan,longPlan.Endpoint,true));
        Check(SpinWait.SpinUntil(()=>stopped.Submitted==1,3000),"No first frame");
        stopped.Stop();
        Check(running.Wait(1000)&&running.Result.Stopped&&running.Result.Submitted==1,"Stop did not cancel future messages");
        using var unresponsive=new OutputExecution(_=>new Fake());
        var lost=unresponsive.Start(new(longPlan,longPlan.Endpoint,true));
        Check(lost.Wait(4500)&&lost.Result.Stopped&&lost.Result.Fault!=null&&lost.Result.Submitted==1,"UI watchdog");
    }
    internal static void Run()
    {
        Plans();
        using var form=MarineCentre.Desktop(false);
        form.ShowInTaskbar=false;form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-27000,-27000);
        Exception? error=null;
        form.Shown+=(_,_)=>form.BeginInvoke(new Action(async()=>{
            try{await Exercise(form);}
            catch(Exception e){error=e;}
            finally{form.Close();}
        }));
        Application.Run(form);
        if(error!=null)throw new Exception("Output dialog",error);
    }
    static async Task Exercise(MarineCentre owner)
    {
        using var udp=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        var destination=new InputOptions("Lab heading","nmea0183","UDP","127.0.0.1",((IPEndPoint)udp.Client.LocalEndPoint!).Port,0);
        Reject(()=>OutputRegistry.Validate(destination with {Endpoint="0.0.0.0"}));
        owner.Stage(destination);
        using var form=new MarineCentre.OutputStudio(owner,false);
        form.StartPosition=FormStartPosition.Manual;form.Location=owner.Location;form.Show(owner);
        T Find<T>(string name) where T:Control=>(T)form.Controls.Find("output"+name,true).Single();
        async Task Until(Func<bool> ready)
        {
            var watch=Stopwatch.StartNew();
            while(!ready()&&watch.ElapsedMilliseconds<6000)await Task.Delay(20);
            Check(ready(),Find<Label>("Status").Text);
        }
        form.Size=form.MinimumSize;
        bool checkedEditor=false;
        form.BeginInvoke(new Action(()=>{
            var dialog=Application.OpenForms.OfType<MarineEditor>().Single();
            try
            {
                var link=(ComboBox)dialog.Controls.Find("Interface",true).Single();
                var endpoint=dialog.Controls.Find("COM port or IP address",true).Single();
                var port=dialog.Controls.Find("TCP or UDP port",true).Single();
                link.SelectedItem="UDP";
                bool specific=endpoint.AccessibleName=="Remote IPv4"&&endpoint.Text==""&&port.AccessibleName=="Remote port";
                link.SelectedItem=InputOptions.YachtModels[0];
                var mode=(ComboBox)dialog.Controls.Find("Gateway connection",true).Single();
                mode.SelectedIndex=1;
                checkedEditor=specific&&mode.Visible&&mode.Text=="UDP sender"&&endpoint.Text==""&&
                    !dialog.Controls.Find("Gateway test",true).Single().Visible;
                VesselWorkspaceTests.Render(dialog,"output51-target");
            }
            finally{dialog.Close();}
        }));
        Find<Button>("New").PerformClick();
        Check(checkedEditor&&Find<ComboBox>("Target").Items.Count==1,"Output editor used a monitoring endpoint or created a cancelled target");
        Find<ComboBox>("Target").SelectedIndex=0;
        var editor=Find<TextBox>("Messages");
        editor.Text="$IIHDT,112.3,T\r\n@5000 $IIHDT,098.0,T";
        Check(editor.Visible&&editor.Height>=form.Font.Height*3,"Clipped message editor");
        VesselWorkspaceTests.Render(form,"output51-prepare");
        Find<Button>("Review").PerformClick();
        await Until(()=>Find<DataGridView>("Preview").RowCount==2);
        var send=Find<Button>("Start");var arm=Find<Button>("Arm");
        Check(udp.Available==0&&!send.Enabled&&!arm.Enabled&&Find<DataGridView>("Preview").Height>=form.Font.Height*3,"Preview sends or clips");
        VesselWorkspaceTests.Render(form,"output51-review");
        Find<TextBox>("Confirm").Text=OutputRegistry.Destination(destination);
        Check(!arm.Enabled,"Skipped isolation acknowledgement");
        Find<CheckBox>("Isolated").Checked=true;
        arm.PerformClick();Check(send.Enabled&&udp.Available==0,"Arming sent data");
        Find<TextBox>("Confirm").Text="different";
        Check(!send.Enabled&&!Find<Label>("Status").Text.StartsWith("ARMED"),"Changed destination retained approval");
        Find<TextBox>("Confirm").Text=OutputRegistry.Destination(destination);
        arm.PerformClick();send.PerformClick();
        using var timeout=new CancellationTokenSource(4000);
        var packet=await udp.ReceiveAsync(timeout.Token);
        Check(Encoding.ASCII.GetString(packet.Buffer).StartsWith("$IIHDT,112.3,T*"),"Incorrect NMEA payload");
        var stop=Find<Button>("Stop");
        Check(stop.Visible&&stop.Enabled&&stop.Parent!.ClientRectangle.Contains(stop.Bounds),"Output stop inaccessible");
        VesselWorkspaceTests.Render(form,"output51-active");
        stop.PerformClick();await Until(()=>!stop.Visible);
        Check(udp.Available==0&&!owner.Connections[0].Open&&!send.Enabled,"Output was not disarmed");
        form.Close();
    }
}
