using System;
using System.Collections.Generic;
using System.Linq;

namespace Nmea.Diagnostics;

internal static class MarineSerialTests
{
    static readonly DateTime Start=new(2026,1,1,0,0,0,DateTimeKind.Utc);
    static byte[] Hex(string bytes)=>Convert.FromHexString(bytes);
    static MarinePacket Packet(string key,byte[] b,int sequence=1)=>new("Serial",key,sequence,Start.AddMilliseconds(sequence*10),b);
    static DecodedPacket Decode(string key,byte[] data)=>MarineSerial.Create(key).Decode(Packet(key,data));
    static void Check(bool success,string error){if(!success)throw new Exception(error);}
    static void Reading(DecodedPacket p,string metric,double expected)
    {
        Check(!p.Rejected && p.Signals.Count(v=>v.Metric==metric && v.Value.HasValue && Math.Abs(v.Value.Value-expected)<1e-6)==1,
            $"{p.Kind} · {p.Summary} · {metric} ≠ {expected}");
    }
    static void Frames(string key,byte[] stream,params byte[][] expected)
    {
        for(int step=1;step<=stream.Length;step+=Math.Max(1,stream.Length-1))
        {
            var framer=MarineSerial.Framer(key);
            List<byte[]> received=[];
            void Fail(string reason)=>throw new Exception($"{key} framing · {reason}");
            for(int i=0;i<stream.Length;i+=step)
                framer.Feed(stream.AsSpan(i,Math.Min(stream.Length-i,step)),received.Add,Fail);
            framer.Idle(received.Add,Fail);
            Check(received.Count==expected.Length && received.Zip(expected).All(pair=>pair.First.SequenceEqual(pair.Second)),
                $"{key} framing · {step} byte reads · {received.Count} frames");
        }
    }

    static void Sample(string key,byte[] data)
    {
        Check(!Decode(key,data).Rejected,key+" valid packet rejected");
        Frames(key,[..data,..data],data,data);
        var broken=data.ToArray();
        broken[^2]^=1;
        Check(Decode(key,broken).Rejected,key+" corruption not rejected");
        for(int n=0;n<data.Length;n++)Check(Decode(key,data[..n]).Rejected,key+" accepted prefix "+n);
    }

    internal static void Run()
    {
        Wind();Engine();Propulsion();Fuel();Lighting();Robustness();
    }

    static void Wind()
    {
        byte[] polar="\u0002Q,229,002.74,M,00,\u000316"u8.ToArray();
        byte[] uv="\u0002Q,+001.59,-002.74,M,00,\u00033A"u8.ToArray();
        Sample("gill",polar);
        Frames("gill",[..polar,13,10,..uv,13,10],polar,uv);
        Reading(Decode("gill",polar),"wind.speed",2.74*3600/1852);
        Reading(Decode("gill",polar),"wind.angle",229);
        Reading(Decode("gill",uv),"gill.v",-2.74*3600/1852);
        Check(Decode("gill","\u0002Q,,,M,01,\u000331"u8.ToArray()).Signals.Single().Alarm,"Gill faulty reading");
        Check(Decode("gill","\u0002Q,,000.03,M,00,\u00032D"u8.ToArray()).Signals.All(s=>s.Metric!="wind.angle"),"Gill calm direction");
        var fast=Hex("FF050C01EF4141003D5141FED48D48007E34");
        Sample("fastnet",fast);
        var packet=Decode("fastnet",fast);
        Reading(packet,"speed.stw",6.1);
        Reading(packet,"wind.angle",330);
        Reading(packet,"battery.voltage",12.6);
        // H2000-style unseeded payload from Oppedijk's Fastnet example.
        var weather=Hex("FF051401E71D6100581C5101DF870600BEE8E8860600BEE8E8A8");
        Sample("fastnet",weather);
        Check(Decode("fastnet",weather).Signals.Any(v=>v.Metric=="weather.temperature" && Math.Abs(v.Value!.Value-8.8)<.001),"H2000 temperature");
        var h2000=Decode("fastnet",Hex("FF051001EB419102714F4100645541006AC241006460"));
        Reading(h2000,"speed.stw",6.25);
        Reading(h2000,"depth.depth",3.048);
        Check(h2000.Signals.Count(v=>v.Metric=="wind.speed")==2 &&
            h2000.Signals.Any(v=>v.Definition.EndsWith(" · Apparent") && v.Value==10*3600d/1852) &&
            h2000.Signals.Any(v=>v.Definition.EndsWith(" · True boat") && v.Value==10.6),"H2000 wind references");
        Check(Decode("fastnet",Hex("FF050301F841410028")).Rejected,"Fastnet partial channel");
    }

    static void Engine()
    {
        var engine=Hex("80BE401F6EB464646064B5");
        var electrical=Hex("80A80E015C78F70440E20100D7");
        Sample("j1587",engine);
        Frames("j1587",[..engine,..electrical,..engine],engine,electrical,engine);
        var packet=Decode("j1587",engine);
        Reading(packet,"engine.rpm",2000);
        Reading(packet,"engine.coolantTemp",148d*5/9);
        Reading(packet,"engine.oilPressure",345);
        Reading(packet,"tank.level",50);
        var second=Decode("j1587",electrical);
        Reading(second,"engine.hours",6172.8);
        Reading(second,"battery.voltage",13.5);
        var faults=Decode("j1587",Hex("80C20564A3036E61E0")).Signals.Single();
        Check(faults.Alarm && faults.Text!.Contains("Active PID 100 · FMI 3 · count 3") && faults.Text.Contains("Inactive PID 110"),"J1587 DTC status");
        Check(Decode("j1587",Hex("80C20264A3B5")).Rejected && Decode("j1587",Hex("80BE401F6EF5")).Rejected,"Truncated count or PID");
        Check(Decode("j1587",Hex("80FF6064BD")).Signals.Count==0,"Page 2 decoded as page 1");
    }

    static void Propulsion()
    {
        var display=Hex("AC2041E200000009C4007B01AE2CFED423254B0A28007D02580042005A222156AD");
        Sample("tqbus",display);
        var packet=Decode("tqbus",display);
        Reading(packet,"engine.rpm",-300);
        Reading(packet,"motor.power",428);
        Reading(packet,"battery.soc",75);
        Reading(packet,"battery.voltage",26);
        Reading(packet,"navigation.sog",6);
        Reading(packet,"battery.timeRemaining",1.5);
        Check(Decode("tqbus",Hex("AC20410000EAAD")).Rejected,"Incomplete TQ system state");
        var request=Hex("AC3003CFAD");
        var reply=Hex("AC000005DC025809C400F0012C015E1EAD");
        Frames("tqbus",[..request,..reply],request,reply);
        var decoder=MarineSerial.Create("tqbus");
        Check(decoder.Decode(Packet("tqbus",reply)).Signals.Count==0,"Unpaired TQ Bus reply");
        decoder.Decode(Packet("tqbus",request,2));
        var motor=decoder.Decode(Packet("tqbus",reply,3));
        Reading(motor,"engine.rpm",1500);
        Reading(motor,"motor.current",24);
        Check(motor.Signals.First().Frames.SequenceEqual(new long[]{2,3}),"TQ request evidence");
        decoder.Decode(Packet("tqbus",request,4));
        Check(decoder.Decode(Packet("tqbus",reply,6)).Signals.Count==0,"TQ pair bridged lost frame");
        decoder.Decode(Packet("tqbus",request,7));
        Check(decoder.Decode(Packet("tqbus",reply,8) with {Utc=Start.AddSeconds(1)}).Signals.Count==0,"TQ stale reply");
        decoder.Decode(Packet("tqbus",Hex("AC300173AD"),9));
        var status=decoder.Decode(Packet("tqbus",Hex("AC0000040102E6AD"),10));
        Check(status.Signals.Single(v=>v.Metric=="motor.timeout").Alarm,"TQ motor alarm");
    }

    static void Fuel()
    {
        var request=Hex("3101066C");
        var answer=Hex("3E0106FE00012C01B7");
        Sample("lls",answer);Sample("dfm",answer);
        Frames("lls",[..request,..answer],request,answer);
        var ack=Hex("3E030700D7");var periodic=Hex("3E03071401030506AD");
        Frames("lls",[..ack,..periodic],ack,periodic);
        Reading(Decode("lls",answer),"tank.temperature",-2);
        Reading(Decode("lls",answer),"lls.level",256);
        Reading(Decode("lls",periodic),"lls.level",769);
        Reading(Decode("dfm",answer),"engine.fuelRate",30);
        Check(Decode("dfm",answer).Signals.Single(v=>v.Metric=="engine.fuelRate").Tentative,"DFM order not flagged");
        Check(Decode("dfm",Hex("3E03067A0001000195")).Signals.Single().Alarm,"DFM interference not flagged");
        var extended=Hex("3E01230AC80001E803000000000000000000000000000000000000100E00000000000000000000000000000000000000000000C4");
        Sample("dfm",extended);
        Reading(Decode("dfm",extended),"dfm.hours",1);
        Reading(Decode("dfm",extended),"engine.fuelRate",10);
        byte[] text="Q=10000.250 B=60.5 t=20"u8.ToArray();
        Frames("dfm",[..text,13,10],text);
        Reading(Decode("dfm",text),"engine.fuelUsed",10000.25);
        Reading(Decode("lls","F=0AF9 t=FE N=03FF.0"u8.ToArray()),"tank.temperature",-2);
        Check(Decode("lls","F=1AF9 t=FE N=03FF.0"u8.ToArray()).Rejected,"Invalid LLS frequency");
    }

    static void Lighting()
    {
        var wire=MarineSerial.Framer("dmx");
        List<byte[]> messages=[];List<string> gaps=[];
        wire.Feed([0,5],messages.Add,gaps.Add);
        wire.Idle(messages.Add,gaps.Add);
        Check(messages.Count==0,"Silence is not a DMX BREAK");
        wire.Feed([0,10],messages.Add,gaps.Add);
        wire.Break(messages.Add,gaps.Add);
        var lights=Decode("dmx",messages.Single()).Signals;
        Check(lights.Count==3 && lights[2].Value==10 && lights[2].Instance==3,"DMX slot indexing");
        Check(Decode("dmx",new byte[513]).Signals.Count==512,"DMX universe");
        wire.Feed(new byte[514],messages.Add,gaps.Add);
        wire.Break(messages.Add,gaps.Add);
        Check(gaps.Count==1 && messages.Count==1,"Missing BREAK");
        var rdm=Hex("CC011A12340000000143210000000203000000002100F0020180032B");
        Sample("rdm",rdm);
        Reading(Decode("rdm",rdm),"rdm.address",384);
        Check(Decode("rdm",Hex("CC011A12340000000143210000000203000000003000F0020180033A")).Signals.Count==0,"RDM SET interpreted as status");
        Check(Decode("rdm",Hex("CC011A12340000000143210000000203020000002100F002000302AF")).Signals.Single().Alarm,"RDM NACK");
        Reading(Decode("rdm",Hex("CC012B123400000001432100000002030000000021006013010000050002000000080009010200080000020262")),"rdm.footprint",9);
        Reading(Decode("rdm",Hex("CC012112340000000143210000000203000000002102010901FFFDFFF90007000005C7")),"rdm.sensor",-3);
        Check(Decode("rdm",Hex("CC011C123400000001432100000002030000000021008204506F727403E5")).Signals.Single().Text=="Port","RDM fixture name");
    }

    static void Robustness()
    {
        var random=new Random(71);
        foreach(string key in MarineSerial.Keys)
        {
            var decoder=MarineSerial.Create(key);
            var wire=MarineSerial.Framer(key);
            Check(MarineSerial.Label(key).Length>1 && MarineSerial.Baud(key)>0 && MarineSerial.Format(key).Length==3,key+" metadata");
            void Frame(byte[] data)=>decoder.Decode(Packet(key,data));
            for(int i=0;i<90;i++)
            {
                var junk=new byte[i<64?i:random.Next(30,4097)];
                random.NextBytes(junk);
                Frame(junk);
                wire.Feed(junk,Frame,_=>{});
                wire.Break(Frame,_=>{});
            }
        }
    }
}
