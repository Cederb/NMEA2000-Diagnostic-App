using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using static Nmea.Diagnostics.CaptureTests;
using static Nmea.Diagnostics.FramedCanOutput;

namespace Nmea.Diagnostics;

internal static class FramedCanOutputTests
{
    static readonly MarinePacket example=new("Bench","raw",1,DateTime.UnixEpoch,Convert.FromHexString("1122334455667788"))
        {CanId=0x123,Extended=false};
    static readonly MarinePacket extended=example with {CanId=0x1234567,Extended=true};
    static readonly MarinePacket remote=extended with {CanId=1,RemoteDlc=8,Data=[]};
    static readonly MarinePacket fd=extended with {Data=Convert.FromHexString("000102030405060708090A0B"),
        Flags=CanFrameFlags.Fd|CanFrameFlags.BitRateSwitch};

    static void Expect<T>(Action action) where T:Exception
    {
        try{action();}catch(T){return;}
        throw new Exception($"Expected {typeof(T).Name}.");
    }

    static void CheckHex(string driver,MarinePacket packet,string hex)=>
        Check(Convert.ToHexString(Encode(driver,packet))==hex,$"{driver} CAN vector {hex}");

    static void Vectors()
    {
        CheckHex("Waveshare",example,"AA55010101230100000811223344556677880093");
        CheckHex("Waveshare",extended with {CanId=0x12345678,Data=[1,2,3,4,5,6,7,8]},
            "AA55010201785634120801020304050607080044");
        CheckHex("Waveshare",remote,"AA5501020201000000080000000000000000000E");
        CheckHex("Seeed",example,"AAC82301112233445566778855");
        CheckHex("Seeed",extended,"AAE867452301112233445566778855");
        Expect<ArgumentException>(()=>Encode("Seeed",remote));
        CheckHex(WaveNetwork.Driver,remote,"C8000000010000000000000000");
        CheckHex(WaveNetwork.FdDriver,example with {Data=[0x55]},"01000001235500000000000000");
        CheckHex(WaveNetwork.FdDriver,fd,"B901234567000102030405060708090A0B"+new string('0',104));
        Check(Encoding.ASCII.GetString(Encode("SLCAN",remote))=="R000000018\r" &&
            Encoding.ASCII.GetString(Encode("SLCAN",remote with {Extended=false}))=="r0018\r" &&
            Encoding.ASCII.GetString(Encode("CANable",remote))=="R0000000180000000000000000\r","RTR encoding");
        for(int dlc=0;dlc<=15;++dlc)
        {
            var frame=fd with {CanId=0x456,Extended=false,Data=new byte[CanFd.Length(dlc)],Flags=CanFrameFlags.Fd};
            Check(Encoding.ASCII.GetString(Encode("CANable",frame))==$"d456{dlc:X1}"+new string('0',frame.Data.Length*2)+"\r",
                "CANable FD hexadecimal DLC");
            var wire=Encode(WaveNetwork.FdDriver,frame);
            Check(wire.Length==69 && wire[0]==0x20+dlc && wire[3]==4 && wire[4]==0x56,"Gateway FD DLC");
        }
        foreach(string driver in new[]{"Waveshare","Seeed","SLCAN",WaveNetwork.Driver})
            Expect<ArgumentException>(()=>Encode(driver,fd));
        Expect<ArgumentException>(()=>Encode("Unknown",example));
        foreach(var invalid in new[]{example with {CanId=0x800}, extended with {CanId=0x20000000},example with {CanId=null},
            example with {Gap="Lost data"},example with {RemoteDlc=1},remote with {RemoteDlc=-1},remote with {RemoteDlc=9},
            example with {Flags=CanFrameFlags.BitRateSwitch},fd with {Flags=CanFrameFlags.Fd|CanFrameFlags.ErrorStateIndicator},
            remote with {Flags=CanFrameFlags.Fd},fd with {Data=new byte[9]},example with {Data=new byte[12]}})
            Expect<ArgumentException>(()=>Encode("CANable",invalid));
    }

    sealed class Serial(string driver) : ICanSerialOutput
    {
        readonly Queue<byte> reply=new();
        public readonly List<byte[]> Config=[],Frames=[];
        public string Version="1.0 canable2-fw\r";
        public bool Reject,Partial,Closed,Aborted;
        public Action? OnFrame;
        public void Open(string port)=>Check(port=="COM42","Serial endpoint");
        public void SetSerialOptions(int baud)=>Check(baud==115200,"Serial speed");
        public void Purge()=>reply.Clear();
        public ReceiveStatus Query()=>new(reply.Count);
        public int PendingBytes()=>0;
        public void AbortWrite()=>Aborted=true;
        public void Dispose()=>Closed=true;
        internal void Push(byte[] bytes){foreach(byte b in bytes)reply.Enqueue(b);}
        void Reply(string text)
        {
            foreach(byte b in Encoding.ASCII.GetBytes(text))reply.Enqueue(b);
        }
        public int Read(byte[] buffer,int count)
        {
            int read=Math.Min(count,reply.Count);
            for(int i=0;i<read;i++)buffer[i]=reply.Dequeue();
            return read;
        }
        public int WriteConfiguration(byte[] packet)
        {
            Config.Add(packet);
            if(driver=="SLCAN")Reply(packet[0]=='C'?"\a":"\r");
            if(driver=="CANable" && packet[0]=='V')Reply(Version);
            return packet.Length;
        }
        public int WriteFrame(byte[] frame)
        {
            Frames.Add(frame);
            OnFrame?.Invoke();
            if(Reject)Reply("\a");
            else if(driver=="SLCAN")Reply("t123100\rz\r");
            return Partial?frame.Length-1:frame.Length;
        }
        public string Commands=>string.Concat(Config.Select(a=>Encoding.ASCII.GetString(a)));
    }

    static InputOptions Target(string driver,int? data=null)=>new("Bench","raw",driver,"COM42",0,115200,
        new(new(500,true){DataKbps=data},"raw"));

    static void SerialTests()
    {
        foreach(string driver in new[]{"Waveshare","Seeed"})
        {
            var fake=new Serial(driver);
            using(var output=new FramedCanOutput(()=>fake))
            {
                var inbox=new OutputInbox(Target(driver));
                output.Observe(inbox);
                output.Open(inbox.Target,default);
                output.Send(extended,default);
                var wire=Encode(driver,example);
                fake.Push(wire[..3]);output.Poll(default);
                fake.Push(wire[3..]);output.Poll(default);inbox.Pump();
                Check(inbox.Decoded==1&&inbox.Observed.Traffic.Single().Packet.CanId==example.CanId,driver+" split receive");
            }
            Check(fake.Config.Count==2 && fake.Config[0][13]==0 && fake.Config[1][13]==(driver=="Waveshare"?1:2) &&
                fake.Config[0][2]==(driver=="Waveshare"?0x02:0x12) && fake.Config[1][2]==0x12 &&
                fake.Config.All(bytes=>bytes.Length==20 && bytes[3]==3 && bytes[4]==2 &&
                    bytes[14]==1 && bytes[19]==bytes.Skip(2).Take(17).Sum(v=>(int)v)%256) &&
                fake.Aborted && fake.Closed && fake.Frames.Single().SequenceEqual(Encode(driver,extended)),driver+" normal and silent restore");
        }

        var canable=new Serial("CANable");
        using(var output=new FramedCanOutput(()=>canable))
        {
            var inbox=new OutputInbox(Target("CANable",2000));
            output.Observe(inbox);output.Open(inbox.Target,default);
            output.Send(fd,default);
            canable.Push(Encode("CANable",fd));output.Poll(default);inbox.Pump();
            Check(inbox.Decoded==1&&inbox.Observed.Traffic.Single().Packet.Flags==fd.Flags,"CANable FD response");
            canable.Reject=true;
            Expect<IOException>(()=>output.Send(example,default));
            Expect<InvalidOperationException>(()=>output.Send(example,default));
        }
        Check(canable.Commands=="C\rV\rS6\rY2\rM0\rA0\rO\rC\r" &&
            Encoding.ASCII.GetString(canable.Frames[0])=="B012345679000102030405060708090A0B\r" &&
            canable.Frames.Count==2 && canable.Closed,"CANable FD session and rejection");
        foreach(string firmware in new[]{"1.0 canable-fw\r","V1234\r"})
        {
            var fake=new Serial("CANable"){Version=firmware};
            using var output=new FramedCanOutput(()=>fake);
            Expect<IOException>(()=>output.Open(Target("CANable",5000),default));
            Check(fake.Commands=="C\rV\r" && fake.Closed && fake.Frames.Count==0,"CANable firmware gate");
        }

        var lawicel=new Serial("SLCAN");
        using(var output=new FramedCanOutput(()=>lawicel))
        {
            var inbox=new OutputInbox(Target("SLCAN"));
            output.Observe(inbox);output.Open(inbox.Target,default);
            output.Send(example,default);
            inbox.Pump();Check(inbox.Decoded==1&&inbox.Observed.Traffic.Single().Packet.CanId==0x123,"SLCAN frame before ack");
            lawicel.Reject=true;
            Expect<IOException>(()=>output.Send(example,default));
        }
        Check(lawicel.Commands=="C\rS6\rO\rC\r" &&
            Encoding.ASCII.GetString(lawicel.Frames[0])=="t12381122334455667788\r" && lawicel.Frames.Count==2,
            "LAWICEL handles auto-poll and rejection");

        var shortWrite=new Serial("SLCAN"){Partial=true};
        using(var output=new FramedCanOutput(()=>shortWrite))
        {
            output.Open(Target("SLCAN"),default);
            Expect<IOException>(()=>output.Send(example,default));
            Expect<InvalidOperationException>(()=>output.Send(example,default));
        }
        Check(shortWrite.Aborted && shortWrite.Closed && shortWrite.Frames.Count==1 &&
            shortWrite.Commands=="C\rS6\rO\r","Partial send aborted without retry or stray terminator");

        using var cancel=new CancellationTokenSource();
        var stopped=new Serial("SLCAN"){OnFrame=cancel.Cancel};
        using(var output=new FramedCanOutput(()=>stopped))
        {
            output.Open(Target("SLCAN"),default);
            Expect<OperationCanceledException>(()=>output.Send(example,cancel.Token));
            Expect<InvalidOperationException>(()=>output.Send(example,default));
        }
        Check(stopped.Aborted && stopped.Commands.EndsWith("C\r",StringComparison.Ordinal) &&
            stopped.Frames.Count==1 && stopped.Closed,"Stop while awaiting response");
        using var unopened=new FramedCanOutput(()=>throw new Exception("Unexpected connection"));
        Expect<OperationCanceledException>(()=>unopened.Open(Target("SLCAN"),cancel.Token));
    }

    static InputOptions Gateway(bool udp,bool supportsFd,int port)=>new("Bench","raw",
        supportsFd?WaveNetwork.FdDriver:WaveNetwork.Driver,WaveNetwork.Label(udp,supportsFd,"127.0.0.1",port.ToString()),0,0,
        new(new(250,true){DataKbps=supportsFd?5000:null},"raw"));

    static void Gateways()
    {
        using var udp=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        udp.Client.ReceiveTimeout=2000;
        int port=((IPEndPoint)udp.Client.LocalEndPoint!).Port;
        using(var output=new FramedCanOutput())
        {
            var inbox=new OutputInbox(Gateway(true,false,port));
            output.Observe(inbox);output.Open(inbox.Target,default);
            output.Send(remote,default);
            IPEndPoint peer=new(IPAddress.Any,0);
            Check(Convert.ToHexString(udp.Receive(ref peer))=="C8000000010000000000000000" &&
                IPAddress.IsLoopback(peer.Address),"UDP remote destination and single complete record");
            var response=Encode(WaveNetwork.Driver,example);
            udp.Send(response,response.Length,peer);
            Check(SpinWait.SpinUntil(()=>output.Poll(default),1000)&&inbox.Sequence==1,"Gateway response to same UDP endpoint");
            Expect<ArgumentException>(()=>output.Send(fd,default));
        }

        using var tcp=new TcpListener(IPAddress.Loopback,0);
        tcp.Start();
        using(var output=new FramedCanOutput())
        {
            var inbox=new OutputInbox(Gateway(false,true,((IPEndPoint)tcp.LocalEndpoint).Port));
            output.Observe(inbox);output.Open(inbox.Target,default);
            Check(tcp.Pending(),"No gateway TCP connection");
            using var peer=tcp.AcceptTcpClient();
            peer.ReceiveTimeout=2000;
            output.Send(example,default);
            output.Send(fd,default);
            byte[] records=new byte[82];
            peer.GetStream().ReadExactly(records);
            Check(Convert.ToHexString(records)=="08000001231122334455667788B901234567000102030405060708090A0B"+
                new string('0',104),"TCP classic and FD record boundaries");
            peer.GetStream().Write(records);
            Check(SpinWait.SpinUntil(()=>{output.Poll(default);return inbox.Sequence==2;},1500),"Gateway classic and FD replies");
            using var stop=new CancellationTokenSource();
            stop.Cancel();
            Expect<OperationCanceledException>(()=>output.Send(fd,stop.Token));
            Check(peer.Available==0,"No send after stop");
        }
    }

    internal static void Run()
    {
        Vectors();
        SerialTests();
        Gateways();
    }
}
