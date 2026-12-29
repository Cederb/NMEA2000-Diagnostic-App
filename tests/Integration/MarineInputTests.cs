using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

internal static class MarineInputTests
{
    static readonly DateTime Start=new(2026,1,1,0,0,0,DateTimeKind.Utc);
    static void Check(bool value,string message) {if(!value) throw new Exception(message);}
    static byte[] Sentence(string body)=>Encoding.ASCII.GetBytes((body.StartsWith("AI")?"!":"$")+body+"*"+SentenceDecoder.Checksum(body));
    static MarinePacket Frame(string body,int seconds=0,string network="Bridge")=>
        new(network,"nmea0183",1+seconds,Start.AddSeconds(seconds),Sentence(body));
    static double Number(DecodedPacket p,string metric)=>p.Signals.Single(s=>s.Metric==metric).Value!.Value;

    internal static void Run()
    {
        Sentences();Ais();Framing();
        Task.Run(Loopback).WaitAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
    }

    static void Sentences()
    {
        var reader=new SentenceDecoder();
        var reference=Frame("") with {Data="$GPRMC,123519,A,4807.038,N,01131.000,E,022.4,084.4,230394,003.1,W*6A\r\n"u8.ToArray()};
        var position=reader.Decode(reference);
        Check(Math.Abs(Number(position,"navigation.latitude")-48.1173)<1e-6 &&
            Math.Abs(Number(position,"navigation.longitude")-11.5166666667)<1e-6 &&
            Number(position,"navigation.sog")==22.4 && Number(position,"navigation.cog")==84.4 &&
            position.Signals.All(v=>v.Source=="GP"),"RMC hemispheres, units and talker");
        Check(reader.Decode(reference with {Data="$GPRMC,123519,A,4807.038,N,01131.000,E,022.4,084.4,230394,003.1,W*60"u8.ToArray()}).Rejected,
            "Bad checksum accepted");
        Check(Number(reader.Decode(Frame("IIMWV,30,R,18.52,K,A")),"wind.speed") is >9.999 and <10.001,"MWV km/h conversion");
        Check(Number(reader.Decode(Frame("PGRME,15.0,M,45.0,M,25.0,M")),"navigation.positionError")==25,"Proprietary Garmin error");
        Check(Number(reader.Decode(Frame("ERRPM,E,2,1850,0,A")),"engine.rpm")==1850,"Engine RPM");
        Check(Number(reader.Decode(Frame("IIHDM,12.5,M")),"navigation.magneticHeading")==12.5,"Magnetic heading reference");
        Check(reader.Decode(Frame("PABC,unknown")) is {Rejected:false,Signals.Count:0},"Unrecognized sentence must stay raw");
        foreach(string bad in new[]{"GPHDM,310,T","GPGLL,4404.14012,N,12118.85993,W,001037.00,V,A",
            "GPGLL,4404.14012,N,12118.85993,W,001037.00,A,N","GPGLL,4499.14,N,12118.85,W,001037.00,A,A",
            "GPGLL,4404.14,N,12118.85,W,241037.00,A,A","GPGGA,001037,4404.14,N,12118.85,W,0,10,1.1,1.0,M,,,,",
            "GPRMC,123519,V,4807.038,N,01131.000,E,022.4,084.4,230394,003.1,W",
            "IIMWV,10,R,5,M,V","IIMWV,10,R,5,X,A","IIDPT,-1,0","ERRPM,E,1,1850,0,V","IIRSA,12,V,,","GPVTG,11,T,22,M,99,N,23,K,N"})
            Check(reader.Decode(Frame(bad)) is {Rejected:true,Signals.Count:0},"Invalid sentence published values "+bad);
    }

    static void Ais()
    {
        var reader=new SentenceDecoder();
        foreach(var body in new[]{"AIVDM,1,1,,A,1>pmb0001uNdMDPR<746nh000000,0","AIVDO,1,1,,B,B>pmb000OGc7E88S1i1ed0000000,0"})
        {
            var p=reader.Decode(Frame(body));
            Check(Number(p,"ais.mmsi")==999123456 && Number(p,"ais.sog")==12.5 && Number(p,"ais.cog")==175.5 &&
                Number(p,"ais.longitude")==-18.25 && Number(p,"ais.latitude")==59.75,"AIS signed position or class B offset");
        }
        const string first="AIVDM,2,1,7,A,5>pmb00000000000001<D61@E=@00000000000000000000000,0";
        const string last="AIVDM,2,2,7,A,000000000000000000000,2";
        Check(reader.Decode(Frame(first)) is {Rejected:false,Signals.Count:0},"Premature AIS decode");
        Check(reader.Decode(Frame(last,1,"Other")).Rejected,"AIS fragments crossed networks");
        Check(reader.Decode(Frame(last.Replace(",A,",",B,"),1)).Rejected,"AIS fragments crossed channels");
        var name=reader.Decode(Frame(last,1)).Signals.Single(v=>v.Metric=="ais.name");
        Check(name.Text=="SEA TEST" && name.Frames.SequenceEqual([1L,2L]),"Multipart AIS name and evidence");
        Check(reader.Decode(Frame(last,2)).Rejected,"Orphan second fragment");
        reader.Decode(Frame(first));
        Check(reader.Decode(Frame(last,6)).Rejected,"Expired fragments merged");
        reader.Decode(Frame(first));
        Check(reader.Decode(Frame(first,1)).Rejected && reader.Decode(Frame(last,2)).Rejected,"Ambiguous group accepted");
        foreach(var bad in new[]{first[..^1]+"2",first.Replace(",7,",",X,"),first.Replace(",A,",",Z,"),
            "AIVDM,1,1,,A,12345,0","AIVDM,1,1,,B,1>pmb0001uNdMDPR<746nh000000,1"})
            Check(reader.Decode(Frame(bad)).Rejected,"Invalid AIS payload "+bad);
    }

    static void Framing()
    {
        var messages=new List<byte[]>();var gaps=new List<string>();
        var framer=new MarineFramer("nmea0183");
        var heading=Sentence("IIHDT,55.2,T");
        foreach(byte b in heading) framer.Feed([b],messages.Add,gaps.Add);
        Check(messages.Count==0,"Early serial emission");
        framer.Feed([13,10,..heading,10],messages.Add,gaps.Add);
        framer.Feed([..new byte[1200],10,..heading],messages.Add,gaps.Add);
        framer.DatagramEnd(messages.Add,gaps.Add);
        Check(messages.Count==3 && messages.All(b=>b.SequenceEqual(heading)) && gaps.Count==1,"Serial line split, resync or datagram boundary");
        var direct=new MarineFramer("vedirect");
        byte[] binary="\r\nV\t12500\r\nChecksum\t\n"u8.ToArray();
        direct.Feed(binary.AsSpan(0,binary.Length-1),messages.Add,gaps.Add);
        direct.Feed([10,..binary],messages.Add,gaps.Add);
        Check(messages.Count==5 && messages[3].SequenceEqual(binary) && messages[4].SequenceEqual(binary),"Binary checksum byte split");
        var wrong=new InputOptions("Wrong","nmea0183","TCP","127.0.0.1",10110,4800,Register:new(1,1,"battery.voltage",.1));
        try {wrong.Validate();throw new Exception("Unsolicited register read permitted on a passive input");}
        catch(ArgumentException){}
    }

    static async Task<MarinePacket> Next(MarineReceiver receiver,CancellationToken cancel)
    {
        while(true)
        {
            cancel.ThrowIfCancellationRequested();
            if(receiver.Read(out var p)) return p!;
            if(receiver.Finished)
            {
                if(receiver.Read(out p)) return p!;
                throw new Exception(receiver.Status);
            }
            await Task.Delay(5,cancel);
        }
    }

    static async Task Loopback()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var cancel=timeout.Token;
        using var server=new TcpListener(IPAddress.Loopback,0);
        server.Start();
        int port=((IPEndPoint)server.LocalEndpoint).Port;
        var options=new InputOptions("Bridge","nmea0183","TCP","127.0.0.1",port,4800);
        await using var tcp=new MarineReceiver(options);
        using var sender=await server.AcceptTcpClientAsync(cancel);
        var stream=sender.GetStream();
        var line=Sentence("IIHDT,222.5,T");
        await stream.WriteAsync(line.AsMemory(0,6),cancel);
        await stream.WriteAsync(line.AsMemory(6),cancel);
        await stream.WriteAsync("\r\n"u8.ToArray(),cancel);

        int udpPort;
        using(var binding=new UdpClient(new IPEndPoint(IPAddress.Loopback,0))) udpPort=((IPEndPoint)binding.Client.LocalEndPoint!).Port;
        await using var udp=new MarineReceiver(options with {Network="Depth",Transport="UDP",Port=udpPort});
        using var datagrams=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        while(udp.Status=="Opening") await Task.Delay(5,cancel);
        Check(!udp.Finished,udp.Status);
        await datagrams.SendAsync(Sentence("IIDPT,12.5,0.2"),new IPEndPoint(IPAddress.Loopback,udpPort),cancel);
        var a=await Next(tcp,cancel);var b=await Next(udp,cancel);
        var run=new MarineRun();
        run.Accept(a);run.Accept(b);run.Publish(DateTime.UtcNow);
        Check(run.Inputs.Length==2 && run.Signals.Any(s=>s.Network=="Depth" && s.Value==12.5) &&
            run.Signals.Any(s=>s.Network=="Bridge" && s.Value==222.5) && sender.Available==0,"Simultaneous passive TCP and UDP");
        string path=Path.Combine(Runner.OutputDirectory,"marine-"+Guid.NewGuid()+".jsonl");
        using(var recorder=new MarineWriter(path)){recorder.Append(a);recorder.Append(b);}
        var tape=MarineTape.Merge([MarineTape.Read(path,"test")],false);
        var replay=new FleetReplay(tape);
        var second=new MarineRun();
        replay.Advance(second,replay.End);
        Check(second.Signals.OrderBy(v=>v.Id).Select(v=>(v.Id,v.Value)).SequenceEqual(run.Signals.OrderBy(v=>v.Id).Select(v=>(v.Id,v.Value))),
            "Loopback recording lost identities or readings");
        sender.Close();
        var stopped=await Next(tcp,cancel);
        Check(stopped.Gap!=null,"Missing TCP disconnection observation");
        await datagrams.SendAsync(Sentence("IIDPT,15,0.2"),new IPEndPoint(IPAddress.Loopback,udpPort),cancel);
        Check((await Next(udp,cancel)).Sequence==2,"A stopped TCP input interrupted UDP");

        var meter=new MeterRegister(100,840,"battery.current",.01,true);
        await using var modbus=new MarineReceiver(options with {Network="DC",Protocol="modbus",Register=meter});
        using var device=await server.AcceptTcpClientAsync(cancel);
        var channel=device.GetStream();
        var request=new byte[12];
        await channel.ReadExactlyAsync(request,cancel);
        Check(request.SequenceEqual(new byte[]{0,1,0,0,0,6,100,3,3,72,0,1}),"Expected one FC03 read, unit 100, offset 840");
        await channel.WriteAsync(new byte[]{0,1,0,0,0,5,100},cancel);
        await channel.WriteAsync(new byte[]{3,2,0xff,0x9c},cancel);
        var meterPacket=await Next(modbus,cancel);
        var decoder=new ModbusMeter();
        Check(Number(decoder.Decode(meterPacket),"battery.current")==-1,"Signed and scaled Modbus response");
        foreach(int byteIndex in new[]{13,15,17,18,19,20})
        {
            byte[] wrong=meterPacket.Data.ToArray();wrong[byteIndex]^=1;
            Check(decoder.Decode(meterPacket with {Data=wrong}).Rejected,"Modbus accepted corrupt response byte "+byteIndex);
        }
        Check(decoder.Decode(meterPacket with {Data=meterPacket.Data[..^1]}).Rejected,"Modbus accepted partial response");

        // Deliberately leave one local reader unconsumed until the sender closes.
        await using var blocked=new MarineReceiver(options with {Network="Stalled"});
        using var burst=await server.AcceptTcpClientAsync(cancel);
        var bytes=Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat(Encoding.ASCII.GetString(line)+"\n",8300)));
        await burst.GetStream().WriteAsync(bytes,cancel);
        burst.Client.Shutdown(SocketShutdown.Send);
        while(!blocked.Finished) await Task.Delay(5,cancel);
        int delivered=0;MarinePacket? tail=null;
        while(blocked.Read(out var entry)) {delivered++;tail=entry;}
        Check(delivered==8193 && tail?.Gap?.Contains("backlog")==true,"Lost terminal overflow marker");
    }
}
