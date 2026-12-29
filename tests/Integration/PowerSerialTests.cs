using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Nmea.Diagnostics;

internal static class PowerSerialTests
{
    static readonly DateTime Start=new(2026,1,1,0,0,0,DateTimeKind.Utc);
    static void Check(bool ok,string detail){if(!ok)throw new Exception(detail);}
    static byte[] Frame(string raw)=>raw[0] switch
    {
        '~'=>Encoding.ASCII.GetBytes(raw+"\r"),
        ':'=>Encoding.ASCII.GetBytes(raw+"\n"),
        _=>Convert.FromHexString(raw)
    };
    static MarinePacket Packet(string key,byte[] bytes,int index)=>
        new("Power",key,index,Start.AddMilliseconds(120*index),bytes);
    static DecodedPacket[] Read(string key,params string[] examples)
    {
        var frames=examples.Select(Frame).ToArray();
        var wire=frames.SelectMany(x=>x).ToArray();
        foreach(int size in new[]{1,3,7,wire.Length})
        {
            var framer=PowerSerial.Framer(key);
            List<byte[]> got=[];
            for(int i=0;i<wire.Length;i+=size)
                framer.Feed(wire.AsSpan(i,Math.Min(size,wire.Length-i)),got.Add,reason=>throw new Exception(key+" · "+reason));
            Check(got.Count==frames.Length && got.Zip(frames).All(pair=>pair.First.SequenceEqual(pair.Second)),key+" fragmented stream");
        }
        var reader=PowerSerial.Create(key);
        return frames.Select((bytes,i)=>
        {
            var message=JsonSerializer.Deserialize<MarinePacket>(JsonSerializer.Serialize(Packet(key,bytes,i+1)))!;
            var result=reader.Decode(message);
            Check(!result.Rejected,key+" · "+result.Summary);
            byte[] corrupt=bytes.ToArray();
            corrupt[^2]^=1;
            Check(PowerSerial.Create(key).Decode(message with {Data=corrupt}).Rejected,key+" accepted corrupt frame");
            return result;
        }).ToArray();
    }
    static void Expect(DecodedPacket p,string metric,double expected)
    {
        var reading=p.Signals.Single(x=>x.Metric==metric);
        Check(reading.Value is double actual && Math.Abs(actual-expected)<1e-6,metric+" expected "+expected+" got "+reading.Value);
    }
    internal static void Run()
    {
        const string req="~20014642E00201FD35";
        const string answer="~20014600B0320001040CE40CE80CED0CDA010BA5FFF6CD145DC002C3500028F277";
        var fields=Read("pylon485",req,answer,req,"~20014600F03E0001040CE40CE80CED0CDA010BA5FFF6CD14FFFF04FFFF002800C3500186A0EF7A",
            "~20014644E00201FD33","~20014600101E000102010201000000000000000000F7F5",
            "~20014692E00201FD30","~20014600B01401D672A41001F4FC18C0F942");
        Check(fields[0].Signals.Count==0 && fields[1].Signals.Count(v=>v.Metric=="battery.cellVoltage")==4,"Pylon cells");
        Expect(fields[1],"battery.current",-1);
        Expect(fields[1],"battery.soc",48);
        Expect(fields[3],"battery.soc",50);
        Expect(fields[3],"battery.remainingCapacity",50);
        Check(fields[5].Signals.Count(s=>s.Alarm)==2,"Pylon alarm layout");
        Expect(fields[7],"battery.chargeVoltageLimit",54.898);
        Check(Read("pylon485",answer).Single().Signals.Count==0,"Orphan Pylon response");
        var prior=PowerSerial.Create("pylon485");
        prior.Decode(Packet("pylon485",Frame(req),1));
        Check(prior.Decode(Packet("pylon485",Frame(answer),2) with {Utc=Start.AddSeconds(3)}).Signals.Count==0,"Stale Pylon request");

        var jk=Read("jkserial","4E5700130000000006030000000000006800000129",
            "4E57003D000000000600017906010CE4020CEE80001A81001E8200658314008480C8854B860287001389000000008A00028B0001C001000000006800000C94",
            "4E57003D000000000600017906010CE4020CEE80001A81001E820065831400842AF8854B860287001389000000008A00028B0001C000000000006800000C6D");
        Check(jk[0].Signals.Count==0 && jk[1].Signals.Count(x=>x.Alarm)==1,"JK read request and warning");
        Expect(jk[1],"battery.current",2);Expect(jk[1],"battery.voltage",51.2);
        Expect(jk[2],"battery.current",-10);Expect(jk[2],"battery.soc",75);

        var pb=Read("jkpb","010312900006C09D","01030C0000C80000006400FFFFFE0C5FC3",
            "010312000002C173","0103040CE40CE63DDE","010312A600016151","0103020048B872");
        Expect(pb[1],"battery.voltage",51.2);Expect(pb[1],"battery.current",-.5);
        Expect(pb[1],"battery.power",-25.6);Expect(pb[5],"battery.soc",72);
        Check(pb[3].Signals.Count==2 && pb[3].Signals.All(x=>x.Metric=="battery.cellVoltage" && x.Frames.SequenceEqual(new long[]{3,4})),"JK-PB byte offsets");
        Check(PowerSerial.Create("jkpb").Decode(Packet("jkpb",Frame("0103020048B872"),1)).Rejected,"Unmatched PB response");

        var ved=Read("vedirecthex",":78DED00D4",":78DED00D00400",":A8FED00F6FFDA",":7FF0F004C1DD7",":ABCED00102700006B",":88DED00D004FF");
        Check(ved[0].Signals.Count==0 && ved[5].Signals.Count==0,"VE.Direct request/SET produced a reading");
        Expect(ved[1],"battery.voltage",12.32);Expect(ved[2],"battery.current",-1);Expect(ved[3],"battery.soc",75);
        Expect(ved[4],"solar.power",100);
        foreach(string value in new[]{":78DED00FFD5",":A8FED01F6FFD9"})
            Check(PowerSerial.Create("vedirecthex").Decode(Packet("vedirecthex",Frame(value),1)).Rejected,"HEX returned error or wrong width");

        // Winmon calibration exchange followed by the DC and limit layout from the Victron MK2 guide.
        var mk=Read("vebusmk3","0F207F9A81790C510A00000000000088CF","05FF573604006B","08FF578E9C7F8F00006A",
            "05FF573605006A","08FF578E64808F0000A1","0F207F9A81790C510A00010014000088BA","0C4110090000003E00E803F4017C","04FF4C1000A1");
        Check(mk[0].Signals.All(v=>v.Unit=="counts"),"Uncalibrated VE.Bus presented as engineering units");
        Expect(mk[5],"battery.voltage",26.41);Expect(mk[5],"battery.current",-2.36);
        Expect(mk[6],"vebus.inputLimit",50);
        Check(mk[7].Signals.Single(x=>x.Label=="Inverter LED").Value==1,"Victron LED flags");
        var ac=Read("vebusmk3","05FF573600006F","08FF578E9C7F8F00006A","05FF573601006E","08FF578E9C7F8F00006A",
            "05FF573602006D","08FF578E9C7F8F00006A","05FF573603006C","08FF578E9C7F8F00006A",
            "05FF5736080067","08FF578E2F7C8F0000DA","0F2001018179083753490037532700C386").Last();
        Expect(ac,"electrical.voltage",213.03);Expect(ac,"inverter.current",.39);Expect(ac,"electrical.frequency",9770d/195);
        CompareReplay();

        foreach(var (profile,raw) in new[]{("vebusmk3","04FF4C1000A1"),("pylon485",req),("vedirecthex",":78DED00D00400"),
            ("jkserial","4E5700130000000006030000000000006800000129"),("jkpb","010312900006C09D")})
        {
            var split=PowerSerial.Framer(profile);
            byte[] good=Frame(raw);
            List<byte[]> got=[];List<string> gaps=[];
            split.Feed(good.AsSpan(0,2),got.Add,gaps.Add);
            split.Break(got.Add,gaps.Add);
            split.Feed(good,got.Add,gaps.Add);
            Check(gaps.Count==1 && got.Single().SequenceEqual(good),profile+" carried partial bytes across break");
        }

        var random=new Random(19);
        foreach(string key in PowerSerial.Keys)
        {
            var decoder=PowerSerial.Create(key);
            var framer=PowerSerial.Framer(key);
            for(int i=0;i<300;i++)
            {
                var junk=new byte[i];random.NextBytes(junk);
                decoder.Decode(Packet(key,junk,i+1));
                framer.Feed(junk,frame=>decoder.Decode(Packet(key,frame,i+1)),_=>{});
            }
            framer.Idle(_=>{},_=>{});
        }
    }
    static void CompareReplay()
    {
        List<MarinePacket> tape=[];
        for(int i=0;i<3;i++)
        {
            DateTime stamp=Start.AddSeconds(i);
            tape.Add(new("Bank","jkpb",i*2+1,stamp,Frame("010312900006C09D")));
            tape.Add(new("Bank","jkpb",i*2+2,stamp.AddMilliseconds(25),Frame("01030C0000C80000006400FFFFFE0C5FC3")));
            tape.Add(new("Victron","vedirecthex",i+1,stamp.AddMilliseconds(50),Frame(i==1?":78DED009C1424":":78DED000014C0")));
        }
        var cursor=new FleetReplay(tape.ToArray());
        var run=new MarineRun();
        cursor.Advance(run,Start.AddMilliseconds(100));
        string Id(string network)=>run.Signals.Single(x=>x.Network==network && x.Metric=="battery.voltage").Id;
        var link=new GatewayPair(Id("Bank"),Id("Victron"),.2,.25);
        run.Diagnostics.Link(link);
        Comparison Compare()=>run.Diagnostics.Compare(link,run.Signals.ToDictionary(x=>x.Id));
        Check(Compare().State=="Matched","Shared battery voltage metric");
        cursor.Advance(run,Start.AddSeconds(1.1));
        Check(Compare().State=="Disagreement","Missed battery voltage difference");
        cursor.Advance(run,cursor.End);
        Check(Compare().State=="Matched" && run.Inputs.All(x=>x.Rejected==0),"Battery gateway recovery");
        cursor.Advance(run,Start.AddSeconds(1.1));
        Check(Compare().State=="Disagreement","Battery evidence after rewind");
    }
}
