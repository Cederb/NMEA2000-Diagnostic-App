using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using static Nmea.Diagnostics.VesselSystem;

namespace Nmea.Diagnostics;

public static partial class MarineSerial
{
    static int GillSize(ReadOnlySpan<byte> b,bool idle)
    {
        if(b[0] is 10 or 13)return -2;
        if(b[0]!=2 || b.Length>100 || b[1..].Contains((byte)2))return -1;
        int end=b.IndexOf((byte)3);
        return end>0 && b.Length>=end+3?end+3:0;
    }
    static DecodedPacket Gill(MarinePacket p)
    {
        var b=p.Data;
        if(b.Length is <11 or >100 || b[0]!=2 || b[^3]!=3 ||
            !byte.TryParse(Encoding.ASCII.GetString(b.AsSpan(^2)),NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out byte expected))
            return DecodedPacket.Reject("Invalid Gill envelope");
        byte check=0;
        foreach(byte c in b.AsSpan(1,b.Length-4))
        {
            if(c is <32 or >126)return DecodedPacket.Reject("Invalid Gill character");
            check^=c;
        }
        if(check!=expected)return DecodedPacket.Reject("Gill checksum mismatch");
        var fields=Encoding.ASCII.GetString(b,1,b.Length-4).Split(',',StringSplitOptions.TrimEntries);
        if(fields.Length!=6 || fields[^1]!="" || fields[0].Length!=1 || fields[0][0] is <'A' or >'Z' ||
            fields[4].Length!=2 || !byte.TryParse(fields[4],NumberStyles.None,CultureInfo.InvariantCulture,out byte status))
            return DecodedPacket.Reject("Expected Gill WindSonic polar or UV fields");

        string source="WindSonic "+fields[0];
        var values=new List<MarineValue>{MarineInput.Reading(p,Weather,source,"gill.status","Status","",status,
            status==0?"OK":"Sensor error "+fields[4],"Gill sensor status",alarm:status!=0)};
        // A sensor fault may ship with blanks or stale measurements. Publish the fault only.
        if(status!=0)return new("Gill ASCII",source+" · fault "+fields[4],values);
        double factor=fields[3] switch
        {
            "M"=>3600d/1852,"N"=>1,"K"=>1d/1.852,"P"=>1609.344/1852,"F"=>0.3048*60/1852,_=>0
        };
        static bool Number(string s,out double value)=>
            double.TryParse(s,NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out value) &&
            double.IsFinite(value) && Math.Abs(value)<=100000;
        static bool Signed(string s)=>s.Length!=0 && s[0] is '+' or '-';
        if(factor==0 || !Number(fields[2],out double second))return DecodedPacket.Reject("Invalid Gill speed or units");
        void Add(string key,string label,string unit,double value)=>
            values.Add(MarineInput.Reading(p,Weather,source,key,label,unit,value,definition:"Gill ASCII · sensor reference · "+fields[3]));
        double speed;
        if(Signed(fields[1]) || Signed(fields[2]))
        {
            if(!Signed(fields[1]) || !Signed(fields[2]) || !Number(fields[1],out double u))
                return DecodedPacket.Reject("Expected two signed Gill wind components");
            Add("gill.u","U wind","kn",u*factor);
            Add("gill.v","V wind","kn",second*factor);
            speed=Math.Sqrt(u*u+second*second)*factor;
        }
        else
        {
            speed=second*factor;
            if(fields[1]!="")
            {
                if(!Number(fields[1],out double angle) || angle is <0 or >360)return DecodedPacket.Reject("Invalid wind direction");
                Add("wind.angle","Sensor direction","°",angle);
            }
        }
        Add("wind.speed","Wind speed","kn",speed);
        return new("Gill ASCII",$"{source} · {speed:0.##} kn",values);
    }

    static int FastnetSize(ReadOnlySpan<byte> b,bool idle)
    {
        if(b.Length<5)return 0;
        if((Sum(b[..5])&255)!=0)return -1;
        int size=b[2]==0?5:b[2]+6;
        return b.Length>=size?size:0;
    }
    static DecodedPacket Fastnet(MarinePacket p)
    {
        var b=p.Data;
        if(b.Length<5 || FastnetSize(b,false)!=b.Length)
            return DecodedPacket.Reject("Fastnet length or checksum mismatch");
        // The H2000-style data sum and legacy Network seeded sum differ.
        // Both have a separate, zero-sum header.
        int seed=(-Sum(b.AsSpan(5)))&255;
        if(seed is not (0 or 0x56))return DecodedPacket.Reject("Fastnet payload checksum mismatch");
        string source=$"Fastnet {b[1]:X2}";
        if(b[3]!=1 || b[2]==0)return new("B&G Fastnet",$"{source} → {b[0]:X2} · command {b[3]:X2} · raw",[]);
        List<MarineValue> values=[];
        int last=b.Length-1;
        for(int i=5;i<last;)
        {
            if(last-i<2)return DecodedPacket.Reject("Truncated Fastnet channel");
            int channel=b[i],format=b[i+1],type=format&15;
            int width=type switch {1 or 2 or 8=>4,3=>5,4 or 6 or 11=>6,_=>0};
            if(width==0)return new("B&G Fastnet",$"{source} · unknown format 0x{format:X2} · raw remainder",values);
            if(last-i<width)return DecodedPacket.Reject("Truncated Fastnet value");
            if(type is 1 or 8)
            {
                int word=Big(b,i+2);
                double number=(type==1?(short)word:word)/Math.Pow(10,format>>6);
                number=channel switch
                {
                    0x1c or 0x1e=>(number-32)*5/9,
                    0x4f or 0x56=>number*3600/1852,
                    0xc2=>number*.3048,
                    0xc3=>number*1.8288,
                    _=>number
                };
                (VesselSystem system,string metric,string label,string unit) field=channel switch
                {
                    0x0b=>(Steering,"steering.rudder","Rudder angle","°"),
                    0x1c=>(Weather,"weather.temperature","Air temperature (F channel)","°C"),
                    0x1d=>(Weather,"weather.temperature","Air temperature","°C"),
                    0x1e=>(Weather,"weather.waterTemp","Sea temperature (F channel)","°C"),
                    0x1f=>(Weather,"weather.waterTemp","Sea temperature","°C"),
                    0x41=>(DepthSpeed,"speed.stw","Boat speed","kn"),
                    0x49=>(Navigation,"fastnet.heading","Heading · unknown reference","°"),
                    0x4d=>(Weather,"wind.speed","Apparent wind","kn"),
                    0x4f=>(Weather,"wind.speed","Apparent wind (m/s channel)","kn"),
                    0x50 when seed==0x56=>(Weather,"wind.speed","Apparent wind · Network","kn"),
                    0x51=>(Weather,"wind.angle","Apparent angle","°"),
                    0x55=>(Weather,"wind.speed","True wind","kn"),
                    0x56=>(Weather,"wind.speed","True wind (m/s channel)","kn"),
                    0x57 when seed==0x56=>(Weather,"wind.speed","Measured wind","kn"),
                    0x59=>(Weather,"wind.angle","True angle","°"),
                    0x64=>(DepthSpeed,"speed.average","Average speed","kn"),
                    0x7f=>(Navigation,"navigation.vmg","Velocity made good","kn"),
                    0x8d=>(Batteries,"battery.voltage","Battery voltage","V"),
                    0xc1=>(DepthSpeed,"depth.depth","Depth","m"),
                    0xc2=>(DepthSpeed,"depth.depth","Depth (feet channel)","m"),
                    0xc3=>(DepthSpeed,"depth.depth","Depth (fathoms channel)","m"),
                    0xcd=>(DepthSpeed,"speed.log","Stored log","NM"),
                    0xcf=>(DepthSpeed,"speed.trip","Trip log","NM"),
                    0xe9=>(Navigation,"navigation.cog","Course over ground","°"),
                    0xeb=>(Navigation,"navigation.sog","Speed over ground","kn"),
                    _=>(Other,$"fastnet.channel{channel:X2}",$"Channel {channel:X2}","")
                };
                if(field.metric=="wind.angle" && number is >=-180 and <0)number+=360;
                values.Add(MarineInput.Reading(p,field.system,source,field.metric,field.label,field.unit,number,
                    definition:$"Fastnet channel 0x{channel:X2} · format 0x{format:X2}"+
                        (channel switch {0x4d or 0x4f or 0x50 or 0x51=>" · Apparent",0x55 or 0x56 or 0x59=>" · True boat",_=>""})));
            }
            i+=width;
        }
        return new("B&G Fastnet",$"{source} · {values.Count} decoded channels",values);
    }
}
