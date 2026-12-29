using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class SerialWorkspaceTests
{
    const string Line="17:33:21.141 R 09F80115 A0 7D E6 18 C0 05 FB D5";
    static readonly DateTime Start=new(2026,1,1,12,0,0,DateTimeKind.Utc);
    static readonly InputOptions Gateway=new("Yacht","ydraw","TCP","127.0.0.1",1459,0)
        {GatewayClock=true,YachtModel=InputOptions.YachtModels[0]};
    static readonly InputOptions Raw=new("Lab",SerialProfiles.Raw,InputOptions.Usb485,"COM99",0,28800)
        {LineFormat="8O2",Framing=new("Fixed length",3)};
    static void Reject(Action action)
    {
        try{action();}catch(ArgumentException){return;}
        throw new Exception("Invalid serial configuration accepted");
    }
    internal static void Run()
    {
        Settings();FrameChecks();Sample();
        Task.Run(Loopback).WaitAsync(TimeSpan.FromSeconds(25)).GetAwaiter().GetResult();
        EditorChecks();
    }
    static void Settings()
    {
        Check(SerialProfiles.Keys.Distinct().Count()==SerialProfiles.Keys.Length,"Serial profile collision");
        foreach(var key in SerialProfiles.Keys)
        {
            var link=key is "vedirecthex" or "vebusmk3"?"Serial":InputOptions.Usb485;
            var input=new InputOptions(key,key,link,"COM77",0,SerialProfiles.Baud(key)){LineFormat=SerialProfiles.Format(key)};
            input.Validate();
            Check(!input.NeedsPolling && !input.IsAdapter && !string.IsNullOrEmpty(SerialProfiles.Label(key)),"Unexpected hardware command");
            var decoder=SerialProfiles.Create(key);var framer=SerialProfiles.Framer(key);
            Check(decoder!=null && framer!=null,"Missing decoder");
        }
        foreach(string model in InputOptions.YachtModels)(Gateway with {YachtModel=model}).Validate();
        var legacy=new InputOptions("Legacy","nmea0183",InputOptions.Usb422,"COM72",0,38400){LineFormat="8N1"};
        var path=Path.Combine(Runner.OutputDirectory,"serial-vessel-"+Guid.NewGuid()+".json");
        var vessel=new VesselSetup("Lab",[Gateway,Raw,legacy]);
        vessel.Save(path);
        Check(vessel.Inputs.SequenceEqual(VesselSetup.Load(path).Inputs),"Serial settings lost");
        Reject(()=>VesselSetup.ValidateSet([Raw,legacy with {Endpoint="com99"}]));
        Reject((Gateway with {Endpoint="0.0.0.0"}).Validate);
        Reject((Gateway with {Protocol="nmea0183"}).Validate);
        Reject((Gateway with {SerialServer=InputOptions.SerialServers[0]}).Validate);
        Reject((Raw with {Framing=new("Idle",32,5001)}).Validate);
        Reject((Raw with {Framing=new("Fixed length",4097)}).Validate);
        Reject((Raw with {Protocol="vebusmk3",Framing=null}).Validate);
        Reject((Raw with {Protocol="dmx",Framing=null}).Validate);
        Reject((Raw with {Protocol="raw"}).Validate);
        Reject((legacy with {Protocol="modbus"}).Validate);
        var clock=new GatewayTimeline();
        var a=clock.Map(new TimeSpan(0,23,59,59,950),Start);
        var b=clock.Map(TimeSpan.FromMilliseconds(10),Start.AddMilliseconds(120));
        var c=clock.Map(TimeSpan.FromHours(2),Start.AddSeconds(1));
        Check((b.Utc-a.Utc).TotalMilliseconds==60 && c.Note!=null && c.Utc==Start.AddSeconds(1),"Gateway rollover or jump");
    }

    static void FrameChecks()
    {
        byte[] source=new byte[9053];new Random(39).NextBytes(source);
        foreach(var mode in SerialFraming.Modes)
        {
            var capture=new SerialCapture(new(mode,13));List<byte[]> chunks=[];
            for(int i=0;i<source.Length;i+=55)
                capture.Feed(source.AsSpan(i,Math.Min(55,source.Length-i)),chunks.Add,s=>throw new Exception(s));
            capture.Idle(chunks.Add,_=>{});capture.Flush(chunks.Add);
            Check(chunks.All(p=>p.Length is >0 and <=4096) && source.SequenceEqual(chunks.SelectMany(p=>p)),"Raw byte loss in "+mode);
        }
        Check(SerialProfiles.Suggest(Encoding.ASCII.GetBytes(Line)).Contains("Yacht"),"No gateway identification");
        Check(SerialProfiles.Suggest([1,3,0,0,0,1,132,10]).Contains("CRC OK"),"Modbus clue");
        Check(!SerialProfiles.Suggest([1,3,0,0,0,1,132,11]).Contains("CRC OK"),"Bad CRC clue");
        var packet=new MarinePacket("Bus",SerialProfiles.Raw,1,Start,[1,3,0,0,0,1,132,10]);
        var reply=packet with {Data=[1,3,2,0,100,185,175],Sequence=2,Utc=Start.AddMilliseconds(12)};
        Check(SerialInspector.Preview("modbus",[packet,reply]).Contains("1 of 1 frames accepted"),"Offline Modbus");
        Check(SerialInspector.Changes([packet,reply]).Contains("0002"),"No byte comparison");
        Check(SerialInspector.Dump(packet).Contains("01 03 00"),"No hex dump");
        Check(SerialInspector.Preview("ydraw",[packet with {Data=Encoding.ASCII.GetBytes(Line+"\r\n")}]).Contains("129025"),"Offline RAW");
    }

    static async Task<MarinePacket> Next(MarineReceiver worker,CancellationToken cancel)
    {
        while(true)
        {
            if(worker.Read(out var p))return p!;
            if(worker.Finished)throw new IOException(worker.Status);
            await Task.Delay(5,cancel);
        }
    }

    static async Task Loopback()
    {
        using var limit=new CancellationTokenSource(17000);
        var token=limit.Token;
        using var server=new TcpListener(IPAddress.Loopback,0);
        server.Start();
        var tcp=Gateway with {Port=((IPEndPoint)server.LocalEndpoint).Port};
        var bytes=Encoding.ASCII.GetBytes(Line+"\r\n"+Line.Replace(".141",".156")+"\r\n"+Line.Replace(" R "," T ")+"\r\n");
        var verify=GatewayCheck.Listen(tcp,token);
        using(var peer=await server.AcceptTcpClientAsync(token))
        {
            await peer.GetStream().WriteAsync(bytes,token);
            Check((await verify).Contains("129025") && peer.Available==0,"Gateway test sent data or missed a valid RAW line");
        }
        verify=GatewayCheck.Listen(tcp,token);
        using(var peer=await server.AcceptTcpClientAsync(token))
        {
            await peer.GetStream().WriteAsync("$IIHDM,12.5,M*00\r\n"u8.ToArray(),token);
            Check((await verify).Contains("0183 detected"),"Factory server mismatch");
        }
        int port;
        using(var listener=new UdpClient(new IPEndPoint(IPAddress.Loopback,0)))port=((IPEndPoint)listener.Client.LocalEndPoint!).Port;
        await using(var first=new MarineReceiver(tcp))
        await using(var second=new MarineReceiver(tcp with {Network="UDP",Transport="UDP",Port=port}))
        {
            using var peer=await server.AcceptTcpClientAsync(token);
            using var sender=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
            while(second.Status=="Opening")await Task.Delay(5,token);
            await peer.GetStream().WriteAsync(bytes.AsMemory(0,13),token);
            await Task.Delay(10,token);
            await peer.GetStream().WriteAsync(bytes.AsMemory(13),token);
            await sender.SendAsync(bytes,new IPEndPoint(IPAddress.Loopback,port),token);
            foreach(var input in new[]{first,second})
            {
                var run=new MarineRun();
                var a=await Next(input,token);var b=await Next(input,token);var c=await Next(input,token);
                Check(a.ArrivalUtc.HasValue && b.Utc==a.Utc.AddMilliseconds(15),"Gateway time not used");
                Check(run.AcceptPacket(a).Packet.CanId==0x09F80115 && !run.AcceptPacket(b).Rejected && run.AcceptPacket(c).Rejected,"Receive and echo");
                run.Publish(c.Utc);
                Check(run.Signals.Any(s=>s.Metric=="navigation.latitude"),"Gateway data missing");
            }
            Check(sender.Available==0 && peer.Available==0,"Read-only test transmitted");
        }

        await using(var serial=new MarineReceiver(Raw with {Transport="TCP",Endpoint="127.0.0.1",Port=tcp.Port,Baud=0,LineFormat=null}))
        {
            using var peer=await server.AcceptTcpClientAsync(token);
            await peer.GetStream().WriteAsync(new byte[]{1,2,3,4,5},token);
            Check((await Next(serial,token)).Data.SequenceEqual(new byte[]{1,2,3}),"Fixed frame");
            peer.Close();
            Check((await Next(serial,token)).Data.SequenceEqual(new byte[]{4,5}),"Partial frame dropped at EOF");
            Check((await Next(serial,token)).Gap!=null,"Missing disconnect boundary");
        }
        await using(var serial=new MarineReceiver(Raw with {Transport="TCP",Endpoint="127.0.0.1",Port=tcp.Port,Baud=0,LineFormat=null,Framing=new()}))
        {
            using var peer=await server.AcceptTcpClientAsync(token);
            await peer.GetStream().WriteAsync(new byte[]{1,2},token);
            Check((await Next(serial,token)).Data.Length==2,"Idle framing requires next read");
        }
    }

    static void Sample()
    {
        var path=Path.Combine(Runner.OutputDirectory,"serial-workshop.marine");
        var packets=SerialWorkshop.Create();
        using(var writer=new MarineWriter(path))foreach(var p in packets)writer.Append(p);
        var sorted=MarineTape.Merge([MarineTape.Read(path,"Test")],false);
        var replay=new FleetReplay(sorted);var run=new MarineRun();
        SerialWorkshop.Open(run,replay);
        AgentChecks(run);
        var a=run.Signals.Single(s=>s.Network=="Battery monitor" && s.Metric=="battery.soc");
        var b=run.Signals.Single(s=>s.Network=="VE.Direct meter" && s.Metric=="battery.soc");
        Check(MarineDiagnostics.Compatible(a,b) && MarineDiagnostics.Difference(a,b)==3,"Cross-protocol state of charge");
        replay.Advance(run,replay.End);
        Check(run.Signals.Single(s=>s.Network=="VE.Direct meter" && s.Metric=="battery.soc").Value==72,"Serial recovery");
        Check(run.Inputs.All(i=>i.Rejected==0) && run.Signals.Any(v=>v.Metric=="navigation.longitude"),"Simulator output rejected");
        replay.Advance(run,Start.AddSeconds(1).AddMilliseconds(25));
        Check(run.Inputs.Length==16 && run.Signals.All(v=>v.Utc<=run.Now),"Rewind leaked decoder state");
    }

    static void AgentChecks(MarineRun run)
    {
        var offline=new AgentSession(new([]));
        var open=offline.Execute(new("marine_open",JsonSerializer.SerializeToElement(new{source="serial"})),default);
        Check(!open.Failed && offline.Run.Inputs.Length==16 && offline.Run.Diagnostics.Links.Count()==1,"Offline serial MCP source");
        foreach(bool detail in new[]{false,true})
        {
            var options=AgentOptions.Parse(detail?["--mcp","--private"]:["--mcp"]);
            var session=new AgentSession(options,run);
            JsonElement Query(string name,object args)=>session.Execute(
                new("marine_"+name,JsonSerializer.SerializeToElement(args)),default).Body.GetProperty("data");
            var filtered=Query("traffic",new{pgn=129025}).GetProperty("items");
            Check(filtered.GetArrayLength()==8,"MCP PGN filtering missed gateway traffic");
            var frame=Query("traffic",new{limit=40}).GetProperty("items").EnumerateArray().First(p=>p.GetProperty("protocol").GetString()==SerialProfiles.Raw);
            var row=Query("packet",new{network=frame.GetProperty("network").GetString(),sequence=frame.GetProperty("sequence").GetInt64()});
            Check((row.GetProperty("ascii").ValueKind==JsonValueKind.String)==detail &&
                (row.GetProperty("serialHint").ValueKind==JsonValueKind.String)==detail,"MCP serial evidence permissions");
        }
    }

    static void EditorChecks()
    {
        using var owner=new Form{ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(-27000,-27000)};
        owner.Show();
        var style=ViewStyle.For(false);
        InputOptions Edit(string? guided,Action<MarineEditor> body,InputOptions? previous=null)
        {
            Exception? error=null;
            owner.BeginInvoke(new Action(()=>{
                var e=Application.OpenForms.OfType<MarineEditor>().Single();
                try
                {
                    body(e);
                    ((Button)e.Controls.Find("marineApply",true).Single()).PerformClick();
                }
                catch(Exception ex){error=ex;}
                finally{if(e.Visible)e.Close();}
            }));
            var result=MarineEditor.Input(owner,style,1,previous,guided:guided,stage:true);
            if(error!=null)throw error;
            return result??throw new Exception("Input editor did not save "+guided);
        }
        static ComboBox Choice(Form f,string key)=>(ComboBox)f.Controls.Find(key,true).Single();
        var gateway=Edit(InputOptions.YachtModels[0],e=>{
            Check(Choice(e,"Protocol").Items.Count==2 && Choice(e,"Protocol").Text.Contains("RAW"),"Gateway protocol filter");
            Choice(e,"Gateway connection").SelectedIndex=1;
            VesselWorkspaceTests.Render(e,"yacht-gateway");
        });
        Check(gateway is {GatewayClock:true,Protocol:"ydraw",Transport:"UDP",Endpoint:"192.168.4.1",Port:1459},"Preset");
        Check(Edit(null,_=>{},gateway)==gateway,"Gateway edit mismatch");
        var stream=Edit(InputOptions.Usb422,e=>{
            Check(!Choice(e,"Protocol").Items.Contains(SerialProfiles.Label("j1587")),"J1708 on RS422");
            Choice(e,"Protocol").SelectedItem=SerialProfiles.Label(SerialProfiles.Raw);
            Choice(e,"COM port or IP address").Text="COM42";
            Choice(e,"Serial baud").Text="12600";
            Choice(e,"Serial format").SelectedItem="7E2";
            Choice(e,"Packet boundary").SelectedItem="Byte delimiter";
            e.Controls.Find("Delimiter · hex byte",true).Single().Text="FE";
            VesselWorkspaceTests.Render(e,"serial-raw");
        });
        Check(stream is {Baud:12600,LineFormat:"7E2",Framing.Size:254},"Custom framing");
        var restored=Edit(null,e=>VesselWorkspaceTests.Render(e,"raw-restored"),stream);
        Check(restored==stream,$"Raw edit mismatch · {restored} vs {stream}");
        var mk=Edit("Serial",e=>{
            Choice(e,"Protocol").SelectedItem=SerialProfiles.Label("vebusmk3");
            Choice(e,"COM port or IP address").Text="COM23";
        });
        Check(mk.Baud==2400 && !mk.NeedsPolling,"MK interface");
        var map=ModbusMapEditor.Meter(ModbusMap.Inventory) with {SerialRtu=true,MonitorOnly=true};
        var inventory=Raw with {Protocol="modbus",Register=map,Framing=null};
        Check(Edit(null,_=>{},inventory)==inventory,"Modbus inventory edit mismatch");
        var sample=MarineTape.Read(Path.Combine(Runner.OutputDirectory,"serial-workshop.marine"),"Test")
            .Where(p=>p.Protocol==SerialProfiles.Raw).ToArray();
        using var inspector=new SerialInspector(style,sample);
        inspector.Show(owner);VesselWorkspaceTests.Render(inspector,"byte-inspector");
        Choice(inspector,"byteView").SelectedIndex=2;
        Check(inspector.Controls.Find("byteReport",true).Single().Text.Contains("Yacht Devices RAW"),"No gateway identification");
        Choice(inspector,"byteView").SelectedIndex=4;
        Check(inspector.Controls.Find("byteReport",true).Single().Text.Contains("PGN 129025"),"RAW preview UI");
        VesselWorkspaceTests.Render(inspector,"serial-preview");
        inspector.Close();
        owner.Close();
    }
}
