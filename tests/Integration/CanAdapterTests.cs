using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class CanAdapterTests
{
    sealed class Serial : ISerialConnection
    {
        internal readonly ConcurrentQueue<byte> Rx=new();
        internal readonly List<string> Commands=[];
        internal string? ErrorOn;
        internal string Version="abc123 https://github.com/normaldotcom/canable2-fw.git\r";
        internal byte[] Written=[];
        internal bool Lawicel,Closed;
        internal int Baud;
        public void Open(string port)=>Check(port=="COM7","Serial transport passed a display name");
        public void SetSerialOptions(int baud)=>Baud=baud;
        public void Purge()=>Rx.Clear();
        internal void Feed(string text){foreach(byte b in Encoding.ASCII.GetBytes(text))Rx.Enqueue(b);}
        public ReceiveStatus Query()=>new(Rx.Count);
        public int Read(byte[] buffer,int count)
        {
            int n=0;
            while(n<Math.Min(11,count) && Rx.TryDequeue(out var b))buffer[n++]=b;
            return n;
        }
        public int WriteConfiguration(byte[] packet)
        {
            Written=packet;
            if(packet[0]==0xaa)return packet.Length;
            Check(packet[^1]==13,"SLCAN command delimiter");
            string cmd=Encoding.ASCII.GetString(packet[..^1]);
            Commands.Add(cmd);
            if(cmd==ErrorOn)Feed("\a");
            else if(cmd=="V")Feed(Version);
            else if(Lawicel)Feed("\r");
            return packet.Length;
        }
        public void Dispose()=>Closed=true;
    }

    sealed class Native : IVendorChannel
    {
        public string Description=>"Simulated CANlib";
        internal int ThreadId,Reads,Releases;
        public void Start(int kbps,CanMode mode)
        {
            Check(kbps==250 && mode==CanMode.Silent,"Expected silent vendor session");
            ThreadId=Environment.CurrentManagedThreadId;
        }
        public bool Poll(Action<ParsedPacket> accept,Action<ParserIssue> reject)
        {
            Check(ThreadId==Environment.CurrentManagedThreadId,"Moved native handle across threads");
            if(Reads++!=0)return false;
            KvaserChannel.Decode(0x09f11215,8,4,new byte[8],accept,reject);
            return true;
        }
        public void Dispose()
        {
            Check(ThreadId==Environment.CurrentManagedThreadId,"Released vendor handle on different thread");
            Releases++;
        }
    }

    static void Reject(Action action)
    {
        try{action();}catch(Exception e) when(e is IOException or ArgumentException or InvalidDataException){return;}
        throw new Exception("Invalid adapter operation accepted");
    }

    internal static void Run()
    {
        SerialModes();
        NativeMessages();
        Task.Run(Capture).WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        var agent=new AgentSession(new([]),new MarineRun()) { SharedAdapters=()=>[
            new("Engine bay COM7",CanAdapters.Features("CANable"),new(500,true){DataKbps=2000},false)] };
        var body=agent.Execute(new("marine_status",JsonSerializer.SerializeToElement(new{})),default).Body;
        var adapter=body.GetProperty("data").GetProperty("adapters")[0];
        Check(adapter.GetProperty("dataKbps").GetInt32()==2000 && !adapter.GetProperty("modeVerified").GetBoolean() &&
            !body.ToString().Contains("COM7") && body.ToString().Contains("CANable SLCAN"),"Adapter capability privacy");
        using var form=new AdapterManager(ViewStyle.For(false),"",2000000)
            {ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(-27000,-27000)};
        form.Show();Application.DoEvents();
        form.Populate(["COM7","UCAN 123ABC","PCAN USB1","Kvaser 12A9C42B"],"Simulated interfaces · no hardware opened");
        var list=(ListView)form.Controls.Find("adapterChannels",true).Single();
        var firmware=(ComboBox)form.Controls.Find("adapterDriver",true).Single();
        list.Items[0].Selected=true;
        Check(firmware.Enabled && form.Selection=="","Unidentified COM port defaulted to a driver");
        firmware.SelectedItem="CANable";
        Check(form.Selection=="CANable COM7" && form.SerialRate==115200,"CANable driver selection");
        VesselWorkspaceTests.Render(form,"adapter-manager");
        list.Items[1].Selected=true;
        Check(form.Selection=="UCAN 123ABC" && !firmware.Enabled,"USB selection kept serial firmware");
        list.Items[2].Selected=true;
        Check(form.Selection=="PCAN USB1","PCAN selection");
        form.Close();
    }

    static void SerialModes()
    {
        Check(KvaserChannel.IsLabel(KvaserChannel.Label([1,2,3])) &&
            KvaserChannel.Label([1,2,3])!=KvaserChannel.Label([1,2,4]),"Channel fingerprint");
        foreach(string driver in CanAdapters.Drivers)
        {
            string port=driver switch {WavePort.Classic=>"CAN-B 0:1",WavePort.Fd=>"FD-B 0:2",WaveNetwork.Driver=>"TCP 192.168.0.7:20001",WaveNetwork.FdDriver=>"TCP-FD 192.168.0.7:502",
                "PCAN"=>"PCAN USB16","Kvaser"=>"Kvaser EB5826D1","UCAN"=>"UCAN 123ABC",_=>"COM7"};
            string name=CanAdapters.Label(driver,port);
            Check(CanAdapters.Driver(name)==driver && CanAdapters.Endpoint(name)==port && !CanAdapters.Features(driver).CanTransmit,"Driver registry");
            using var source=CanAdapters.Create(name);
            new InputOptions("Test","nmea2000",driver,port,0,CanAdapters.Baud(name,115200)).Validate();
        }
        foreach(string invalid in new[]{"Kvaser -1","PCAN USB0","PCAN USB17","Seeed COM0","CANable COM3x","COM7 SLCAN"})
            Reject(()=>CanAdapters.Create(invalid));
        var serial=new Serial();
        using(var seeed=new WaveshareSource(()=>serial,()=>{},_=>null){Seeed=true})
        {
            seeed.Open(new("Seeed COM7"));seeed.Configure(CanMode.Silent);
            var bytes=serial.Written;
            Check(bytes[3]==5 && bytes[4]==2 && bytes[13]==2 && bytes[14]==1 &&
                bytes[19]==(byte)bytes.Skip(2).Take(17).Sum(v=>(int)v),"Seeed silent configuration");
        }
        var context=new AdapterContext("SLCAN COM7",115200);
        serial=new(){Lawicel=true};
        using(var law=new SlcanSource(false,()=>serial))
        {
            law.Open(context);law.Configure(CanMode.Silent);
            Check(serial.Commands.SequenceEqual(new[]{"C","S5","L"}),"LAWICEL silent handshake");
            var frames=new List<ParsedPacket>();var errors=new List<ParserIssue>();
            void Feed(string input)=>law.Decode(Encoding.ASCII.GetBytes(input),frames.Add,errors.Add);
            Feed("t1232A");Feed("Bcd0033\r\nR09F112010\rT123456781FF\rr3218\rF02\r");
            Check(frames.Count==4 && frames[0].Data.SequenceEqual(new byte[]{0xab,0xcd}) && frames[1].Remote &&
                frames[1].Extended && frames[3].Dlc==8 && frames[3].Data.Length==0 && errors.Single().Code=="CanStatus","SLCAN framing");
            Feed("tFFF1FF\rt1119FF\rTFFFFFFFF0\rt123200\rB1230\r"+new string('x',205)+"\rt3300\r");
            Check(frames.Count==5 && errors.Count==7,"SLCAN invalid data or resynchronization");
            Reject(()=>Feed("\a"));
        }
        Check(serial.Closed && serial.Commands.Last()=="C","Serial close");
        serial=new(){Lawicel=true,ErrorOn="L"};
        using(var law=new SlcanSource(false,()=>serial))
        {law.Open(context);Reject(()=>law.Configure(CanMode.Silent));}
        Check(!serial.Commands.Contains("O"),"Unsafe open fallback");
        foreach(var device in new[]{new Serial{Version="V1234\r"},new Serial{ErrorOn="M1"}})
        {
            using var source=new SlcanSource(true,()=>device);
            source.Open(new("CANable COM7",115200));Reject(()=>source.Configure(CanMode.Silent));
            Check(!device.Commands.Contains("O"),"Open on wrong or rejecting firmware");
        }
    }

    static void NativeMessages()
    {
        Check(PeakChannel.Handle(8)==0x58 && PeakChannel.Handle(9)==0x509 && PeakChannel.Handle(16)==0x510 &&
            PeakChannel.Bitrate(250)==0x11c && KvaserChannel.Bitrate(250)==-3,"Native channel or speed");
        var frames=new List<ParsedPacket>();var issues=new List<ParserIssue>();
        var bytes=Convert.FromHexString("15F1F10902080102030405060708");
        PeakChannel.Decode(bytes,frames.Add,issues.Add);
        Check(frames.Single() is {CanId:0x09f1f115,Extended:true,Dlc:8} && frames[0].Data[^1]==8,"PEAK native layout");
        bytes[4]=0x20;PeakChannel.Decode(bytes,frames.Add,issues.Add);
        bytes[4]=0x80;PeakChannel.Decode(bytes,frames.Add,issues.Add);
        KvaserChannel.Decode(0x123,6,3|0x200,new byte[8],frames.Add,issues.Add);
        KvaserChannel.Decode(0x123,8,0x20,new byte[8],frames.Add,issues.Add);
        KvaserChannel.Decode(0x123,8,0x40,new byte[8],frames.Add,issues.Add);
        Check(frames.Count==2 && frames[1] is {Extended:false,Remote:true,Dlc:6} && issues.Count==3,"Echo, error and overflow handling");
    }

    static async Task Capture()
    {
        var serial=new Serial();
        var can=new CanSettings(new(500,true){DataKbps=5000},"raw");
        var context=new AdapterContext("CANable COM7",115200){Can=can};
        var clock=SystemClock.Instance;
        string path=Path.Combine(Runner.OutputDirectory,"fd.csv");
        await using(var session=new CaptureSession(()=>new SlcanSource(true,()=>serial),clock,new CanAnalysis(clock,can)))
        {
            var result=await session.ConnectAsync(context);
            Check(result.Success && serial.Commands.SequenceEqual(new[]{"C","V","S6","Y5","M1","O"}),result.Message);
            Check((await session.StartRecordingAsync(path)).Success,"FD recording");
            for(int i=0;i<16;++i)
                serial.Feed("B12345678"+i.ToString("X")+new string('A',CanFd.Length(i)*2)+"\r");
            serial.Feed("t1231FF\rd1230\r");
            Until(()=>session.Latest.Sequence==18,"FD traffic missing");
            Check(session.Latest.Analysis.RawFrames.Any(f=>f.IsFd && f.Data.Length==64 && f.Dlc==15),"64-byte FD");
            Check((await session.StopRecordingAsync()).Success,"FD recording stop");
        }
        Check(serial.Commands.Last()=="C" && serial.Closed,"CANable close");
        var info=TrafficLog.Inspect(path,strict:true);
        Check(info.RecordedCan==can && info.Count==18,"FD log settings");
        var frames=TrafficLog.Read(path,Guid.NewGuid()).Select(x=>x.Frame!).ToArray();
        Check(frames[15].Data.Length==64 && frames[15].Flags==(CanFrameFlags.Fd|CanFrameFlags.BitRateSwitch)
            && !frames[16].IsFd && frames[17].IsFd,"FD CSV flags");
        string subset=Path.Combine(Runner.OutputDirectory,"fd-subset.csv");
        LogTools.ExportSelection(subset,frames);
        Check(TrafficLog.Inspect(subset,strict:true).Count==18,"FD selection export");
        using(var timeline=new ReplayTimeline(info,c=>new CanAnalysis(c,can)))
            Check(timeline.Advance(info.Duration).Analysis.RawFrames.Count(f=>f.IsFd)==17,"FD replay");
        var marine=MarineTape.Read(path,"FD");
        Check(marine[15].Flags==frames[15].Flags && marine[15].Data.Length==64,"FD Marine import");
        Reject(()=>MarineTape.Validate(marine[15] with {Protocol="nmea2000",Can=null}));
        Reject(()=>new Frame(Guid.Empty,1,DateTime.UtcNow,0,context,1,false,true,0,[],CanFrameFlags.Fd));
        Reject(()=>new Frame(Guid.Empty,1,DateTime.UtcNow,0,context,1,false,false,15,new byte[63],CanFrameFlags.Fd));
        Reject(()=>new Frame(Guid.Empty,1,DateTime.UtcNow,0,context,1,false,false,1,[1],CanFrameFlags.BitRateSwitch));
        var native=new Native();
        await using(var receiver=new MarineReceiver(new("Engine","nmea2000","Kvaser","Kvaser 12A9C42B",0,0),_=>new VendorSource(()=>native)))
        {
            MarinePacket? p=null;
            Until(()=>receiver.Read(out p),"Vendor marine path");
            Check(p?.CanId==0x09f11215,"Native Marine packet");
        }
        Check(native.Releases==1,"Vendor thread cleanup");
        native=new Native();
        await using(var capture=new CaptureSession(()=>new VendorSource(()=>native),clock,new CaptureProbe()))
        {
            Check((await capture.ConnectAsync(new("PCAN USB1",0))).Success,"Vendor session");
            Until(()=>capture.Latest.Sequence==1,"Vendor capture");
        }
        Check(native.Releases==1,"Vendor close");
    }
}
