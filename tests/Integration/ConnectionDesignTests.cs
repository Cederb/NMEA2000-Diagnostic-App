using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class ConnectionDesignTests
{
    internal static void Run()
    {
        var n2k=MarineEditor.Interfaces("nmea2000");
        Check(n2k.Contains("CANable") && InputOptions.YachtModels.All(n2k.Contains) &&
            !MarineEditor.Interfaces("j1939").Any(InputOptions.YachtModels.Contains),"NMEA RAW gateway compatibility");
        var ranked=MarineCentre.AvailableFirst(["","Waveshare","Kvaser","UCAN"],driver=>
            driver=="Kvaser"?["Kvaser ABCDEF12"]:driver=="UCAN"?throw new IOException("missing driver"):["COM5"]);
        Check(ranked[0].Key=="" && ranked[1].Key=="Kvaser" && ranked[1].Label.Contains("Detected") &&
            ranked[2].Key=="Waveshare" && !ranked[2].Label.Contains("Detected"),"COM port mistaken for a model");
        var modbus=MarineEditor.Interfaces("modbus");
        Check(modbus.Contains(InputOptions.Usb485) && InputOptions.SerialServers.All(modbus.Contains) &&
            !modbus.Contains(InputOptions.Usb422),"Modbus route compatibility");
        var adapter=MarineCentre.LocalBus("Helm","nmea2000","Waveshare","COM19");
        Check(MarineCentre.BusRate(adapter)=="USB serial 2 Mbaud · CAN 250 kbit/s · Listen-only requested · Unverified",
            "Serial and CAN rates must be distinct");
        var raw=new Frame(Guid.NewGuid(),1,DateTime.UtcNow,0,new AdapterContext("Test"),
            (uint)((2<<26)|(127488<<8)|15),true,false,8,new byte[8]);
        var guess=MarineCentre.PassiveCanHint(AnalysisSnapshot.Empty with {RawFrames=[raw]});
        Check(guess.Contains("Possible")&&guess.Contains("PGN 127488")&&
            MarineCentre.PassiveCanHint(AnalysisSnapshot.Empty).Contains("No clear match"),"Unsupported certainty in a passive hint");
        var token=new string('A',64);
        var recent=new RecentConnection(adapter,token);
        Check(recent.CanSelect(["COM19"],token) && !recent.CanSelect(["COM20"],token) &&
            !recent.CanSelect(["COM19"],new string('B',64)) && !recent.CanSelect(["COM19","COM19"],token) &&
            !(recent with {Identity=null}).CanSelect(["COM19"],null),"Port reuse requires unambiguous identity");
        string path=Path.Combine(Runner.OutputDirectory,"last-input-test.json");
        recent.Save(path);
        Check(RecentConnection.Load(path)==recent,"Restored passive settings");
        var poll=new InputOptions("Workshop","modbus","TCP","127.0.0.1",502,0,
            Register:new(2,42,"battery.voltage",0.1));
        try{new RecentConnection(poll,null).Save(path);throw new Exception("Saved active settings");}
        catch(InvalidDataException){}
        Check(RecentConnection.Load(path)==recent,"Rejected setting overwrote prior passive input");
        string plan=MarineEditor.PollingPlan(poll);
        Check(plan.Contains("TCP 127.0.0.1:502") && plan.Contains("Unit 2 · FC03 · 42") &&
            plan.Contains("wait 1 s"),"Review omits polling destination, request or timing");
        var map=ModbusMapEditor.Meter(string.Join("\n",ModbusMapEditor.Profiles[4].Rows.Prepend(ModbusMap.Header)));
        Check(MarineEditor.PollingPlan(poll with {Register=map}).Contains("Unit 2 · FC01 · 4"),"Review omits map reads");

        using var form=MarineCentre.Desktop(false);
        form.ShowInTaskbar=false;form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-27000,-27000);
        int port;
        using(var free=new UdpClient(new IPEndPoint(IPAddress.Loopback,0)))port=((IPEndPoint)free.Client.LocalEndPoint!).Port;
        var endpoint=new InputOptions("Helm","nmea0183","UDP","127.0.0.1",port,0);
        new RecentConnection(endpoint,null).Save(path);
        Check(!form.Controls.Find("fleetInspect",true).Single().Enabled &&
            !form.Controls.Find("fleetCapture",true).Single().Enabled,
            "No interface should leave both start actions disabled");
        form.RestoreQuickConnection(path);
        Check(form.Connections.Count==0,"Restoring an input opened it");
        Exception? error=null;
        form.Shown+=(_,_)=>form.BeginInvoke(new Action(async()=>{
            try{await Exercise(form,endpoint,poll);}
            catch(Exception e){error=e;}
            finally{form.Close();}
        }));
        Application.Run(form);
        if(error!=null)throw new Exception("Connection workflow failed",error);
    }

    static async Task Exercise(MarineCentre form,InputOptions endpoint,InputOptions poll)
    {
        T Find<T>(string name) where T:Control=>(T)form.Controls.Find("fleet"+name,true).Single();
        Check(Find<Label>("BusHint").Text.Contains("Remembered") && Find<ComboBox>("BusChannel").Text.Contains("127.0.0.1")
            && Find<Button>("Inspect").Enabled && Find<Button>("Capture").Enabled && form.Connections.Count==0,
            "Returning to Start must display the passive endpoint stopped");
        VesselWorkspaceTests.Render(form,"connection-remembered");
        Find<Button>("Inspect").PerformClick();
        var input=form.Connections.Single();
        Check(input.Options==endpoint && input.Open,"One-click passive connection");
        await form.StopConnection(input);
        form.RestoreSetup(new("Review",[]));
        bool seen=false;
        form.BeginInvoke(new Action(()=>{
            var e=Application.OpenForms.OfType<MarineEditor>().Single();
            seen=e.Controls.Find("Request plan",true).Single().Text.Contains("Unit 2 · FC03 · 42") && e.AcceptButton==null;
            VesselWorkspaceTests.Render(e,"polling-review");
            e.Close();
        }));
        Check(!MarineEditor.ConfirmPolling(form,ViewStyle.For(false),poll) && seen && form.Connections.Count==0,
            "Cancelling a polling review must keep the input stopped");
        form.BeginInvoke(new Action(()=>{
            var e=Application.OpenForms.OfType<MarineEditor>().Single();
            ((Button)e.Controls.Find("marineApply",true).Single()).PerformClick();
            if(e.Visible)e.Close();
        }));
        var gateway=MarineEditor.Input(form,ViewStyle.For(false),1,stage:true,initialProtocol:"nmea2000",initialLink:InputOptions.YachtModels[0]);
        Check(gateway is {Protocol:"ydraw",Port:1459,GatewayClock:true} && gateway.YachtModel==InputOptions.YachtModels[0],
            "NMEA 2000 over Yacht Devices must use RAW and stay stopped");
        Check(form.Connections.Count==0,"Gateway setup sent traffic");
        await DuringModal(form,poll);
    }

    // Exercise an actual owner-disabled modal loop while requests are in flight.
    // The guard cancels both pollers without waiting for the dialog to close.
    static async Task DuringModal(MarineCentre form,InputOptions poll)
    {
        using var one=new TcpListener(IPAddress.Loopback,0);
        using var two=new TcpListener(IPAddress.Loopback,0);
        one.Start();two.Start();
        LiveConnection Create(TcpListener server,string name)
        {
            var c=form.Stage(poll with {Network=name,Port=((IPEndPoint)server.LocalEndpoint).Port});
            form.StartConnection(c,true);
            return c;
        }
        var a=Create(one,"One");
        var b=Create(two,"Two");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(6));
        using var client1=await one.AcceptTcpClientAsync(deadline.Token);
        using var client2=await two.AcceptTcpClientAsync(deadline.Token);
        await client1.GetStream().ReadExactlyAsync(new byte[12],deadline.Token);
        await client2.GetStream().ReadExactlyAsync(new byte[12],deadline.Token);
        using var dialog=new Form{StartPosition=FormStartPosition.Manual,Location=form.Location,ShowInTaskbar=false};
        bool attempted=false;
        var clock=Stopwatch.StartNew();
        using var timer=new System.Windows.Forms.Timer{Interval=45};
        timer.Tick+=(_,_)=>{
            if(clock.ElapsedMilliseconds>3000 || !a.Open&&!b.Open){dialog.Close();return;}
            if(attempted)return;
            var guard=Application.OpenForms["pollingGuard"];
            if(guard==null||!guard.IsHandleCreated)return;
            attempted=true;
            guard.BeginInvoke(new Action(()=>((Button)guard.Controls.Find("stopPolling",true).Single()).PerformClick()));
        };
        timer.Start();
        dialog.ShowDialog(form);
        timer.Stop();
        Check(attempted && !a.Open && !b.Open,"Stop polling was inaccessible or delayed by a modal dialog");
    }
}
