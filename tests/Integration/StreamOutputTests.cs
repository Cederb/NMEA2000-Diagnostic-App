using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

// Hardware-free. Every COM open uses a fake, every network destination is IPv4 loopback.
internal static class StreamOutputTests
{
    static readonly InputOptions Local=new("Bench",SerialProfiles.Raw,InputOptions.Usb485,"COM99",0,9600){LineFormat="8N1"};
    static readonly InputOptions Network=new("Bench",SerialProfiles.Raw,"TCP","127.0.0.1",1459,0);
    static readonly MeterRegister Meter=new(1,0,"battery.voltage",0.1);
    static readonly byte[] Request=Convert.FromHexString("010300000001840A");
    static readonly byte[] Response=Convert.FromHexString("0103020064B9AF");

    sealed class Fake : IStreamSerialOutput
    {
        public readonly List<byte> Sent=[];
        public readonly List<bool> Breaks=[];
        public readonly Queue<byte> Received=[];
        public bool Stalled,Aborted,Disposed,Partial;
        public Action<byte[]>? Respond;
        public (int Rate,string Format) Configured;
        public void Open(string port)=>Check(port==Local.Endpoint,"Wrong fake serial device");
        public void ConfigureRs485(int baud,string format)=>Configured=(baud,format);
        public ReceiveStatus Query()=>new(Math.Min(2,Received.Count));
        public int Read(byte[] buffer,int count)
        {
            for(int i=0;i<count;i++)buffer[i]=Received.Dequeue();
            return count;
        }
        public int Write(byte[] data)
        {
            Sent.AddRange(data);
            Respond?.Invoke(data);
            return data.Length-(Partial?1:0);
        }
        public void SetBreak(bool active)=>Breaks.Add(active);
        public int PendingBytes()=>Stalled?1:0;
        public void AbortWrite()=>Aborted=true;
        public void Dispose()=>Disposed=true;
    }

    static void Reject<T>(Action action) where T:Exception
    {
        try{action();}catch(T){return;}
        throw new Exception($"Expected {typeof(T).Name}");
    }

    internal static void Run()
    {
        Encoders();
        Workshop();
        FakeSerial();
        Modbus();
        Task.Run(Loopback).WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
    }

    static void Encoders()
    {
        var nmea=Local with {Transport=InputOptions.Usb422,Protocol="nmea0183"};
        const string heading="$GPHDT,123.4,T*31";
        var line=StreamOutput.Manual(nmea,"$GPHDT,123.4,T");
        Check(Encoding.ASCII.GetString(line.Data)==heading,"Heading XOR");
        Check(Encoding.ASCII.GetString(StreamOutput.Encode(nmea,line))==heading+"\r\n","Heading CRLF");
        Check(StreamOutput.Manual(nmea,heading+"\r\n").Data.SequenceEqual(line.Data),"Normalized line");
        foreach(string invalid in new[]{heading+"0","$GPHDT,123.4,T*00","$GPHDT,123.4,T\r\n$X","$GPHDT,°","$GP","no start"})
            Reject<FormatException>(()=>StreamOutput.Manual(nmea,invalid));
        Reject<FormatException>(()=>StreamOutput.Encode(nmea,line with {Data="$GPHDT,123.4,T"u8.ToArray()}));
        var raw=StreamOutput.Manual(Local,"01 FF\t00 0D0A");
        Check(Convert.ToHexString(StreamOutput.Encode(Local,raw))=="01FF000D0A","Raw bytes changed");
        Reject<InvalidDataException>(()=>StreamOutput.Encode(Local with {LineFormat="7O2"},raw));
        Reject<InvalidDataException>(()=>StreamOutput.Encode(Local,raw with {Gap="discard"}));
        Reject<InvalidDataException>(()=>StreamOutput.Encode(Local,line));
        Reject<InvalidDataException>(()=>StreamOutput.Encode(Local,raw with {Data=new byte[4097]}));
        Reject<FormatException>(()=>StreamOutput.Manual(Local,"0 f 3"));
        var ve=Local with {Protocol="vedirect"};
        byte[] text="\r\nV\t12590\r\nChecksum\t"u8.ToArray();
        byte[] block=[..text,unchecked((byte)-text.Sum(b=>(int)b))];
        var packet=StreamOutput.Manual(ve,Convert.ToHexString(block));
        Check(StreamOutput.Encode(ve,packet).SequenceEqual(block),"VE.Direct binary checksum");
        block[^1]^=1;
        Reject<InvalidDataException>(()=>StreamOutput.Encode(ve,packet with {Data=block}));

        var yacht=Network with {Protocol="ydraw",YachtModel=InputOptions.YachtModels[0]};
        var capture=SerialWorkshop.Create().First(p=>p.Protocol=="ydraw");
        var can=StreamOutput.ToCan(capture);
        const string formatted="09F80115 A0 7D E6 18 C0 05 FB D5\r\n";
        foreach(var p in new[]{capture,can,can with {Protocol="j1939"},OutputPlan.CanMessage(yacht,formatted)})
            Check(Encoding.ASCII.GetString(StreamOutput.Encode(yacht,p))==formatted,"Yacht RAW send format");
        var plan=OutputPlan.Build(yacht,[capture],filter:"pgn=129025",address:42);
        Check(Encoding.ASCII.GetString(StreamOutput.Encode(yacht,plan.Steps.Single().Packet))==formatted.Replace("0115","012A"),
            "Yacht RAW address override");
        Reject<InvalidDataException>(()=>StreamOutput.Encode(yacht,capture with {CanId=1}));
        Reject<InvalidDataException>(()=>StreamOutput.Encode(yacht,can with {Extended=false}));
        Reject<InvalidDataException>(()=>StreamOutput.Encode(yacht,can with {Flags=CanFrameFlags.Fd}));
        Reject<InvalidDataException>(()=>StreamOutput.Encode(yacht,can with {Data=[]}));
        Reject<InvalidDataException>(()=>StreamOutput.Encode(yacht,can with {RemoteDlc=4}));
        Reject<InvalidDataException>(()=>StreamOutput.Encode(yacht,capture with {Data="00:00:00.000 T 09F80115 AA"u8.ToArray()}));
        foreach(string host in new[]{"0.0.0.0","255.255.255.255","224.0.0.1","127.0.0.255","::"})
            Reject<ArgumentException>(()=>OutputPlan.Build(Network with {Transport="UDP",Endpoint=host},[raw]));
    }

    static void Workshop()
    {
        var sample=SerialWorkshop.Create();
        foreach(string key in SerialProfiles.Keys)
        {
            var target=Local with {Protocol=key,Transport=key is "vedirecthex" or "vebusmk3"?"Serial":InputOptions.Usb485,
                Baud=SerialProfiles.Baud(key),LineFormat=SerialProfiles.Format(key)};
            target.Validate();
            var frames=sample.Where(p=>p.Protocol==key).Take(5).ToArray();
            Check(frames.Length!=0 && StreamOutput.Supports(target),"Missing serial coverage for "+key);
            foreach(var p in frames)
            {
                var bytes=StreamOutput.Encode(target,p);
                byte[] expected=key is "gill" or "dfm"?[..p.Data,13,10]:p.Data;
                Check(bytes.SequenceEqual(expected),key+" changed");
                var copy=StreamOutput.Manual(target,Convert.ToHexString(bytes));
                Check(StreamOutput.Encode(target,copy).SequenceEqual(bytes),key+" editor round trip");
            }
            if(key is "dmx" or "rdm")
            {
                var fake=new Fake();
                using var output=new StreamOutput(()=>fake);
                output.Open(target,default);
                output.Send(frames[0],default);
                Check(fake.Breaks.SequenceEqual([true,false]) && fake.Sent.SequenceEqual(frames[0].Data),
                    "Expected BREAK followed by one lighting frame");
            }
        }
        var jk=Local with {Protocol="jkpb"};
        Reject<InvalidDataException>(()=>StreamOutput.Manual(jk,"010600000001480A"));
        Reject<InvalidDataException>(()=>StreamOutput.Manual(jk,"01030200640000"));
        var dmx=Local with {Protocol="dmx",Baud=250000,LineFormat="8N2"};
        Reject<InvalidDataException>(()=>StreamOutput.Manual(dmx,"CC 01"));
        Reject<InvalidDataException>(()=>StreamOutput.Manual(dmx,new string('0',1028)));
    }

    static void FakeSerial()
    {
        using(var unopened=new StreamOutput(()=>throw new Exception("Stop opened the port")))
            Reject<OperationCanceledException>(()=>unopened.Open(Local,new CancellationToken(true)));
        foreach(var transport in new[]{"Serial",InputOptions.Usb485,InputOptions.Usb422})
        {
            var target=Local with {Transport=transport,LineFormat="8O2"};
            var fake=new Fake();
            using(var output=new StreamOutput(()=>fake))
            {
                output.Open(target,default);
                var packet=StreamOutput.Manual(target,new string('A',2048));
                output.Send(packet,default);
                Check(fake.Configured==(9600,"8O2") && fake.Sent.SequenceEqual(packet.Data),"Split serial writes");
            }
            Check(fake.Disposed,"Fake serial handle leak");
        }
        var packet2=StreamOutput.Manual(Local,"5501");
        foreach(bool partial in new[]{true,false})
        {
            var fake=new Fake {Partial=partial,Stalled=!partial};
            using var output=new StreamOutput(()=>fake);
            output.Open(Local,default);
            using var stop=new CancellationTokenSource();
            if(partial)Reject<IOException>(()=>output.Send(packet2,stop.Token));
            else
            {
                fake.Respond=_=>stop.Cancel();
                Reject<OperationCanceledException>(()=>output.Send(packet2,stop.Token));
            }
            Check(fake.Aborted && fake.Disposed && fake.Sent.Count==2,"Stop must abort pending writes without retries");
        }
    }

    static void Modbus()
    {
        var serial=Local with {Protocol="modbus",Register=Meter with {SerialRtu=true}};
        var read=StreamOutput.ModbusReads(serial).Single();
        Check(StreamOutput.Encode(serial,read).SequenceEqual(Request),"FC03 RTU request");
        Reject<ArgumentException>(()=>StreamOutput.ModbusReads(serial with {Register=serial.Register! with {MonitorOnly=true}}));
        Reject<ArgumentException>(()=>StreamOutput.Manual(serial,Convert.ToHexString(Request)));
        foreach(var invalid in new[]{Response,Convert.FromHexString("010600000001480A"),Request.Concat(Response).ToArray(),
            ModbusMeter.Request(0,serial.Register! with {Address=1})})
            Reject<InvalidDataException>(()=>StreamOutput.Encode(serial,read with {Data=invalid}));
        var tcp=Network with {Protocol="modbus",Register=Meter};
        var tcpRead=StreamOutput.ModbusReads(tcp).Single();
        Reject<InvalidDataException>(()=>StreamOutput.Encode(tcp,tcpRead with {Data=Convert.FromHexString("000000000006010600000001")}));
        Reject<InvalidDataException>(()=>StreamOutput.Encode(tcp,tcpRead with {Data=ModbusMeter.Request(0,Meter with {Unit=2})}));
        var mapped=tcp with {Register=Meter with {Map=ModbusMap.Header+
            "\n1,1,1,BOOL,BE,relay.on,,1,0,\n1,2,2,BOOL,BE,switch.on,,1,0,\n1,3,200,U16,BE,tank.level,,1,0,\n1,4,0,U16,BE,battery.voltage,V,1,0,"}};
        Check(StreamOutput.ModbusReads(mapped).Select(p=>StreamOutput.Encode(mapped,p)[7]).SequenceEqual(new byte[]{1,2,3,4}),
            "All four supported read functions");
        var fake=new Fake();
        fake.Respond=bytes=>
        {
            foreach(var b in bytes.Concat(Response))fake.Received.Enqueue(b);
        };
        using(var output=new StreamOutput(()=>fake))
        {
            var inbox=new OutputInbox(serial);output.Observe(inbox);
            output.Open(serial,default);
            output.Send(read,default);
            inbox.Pump();Check(inbox.Observed.Signals.Any(s=>s.Metric=="battery.voltage"&&s.Value==10),"Modbus response was not decoded");
            Check(fake.Sent.SequenceEqual(Request) && fake.Received.Count==0,"Fragmented USB echo/reply");
        }
        var busy=new Fake();
        busy.Received.Enqueue(1);
        using(var output=new StreamOutput(()=>busy))
        {
            output.Open(serial,default);
            Reject<IOException>(()=>output.Send(read,default));
            Check(busy.Sent.Count==0,"Traffic present on RTU line");
        }
        var corrupt=new Fake();
        corrupt.Respond=_=>
        {
            foreach(var b in Response[..^1])corrupt.Received.Enqueue(b);
            corrupt.Received.Enqueue(0);
        };
        using(var output=new StreamOutput(()=>corrupt))
        {
            output.Open(serial,default);
            Reject<InvalidDataException>(()=>output.Send(read,default));
            Check(corrupt.Disposed && corrupt.Sent.SequenceEqual(Request),"Bad RTU reply should stop without retrying");
        }
    }

    static async Task Loopback()
    {
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var cancel=limit.Token;
        foreach(string model in InputOptions.YachtModels)
        {
            using var udp=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
            var target=Network with {Transport="UDP",Port=((IPEndPoint)udp.Client.LocalEndPoint!).Port,
                YachtModel=model,Protocol="ydraw"};
            using var output=new StreamOutput();
            output.Open(target,cancel);
            output.Send(OutputPlan.CanMessage(target,"19F51234 0001"),cancel);
            var result=await udp.ReceiveAsync(cancel);
            Check(Encoding.ASCII.GetString(result.Buffer)=="19F51234 00 01\r\n","One UDP datagram per Yacht frame");
        }
        foreach(string model in InputOptions.SerialServers)
        {
            using var listener=new TcpListener(IPAddress.Loopback,0);
            listener.Start();
            var target=Network with {SerialServer=model,Port=((IPEndPoint)listener.LocalEndpoint).Port,Protocol="nmea0183"};
            using var output=new StreamOutput();
            output.Open(target,cancel);
            using var peer=await listener.AcceptTcpClientAsync(cancel);
            output.Send(StreamOutput.Manual(target,"$GPHDT,123.4,T"),cancel);
            var expected="$GPHDT,123.4,T*31\r\n"u8.ToArray();
            byte[] data=new byte[expected.Length];
            await peer.GetStream().ReadExactlyAsync(data,cancel);
            Check(data.SequenceEqual(expected),"NMEA TCP line for "+model);
        }
        foreach(string variant in new[]{"rtu","tcp","wrong","cancel"})
        {
            bool rtu=variant=="rtu";
            using var listener=new TcpListener(IPAddress.Loopback,0);
            listener.Start();
            var target=Network with {Port=((IPEndPoint)listener.LocalEndpoint).Port,Protocol="modbus",
                Register=Meter with {RtuOverTcp=rtu}};
            using var output=new StreamOutput();
            output.Open(target,cancel);
            using var peer=await listener.AcceptTcpClientAsync(cancel);
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(cancel);
            var send=Task.Run(()=>output.Send(StreamOutput.ModbusReads(target).Single(),stop.Token));
            var expected=rtu?Request:Convert.FromHexString("000000000006010300000001");
            var buffer=new byte[expected.Length];
            await peer.GetStream().ReadExactlyAsync(buffer,cancel);
            Check(buffer.SequenceEqual(expected),"Modbus wire request");
            if(variant=="cancel")
            {
                stop.Cancel();
                try{await send;throw new Exception("Reply wait ignored stop");}catch(OperationCanceledException){}
                continue;
            }
            var reply=rtu?Response:Convert.FromHexString("0000000000050103020064");
            if(variant=="wrong")reply[1]=7;
            await peer.GetStream().WriteAsync(reply.AsMemory(0,2),cancel);
            await peer.GetStream().WriteAsync(reply.AsMemory(2),cancel);
            if(variant=="wrong")
            {
                try{await send;throw new Exception("Mismatched transaction accepted");}catch(InvalidDataException){}
            }
            else await send;
        }
    }
}
