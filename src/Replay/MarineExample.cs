using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace Nmea.Diagnostics;

public static class MarineExample
{
    static MarinePacket[] Embedded(string name,string network,CancellationToken cancel)
    {
        using var source=typeof(MarineExample).Assembly.GetManifestResourceStream("fleet."+name+".csv")
            ?? throw new InvalidDataException("Missing demo "+name);
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".csv");
        try
        {
            using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write)) source.CopyTo(file);
            return MarineTape.Read(path,network,cancel);
        }
        finally { File.Delete(path); }
    }

    public static MarinePacket[] Create(CancellationToken cancel=default)
    {
        var nav=Embedded("vessel-demo","Backbone",cancel);
        var engines=Embedded("j1939-engines","Engines",cancel);
        List<MarinePacket> legacy=[],battery=[],solar=[],panel=[];
        var utc=nav[0].Utc;
        for(int i=0;i<=30;i++)
        {
            string body=$"ERRPM,E,1,{(i==0?1250:1250+i*20)-(i is >=12 and <=20?200:0)},0,A";
            legacy.Add(new("Bridge","nmea0183",i*2+1,utc.AddSeconds(i),
                Encoding.ASCII.GetBytes("$"+body+"*"+SentenceDecoder.Checksum(body))));
            body="IIDPT,10.2,0.0";
            legacy.Add(new("Bridge","nmea0183",i*2+2,utc.AddSeconds(i),
                Encoding.ASCII.GetBytes("$"+body+"*"+SentenceDecoder.Checksum(body))));
            MarinePacket Block(string network,string rows)
            {
                var bytes=Encoding.ASCII.GetBytes("\r\n"+rows+"\r\nChecksum\t");
                byte check=0;
                foreach(byte b in bytes) check=unchecked((byte)(check-b));
                return new(network,"vedirect",i+1,utc.AddSeconds(i),[..bytes,check]);
            }
            battery.Add(Block("House",$"V\t{25500+i}\r\nI\t{(i<8?4500:-6700)}\r\nSOC\t780\r\nT\t22"));
            solar.Add(Block("Solar",$"PPV\t{210+i*3}\r\nVPV\t42100\r\nCS\t3\r\nH20\t186"));
            panel.Add(new("Panel","nmea2000",2*i+1,utc.AddSeconds(i),
                [0x27,0x99,3,0,0,(byte)(i/5%2),0,0]) {CanId=0x18ff034a});
            panel.Add(new("Panel","nmea2000",2*i+2,utc.AddSeconds(i),
                [1,(byte)(i/5%2),0,0,0,0,0,0]) {CanId=0x19f20d4a});
        }
        return MarineTape.Merge([nav,engines,legacy.ToArray(),battery.ToArray(),solar.ToArray(),panel.ToArray()],true);
    }
}
