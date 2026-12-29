using System;
using System.Collections.Generic;
using System.Linq;

namespace Nmea.Diagnostics;

internal sealed partial class AgentSession
{
    // Do not infer safety from a numeric type. Positions, vessel identities and arbitrary
    // extensions can all be numeric. Unknown quantities require separate consent.
    static readonly HashSet<string> allowed=new(("""
        engine.rpm engine.boost engine.trim engine.load engine.torque engine.coolantTemp engine.coolantPressure
        engine.coolantLevel engine.oilTemp engine.oilLevel engine.oilPressure engine.fuelPressure engine.fuelTemp
        engine.fuelRate engine.fuelUsed engine.hours engine.alternatorVoltage engine.checkEngine engine.overTemperature
        engine.lowOilPressure engine.faults engine.previousFaults shaft.rpm transmission.inputSpeed transmission.outputSpeed
        transmission.oilTemp transmission.oilPressure transmission.gear tank.level tank.capacity
        battery.voltage battery.current battery.temperature battery.soc battery.soh battery.remainingCapacity battery.power
        battery.timeRemaining battery.consumed battery.cellVoltage battery.minCell battery.maxCell battery.alarm
        generator.status generator.load generator.power electrical.voltage electrical.current electrical.power
        electrical.frequency electrical.keyswitchVoltage inverter.voltage inverter.current inverter.apparent inverter.power
        charger.current charger.voltage charger.temperature solar.current solar.maxPower solar.yield
        battery.cycles battery.capacity battery.auxVoltage battery.balanceCurrent battery.mosTemperature battery.ripple
        battery.chargeCurrentLimit battery.chargeVoltageLimit battery.dischargeCurrentLimit battery.dischargeVoltageLimit
        engine.crankcasePressure engine.exhaustTemp engine.turboOilTemp engine.throttle tank.temperature
        lls.frequency lls.level dfm.hours dfm.fault gill.u gill.v motor.current motor.voltage motor.power
        motor.pcbTemp motor.statorTemp motor.overTemp motor.overCurrent motor.emergencyStop motor.batteryLow
        motor.tempWarning motor.limited motor.timeout motor.stalled motor.error motor.errors
        solar.power solar.voltage solar.daily load.power load.current shore.power charger.state charger.error
        charger.power alternator.power switch.state steering.rudder navigation.heading navigation.magneticHeading
        navigation.sog navigation.cog navigation.satellites navigation.positionError time.utc depth.depth depth.offset
        speed.stw weather.waterTemp weather.temperature weather.pressure weather.humidity wind.speed wind.angle
        """).Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
    static readonly HashSet<string> units=["","°","deg","rad","°C","V","A","mV","W","Wh","Ah","VA","kn","m","kPa",
        "rpm","%","s","h","L","L/h","kW","Hz","flags","°/s","m/s","bar","Pa","kWh","counts"];
    bool Visible(MarineValue v)=>options.Private || allowed.Contains(v.Metric) && units.Contains(v.Unit);
    static string? Clip(string? s,int limit=140)=>s!=null && s.Length>limit?s[..limit]+"…":s;
    internal MarineValue? FindSignal(string? id)=>Run.Signals.FirstOrDefault(v=>Visible(v)&&Signal(v.Id)==id);
    Dictionary<string,MarineValue> Index()=>Run.Signals.GroupBy(v=>v.Id).ToDictionary(g=>g.Key,g=>g.Last());
    bool Within(AgentCall call,string network)=>call.Get("network") is not string filter || Network(network)==filter;
    static bool Match(AgentCall call,string value)=>call.Get("query") is not string query ||
        query.Split(' ',StringSplitOptions.RemoveEmptyEntries).All(word=>value.Contains(word,StringComparison.OrdinalIgnoreCase));
    AgentReply Paged<T>(AgentCall call,IEnumerable<T> rows,object? context=null)
    {
        int offset=call.Int("offset"),limit=call.Int("limit",12);
        var items=rows.Skip(offset).Take(limit+1).ToList();
        bool more=items.Count>limit;
        if(more)items.RemoveAt(limit);
        return Result(new{offset,items,returned=items.Count,hasMore=more,context,nextOffset=more?(int?)(offset+limit):null});
    }
    object Reading(MarineValue v)=>new
    {
        signal=Signal(v.Id),network=Network(v.Network),equipment=EquipmentRef(v),
        protocol=v.Protocol,system=v.System.ToString(),metric=Clip(v.Metric),unit=Clip(v.Unit,25),
        value=v.Value is double x && double.IsFinite(x)?(double?)x:null,validity=v.Validity.ToString(),
        v.Stale,v.Tentative,v.Alarm,v.AgeSeconds,v.Utc,v.Pgn,v.Spn,v.Instance,v.Sequence,
        frames=v.Frames.Take(32),reference=MarineDiagnostics.ComparisonKey(v).Reference,
        source=options.Private?Clip(v.Source):null,label=options.Private?Clip(v.Label):null,
        display=options.Private?Clip(v.Display):null
    };
    AgentReply Signals(AgentCall c)=>Paged(c,Run.Signals.Where(v=>Visible(v)&&Within(c,v.Network) &&
        (c.Get("signal") is not string id || Signal(v.Id)==id) &&
        (c.Get("equipment") is not string eq || EquipmentRef(v)==eq) &&
        (c.Get("protocol") is not string protocol || protocol==v.Protocol) &&
        (c.Get("metric") is not string metric || v.Metric.Equals(metric,StringComparison.OrdinalIgnoreCase)) &&
        (c.Int("pgn",-1)<0 || c.Int("pgn")==v.Pgn) && (c.Int("spn",-1)<0 || c.Int("spn")==v.Spn) &&
        (!c.Flag("staleOnly")||v.Stale) &&
        (!c.Flag("alertsOnly")||v.Alarm) && Match(c,$"{v.Metric} {v.Pgn} {v.Spn} {v.Protocol} {v.System} {v.Unit} "+
            (options.Private?v.Label+" "+v.Source:""))).Select(Reading));

    AgentReply History(AgentCall c)
    {
        var v=FindSignal(c.Get("signal"));
        if(v==null)return Missing();
        var samples=Samples(v);
        return Paged(c,samples.Select(x=>new{x.Utc,x.Sequence,x.Value,x.Unit}),Trend(v,samples));
    }

    static int? Pgn(MarinePacket p)=>p.Protocol is "nmea2000" or "j1939" or "ydraw" && p.CanId is uint id ?
        Header.Decode(id,p.Extended)?.Pgn:null;
    object PacketInfo(MarineWire w)=>new
    {
        network=Network(w.Packet.Network),w.Packet.Protocol,w.Packet.Sequence,w.Packet.Utc,
        pgn=Pgn(w.Packet),loss=w.Packet.Gap!=null,w.Rejected,bytes=w.Packet.Data.Length,
        w.Packet.ArrivalUtc,w.Packet.ModbusLatencyMs
    };
    AgentReply Traffic(AgentCall c)
    {
        bool Include(MarineWire w)=>(c.Get("protocol") is not string type || type==w.Packet.Protocol) &&
            (!c.Flag("rejectedOnly")||w.Rejected||w.Packet.Gap!=null) && (c.Int("pgn",-1)<0 || c.Int("pgn")==Pgn(w.Packet));
        var window=Run.Traffic.Where(w=>Within(c,w.Packet.Network));
        if(!c.Arguments.TryGetProperty("afterSequence",out var field))return Paged(c,window.Where(Include).Select(PacketInfo));
        var all=window.Reverse().ToArray();
        long after=field.GetInt64();
        long? oldest=all.FirstOrDefault()?.Packet.Sequence,latest=all.LastOrDefault()?.Packet.Sequence;
        if(latest.HasValue&&after>latest)return AgentReply.Error("cursor_ahead","The replay may have moved backwards. Restart afterSequence at zero.");
        int limit=c.Int("limit",12);
        var selected=all.Where(w=>w.Packet.Sequence>after && Include(w)).Take(limit+1).ToArray();
        bool more=selected.Length>limit;
        var items=selected.Take(limit).Select(PacketInfo).ToArray();
        // Advance over non-matching packets too so a quiet filter never polls the same block forever.
        long next=more?selected[limit-1].Packet.Sequence:latest??after;
        long previous=after;
        bool possibleGap=all.Length==0 && Run.Inputs.Any(i=>Within(c,i.Network)&&i.Count>0);
        foreach(var w in all)
        {
            var p=w.Packet;
            if(p.Sequence<=after||p.Sequence>next)continue;
            if(p.Sequence>previous+1||p.Gap!=null)possibleGap=true;
            previous=p.Sequence;
        }
        return Result(new{items,returned=items.Length,hasMore=more,oldestSequence=oldest,latestSequence=latest,
            nextSequence=next,possibleGap});
    }
    internal MarineWire? FindPacket(AgentCall c)=>Run.Traffic.FirstOrDefault(w=>
        Network(w.Packet.Network)==c.Get("network") && w.Packet.Sequence==c.Sequence);
    AgentReply Packet(AgentCall c)
    {
        var entry=FindPacket(c);
        if(entry==null)return Gone();
        var p=entry.Packet;
        return Result(new{network=Network(p.Network),p.Sequence,p.Utc,p.Protocol,pgn=Pgn(p),entry.Rejected,
            p.ArrivalUtc,p.ModbusLatencyMs,
            serialHint=options.Private && p.Protocol==SerialProfiles.Raw?SerialProfiles.Suggest(p.Data):null,
            ascii=options.Private && p.Protocol==SerialProfiles.Raw?Clip(SerialProfiles.Ascii(p.Data),600):null,
            loss=p.Gap!=null,bytes=p.Data.Length,rawHex=options.Private?Convert.ToHexString(p.Data):null,
            canId=options.Private?p.CanId:null,description=options.Private?Clip(entry.Detail,400):null});
    }
    object Gateway(GatewayPair link,Comparison result,MarineValue a,MarineValue b)=>new
    {
        original=Signal(link.Original),translated=Signal(link.Translated),unit=a.Unit,metric=Clip(a.Metric),link.Tolerance,link.MaxSkewSeconds,
        originalReading=Point(a),translatedReading=Point(b),
        result.State,result.Difference,result.SkewSeconds,result.Pairs,result.Correlation
    };
    AgentReply Gateways(AgentCall c)
    {
        var index=Index();
        // Missing endpoints are safe to describe by state alone. No concealed quantities or deltas.
        IEnumerable<object> Rows()
        {
            foreach(var p in Run.Diagnostics.Links)
            {
                if(c.Get("translated") is string target && target!=Signal(p.Translated))continue;
                if(!index.TryGetValue(p.Original,out var a)||!index.TryGetValue(p.Translated,out var b))
                {if(c.Get("network")==null&&c.Get("translated")==null)yield return new {state="Missing"};continue;}
                if(Visible(a)&&Visible(b)&&(Within(c,a.Network)||Within(c,b.Network)))yield return Gateway(p,Run.Diagnostics.Compare(p,index),a,b);
            }
        }
        return Paged(c,Rows());
    }
    AgentReply Energy(AgentCall c)
    {
        var index=Index();
        return Paged(c,Run.Flows.Where(f=>index.TryGetValue(f.Id,out var v)&&Visible(v)&&Within(c,v.Network)).Select(f=>new
        {
            signal=Signal(f.Id),network=Network(index[f.Id].Network),f.Role,f.Utc,f.Watts,f.InWh,f.OutWh,f.Hours,
            convention=f.Role=="battery"?"positive charges, negative discharges":"reported power",
            calculation=Clip(f.Detail),source=options.Private?Clip(f.Source):null
        }));
    }
    AgentReply Switches(AgentCall c)=>Paged(c,Run.Switches.Changes.Where(x=>Within(c,x.After.Network)&&
        Visible(x.After)&&Visible(x.Before)).Select(x=>new{before=Reading(x.Before),after=Reading(x.After)}));
    AgentReply Catalog(AgentCall c)=>Paged(c,Canboat.Entries.Where(e=>e.Source!="Custom" &&
        (c.Int("pgn",-1)<0 || c.Int("pgn")==e.Pgn) && Match(c,$"{e.Pgn} {e.Description} {e.Fields}")).Select(e=>
            new{e.Pgn,e.Description,e.Transport,e.Size,e.Status,e.Source,fields=Clip(e.Fields,600)}));
}
