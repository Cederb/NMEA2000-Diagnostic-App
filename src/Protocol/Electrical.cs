using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using static Nmea.Diagnostics.VesselSystem;

namespace Nmea.Diagnostics;

public sealed class VeDirectDecoder : IMarineDecoder
{
    public DecodedPacket Decode(MarinePacket packet)
    {
        var bytes=packet.Data;
        if(bytes.Length is <15 or >4096 || !bytes.AsSpan().StartsWith("\r\n"u8) ||
            !bytes.AsSpan(0,bytes.Length-1).EndsWith("\r\nChecksum\t"u8) || bytes.Sum(b=>(int)b)%256!=0)
            return DecodedPacket.Reject("Invalid VE.Direct block or checksum");
        // The checksum byte may be binary, but embedded control bytes in TEXT fields
        // must never become part of a reading.
        var fields=new Dictionary<string,string>();
        foreach(string row in Encoding.ASCII.GetString(bytes,2,bytes.Length-3).Split("\r\n"))
        {
            var pair=row.Split('\t');
            if(pair.Length!=2 || pair[0].Length==0 || pair.Any(part=>part.Any(c=>c<' ' || c>'~')) ||
                !fields.TryAdd(pair[0],pair[1]))
                return DecodedPacket.Reject("Malformed VE.Direct fields");
        }
        var values=new List<MarineValue>();
        const string src="VE.Direct";
        foreach(var (key,text) in fields)
        {
            if(text is "---" or "") continue;
            (VesselSystem sys,string metric,string title,string unit,double scale) field=key switch
            {
                "V"=>(Batteries,"battery.voltage","Bank voltage","V",.001),
                "I"=>(Batteries,"battery.current","Bank current","A",.001),
                "P"=>(Batteries,"battery.power","Battery power","W",1),
                "SOC"=>(Batteries,"battery.soc","State of charge","%",.1),
                "TTG"=>(Batteries,"battery.timeRemaining","Time to go","h",1d/60),
                "T"=>(Batteries,"battery.temperature","Battery temperature","°C",1),
                "CE"=>(Batteries,"battery.consumed","Consumed charge","Ah",.001),
                "PPV"=>(Electrical,"solar.power","Solar production","W",1),
                "VPV"=>(Electrical,"solar.voltage","Panel voltage","V",.001),
                "IL"=>(Electrical,"load.current","Load current","A",.001),
                "H20"=>(Electrical,"solar.daily","Yield today","Wh",10),
                "AC_OUT_V"=>(Electrical,"inverter.voltage","Inverter output","V",.01),
                "AC_OUT_I"=>(Electrical,"inverter.current","Inverter current","A",.1),
                "AC_OUT_S"=>(Electrical,"inverter.apparent","Inverter output","VA",1),
                "CS"=>(Electrical,"charger.state","Operation state code","",1),
                "ERR"=>(Electrical,"charger.error","Error code","",1),
                "Alarm" or "LOAD" or "Relay" or "MODE"=>(Electrical,"vedirect."+key,key,"",0),
                _=>(Other,"","","",0)
            };
            if(field.sys==Other) continue;
            double? n=null;
            if(field.scale!=0)
            {
                if(!int.TryParse(text,NumberStyles.Integer,CultureInfo.InvariantCulture,out var number))
                    return DecodedPacket.Reject("Invalid VE.Direct "+key);
                if(key=="SOC" && number is <0 or >1000 || key is "TTG" or "V" or "VPV" && number<0)
                    return DecodedPacket.Reject("Out-of-range VE.Direct "+key);
                n=number*field.scale;
            }
            values.Add(MarineInput.Reading(packet,field.sys,src,field.metric,field.title,field.unit,n,n==null?text:null,
                $"VE.Direct TEXT · {key} {text}",key=="ERR" && n!=0 || key=="Alarm" && text=="ON"));
        }
        return new("VE.Direct",$"{values.Count} readings · checksum verified",values);
    }
}

public sealed record EnergyFlow(string Id,string Source,string Role,double? Watts,double InWh,double OutWh,
    double? Hours,DateTime Utc,string Detail);
public sealed class EnergyLedger
{
    sealed class Counter
    {
        public string Network="";
        public DateTime Time;
        public double? Watts;
        public double Positive,Negative;
        public int Polarity;
    }
    readonly Dictionary<string,Counter> counters=[];
    readonly Queue<EnergyFlow> history=[];
    public IEnumerable<EnergyFlow> History=>history.Reverse();
    public void Clear(){ counters.Clear();history.Clear(); }
    public void Break(string? network=null){foreach(var c in counters.Values)if(network==null || c.Network==network)c.Watts=null;}
    public EnergyFlow[] Update(IEnumerable<MarineValue> values,double? capacityAh,int sign)
    {
        if(sign is < -1 or >1 || capacityAh.HasValue && (!double.IsFinite(capacityAh.Value) || capacityAh<=0))
            throw new ArgumentException("Choose a valid polarity and a positive battery capacity.");
        List<EnergyFlow> result=[];
        var live=values.Where(v=>!v.Stale && !v.Tentative && v.Validity==FieldValidity.Valid && v.Utc!=default &&
            v.Value is double n && double.IsFinite(n));
        // NMEA PGN 127506 carries SOC and PGN 127508 carries volts and amps. Their
        // display names differ, but a shared NAME and bank instance link them.
        static string Bank(MarineValue v)=>v.Protocol=="nmea2000" && v.Instance!=null &&
            v.Pgn is 127506 or 127508 ? "DC bank" : v.Source;
        foreach(var g in live.Where(v=>v.System is Batteries or Electrical or Generators)
            .GroupBy(v=>(v.Network,v.Protocol,v.EquipmentId,v.Instance,Bank(v))))
        {
            MarineValue? Get(string key,string unit)=>g.Where(v=>v.Metric==key && v.Unit==unit).MaxBy(v=>v.Utc);
            var v=Get("battery.voltage","V");var a=Get("battery.current","A");
            if(v?.Value>0 && a!=null && Math.Abs((v.Utc-a.Utc).TotalSeconds)<=2 && Get("battery.power","W")==null)
                Add(a,"battery",v.Value.Value*a.Value!.Value,sign);
            foreach(var p in g.Where(v=>v.Unit=="W" && v.Metric.EndsWith(".power",StringComparison.Ordinal)))
                Add(p,p.Metric.Split('.')[0],p.Value!.Value,p.Metric=="battery.power"?sign:1);
            void Add(MarineValue p,string role,double watts,int polarity)
            {
                if(!double.IsFinite(watts)) return;
                if(polarity==0) polarity=p.Protocol=="jk-legacy"?-1:
                    p.Protocol is "vedirect" or "jk-v21" or "jbd" ? 1:0;
                string detail=role=="battery" ? polarity==0 ? "Set the bank current direction" :
                    "Positive charges · negative discharges" : "Reported power";
                if(role=="battery" && polarity==0)
                {
                    if(counters.TryGetValue(p.Id,out var prior)) prior.Watts=null;
                    result.Add(new(p.Id,p.Network+" · "+p.Source,role,null,0,0,null,p.Utc,detail));return;
                }
                watts*=polarity;
                if(!counters.TryGetValue(p.Id,out var c))
                {
                    if(counters.Count>=1024) return;
                    counters[p.Id]=c=new(){Network=p.Network};
                }
                if(c.Polarity!=polarity)
                {
                    c.Watts=null;
                    c.Polarity=polarity;
                    c.Positive=c.Negative=0;
                }
                double elapsed=(p.Utc-c.Time).TotalSeconds;
                if(elapsed<0)
                {
                    c.Positive=c.Negative=0;
                    c.Watts=null;
                }
                if(c.Watts is double old && elapsed is >0 and <=5)
                {
                    double hours=elapsed/3600;
                    if(old*watts<0)
                    {
                        double ratio=Math.Abs(old)/(Math.Abs(old)+Math.Abs(watts));
                        c.Positive+=Math.Max(0,old)*hours*ratio/2+Math.Max(0,watts)*hours*(1-ratio)/2;
                        c.Negative-=Math.Min(0,old)*hours*ratio/2+Math.Min(0,watts)*hours*(1-ratio)/2;
                    }
                    else if(old+watts>=0) c.Positive+=(old+watts)*hours/2;
                    else c.Negative-=(old+watts)*hours/2;
                }
                c.Time=p.Utc;c.Watts=watts;
                double? runtime=null;
                if(role=="battery" && watts<0)
                {
                    var remaining=Get("battery.timeRemaining","h");
                    var charge=Get("battery.soc","%");
                    if(remaining?.Value is double ttg && ttg>=0 && Math.Abs((remaining.Utc-p.Utc).TotalSeconds)<=5)
                    {runtime=ttg;detail+=" · reported runtime";}
                    else if(capacityAh>0 && charge?.Value is double soc && soc is >=0 and <=100 && v?.Value>0 &&
                        Math.Abs((charge.Utc-p.Utc).TotalSeconds)<=5 && Math.Abs((v.Utc-p.Utc).TotalSeconds)<=2)
                    {
                        double hours=capacityAh.Value*soc/100*v.Value.Value/-watts;
                        if(double.IsFinite(hours)){runtime=hours;detail+=" · estimated at present load";}
                    }
                }
                var item=new EnergyFlow(p.Id,p.Network+" · "+p.Source,role,watts,c.Positive,c.Negative,runtime,p.Utc,detail);
                result.Add(item);
                if(elapsed>0){history.Enqueue(item);if(history.Count>4096) history.Dequeue();}
            }
        }
        foreach(var key in counters.Keys.Except(result.Select(r=>r.Id)).ToArray()) counters[key].Watts=null;
        return result.ToArray();
    }
}
