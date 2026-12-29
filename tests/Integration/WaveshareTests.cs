using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class WaveshareTests
{
    static readonly CanSettings Raw=new(new CanBus(500,true){DataKbps=5000},"raw");
    static readonly byte[] Example=[0x85,0x12,0x34,0x56,0x78,0x12,0x34,0x56,0x78,0,0,0,0];
    static readonly byte[] Remote=[0x48,0,0,6,0x78,0,0,0,0,0,0,0,0];
    sealed class Board : IWaveDevice
    {
        internal readonly List<uint> Started=[],ResetChannels=[];
        internal int Opens,Closes,Nominal,Data;
        internal byte Channels=2;
        internal bool Fail,Overflow;
        internal byte[] Config=[],Classic=[],Fd=[];
        public void Open(byte[] info){ Opens++;info[10]=Channels;info[2]=0x21;info[3]=1; }
        public void Initialize(uint channel,byte[] config,int nominalBps,int dataBps)
        { Config=config;Nominal=nominalBps;Data=dataBps; }
        public void Start(uint channel)
        {
            if(Fail)throw new IOException("simulated failure");
            Started.Add(channel);
        }
        public uint Receive(uint channel,bool fd,byte[] buffer,uint capacity)
        {
            if(Overflow)return uint.MaxValue;
            if(Config.Length==16)Check(!fd && capacity>2500,"USB-CAN-B minimum buffer");
            int stride=fd?80:24;
            Check(buffer.Length==capacity*stride,"Native buffer capacity");
            byte[] data=fd?Fd:Classic;
            data.CopyTo(buffer,0);
            if(fd)Fd=[];else Classic=[];
            return (uint)(data.Length/stride);
        }
        public void Reset(uint channel)=>ResetChannels.Add(channel);
        public void Dispose()=>Closes++;
    }

    static void Reject(Action operation)
    {
        try{ operation(); }
        catch(Exception ex) when(ex is IOException or ArgumentException or InvalidDataException){return;}
        throw new Exception("Invalid Waveshare configuration accepted");
    }

    static void Native()
    {
        foreach(var name in new[]{"CAN-B 0:0","CAN-B 01:2","FD-B 7:3","FD-B -1:2","FD-B 8:1","TCP 0.0.0.0:123",
            "UDP 127.1:12","TCP 127.0.0.1:65536","UDP-FD 127.0.0.1:0","TCP-FD host:502","TCP 127.0.0.1:0502"})
            Reject(()=>CanAdapters.Create(name));
        foreach(string driver in new[]{WavePort.Classic,WavePort.Fd})
            Check(CanAdapters.Channels(driver).Distinct().Count(n=>CanAdapters.Driver(n)==driver)==16,"Manual channels");
        Reject(()=>WaveLibrary.Classic.Verify(new MemoryStream([1,2,3])));
        Reject(()=>WaveshareSource.Configuration(CanMode.Gateway));
        Reject(()=>WaveChannel.Config(false,250,CanMode.Gateway));
        var settings=new[]{(125,3,28),(250,1,28),(500,0,28),(1000,0,20)};
        foreach(var (rate,a,b) in settings)
        {
            byte[] config=WaveChannel.Config(false,rate,CanMode.Silent);
            Check(config.SequenceEqual(new byte[]{0,0,0,0,255,255,255,255,0,0,0,0,1,(byte)a,(byte)b,1}),"Classic timing");
        }
        var board=new Board();
        var pool=new WavePool(_=>board);
        using var one=WavePort.Source("CAN-B 0:1",pool);
        using var two=WavePort.Source("CAN-B 0:2",pool);
        using var duplicate=WavePort.Source("CAN-B 0:1",pool);
        Reject(()=>one.Open(new("CAN-B 0:1",0){Can=Raw}));
        one.Open(new("CAN-B 0:1",0));one.Configure(CanMode.Silent);
        two.Open(new("CAN-B 0:2",0));two.Configure(CanMode.Normal);
        duplicate.Open(new("CAN-B 0:1",0));
        Reject(()=>duplicate.Configure(CanMode.Silent));
        Check(board.Opens==1 && board.Config[15]==0 && board.Started.SequenceEqual(new uint[]{0,1}),"Single device ownership");
        two.Close();two.Close();
        Check(board.Closes==0 && board.ResetChannels.SequenceEqual(new uint[]{1}),"Second channel interrupted first");
        board.Classic=new byte[72];
        var bytes=board.Classic;
        BinaryPrimitives.WriteUInt32LittleEndian(bytes,0x09f11215);
        bytes[11]=1;bytes[12]=2;bytes[13]=42;
        bytes[24]=0x55;bytes[34]=1;bytes[36]=8;
        bytes[60]=9;
        var packets=new List<ParsedPacket>();
        var issues=new List<ParserIssue>();
        Check(one.Poll(packets.Add,issues.Add) && !one.Poll(packets.Add,issues.Add),"Receive batch");
        Check(packets.Count==2 && packets[0].CanId==0x09f11215 && packets[0].Extended && packets[0].Data[0]==42 &&
            packets[1] is {Remote:true,Dlc:8,Data.Length:0} && issues.Count==1,"VCI decoding");
        board.Overflow=true;
        Reject(()=>one.Poll(packets.Add,issues.Add));
        one.Close();
        Check(board.Closes==1,"Device release");
        board.Fail=true;
        Reject(()=>duplicate.Configure(CanMode.Silent));
        Check(board.Closes==2 && board.ResetChannels.Count==3,"Failed start cleanup");
        board.Channels=1;
        Reject(()=>duplicate.Configure(CanMode.Silent));
        Check(board.Closes==3,"Invalid board cleanup");

        board=new();
        using var fd=WavePort.Source("FD-B 2:2",pool);
        fd.Open(new("FD-B 2:2",0){Can=Raw});
        Reject(()=>fd.Configure(CanMode.Normal));
        fd.Configure(CanMode.Silent);
        Check(board.Nominal==500000 && board.Data==5000000 && board.Config.Length==32 && board.Config[0]==1 &&
            BitConverter.ToUInt32(board.Config,8)==uint.MaxValue && board.Config[24]==1 && board.Config[25]==1 &&
            fd.AdapterDetails!.Contains("1.21"),"ZCAN config");
        board.Classic=new byte[24];
        board.Classic[0]=77;board.Classic[16]=10;
        board.Fd=new byte[80*5];
        board.Fd[3]=128;board.Fd[4]=64;board.Fd[5]=3;board.Fd[71]=55;board.Fd[72]=9;
        board.Fd[84]=9;board.Fd[163]=64;board.Fd[245]=8;board.Fd[323]=32;
        packets.Clear();issues.Clear();
        fd.Poll(packets.Add,issues.Add);
        Check(packets.Count==2 && packets[0].Data[63]==55 && packets[0].Dlc==15 && packets[0].Flags==(CanFrameFlags)7 &&
            packets[1].CanId==77 && issues.Count==4,"FD width, invalid frames and queue merge");
        fd.Close();fd.Open(new("FD-B 2:2",0));fd.Configure(CanMode.Silent);
        board.Fd=new byte[80];
        fd.Poll(packets.Add,issues.Add);
        Check(packets.Count==2 && issues.Count==5,"FD must not leak into NMEA");
    }

    static void Picker()
    {
        using var form=new AdapterManager(ViewStyle.For(false),"FD-B 1:2",2000000)
            {ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(-27000,-27000)};
        form.Show();Application.DoEvents();
        form.Populate([],"Manual selection · no devices opened");
        var list=(ListView)form.Controls.Find("adapterChannels",true).Single();
        ComboBox Pick(string name)=>(ComboBox)form.Controls.Find(name,true).Single();
        Check(form.Selection=="FD-B 1:2" && Pick("waveChannel").Visible,"Restored USB choice");
        Pick("waveDevice").SelectedIndex=0;
        Pick("waveChannel").SelectedIndex=0;
        Check(form.Selection=="FD-B 0:1","USB channel selector");
        list.Items[0].Selected=true;
        Check(form.Selection=="CAN-B 0:1","Classic choice");
        list.Items[2].Selected=true;
        Check(form.Selection=="TCP 192.168.0.7:20001","TCP preset");
        Pick("gatewayPort").Text="20005";
        Check(form.Selection=="TCP 192.168.0.7:20005","TCP second channel");
        VesselWorkspaceTests.Render(form,"waveshare-gateway");
        list.Items[3].Selected=true;
        Pick("gatewayProtocol").SelectedIndex=1;
        Check(form.Selection=="UDP-FD 192.168.0.7:502","FD preset");
        form.Controls.Find("gatewayIP",true).Single().Text="bad";
        Check(form.Selection=="" && !form.Controls.Find("useAdapter",true).Single().Enabled,"Malformed IP");
        form.Close();
    }

    internal static void Run()
    {
        Native();Picker();
        Task.Run(Network).WaitAsync(TimeSpan.FromSeconds(25)).GetAwaiter().GetResult();
    }

    static async Task Network()
    {
        using var timeout=new CancellationTokenSource(20000);
        var ct=timeout.Token;
        using var server=new TcpListener(IPAddress.Loopback,0);
        server.Start();
        int port=((IPEndPoint)server.LocalEndpoint).Port;
        string label="TCP-FD 127.0.0.1:"+port;
        var clock=SystemClock.Instance;
        byte[] fd=[0xbf,0x18,0xf1,0x12,1,..Enumerable.Range(0,64).Select(i=>(byte)i)];
        string path=Path.Combine(Runner.OutputDirectory,"gateway-fd.csv");
        await using(var session=new CaptureSession(()=>CanAdapters.Create(label),clock,new CanAnalysis(clock,Raw)))
        {
            var result=await session.ConnectAsync(new(label,0,CanMode.Gateway){Can=Raw});
            Check(result.Success && !result.Message.Contains("Silent"),result.Message);
            using var peer=await server.AcceptTcpClientAsync(ct);
            Check(!(await session.SetModeAsync(CanMode.Normal)).Success,"Gateway accepted mode change");
            Check((await session.StartRecordingAsync(path)).Success,"Gateway record");
            var stream=peer.GetStream();
            await stream.WriteAsync(Example.AsMemory(0,8),ct);
            await Task.Delay(25,ct);
            await stream.WriteAsync(Example[8..].Concat(fd[..49]).ToArray(),ct);
            Until(()=>session.Latest.Sequence==1,"TCP fragments");
            await stream.WriteAsync(fd[49..].Concat(Remote).ToArray(),ct);
            Until(()=>session.Latest.Sequence==3,"Mixed TCP records");
            Check(peer.Available==0 && (await session.StopRecordingAsync()).Success,"Unexpected gateway write");
            await stream.WriteAsync(new byte[]{0x60,0,0,0},ct);
            Until(()=>session.Latest.State==CaptureState.Faulted,"Invalid stream accepted");
        }
        var saved=TrafficLog.Read(path,Guid.NewGuid()).Select(x=>x.Frame!).ToArray();
        Check(saved.Length==3 && saved[0].CanId==0x12345678 && saved[0].Data.Length==5 &&
            saved[0].Context.Mode==CanMode.Gateway && saved[1].Dlc==15 && saved[1].Data[63]==63 &&
            saved[1].Flags==(CanFrameFlags.Fd|CanFrameFlags.BitRateSwitch) && saved[2].Remote && saved[2].Dlc==8,"Gateway capture replay");

        int local;
        using(var binding=new UdpClient(new IPEndPoint(IPAddress.Loopback,0)))local=((IPEndPoint)binding.Client.LocalEndPoint!).Port;
        var destination=new IPEndPoint(IPAddress.Loopback,local);
        using var sender=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        using var other=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        async Task<MarinePacket> Next(MarineReceiver source)
        {
            while(true)
            {
                if(source.Read(out var packet))return packet!;
                await Task.Delay(5,ct);
            }
        }
        var options=new InputOptions("CAN2","nmea2000",WaveNetwork.Driver,"UDP 127.0.0.1:"+local,0,0);
        await using(var receiver=new MarineReceiver(options))
        {
            while(receiver.Status=="Opening")await Task.Delay(5,ct);
            Check(!receiver.Finished && !receiver.Status.Contains("Silent"),receiver.Status);
            await sender.SendAsync(Example.Concat(Remote).ToArray(),destination,ct);
            Check((await Next(receiver)).CanId==0x12345678 && (await Next(receiver)).RemoteDlc==8,"UDP frames");
            await other.SendAsync(Remote,destination,ct);
            await sender.SendAsync(Example.Concat(new byte[]{1}).ToArray(),destination,ct);
            await sender.SendAsync(fd,destination,ct);
            await sender.SendAsync(Example,destination,ct);
            Check((await Next(receiver)).Gap!=null && (await Next(receiver)).Gap!=null && (await Next(receiver)).Data.Length==5,
                "UDP boundary, source isolation or recovery");
        }
        var networkFd=options with {Protocol="raw",Transport=WaveNetwork.FdDriver,Endpoint="UDP-FD 127.0.0.1:"+local,Can=Raw};
        Check(networkFd.Conflicts(options) && !networkFd.Conflicts(options with {Endpoint="UDP 127.0.0.1:"+(local-1)}),"Channel collisions");
        await using(var receiver=new MarineReceiver(networkFd))
        {
            while(receiver.Status=="Opening")await Task.Delay(5,ct);
            Check(!receiver.Finished,receiver.Status);
            var records=new List<byte>();
            for(int i=0;i<16;i++)
            {
                var record=fd.ToArray();
                record[0]=(byte)(0x20+i);
                record[1]=record[2]=record[3]=0;
                records.AddRange(record);
            }
            records.AddRange(Example);
            await sender.SendAsync(records.ToArray(),destination,ct);
            for(int i=0;i<16;i++)
            {
                var sample=await Next(receiver);
                Check(!sample.Extended && sample.Flags==CanFrameFlags.Fd && sample.Data.Length==CanFd.Length(i),"UDP FD DLC "+i);
                MarineTape.Validate(sample);
            }
            Check((await Next(receiver)).Flags==CanFrameFlags.None,"Classic after UDP FD");
        }
        var agent=new AgentSession(new([]),new MarineRun()) { SharedAdapters=()=>[
            new(networkFd.Endpoint,CanAdapters.Features(WaveNetwork.FdDriver),Raw.Bus,false)] };
        var body=agent.Execute(new("marine_status",JsonSerializer.SerializeToElement(new{})),default).Body;
        var adapter=body.GetProperty("data").GetProperty("adapters")[0];
        Check((!adapter.TryGetProperty("requestedMode",out var field) || field.ValueKind==JsonValueKind.Null) &&
            !adapter.GetProperty("capabilities").GetProperty("listenOnly").GetBoolean() &&
            !body.ToString().Contains("127.0.0.1"),"Gateway mode or endpoint disclosed incorrectly");
        var tcp=options with {Endpoint="TCP 127.0.0.1:"+port};
        await using(var receiver=new MarineReceiver(tcp))
        {
            using var peer=await server.AcceptTcpClientAsync(ct);
            await peer.GetStream().WriteAsync(Example.Concat(Remote[..4]).ToArray(),ct);
            peer.Client.Shutdown(SocketShutdown.Send);
            Check((await Next(receiver)).CanId==0x12345678 && (await Next(receiver)).Gap!.Contains("during"),"Truncated TCP");
        }
        var passive=new InputOptions("Instrument","nmea0183","UDP","127.0.0.1",local,0){SerialServer=InputOptions.SerialServers[1]};
        const string heading="IIHDT,222.5,T";
        byte[] line=System.Text.Encoding.ASCII.GetBytes("$"+heading+"*"+SentenceDecoder.Checksum(heading)+"\r\n");
        await using(var receiver=new MarineReceiver(passive))
        {
            while(receiver.Status=="Opening")await Task.Delay(5,ct);
            await sender.SendAsync(line[..5],destination,ct);
            await other.SendAsync(line,destination,ct);
            await sender.SendAsync(line[5..],destination,ct);
            Check(new SentenceDecoder().Decode(await Next(receiver)).Signals.Single().Value==222.5,"RS485 UDP fragments");
        }
        await using(var receiver=new MarineReceiver(passive with {Transport="TCP",Port=port}))
        {
            using var peer=await server.AcceptTcpClientAsync(ct);
            await peer.GetStream().WriteAsync(line,ct);
            Check(new SentenceDecoder().Decode(await Next(receiver)).Signals.Single().Value==222.5 && peer.Available==0,"Passive RS485 TCP");
        }
        var meter=new MeterRegister(1,0,"battery.voltage",0.1){RtuOverTcp=true};
        Reject(()=>ModbusMeter.Request(0,meter with {Unit=248}));
        foreach(string model in InputOptions.SerialServers)
        {
            var serial=new InputOptions("DC","modbus","TCP","127.0.0.1",port,0,Register:meter){SerialServer=model};
            await using var receiver=new MarineReceiver(serial);
            using var peer=await server.AcceptTcpClientAsync(ct);
            var wire=peer.GetStream();
            byte[] request=new byte[8];
            await wire.ReadExactlyAsync(request,ct);
            Check(request.SequenceEqual(new byte[]{1,3,0,0,0,1,132,10}),"RTU FC03 and CRC");
            await wire.WriteAsync(new byte[]{1,3},ct);
            await wire.WriteAsync(new byte[]{2,0,100,185,175},ct);
            var response=await Next(receiver);
            var decoder=new ModbusMeter();
            Check(decoder.Decode(response).Signals.Single().Value==10,"RTU voltage");
            var copy=JsonSerializer.Deserialize<MarinePacket>(JsonSerializer.Serialize(response))!;
            MarineTape.Validate(copy);
            Check(decoder.Decode(copy).Signals.Single().Value==10 && copy.Register==meter,"RTU replay");
            for(int i=0;i<response.Data.Length;i++)
            {
                var invalid=response.Data.ToArray();
                invalid[i]^=1;
                Check(decoder.Decode(response with {Data=invalid}).Rejected,"Corrupt RTU byte "+i);
            }
            Check(decoder.Decode(response with {Data=[..request,1,131,2,192,241]}).Rejected,"Exception response");
            Reject(()=>(serial with {Transport="UDP"}).Validate());
        }
    }
}
