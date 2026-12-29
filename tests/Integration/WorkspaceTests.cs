using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class WorkspaceTests
{
    internal static void Run()
    {
        using var form=MarineCentre.Desktop(false);
        form.ShowInTaskbar=false;form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-27000,-27000);
        Exception? error=null;
        form.Shown+=(_,_)=>form.BeginInvoke(new Action(async()=>{
            try{await Exercise(form);}
            catch(Exception e){error=e;}
            finally{form.Close();}
        }));
        Application.Run(form);
        if(error!=null)throw new Exception("Vessel workspace failed",error);
    }
    static void Reject(Action action)
    {
        try{action();}catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException or System.Text.Json.JsonException){return;}
        throw new Exception("Invalid action accepted");
    }
    static async Task Wait(Func<bool> done,string reason)
    {
        var clock=Stopwatch.StartNew();
        while(!done()&&clock.Elapsed.TotalSeconds<12)await Task.Delay(20);
        Check(done(),reason);
    }
    static async Task Exercise(MarineCentre form)
    {
        T Find<T>(string name) where T:Control=>(T)form.Controls.Find("fleet"+name,true).Single();
        void Click(string name)=>Find<Button>(name).PerformClick();
        void Shot(string name)=>VesselWorkspaceTests.Render(form,"workspace-"+name);
        var grid=Find<DataGridView>("Grid");
        var filter=Find<TextBox>("Search");
        Check(Find<Button>("Tools").Visible && Find<Button>("Current").Text.Contains("Protocol tools"),"Missing specialist shortcut");
        Shot("home");
        Check(!Find<TextBox>("Evidence").Visible && Find<Label>("Mode").Text=="READY","Idle evidence or incorrect mode");
        var originalSize=form.Size;
        form.Size=form.MinimumSize;Shot("small-start");
        var landing=Find<TableLayoutPanel>("Landing");
        Check(Find<Button>("StartSearch").Visible && !Find<FlowLayoutPanel>("Navigation").Visible && landing.Controls.OfType<Button>().Count()==4 &&
            landing.Controls.OfType<Button>().All(b=>landing.ClientRectangle.Contains(b.Bounds)) &&
            Find<Button>("Inspect").Visible && Find<Button>("Capture").Visible && form.Controls.Find("fleetDemo",true).Length==0,"Start tasks must fit the compact view");
        foreach(string action in new[]{"Inspect","Capture","BusSettings"})
        {
            var button=Find<Button>(action);
            Check(button.Visible&&button.Parent!.ClientRectangle.Contains(button.Bounds),"Clipped single-bus button "+action);
        }
        Check(Find<ComboBox>("BusProtocol").Text.Contains("NMEA 2000") && Find<ComboBox>("BusChannel").SelectedIndex==0 &&
            !Find<Button>("Add").Visible && form.Controls.Find("fleetStartBench",true).Length==0,"Start disconnected without a selected port");
        SingleBusDefaults();
        form.Size=originalSize;
        filter.Text="waveshare";
        Check(Find<Label>("Title").Text=="Search"&&grid.RowCount==4&&grid[2,0].Value?.ToString()=="Connections"&&grid[2,3].Value?.ToString()=="RS485 over Ethernet","Search for the connection manager and all three Waveshare families");
        Click("Go");Check(Find<Label>("Title").Text=="Connections","Open connection task");
        Click("Back");Check(filter.Text=="waveshare","Restore task search");
        filter.Text="127488";
        Check(grid.RowCount>0&&grid[2,0].Value?.ToString()=="PGN 127488","Catalog search from start");
        bool sawCatalog=false;
        form.BeginInvoke(new Action(()=>{
            var dialog=Application.OpenForms.OfType<Form>().FirstOrDefault(w=>w.Name=="catalog");
            if(dialog==null)return;
            sawCatalog=dialog.Controls.Find("catalogSearch",true).Single().Text=="127488" &&
                ((DataGridView)dialog.Controls.Find("catalogTable",true).Single()).RowCount>0 &&
                dialog.Controls.Find("manageDatabase",true).Length==0;
            VesselWorkspaceTests.Render(dialog,"workspace-catalog");dialog.Close();
        }));
        Click("Go");Check(sawCatalog,"Read-only catalog must open with this PGN");
        filter.Clear();Shot("search");Click("Back");
        Check(Find<TableLayoutPanel>("Landing").Visible,"Back must return to the start screen");
        Click("StartLive");
        Check(Find<Button>("Guided").Visible&&!Find<Button>("Toggle").Enabled,"Connections landing");
        Check(Find<TableLayoutPanel>("InputRoutes").Visible && Find<Button>("Family2").Text.StartsWith("RS485"),"No hardware picker");
        Check(Find<Button>("Family5").Text==InputOptions.Usb485,"USB-RS485 route missing");
        Shot("empty");EditorChecks(form);
        filter.Text="YDWG-02";
        Check(grid.RowCount==1&&Find<Button>("Category").Text.Contains("Input setup"),"Empty connection search should find equipment");
        void Review(string protocol,string link)
        {
            bool correct=false;
            form.BeginInvoke(new Action(()=>{
                var dialog=Application.OpenForms.OfType<MarineEditor>().Single();
                correct=dialog.Controls.Find("Protocol",true).Single().Text.Contains(protocol)
                    &&dialog.Controls.Find("Interface",true).Single().Text.Contains(link)
                    &&dialog.Controls.Find("marineApply",true).Single().Text=="Save stopped";
                dialog.Close();
            }));
            Click("Go");
            Check(correct&&form.Connections.Count==0,"Finder must stage the selected protocol without opening "+link);
        }
        Review("Yacht Devices","YDWG-02");
        filter.Text="jk pb";Review("JK-PB","USB-RS485");
        filter.Text="modbus rtu";Review("Modbus","USB-RS485");
        filter.Text="N2K";Review("NMEA 2000","");
        filter.Text="mk3";Review("VE.Bus","Serial");
        filter.Text="CANable";Check(grid.RowCount==1&&grid[2,0].Value?.ToString()=="USB CAN","Find a hardware family");
        filter.Text="wind";Shot("finder");
        filter.Text="missing-equipment-xyz";
        Check(Find<Button>("Next").Visible && !grid.Visible,"No-match recovery");
        Shot("no-match");Click("Next");
        Check(grid.RowCount>=30 && filter.TextLength==0,"List all setup choices");
        Click("Back");Check(Find<TableLayoutPanel>("InputRoutes").Visible,"Back must show all connection types");
        Click("Page1");Check(!Find<Button>("Find").Visible,"Empty signals should not offer packet actions");Shot("empty-signals");Click("Next");
        Check(Find<TableLayoutPanel>("Landing").Visible,"Empty signals to single bus");Click("StartLive");
        int a,b;
        using(var first=new UdpClient(new IPEndPoint(IPAddress.Loopback,0)))
        using(var second=new UdpClient(new IPEndPoint(IPAddress.Loopback,0)))
        {
            a=((IPEndPoint)first.Client.LocalEndPoint!).Port;
            b=((IPEndPoint)second.Client.LocalEndPoint!).Port;
        }
        var x=new InputOptions("Compass","nmea0183","UDP","127.0.0.1",a,0);
        var y=x with {Network="Depth",Port=b};
        var z=new InputOptions("Bank","modbus","TCP","127.0.0.1",502,0,Register:new(1,0,"battery.voltage",0.1){RtuOverTcp=true})
            {SerialServer=InputOptions.SerialServers[2]};
        var fd=new InputOptions("CAN FD","raw",WaveNetwork.FdDriver,WaveNetwork.Label(false,true,"127.0.0.1","4567"),0,0,
            new(new CanBus(500,true){DataKbps=2000},"raw"));
        await CheckSingleBus(form,x);
        var setup=new VesselSetup("Freja",[x,y,z,fd]){Night=true,Rules=new(StaleSeconds:13),Comparisons=[new("source","target",10,2)],
            Pins=["hold"],Aliases=new(){{"bridge","Helm"}},Circuits=new(){{"port","Deck"}},CapacityAh=200,ChargeSign=-1,
            Filters=new(){{1,"speed"}},Columns=new(){{1,[140,0,180,210,160,130]}}};
        string path=Path.Combine(Runner.OutputDirectory,"freja.vessel.json");
        setup.Save(path);
        var saved=VesselSetup.Load(path);
        Check(saved.Inputs.SequenceEqual(setup.Inputs)&&saved.Rules==setup.Rules&&saved.Comparisons.Single()==setup.Comparisons[0]&&
            saved.Circuits["port"]=="Deck"&&saved.Aliases["bridge"]=="Helm"&&saved.Pins[0]=="hold"&&saved.Filters[1]=="speed"&&
            saved.Columns[1][1]==0&&saved.CapacityAh==200&&saved.Night,"Settings did not round trip");
        form.RestoreSetup(saved);
        Reject(()=>form.RestoreSetup(saved with {Inputs=[x,x with {Network="Another"}]}));
        Reject(()=>form.RestoreSetup(saved with {Version=3}));
        Reject(()=>form.RestoreSetup(saved with {Columns=new(){{0,[0,0]}}}));
        Reject(()=>form.RestoreSetup(saved with {Inputs=[x,y with {Network="COMPASS"}]}));
        File.WriteAllText(path,File.ReadAllText(path).Insert(1,"\"StartOnOpen\":true,"));
        Reject(()=>VesselSetup.Load(path));
        Check(form.Connections.Count==4&&form.Connections.All(c=>!c.Open)&&form.ShareAddress==null,"Setup must restore stopped");
        Reject(()=>form.StartConnection(form.Connections[2],false));
        Check(!Find<Button>("Halt").Visible&&!Find<Button>("Record").Visible,"Restored activity");
        Shot("connections");Click("Page1");Check(!grid.Columns[1].Visible,"Saved column selection");Click("Page9");
        var firstInput=form.Connections[0];var secondInput=form.Connections[1];
        form.StartConnection(firstInput,false);form.StartConnection(secondInput,false);
        Reject(()=>form.RestoreSetup(saved));
        string tape=Path.Combine(Runner.OutputDirectory,"restart.marine");
        form.BeginRecording(tape);
        using var sender=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        async Task Send(LiveConnection input,string body)
        {
            await Wait(()=>input.Status!="Opening","Open input");
            Check(!input.Finished,input.Status);
            long count=input.Count;
            await sender.SendAsync(Encoding.ASCII.GetBytes("$"+body+"*"+SentenceDecoder.Checksum(body)),new IPEndPoint(IPAddress.Loopback,input.Options.Port));
            await Wait(()=>input.Count>count,"Receive datagram on "+input.Options.Network);
            Check(input.Rejected==0,input.LastProblem);
        }
        await Send(firstInput,"IIHDT,55.2,T");
        await Send(secondInput,"IIDPT,12.5,0.2");
        Check(grid[0,1].InheritedStyle.ForeColor==ViewStyle.For(true).Ink && grid[0,0].InheritedStyle.BackColor==ViewStyle.For(true).Surface,"Night grid contrast");
        await Wait(()=>Find<Button>("FileHealth").Text.Contains("2 saved"),"Waiting for confirmed recording progress");
        Check(Find<Label>("Mode").Text=="LIVE" && Find<Button>("FileHealth").Visible,"File and live status should be independent");Shot("live");
        Click("Page7");Click("Hold");
        Check(Find<Label>("Summary").Text.Contains("Held")&&grid.RowCount==2,"Hold traffic");
        await form.StopConnection(firstInput);
        Reject(()=>form.Stage(x with {Network="Renamed"},firstInput));
        Check(secondInput.Open&&Find<Button>("Record").Text=="Stop recording","Stopped unrelated receiver or writer");
        await Send(secondInput,"IIDPT,14.5,0.2");
        Check(grid.RowCount==2 && Find<Button>("Hold").Text=="Resume view","Held rows shifted");
        Shot("held");Click("SourceReadings");Click("Back");
        Check(grid.RowCount==2 && Find<Button>("Hold").Text=="Resume view","Back should restore held packets");
        Click("Hold");
        Check(grid.RowCount==4&&grid[1,0].Value?.ToString()=="Depth","Resume missed background packets");
        form.StartConnection(firstInput,false);
        await Send(firstInput,"IIHDT,85.2,T");
        await form.StopConnection(firstInput);
        await form.StopConnection(secondInput);
        var packets=MarineTape.Merge([MarineTape.Read(tape,"Test")],false);
        Check(packets.Count(p=>p.Gap!=null)==3 && packets.Where(p=>p.Network=="Compass").Select(p=>p.Sequence).SequenceEqual(new long[]{1,2,3,4})&&
            packets.Count(p=>p.Network=="Depth"&&p.Gap==null)==2,"Restart sequence and evidence boundaries");
        var cursor=new FleetReplay(packets);
        var replay=new MarineRun();cursor.Advance(replay,cursor.End);
        Check(replay.Inputs.Length==2&&replay.Inputs.All(x=>x.Rejected==0)&&replay.Signals.Any(s=>s.Value==85.2&&s.Stale)&&replay.Signals.All(s=>s.Stale),"Replay boundaries preserve frozen evidence without reporting errors");
        await CheckPolling(form,x);
        form.AgentNavigate(13,null);Check(grid.RowCount>=8,"Activity trail");
        Click("Page1");Check(form.SnapshotSetup().Vessel=="Loopback","Polling setup");
        form.RestoreSetup(new("Other",[]));
        Check(form.Connections.Count==0&&form.SnapshotSetup().Aliases.Count==0&&form.SnapshotSetup().Pins.Length==0,"Vessel isolation");
        Click("Page0");filter.Text="gateway demo";Click("Go");
        await Wait(()=>Find<Button>("Open").Enabled,"Demo timed out");
        Check(Find<Label>("Mode").Text=="SIMULATION","Simulation must be visible");
        Click("Page0");Click("TotalActive");
        Check(Find<Label>("Title").Text=="Faults"&&filter.Text=="Active"&&grid.RowCount==9,"All-network triage");
        Click("Back");Click("Faults");
        Check(grid.RowCount>0&&Enumerable.Range(0,grid.RowCount).All(i=>grid[6,i].Value!.ToString()!.StartsWith("Backbone")),"Faults escaped selected network");
        Check(Enumerable.Range(0,grid.RowCount).Any(i=>grid[1,i].Value!.ToString()!.Contains("Missing stream · PGN")),"Overdue streams need identifiers");
        Shot("network-faults");
        var beforeJump=Find<TrackBar>("Seek").Value;
        Click("Onset");await Wait(()=>Find<Button>("Open").Enabled,"Event seek timed out");
        Check(Find<Label>("Title").Text=="Traffic"&&Find<TrackBar>("Seek").Value<beforeJump && grid.RowCount>0,"Seek to first fault observation");
        Check(grid[4,grid.CurrentCell!.RowIndex].Value?.ToString()?.Contains("127489")==true,"Expected the engine PGN at onset");
        Shot("onset");
        Click("Back");await Wait(()=>Find<Button>("Open").Enabled,"Return seek timed out");
        Check(Find<Label>("Title").Text=="Faults"&&Find<TrackBar>("Seek").Value==beforeJump&&Find<Label>("Summary").Text.Contains("Backbone"),"Restore the scope and time");
        Click("Earlier");await Wait(()=>Find<Button>("Open").Enabled,"Earlier timed out");
        Check(Find<TrackBar>("Seek").Value<beforeJump,"Step backwards");
        Click("Later");await Wait(()=>Find<Button>("Open").Enabled,"Later timed out");
        Check(Find<TrackBar>("Seek").Value==beforeJump,"Step forwards");
        Click("Reading");Check(Find<Label>("Title").Text=="Signals","Open reading");
        Click("Source");Check(Find<Label>("Title").Text=="Devices","Show source");
        Click("Back");Click("Back");Check(Find<Label>("Summary").Text.Contains("Backbone"),"Back lost network scope");
        Click("Scope");Check(!Find<Button>("Scope").Visible,"Scope not cleared");
        Click("Back");Click("Back");Click("Raw");
        Check(grid.RowCount>0&&grid[1,0].Value?.ToString()=="Backbone","Traffic lost network scope");
        int room=grid.Height;
        Click("Fold");Check(!Find<TextBox>("Evidence").Visible&&grid.Height>room,"No room reclaimed by hiding evidence");
        Click("Fold");Check(Find<TextBox>("Evidence").Visible,"Restore details");
        form.AgentNavigate(10,null);
        Check(Find<Panel>("Topology").Visible&&form.Controls.Find("fleetNode",true).Length>=12,"Topology missing paths");
        Shot("map");Click("MapExpand");Check(form.Controls.Find("fleetNode",true).Length>20,"Expanded topology");
        Click("Page12");
        Check(grid.RowCount>3,"Equipment list");
        Click("EquipmentValues");Check(grid.RowCount>0&&Find<Label>("Title").Text=="Signals","Equipment detail");
        Click("Page1");filter.Text="engine.rpm";
        Check(grid.RowCount==5,"RPM selection");
        Click("Pin");grid.CurrentCell=grid[0,1];Click("Pin");Click("Page11");
        Check(grid.RowCount==2,"Pin signals");
        var before=form.SnapshotSetup().Pins;
        Click("Down");Check(form.SnapshotSetup().Pins.SequenceEqual(before.Reverse()),"Reorder pins");
        Check(Find<FlowLayoutPanel>("Tiles").Visible,"Dashboard tiles");
        Shot("tiles");Click("Layout");Check(grid.Visible&&!form.SnapshotSetup().Tiles,"Dashboard table");
        Click("Detach");
        Check(form.OwnedForms.Any(w=>w.Name=="fleetFloating"),"Independent signal chart");
        Shot("dashboard");
        Click("GlobalFind");filter.Text="engine.rpm";
        Check(grid.RowCount>=5,"Global search");
        Click("Go");Check(Find<Label>("Title").Text=="Signals","Open search hit · "+Find<Label>("Title").Text);
        Click("Find");Check(Find<Label>("Title").Text=="Traffic","Open packet");
        Click("Back");Check(Find<Label>("Title").Text=="Signals","Return from traffic");
        form.MoveTo(.3);await Wait(()=>Find<Button>("Open").Enabled,"Rewind timed out");
        Click("Page11");form.ApplyMarineStyle(true);
        form.Size=form.MinimumSize;Shot("compact");
        Check(grid.Height>form.Font.Height*2,"Dashboard clipped");
        form.RestoreSetup(saved);
        Check(!form.OwnedForms.Any(w=>w.Name=="fleetFloating"),"Obsolete chart across loads");
        Shot("compact-connections");
        form.Size=originalSize;
        Click("Page0");filter.Text="serial workshop";Click("Go");await Wait(()=>Find<Button>("Open").Enabled,"Workshop timed out");
        Check(Find<Label>("Title").Text=="Gateways" && grid.RowCount==1 && Find<Label>("Mode").Text=="SIMULATION","Workshop comparison");
        Shot("workshop");
        Click("Page0");
        Check(grid.RowCount==16,"Workshop must include sixteen inputs");
        Shot("workshop-inputs");
        Click("GlobalFind");filter.Text="Battery monitor charge";
        Check(grid.RowCount>0&&grid[0,0].Value?.ToString()=="Signal","Match words across fields");Click("Go");
        Check(Find<Label>("Title").Text=="Signals","Open reading from search");
        Click("Page7");filter.Text="Wi-Fi gateway";
        Check(Find<Button>("PacketPgn").Enabled,"Yacht RAW packet PGN lookup");
        Click("Page7");filter.Text="Unknown serial";
        Check(Find<Button>("Bytes").Enabled && grid.RowCount>1,"Byte inspector selection");
    }
    static void SingleBusDefaults()
    {
        InputOptions Local(string key,string link)=>MarineCentre.LocalBus("Bus",key,link,"COM7");
        Check(Local("nmea2000","Waveshare") is {Can:null,Baud:2000000} &&
            Local("j1939","CANable") is {Can.Bus.Kbps:250,Baud:115200} &&
            Local("jbd","SLCAN") is {Can.Bus.Kbps:500,Can.Bus.Extended:false} &&
            Local("nmea0183",InputOptions.Usb422) is {Baud:4800,LineFormat:"8N1"} &&
            Local("jkpb",InputOptions.Usb485).Baud==SerialProfiles.Baud("jkpb"),"Quick input settings");
        Reject(()=>Local("modbus",InputOptions.Usb485));
        Reject(()=>Local("orion-jr","Waveshare"));
        Reject(()=>Local("nmea0183","TCP"));
    }
    static async Task CheckSingleBus(MarineCentre form,InputOptions input)
    {
        T Find<T>(string name) where T:Control=>(T)form.Controls.Find("fleet"+name,true).Single();
        void Click(string name)=>Find<Button>(name).PerformClick();
        void Pick(string name,string text)
        {
            var combo=Find<ComboBox>(name);
            combo.SelectedIndex=combo.FindString(text);
            Check(combo.SelectedIndex>=0,"Missing single-bus selection "+text);
        }
        Click("Page0");
        Pick("BusProtocol","Raw CAN");
        Check(Find<Button>("Inspect").Text=="Connect & monitor","Raw inputs should go to Traffic");
        Pick("BusProtocol","NMEA 0183");
        Pick("BusInterface","UDP");
        Check(!Find<ComboBox>("BusChannel").Enabled && !Find<Button>("BusSettings").Visible,"Network settings are mandatory");
        bool sawRecord=false;
        form.BeginInvoke(new Action(()=>{
            var dialog=Application.OpenForms.OfType<MarineEditor>().Single();
            var flag=(CheckBox)dialog.Controls.Find("marineRecordAtStart",true).Single();
            var button=(Button)dialog.Controls.Find("marineApply",true).Single();
            sawRecord=flag.Checked&&button.Text=="Connect & record…";
            flag.Checked=false;
            sawRecord&=button.Text=="Listen on UDP";
            dialog.Close();
        }));
        Click("Capture");
        Check(sawRecord && form.Connections.Count==0 && Find<Label>("Mode").Text=="READY","Cancelled recording opened an input");
        form.BeginInvoke(new Action(()=>{
            var dialog=Application.OpenForms.OfType<MarineEditor>().Single();
            dialog.Controls.Find("TCP or UDP port",true).Single().Text=input.Port.ToString();
            ((Button)dialog.Controls.Find("marineApply",true).Single()).PerformClick();
            if(dialog.Visible)dialog.Close();
        }));
        Click("Inspect");
        var live=form.Connections.Single();
        await Wait(()=>live.Status!="Opening","Start single UDP input");
        Check(!live.Finished && Find<Label>("Title").Text=="Signals" && Find<Button>("Record").Visible,"Direct Signals route");
        await form.StopConnection(live);
        Check(Find<Button>("Restart").Visible && Find<Button>("Record").Text=="Restart and record…","One-click restart");
        Click("Restart");
        await Wait(()=>live.Status!="Opening","Restart input");
        Check(live.Open&&!live.Finished && form.Connections.Count==1,"Restart reused the receiver");
        await form.StopConnection(live);
        form.RestoreSetup(new("Loopback",[input]));
        Check(Find<Button>("StartRecording").Visible&&!form.Connections[0].Open,"Offer recording on a stopped single input");
        Click("Toggle");
        await Wait(()=>Find<Label>("Title").Text=="Signals"&&form.Connections[0].Open,"Saved single input should open Signals");
        await form.StopConnection(form.Connections[0]);
        form.RestoreSetup(new("Loopback",[]));
        string tape=Path.Combine(Runner.OutputDirectory,"from-first-packet.marine");
        File.WriteAllText(tape+".existing","original");
        try {form.StartSingle(input,tape+".existing");throw new Exception("Existing path was accepted");}
        catch(IOException){}
        Check(form.Connections.Count==0 && File.ReadAllText(tape+".existing")=="original","Output failure opened a receiver or replaced evidence");
        form.StartSingle(input,tape);
        live=form.Connections.Single();
        await Wait(()=>live.Status!="Opening","Start recording input");
        Check(Find<Label>("Mode").Text=="LIVE"&&Find<Label>("Title").Text=="Signals"&&
            Find<Button>("FileHealth").Text.Contains("0 saved")&&!Find<Button>("FileHealth").Text.Contains("REC"),"An open empty file is waiting, not recording traffic");
        using var sender=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        const string body="IIHDT,72.5,T";
        await sender.SendAsync(Encoding.ASCII.GetBytes("$"+body+"*"+SentenceDecoder.Checksum(body)),new IPEndPoint(IPAddress.Loopback,input.Port));
        await Wait(()=>live.Count==1,"First datagram missing");
        Check(Find<DataGridView>("Grid").RowCount>0,"Live signal missing");
        VesselWorkspaceTests.Render(form,"workspace-record-single");
        Click("Stop");
        await Wait(()=>Find<Button>("Restart").Enabled && !live.Open,"Finish on stop");
        var packets=MarineTape.Read(tape,"Test");
        Check(packets.First().Sequence==1 && Encoding.ASCII.GetString(packets.First().Data).Contains(body) &&
            packets.Last().Gap==MarinePacket.OperatorStop,"Recording must include first packet and stop boundary");
        form.RestoreSetup(new("Loopback",[]));
    }
    static void EditorChecks(MarineCentre form)
    {
        void Edit(Action<MarineEditor> body)
        {
            form.BeginInvoke(new Action(()=>{
                var e=Application.OpenForms.OfType<MarineEditor>().Single();
                body(e);
                ((Button)e.Controls.Find("marineApply",true).Single()).PerformClick();
                if(e.Visible)e.Close();
            }));
        }
        var style=ViewStyle.For(false);
        Edit(e=>{
            ((ComboBox)e.Controls.Find("Hardware",true).Single()).SelectedIndex=2;
            ((ComboBox)e.Controls.Find("Interface",true).Single()).SelectedIndex=1;
            VesselWorkspaceTests.Render(e,"workspace-hardware");
        });
        var driver=MarineEditor.ChooseHardware(form,style);
        Check(driver==InputOptions.SerialServers[1],"RS485 model");
        Edit(e=>{
            var protocol=(ComboBox)e.Controls.Find("Protocol",true).Single();
            Check(protocol.Items.Count>4 && protocol.Items.Contains(SerialProfiles.Label("gill")) &&
                !protocol.Items.Contains(CanProfiles.Raw.Name) && !e.Controls.Find("Interface",true).Single().Enabled,"Guided protocol filter");
            e.Controls.Find("COM port or IP address",true).Single().Text="127.0.0.1";
            Check(e.Controls.Find("marineApply",true).Single().Text=="Save stopped","Staging requires no network activity");
            VesselWorkspaceTests.Render(e,"workspace-channel");
        });
        var staged=MarineEditor.Input(form,style,1,guided:driver,stage:true);
        Check(staged!=null&&staged.SerialServer==driver&&staged.Protocol=="nmea0183"&&staged.Port==4196,"Guided RS485");
        Edit(e=>Check(((ComboBox)e.Controls.Find("Hardware",true).Single()).Text==InputOptions.Usb485,"USB-RS485 family"));
        Check(MarineEditor.ChooseHardware(form,style,5)==InputOptions.Usb485,"USB model choice");
        Edit(e=>{
            ComboBox Select(string key)=>(ComboBox)e.Controls.Find(key,true).Single();
            Select("COM port or IP address").Text="COM91";
            Check(Select("Serial format").Visible && !Select("Modbus operation").Visible,"Stream framing");
            Select("Protocol").SelectedIndex=3;
            Check(Select("Modbus operation").SelectedIndex==0 && !Select("Modbus framing").Visible &&
                !e.Controls.Find("TCP or UDP port",true).Single().Visible && Select("Serial format").Text=="8E1","USB defaults");
            Select("Serial baud").SelectedItem="19200";
            Select("Serial format").SelectedItem="8N2";
            e.Controls.Find("Modbus unit",true).Single().Text="1";
            e.Controls.Find("Register · zero based",true).Single().Text="0";
            VesselWorkspaceTests.Render(e,"usb-rs485-monitor");
        });
        var usb=MarineEditor.Input(form,style,1,guided:InputOptions.Usb485,stage:true);
        Check(usb is {Direct485:true,Endpoint:"COM91",Baud:19200,Port:0,LineFormat:"8N2",Register:{MonitorOnly:true,SerialRtu:true}},"USB settings");
        Edit(e=>{
            var operation=(ComboBox)e.Controls.Find("Modbus operation",true).Single();
            Check(e.Controls.Find("marineApply",true).Single().Text=="Start listening","USB edit applied polling");
            operation.SelectedIndex=1;
            Check(e.Controls.Find("marineApply",true).Single().Text=="Start polling","No explicit poll action");
            VesselWorkspaceTests.Render(e,"usb-rs485-poll");
        });
        var poll=MarineEditor.Input(form,style,1,usb);
        Check(poll==(usb! with {Register=usb.Register! with {MonitorOnly=false}}),"Poll toggle changed settings");
        Edit(e=>Check(((ComboBox)e.Controls.Find("Modbus operation",true).Single()).SelectedIndex==1 &&
            e.Controls.Find("marineApply",true).Single().Text=="Save stopped","Lost staged poll option"));
        Check(MarineEditor.Input(form,style,2,poll,duplicate:true,stage:true)==(poll! with {Network="Input 1 copy"}),"Duplicate USB channel");
        Edit(e=>{
            ((ComboBox)e.Controls.Find("Interface",true).Single()).SelectedItem=InputOptions.Usb485;
            e.Controls.Find("COM port or IP address",true).Single().Text="COM92";
            ((ComboBox)e.Controls.Find("Serial baud",true).Single()).SelectedItem="2400";
        });
        Check(MarineEditor.Input(form,style,1) is {Direct485:true,Endpoint:"COM92",Baud:2400,LineFormat:"8N1",Register:null},"Quick USB stream");
        bool back=false;
        form.BeginInvoke(new Action(()=>{
            var e=Application.OpenForms.OfType<MarineEditor>().Single();
            ((Button)e.Controls.Find("marineBack",true).Single()).PerformClick();
        }));
        Check(MarineEditor.Input(form,style,1,guided:driver,stage:true,back:()=>back=true)==null && back,"Changing hardware staged an input");
        Edit(e=>Check(((ComboBox)e.Controls.Find("Hardware",true).Single()).SelectedIndex==2,"Lost hardware family"));
        Check(MarineEditor.ChooseHardware(form,style,previousDriver:driver)==driver,"Lost interface selection");
        Edit(e=>Check(e.Controls.Find("Network",true).Single().Text=="Input 1 copy","Duplicate name"));
        Check(MarineEditor.Input(form,style,2,staged,duplicate:true,stage:true)==(staged! with {Network="Input 1 copy"}),"Duplicate restores channel");
    }
    static async Task CheckPolling(MarineCentre form,InputOptions passive)
    {
        using var server=new TcpListener(IPAddress.Loopback,0);
        server.Start();
        int port=((IPEndPoint)server.LocalEndpoint).Port;
        var meter=new InputOptions("Meter","modbus","TCP","127.0.0.1",port,0,Register:new(1,0,"battery.voltage",0.1));
        form.RestoreSetup(new("Loopback",[passive,meter]));
        var listen=form.Connections[0];var polling=form.Connections[1];
        form.StartConnection(listen,false);
        Reject(()=>form.StartConnection(polling,false));
        Check(!server.Pending(),"Passive restore or rejected action opened socket");
        form.StartConnection(polling,true);
        using var deadline=new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(6));
        using var remote=await server.AcceptTcpClientAsync(deadline.Token);
        byte[] frame=new byte[12];
        await remote.GetStream().ReadExactlyAsync(frame,deadline.Token);
        Check(frame[7]==3&&frame[11]==1,"Expected one FC03 read");
        var stop=(Button)form.Controls.Find("fleetHalt",true).Single();
        Check(stop.Visible&&stop.Text.Contains("polling"),"No stop control");
        stop.PerformClick();
        await Wait(()=>!polling.Open,"Stop polling");
        Check(!stop.Visible&&listen.Open&&!listen.Finished,"Stop polling affected passive input");

        using var second=new TcpListener(IPAddress.Loopback,0);
        second.Start();
        var other=form.Stage(meter with{Network="Second meter",Port=((IPEndPoint)second.LocalEndpoint).Port});
        string file=Path.Combine(Runner.OutputDirectory,"polling-and-passive.marine");
        form.BeginRecording(file);
        form.StartConnection(polling,true);form.StartConnection(other,true);
        using var timer=new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var firstPeer=await server.AcceptTcpClientAsync(timer.Token);
        using var secondPeer=await second.AcceptTcpClientAsync(timer.Token);
        await firstPeer.GetStream().ReadExactlyAsync(frame,timer.Token);
        await secondPeer.GetStream().ReadExactlyAsync(frame,timer.Token);
        form.AgentNavigate(1,null);
        var record=(Button)form.Controls.Find("fleetRecord",true).Single();
        Check(stop.Visible&&stop.Enabled&&stop.Text=="Stop all polling"&&record.Visible,"Multi-input stop control");
        VesselWorkspaceTests.Render(form,"preview50-polling");
        stop.PerformClick();
        await Wait(()=>!polling.Open&&!other.Open&&record.Enabled,"Stop both pollers");
        Check(!stop.Visible&&listen.Open&&record.Text=="Stop recording","Stopping polling ended the unrelated recording");
        await form.StopConnection(listen);
    }
}
