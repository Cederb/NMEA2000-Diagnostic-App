using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using static Nmea.Diagnostics.VesselSystem;

namespace Nmea.Diagnostics;

public sealed class SentenceDecoder : IMarineDecoder
{
    sealed record Fragment(int Count,int Next,string Bits,DateTime Start,List<long> Frames);
    readonly Dictionary<string,Fragment> fragments=[];
    public static string Checksum(string body)
    {
        int xor=0;
        foreach(char c in body) xor^=c;
        return $"{xor:X2}";
    }
    public DecodedPacket Decode(MarinePacket packet)
    {
        if(packet.Data.Length>1024 || packet.Data.Any(b=>b>126 || b<32 && b!=13 && b!=10))
            return DecodedPacket.Reject("Invalid sentence length or characters");
        string line=Encoding.ASCII.GetString(packet.Data).TrimEnd('\r','\n');
        if(line.Length<9 || line[0] is not ('$' or '!') || line[^3]!='*' || line.IndexOf('*')!=line.Length-3 ||
            line.Contains('\r') || line.Contains('\n') ||
            !Checksum(line[1..^3]).Equals(line[^2..],StringComparison.OrdinalIgnoreCase))
            return DecodedPacket.Reject("Missing or invalid checksum");
        string[] f=line[1..^3].Split(',');
        if(f[0].Length<4 || !f[0].All(char.IsAsciiLetterOrDigit)) return DecodedPacket.Reject("Invalid talker");
        string type=f[0].StartsWith('P') ? f[0]:f[0][2..];
        string talker=f[0].StartsWith('P')?f[0][..4]:f[0][..2];
        string source=talker;
        int? instance=null;
        List<MarineValue> values=[];
        double Number(int n)
        {
            if(n>=f.Length || !double.TryParse(f[n],NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,out double v) || !double.IsFinite(v)) throw new FormatException("Invalid number");
            return v;
        }
        void Require(bool condition) { if(!condition) throw new FormatException("Invalid status, range or units"); }
        void Add(VesselSystem system,string metric,string label,double value,string unit)
        {
            Require(double.IsFinite(value));
            if(metric is "navigation.cog" or "wind.angle") Require(value is >=0 and <=360);
            if(metric is "navigation.sog" or "wind.speed" or "depth.depth") Require(value>=0);
            values.Add(MarineInput.Reading(packet,system,source,metric,label,unit,value,definition:line,instance:instance)
                with {Id=$"{type}:{source}:{instance}:{metric}"});
        }
        double Degrees(int n,bool lat)
        {
            double raw=Number(n),deg=Math.Floor(raw/100),minutes=raw-deg*100;
            string hemi=f[n+1];
            string whole=f[n].Split('.')[0];
            Require(whole.Length==(lat?4:5) && whole.All(char.IsAsciiDigit));
            Require(raw>=0 && minutes<60 && deg+minutes/60<=(lat?90:180) && (lat ? hemi is "N" or "S":hemi is "E" or "W"));
            return (deg+minutes/60)*(hemi is "S" or "W"?-1:1);
        }
        void Position(int n)
        {
            Add(Navigation,"navigation.latitude","Latitude",Degrees(n,true),"°");
            Add(Navigation,"navigation.longitude","Longitude",Degrees(n+2,false),"°");
        }
        void Heading(int n,string reference)
        {
            double a=Number(n);Require(a is >=0 and <=360);
            Add(Navigation,reference=="T"?"navigation.heading":"navigation.magneticHeading",
                reference=="T"?"True heading":"Magnetic heading",a,"°");
        }
        void Time(int n)
        {
            double t=Number(n),h=Math.Floor(t/10000),m=Math.Floor(t/100)%100,s=t%100;
            string whole=f[n].Split('.')[0];
            Require(whole.Length==6 && whole.All(char.IsAsciiDigit) && t>=0 && h<24 && m<60 && (s<60 || h==23 && m==59 && s<61));
            Add(Navigation,"time.utc","UTC seconds of day",h*3600+m*60+s,"s");
        }
        try
        {
            Require(line[0]=='$' || type is "VDM" or "VDO");
            switch(type)
            {
                case "VDM":case "VDO":
                    Require(line[0]=='!');
                    return AisReport(packet,f,line);
                case "RMC":
                    Require(f[2]=="A" && (f.Length<13||f[12]!="N"));Time(1);Position(3);
                    if(f[7]!="") Add(Navigation,"navigation.sog","Speed over ground",Number(7),"kn");
                    if(f[8]!="") Add(Navigation,"navigation.cog","Course over ground",Number(8),"°");break;
                case "GGA":
                    Require(f[6].Length==1 && f[6][0] is >= '1' and <= '8');Time(1);Position(2);
                    if(f[7]!="") Add(Navigation,"navigation.satellites","Satellites",Number(7),"");
                    if(f[9]!="" && f[10]=="M") Add(Navigation,"navigation.altitude","Altitude",Number(9),"m");break;
                case "GLL": Require(f[6]=="A" && (f.Length<8 || f[7]!="N"));Position(1);if(f[5]!="") Time(5);break;
                case "ZDA":Time(1);break;
                case "HDT":case "HDM":Require(f[2]==(type=="HDT"?"T":"M"));Heading(1,f[2]);break;
                case "HDG":Heading(1,"M");break;
                case "DPT":Add(DepthSpeed,"depth.depth","Depth",Number(1),"m");
                    if(f.Length>2 && f[2]!="") Add(DepthSpeed,"depth.offset","Offset",Number(2),"m");break;
                case "DBT":Require(f[4]=="M");Add(DepthSpeed,"depth.depth","Depth",Number(3),"m");break;
                case "VTG":
                    Require(f[2]=="T" && f[6]=="N" && (f.Length<10||f[9]!="N"));
                    Add(Navigation,"navigation.cog","Course over ground",Number(1),"°");
                    Add(Navigation,"navigation.sog","Speed over ground",Number(5),"kn");break;
                case "VHW":Require(f[6]=="N");Add(DepthSpeed,"speed.stw","Speed through water",Number(5),"kn");
                    if(f[1]!="" && f[2]=="T") Heading(1,"T");break;
                case "MWV":
                    Require(f[5]=="A" && f[2] is "R" or "T");
                    source+=f[2]=="R"?" · apparent":" · true";
                    Add(Weather,"wind.angle","Wind angle",Number(1),"°");
                    Add(Weather,"wind.speed","Wind speed",Number(3)*(f[4] switch{"N"=>1,"K"=>1/1.852,"M"=>3600d/1852,_=>double.NaN}),"kn");break;
                case "MTW":Require(f[2]=="C");Add(Weather,"weather.waterTemp","Water temperature",Number(1),"°C");break;
                case "RSA":Require(f[2]=="A");Add(Steering,"steering.rudder","Rudder",Number(1),"°");break;
                case "RPM":
                    Require(f[5]=="A" && f[1] is "E" or "S" &&
                        int.TryParse(f[2],NumberStyles.None,CultureInfo.InvariantCulture,out _));
                    instance=int.Parse(f[2],CultureInfo.InvariantCulture);source+=$" · {f[1]}{instance}";
                    Add(Propulsion,f[1]=="E"?"engine.rpm":"shaft.rpm","Speed",Number(3),"rpm");break;
                case "PGRME":
                    Require(f[2]=="M" && f[4]=="M" && f[6]=="M");
                    Add(Navigation,"navigation.horizontalError","Horizontal error",Number(1),"m");
                    Add(Navigation,"navigation.verticalError","Vertical error",Number(3),"m");
                    Add(Navigation,"navigation.positionError","Position error",Number(5),"m");break;
                default:return new(type,talker+" · checksum valid · raw only",[]);
            }
            return new(type,talker+" · "+string.Join(" · ",values.Select(v=>v.Display)),values);
        }
        catch(Exception ex) when(ex is IndexOutOfRangeException or FormatException or OverflowException)
        {return DecodedPacket.Reject(type+" · invalid or incomplete fields");}
    }

    DecodedPacket AisReport(MarinePacket p,string[] f,string line)
    {
        if(f.Length!=7 || f[1].Length!=1 || f[2].Length!=1 || f[6].Length!=1 ||
            !int.TryParse(f[1],out int count)||count is <1 or >9 ||
            !int.TryParse(f[2],out int part)||part<1||part>count || f[3].Length>1 || !f[3].All(char.IsAsciiDigit) ||
            f[4] is not ("" or "A" or "B" or "1" or "2") ||
            !int.TryParse(f[6],out int pad)||pad is <0 or >5 || part!=count && pad!=0 ||
            f[5].Length is 0 or >82 || f[5].Any(c=>c is <'0' or >'w' or >'W' and <'\x60'))
            return DecodedPacket.Reject("Invalid AIS fragment");
        string key=$"{p.Network}:{f[0]}:{f[3]}:{f[4]}";
        foreach(var old in fragments.Where(x=>p.Utc<x.Value.Start || (p.Utc-x.Value.Start).TotalSeconds>5).ToArray())
            fragments.Remove(old.Key);
        Fragment group;
        if(part==1)
        {
            // A second first fragment with the same sequence and channel is ambiguous.
            if(count>1 && fragments.Remove(key)) return DecodedPacket.Reject("Ambiguous AIS fragment group");
            if(fragments.Count>=64) fragments.Remove(fragments.Keys.First());
            group=new(count,1,"",p.Utc,[]);
        }
        else if(!fragments.Remove(key,out var prior) || prior.Count!=count || prior.Next!=part)
            return DecodedPacket.Reject("Missing or unordered AIS fragment");
        else group=prior;
        group.Frames.Add(p.Sequence);
        string payload=group.Bits+f[5];
        if(part<count)
        {
            fragments[key]=group with {Next=part+1,Bits=payload};
            return new("AIS",$"Fragment {part}/{count}",[]);
        }
        int size=payload.Length*6-pad;
        int Bits(int start,int length,bool signed=false)
        {
            if(start+length>size) throw new FormatException();
            int number=0;
            for(int i=start;i<start+length;i++)
            {
                int n=payload[i/6]-48;if(n>40) n-=8;
                number=(number<<1)|((n>>(5-i%6))&1);
            }
            return signed && number>=(1<<(length-1))?number-(1<<length):number;
        }
        int type=Bits(0,6),mmsi=Bits(8,30);
        if(type is 0 or >27 || mmsi is 0 or >999999999) return DecodedPacket.Reject("Invalid AIS type or MMSI");
        string source=$"{f[0]} · {mmsi:D9}";
        var values=new List<MarineValue>();
        void Add(string key,string label,double? n,string unit,string? text=null)=>
            values.Add(MarineInput.Reading(p,Ais,source,"ais."+key,label,unit,n,text,$"AIS type {type} · {line}") with
                {Frames=group.Frames.ToArray(),RawHex=Convert.ToHexString(Encoding.ASCII.GetBytes(payload))});
        Add("mmsi","MMSI",mmsi,"",mmsi.ToString("D9"));
        if(type is 1 or 2 or 3 or 18 or 19)
        {
            if(size<(type==19?312:168)) throw new FormatException();
            int d=type>=18?-4:0;
            int sog=Bits(50+d,10),cog=Bits(116+d,12);
            double lon=Bits(61+d,28,true)/600000d,lat=Bits(89+d,27,true)/600000d;
            if(Math.Abs(lon)<=180 && Math.Abs(lat)<=90)
            {Add("latitude","Latitude",lat,"°");Add("longitude","Longitude",lon,"°");}
            if(sog<1023) Add("sog","SOG",sog/10d,"kn");
            if(cog<3600) Add("cog","COG",cog/10d,"°");
        }
        if(type==5 || type==19 || type==24 && Bits(38,2)==0)
        {
            if(type==5 && size<424 || type==24 && size<160) throw new FormatException();
            int offset=type==5?112:type==19?143:40;
            var name=new StringBuilder();
            for(int i=0;i<20;i++)
            {
                int code=Bits(offset+i*6,6);if(code==0) break;
                name.Append((char)(code<32?code+64:code));
            }
            if(name.Length>0) Add("name","Name",null,"",name.ToString().Trim());
        }
        return new($"AIS {type}",source,values);
    }
}
