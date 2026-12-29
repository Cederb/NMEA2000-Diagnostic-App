using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using static Nmea.Diagnostics.VesselSystem;

namespace Nmea.Diagnostics;

/// <summary>Projects the current decoder snapshot only. Never combines reporters, fills a missing
/// reading with its last good value, or infers equipment position from instance numbers.</summary>
public static class MarineMeasurements
{
    static string? Name(string? hex)
    {
        if(hex?.StartsWith("0x",StringComparison.OrdinalIgnoreCase)==true) hex=hex[2..];
        return hex?.Length==16 && ulong.TryParse(hex,NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,
            out var name) && name is not (0 or ulong.MaxValue) ? name.ToString("X16") : null;
    }

    public static string NmeaId(int address,long epoch,string? nameHex) => Name(nameHex) is string name ?
        $"nmea2000:name:{name}" : FormattableString.Invariant($"nmea2000:sa:{address}:{epoch}");

    public static string J1939Id(EngineSource ecu) => Name(ecu.NameHex) is string name ?
        $"j1939:name:{name}" : FormattableString.Invariant($"j1939:sa:{ecu.Address}");

    public static string BatteryId(string protocol,string device) => $"{protocol}:{device}";

    public static IReadOnlyList<MarineValue> Project(AnalysisSnapshot data,string protocol)
    {
        List<MarineValue> result=[];
        if(protocol=="nmea2000" && data.Can==null) Nmea(data,result);
        else if(data.Can is CanSnapshot can && CanProfiles.Find(protocol)!=CanProfiles.Raw)
            Can(data,can,protocol,result);
        return result;
    }

    // Conversions have positive slopes, so current and historical limits use exactly the same transform.
    readonly record struct Scale(string Unit,double Factor=1,double Offset=0)
    {
        public double? Convert(double? value) => value*Factor+Offset;
    }

    static Scale Normalize(string unit,string metric) => unit switch
    {
        "rad" => new("°",180/Math.PI),
        "deg" => new("°"),
        "rad/s" => new("°/s",180/Math.PI),
        "m/s" when metric is "navigation.sog" or "speed.stw" or "wind.speed" or "ais.sog" => new("kn",3600d/1852),
        "s" when metric=="engine.hours" => new("h",1d/3600),
        "Pa" => new("kPa",0.001),
        "K" => new("°C",1,-273.15),
        "V" when metric is "battery.cellVoltage" or "battery.minCell" or "battery.maxCell" => new("mV",1000),
        _ => new(unit)
    };

    static void Nmea(AnalysisSnapshot data,List<MarineValue> result)
    {
        var sources=data.Sources.ToDictionary(s=>(s.Source,s.Epoch));
        var models=data.Devices.Where(d=>d.Address!=null && !string.IsNullOrWhiteSpace(d.Model))
            .ToDictionary(d=>(d.Address!.Value,d.Epoch),d=>d.Model);
        var streams=data.Streams.ToDictionary(s=>s.Key);
        var gap=data.Events.FirstOrDefault(e=>e.IsGap);
        HashSet<StreamKey>? ambiguousChannels=null;
        foreach(var m in data.Measurements)
        {
            var key=m.Key;
            var field=m.Field;
            var refText=key.Reference;
            if(field.Key is "Instance" or "Manufacturer Code" or "Industry Code" or "Reserved" or "Spare"
                || field.Key.EndsWith(" (hex)",StringComparison.Ordinal)) continue;
            var vendor=MarineVendor.Select(key.Reference,field.Key,out bool tentative);
            if((vendor??NmeaSystem(key,field.Key)) is not VesselSystem system) continue;

            // AC input/output lines are repeated groups. Preserve the line in the label and Id.
            string component=field.Key;
            if(key.Pgn is 127503 or 127504 && component.IndexOf("] ",StringComparison.Ordinal) is >=0 and int end)
                component=component[(end+2)..];
            string metric=NmeaMetric(key.Pgn,component,system) ?? $"nmea2000.{key.Pgn}.{field.Key}";
            if(vendor==Switching) metric=field.Key=="Switch Status"?"switch.state":"switch."+field.Key;
            if(vendor==Propulsion && field.Key=="Engine Speed") metric="engine.rpm";
            if(vendor==Steering && field.Key=="Heading True") metric="navigation.heading";
            if(vendor==Steering && field.Key=="Heading Magnetic") metric="navigation.magneticHeading";
            if(system==Switching && refText.StartsWith("Victron · Report · 0xDF07",StringComparison.Ordinal))
            {
                // A reported channel type is needed to tell an output state from an input fault.
                if(field.Key.StartsWith("Unused input bit ",StringComparison.Ordinal)) continue;
                ambiguousChannels??=data.Measurements.Where(m=>m.Field.Key=="Output state / input fault")
                    .Select(m=>m.Key).ToHashSet();
                if(ambiguousChannels.Contains(key)) tentative=true;
                else if(field.Key=="Output state") metric="switch.state";
            }
            var scale=Normalize(field.Unit,metric);
            var reporter=sources.GetValueOrDefault((key.Source,key.Epoch));
            string equipment=NmeaId(key.Source,key.Epoch,reporter?.NameHex);
            // Length protects signal identity even for free-form references containing punctuation.
            string signal=FormattableString.Invariant($"{key.Pgn}:{key.Destination}:{key.Instance}:{refText.Length}:{refText}:{field.Key}");
            string id=FormattableString.Invariant($"{equipment}:{key.Source}:{key.Epoch}:{signal}");
            string limitId=equipment.StartsWith("nmea2000:name:",StringComparison.Ordinal) ? $"{equipment}:{signal}" : id;
            string source=$"SA 0x{key.Source:X2}";
            if(models.TryGetValue((key.Source,key.Epoch),out string? model))
                source=(model.Length>28 ? model[..27]+"…" : model)+" · "+source;
            if(key.Instance is int n) source+=$" · #{n}";
            string context=Context(key,field);
            if(context.Length!=0) source+=" · "+context;
            bool stale=m.AgeMs>=data.InactiveAfterMs ||
                streams.GetValueOrDefault(key)?.MissingAfterMs is >0 and double limit && m.AgeMs>=limit ||
                gap!=null && (gap.Sequence.HasValue ? m.Sequence<=gap.Sequence : m.Utc<=gap.Utc);
            bool valid=field.Validity==FieldValidity.Valid;
            string? text=valid ? field.Meaning : null;
            if(valid && field.Unit=="flags" && field.BitLength==1) text=field.Value==1 ? "Active" : "Clear";
            string label=metric=="switch.state" && field.Key.StartsWith("Indicator",StringComparison.Ordinal)
                ? "Channel "+field.Key["Indicator".Length..] : field.Key;
            result.Add(new(id,system,metric,label,equipment,source,"nmea2000",scale.Unit,
                valid ? scale.Convert(field.Value) : null,text,scale.Convert(m.Minimum),scale.Convert(m.Maximum),
                m.AgeMs/1000,stale,field.Validity,valid && !stale && NmeaAlarm(key,field),m.Utc,m.Sequence)
            {
                Address=key.Source,Instance=key.Instance,Pgn=key.Pgn,RawHex=m.RawHex,Frames=m.FrameSequences,
                LimitId=field.Unit is "" or "flags" || field.IsText || field.Meaning!=null ? "" : limitId,
                Tentative=tentative || key.Pgn is 127500 or 130330 or >=130561 and <=130566 ||
                    refText.StartsWith("Experimental · ",StringComparison.Ordinal) || refText.StartsWith("Custom · ",StringComparison.Ordinal),
                Definition=$"PGN {key.Pgn} · {field.Key} · bit {field.BitOffset}, {field.BitLength} bits"+
                    (field.Signed ? " signed" : "")+(field.Unit.Length>0 ? " · "+field.Unit : "")+
                    (refText.Length>0 ? " · "+refText : "")
            });
        }
    }

    static bool NmeaAlarm(StreamKey key,FieldValue field) => (key.Pgn,field.Key) switch
    {
        (127489,"Check engine" or "Low oil pressure" or "Over temperature") => field.Raw==1,
        // The three flags above have their own rows. Other explicit warnings in the
        // CANboat status tables coexist with ordinary indications (preheat, sail drive).
        (127489,"Status 1") => (field.Raw & 0x9978)!=0, // low levels/pressure/voltage, water in fuel, boost, rev limit, stop
        (127489,"Status 2") => (field.Raw & 0x13)!=0, // warning levels 1/2 or engine communication error
        (127493,"Discrete Status 1") => (field.Raw & 0x0F)!=0,
        (127750,_) => field.Meaning is "Warning" or "Error",
        (61184 or 126720,_) when key.Reference.StartsWith("Victron · Report · 0x0370",StringComparison.Ordinal) =>
            field.Raw==1 && (field.Key.EndsWith(" alarm",StringComparison.Ordinal) ||
                field.Key.EndsWith(" warning",StringComparison.Ordinal)),
        _ => false
    };

    static string Context(StreamKey key,FieldValue field)
    {
        string reference=key.Reference;
        if(reference.StartsWith("Victron · ",StringComparison.Ordinal))
            return "Victron · "+(field.DisplayContext??reference);
        string? table=key.Pgn switch { 127505=>"TANK_TYPE",130312=>"TEMPERATURE_SOURCE",130314=>"PRESSURE_SOURCE",_=>null };
        if(table!=null && ulong.TryParse(reference.AsSpan(reference.LastIndexOf(' ')+1),out var code))
            return Canboat.Lookup(table,code)??reference;
        if(key.Pgn is >=65001 and <=65030) return AcContext(key.Pgn);
        if(key.Pgn is >=127744 and <=127749) return "Phase "+(char)('A'+(key.Pgn-127744)%3);
        return reference;
    }

    // Both CANboat catalogs use this AC series. Keep phase/average/total and
    // line-to-line versus line-to-neutral quantities distinct on polyphase systems.
    static string AcContext(int pgn)
    {
        string group=pgn switch { <=65004=>"Bus 1", <=65017=>"Utility", _=>"Generator" };
        string part=pgn switch
        {
            65001 or 65006 or 65007 or 65008 or 65019 or 65020 or 65021 => "phase C",
            65002 or 65009 or 65010 or 65011 or 65022 or 65023 or 65024 => "phase B",
            65003 or 65012 or 65013 or 65014 or 65025 or 65026 or 65027 => "phase A",
            65004 or 65017 or 65030 => "average",
            _ => "total"
        };
        return group+" "+part;
    }

    static string? AcMetric(int pgn,string field)
    {
        string? kind=field switch
        {
            "Real Power" => "power",
            "Reactive Power" => "reactivePower",
            "Apparent Power" => "apparentPower",
            "Power factor" => "powerFactor",
            "Power Factor Lagging" => "lagging",
            "Line-Neutral AC RMS Voltage" => "voltage",
            "Line-Line AC RMS Voltage" => "lineVoltage",
            "AC Frequency" => "frequency",
            "AC RMS Current" => "current",
            "Total Energy Import" => "energyImport",
            "Total Energy Export" => "energyExport",
            _ => null
        };
        return kind==null ? null : (pgn>=65018 ? "generator." : "electrical.")+kind;
    }

    static VesselSystem? NmeaSystem(StreamKey key,string field) => key.Pgn switch
    {
        61184 or 126720 => VictronSystem(key.Reference,field),
        >=65001 and <=65017 => Electrical,
        >=65018 and <=65030 => Generators,
        127488 or 127489 or 127490 or 127494 or 127496 or 127497 or 127498 or 128002 => Propulsion,
        127493 => Transmission,
        127503 or 127504 or 127509 or 127511 or >=127744 and <=127751 => Electrical,
        127506 => key.Reference=="DC Type Battery" ? Batteries : Electrical,
        127491 or 127495 or 127507 or 127508 or 127510 or 127513 or 128003 => Batteries,
        127505 => Tanks,
        127512 or 127514 => Generators,
        127237 or 127245 or >=128006 and <=128008 => Steering,
        127501 => Switching,
        127500 when field is "State" or "Status" => Switching,
        130330 when field is not ("Default Settings/Command" or "Identify Device") => Switching,
        >=130561 and <=130566 when field!="Control" => Switching,
        128259 when field=="Speed over ground" => Navigation,
        128259 or 128267 or 128275 or 130578 => DepthSpeed,
        >=129038 and <=129041 or >=129792 and <=129798 or >=129800 and <=129807 or >=129809 and <=129816 => Ais,
        127250 or 127251 or 127252 or 127257 or 127258 or 128000 or 128001 or 129025 or 129026 or
            129029 or 129033 or 129539 or >=129283 and <=129285 or 130577 => Navigation,
        130306 or >=130310 and <=130314 or 130316 or >=130320 and <=130329 => Weather,
        _ => null
    };

    static VesselSystem? VictronSystem(string reference,string field)
    {
        // A directed write and a broadcast report can have identical bodies. Only show reports.
        const string prefix="Victron · Report · 0x";
        if(!reference.StartsWith(prefix,StringComparison.Ordinal) || reference.Length<prefix.Length+4 ||
            !int.TryParse(reference.AsSpan(prefix.Length,4),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out int id)
            || field is "Register Id" or "Battery" or "Cell" or "Channel") return null;
        return id switch
        {
            >=0x0370 and <=0x0384 or 0x0FFF or 0xEEFF => Batteries,
            0xDF01 or 0xDF02 or 0xDF06 or 0xDF07 or 0xDF09 or 0xDF0E or 0xDF0F or 0xDF10 => Switching,
            0x0201 or 0x0204 or 0xEDDB or 0xEDDA or 0xEDB3 => Electrical,
            _ => null
        };
    }

    static string? NmeaMetric(int pgn,string field,VesselSystem system) => (pgn,field) switch
    {
        (>=65001 and <=65030,_) => AcMetric(pgn,field),
        (127488,"Engine speed") => "engine.rpm",
        (127488,"Boost pressure") => "engine.boost",
        (127488,"Trim") => "engine.trim",
        (127489,"Load") => "engine.load",
        (127489,"Torque") => "engine.torque",
        (127489,"Oil pressure") => "engine.oilPressure",
        (127489,"Oil temperature") => "engine.oilTemp",
        (127489,"Coolant temperature") => "engine.coolantTemp",
        (127489,"Coolant pressure") => "engine.coolantPressure",
        (127489,"Alternator voltage") => "engine.alternatorVoltage",
        (127489,"Fuel rate") => "engine.fuelRate",
        (127489,"Fuel pressure") => "engine.fuelPressure",
        (127489,"Run time") => "engine.hours",
        (127489,"Check engine") => "engine.checkEngine",
        (127489,"Over temperature") => "engine.overTemperature",
        (127489,"Low oil pressure") => "engine.lowOilPressure",
        (127493,"Transmission Gear") => "transmission.gear",
        (127493,"Oil pressure") => "transmission.oilPressure",
        (127493,"Oil temperature") => "transmission.oilTemp",
        (127505,"Level") => "tank.level",
        (127505,"Capacity") => "tank.capacity",
        (127508,"Voltage") or (128003,"Battery Voltage") => "battery.voltage",
        (127508,"Current") or (128003,"Battery Current") => "battery.current",
        (127508,"Temperature") => "battery.temperature",
        (127491 or 127506 or 61184 or 126720,"State of Charge") when system==Batteries => "battery.soc",
        (127506,"State of Health") when system==Batteries => "battery.soh",
        (127506,"Remaining capacity") when system==Batteries => "battery.remainingCapacity",
        (61184 or 126720,"Cell voltage") => "battery.cellVoltage",
        (61184 or 126720,"Minimum cell voltage") => "battery.minCell",
        (61184 or 126720,"Maximum cell voltage") => "battery.maxCell",
        (127514,"Generator State") => "generator.status",
        (127501,_) when field.StartsWith("Indicator",StringComparison.Ordinal) => "switch.state",
        (127503 or 127504,"Voltage") => "electrical.voltage",
        (127503 or 127504,"Current") => "electrical.current",
        (127503 or 127504,"Real Power") => "electrical.power",
        (127503 or 127504,"Frequency") => "electrical.frequency",
        (127744 or 127745 or 127746,"AC RMS Current") => "electrical.current",
        (127744 or 127745 or 127746,"Power") => "electrical.power",
        (127747 or 127748 or 127749,"AC Voltage Line to Neutral") => "electrical.voltage",
        (127747 or 127748 or 127749,"Frequency") => "electrical.frequency",
        (127751,"DC Voltage") => "electrical.voltage",
        (127751,"DC Current") => "electrical.current",
        (127245,"Position") => "steering.rudder",
        (127237,"Steering Mode") => "steering.mode",
        (127250,"Heading") => "navigation.heading",
        (128259,"Speed through water") => "speed.stw",
        (128267,"Depth") => "depth.depth",
        (128267,"Offset") => "depth.offset",
        (128259 or 129026,"Speed over ground") => "navigation.sog",
        (129026,"Course over ground") => "navigation.cog",
        (129025 or 129029,"Latitude") => "navigation.latitude",
        (129025 or 129029,"Longitude") => "navigation.longitude",
        (>=129038 and <=129041 or 129809 or 129810,"User ID") => "ais.mmsi",
        (>=129038 and <=129041,"Latitude") => "ais.latitude",
        (>=129038 and <=129041,"Longitude") => "ais.longitude",
        (129038 or 129039 or 129040,"SOG") => "ais.sog",
        (129038 or 129039 or 129040,"COG") => "ais.cog",
        (130306,"Wind speed") => "wind.speed",
        (130306,"Wind angle") => "wind.angle",
        (130310 or 130311 or 130314,"Pressure" or "Atmospheric Pressure") => "weather.pressure",
        (130310 or 130311 or 130312 or 130316,"Temperature" or "Outside Ambient Air Temperature") => "weather.temperature",
        (130310,"Water Temperature") => "weather.waterTemp",
        (130311 or 130313,"Humidity" or "Actual Humidity") => "weather.humidity",
        _ => null
    };

    static string EngineSourceLabel(EngineSource ecu) =>
        string.IsNullOrWhiteSpace(ecu.Unit) ? ecu.Device : $"{ecu.Device} · {ecu.Unit}";

    static void Can(AnalysisSnapshot data,CanSnapshot can,string protocol,List<MarineValue> result)
    {
        bool engine=protocol=="j1939";
        var controllers=can.Engines.ToDictionary(e=>e.Device);
        foreach(var reading in can.Readings)
        {
            if(engine!=reading.Pgn.HasValue) continue;
            var frame=reading.Evidence;
            string equipment,source,metric;
            VesselSystem system;
            int? address=null;
            if(engine)
            {
                if(!controllers.TryGetValue(reading.Device,out var ecu)) continue;
                equipment=J1939Id(ecu);
                source=EngineSourceLabel(ecu);
                address=ecu.Address;
                system=EngineSystem(reading);
                metric=EngineMetric(reading)??$"j1939.{reading.Pgn}.{reading.Spn}.{reading.Name}";
                if(reading.Pgn is >=65001 and <=65030)
                    source+=" · "+AcContext(reading.Pgn.Value);
            }
            else
            {
                equipment=BatteryId(protocol,reading.Device);
                source=reading.Device;
                system=Batteries;
                metric=BatteryMetric(reading)??$"battery.{reading.Name}";
            }
            string id=FormattableString.Invariant($"{equipment}:{reading.Pgn}:{reading.Spn}:{reading.Name}");
            var validity=reading.Text switch
            {
                "Unavailable" => FieldValidity.Unavailable,
                "Reserved" or "Parameter specific" => FieldValidity.Reserved,
                "Error" or "Error / reserved" => FieldValidity.Error,
                "Out of range" => FieldValidity.Unknown,
                null when !reading.Value.HasValue => FieldValidity.Unknown,
                _ => FieldValidity.Valid
            };
            var scale=Normalize(reading.Unit,metric);
            bool valid=validity==FieldValidity.Valid;
            string definition=$"CAN 0x{frame.CanId:X} · {reading.Name}";
            if(engine) definition+=" · "+(reading.Definition??J1939Catalog.Description(reading.Pgn!.Value));
            if(protocol=="jk-legacy") definition+=" · positive current discharges";
            if(protocol=="jk-v21") definition+=" · positive current charges";
            result.Add(new(id,system,metric,reading.Name,equipment,source,protocol,scale.Unit,
                valid ? scale.Convert(reading.Value) : null,reading.Text,
                scale.Convert(reading.Minimum),scale.Convert(reading.Maximum),
                reading.AgeSeconds,reading.Stale,validity,valid && !reading.Stale && reading.Alarm==true,
                frame.Utc,frame.Sequence)
            {
                Address=address,Pgn=reading.Pgn,Spn=reading.Spn,Definition=definition,
                LimitId=reading.Unit.Length>0 && reading.Alarm==null ? id : "",
                Tentative=reading.Tentative || protocol is "byd" or "pytes",
                Frames=[frame.Sequence],RawHex=Convert.ToHexString(frame.Data.AsSpan())
            });
        }
        if(!engine) return;
        foreach(var ecu in can.Engines)
        {
            if(ecu.Active!=null) Faults(data,ecu,ecu.Active,result);
            if(ecu.Previous!=null) Faults(data,ecu,ecu.Previous,result);
        }
    }

    static VesselSystem EngineSystem(CanReading reading) => reading.Pgn switch
    {
        61442 or 61445 or 65272 => Transmission,
        >=65001 and <=65017 or 65271 => Electrical,
        >=65018 and <=65030 => Generators,
        65280 when reading.Name.StartsWith("Genset ",StringComparison.Ordinal) => Generators,
        65276 when reading.Spn is 96 or 38 => Tanks,
        65269 => Weather,
        _ => Propulsion
    };

    static string? EngineMetric(CanReading reading) => (reading.Pgn,reading.Spn) switch
    {
        (61444,190) => "engine.rpm",
        (61444,513) => "engine.torque",
        (61443,92) => "engine.load",
        (65262,110) => "engine.coolantTemp",
        (65262,175) => "engine.oilTemp",
        (65262,174) => "engine.fuelTemp",
        (65263,100) => "engine.oilPressure",
        (65263,109) => "engine.coolantPressure",
        (65263,94) => "engine.fuelPressure",
        (65263,111) => "engine.coolantLevel",
        (65263,98) => "engine.oilLevel",
        (65266,183) => "engine.fuelRate",
        (65270,102) => "engine.boost",
        (65253,247) => "engine.hours",
        (65257,250) => "engine.fuelUsed",
        (65271,168) => "electrical.voltage",
        (65271,158) => "electrical.keyswitchVoltage",
        (65269,108) => "weather.pressure",
        (65276,96 or 38) => "tank.level",
        (61442,161) => "transmission.inputSpeed",
        (61442,191) => "transmission.outputSpeed",
        (61445,523) => "transmission.gear",
        (65272,127) => "transmission.oilPressure",
        (65272,177) => "transmission.oilTemp",
        (65280,_) when reading.Name=="Genset status" => "generator.status",
        (65280,_) when reading.Name=="Genset load" => "generator.load",
        (>=65001 and <=65030,_) => AcMetric(reading.Pgn.Value,reading.Name),
        _ => null
    };

    static string? BatteryMetric(CanReading reading) => reading.Name switch
    {
        "Voltage" => "battery.voltage",
        "Current" => "battery.current",
        "SOC" or "High-resolution SOC" => "battery.soc",
        "SOH" => "battery.soh",
        "Temperature" or "Average temperature" => "battery.temperature",
        "Remaining capacity" => "battery.remainingCapacity",
        "Highest cell" => "battery.maxCell",
        "Lowest cell" => "battery.minCell",
        _ when reading.Cell.HasValue => "battery.cellVoltage",
        _ when reading.Alarm.HasValue => "battery.alarm",
        _ => null
    };

    static void Faults(AnalysisSnapshot data,EngineSource ecu,EngineDiagnostics report,List<MarineValue> result)
    {
        bool history=report.Historical;
        int pgn=history ? 65227 : 65226;
        string equipment=J1939Id(ecu);
        string metric=history ? "engine.previousFaults" : "engine.faults";
        // Transport reports retain the exact sequence list even after the bounded raw ring rolls over.
        var frames=new List<long>();
        foreach(var token in report.Frames.Split(',',StringSplitOptions.TrimEntries))
            if(long.TryParse(token.TrimStart('#'),out long number)) frames.Add(number);
        long sequence=frames.LastOrDefault();
        var last=data.RawFrames.FirstOrDefault(f=>f.Sequence==sequence);
        var detail=new StringBuilder(J1939Catalog.Description(pgn)).Append(" · ").Append(report.Lamps);
        foreach(var fault in report.Faults)
            detail.Append($" · SPN {fault.Spn?.ToString()??"?"} FMI {fault.Fmi} {fault.Parameter} ({fault.Meaning})");
        bool stale=report.AgeSeconds>=10;
        result.Add(new($"{equipment}:{pgn}",Propulsion,metric,history ? "Previous faults" : "Active faults",
            equipment,EngineSourceLabel(ecu),"j1939","",report.Faults.Count,null,null,null,
            report.AgeSeconds,stale,FieldValidity.Valid,!history && !stale && report.Faults.Count>0,
            last?.Utc??DateTime.MinValue,sequence)
        {
            Address=ecu.Address,Pgn=pgn,Definition=detail.ToString(),Frames=frames,
            RawHex=frames.Count==1 && last!=null ? Convert.ToHexString(last.Data.AsSpan()) :
                string.Join(" ",report.Faults.Select(f=>f.Raw))
        });
    }
}
