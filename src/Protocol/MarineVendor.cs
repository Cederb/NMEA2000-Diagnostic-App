using System;
using System.Collections.Generic;
using System.Linq;

namespace Nmea.Diagnostics;

internal static class MarineVendor
{
    // Match only descriptions already selected by the catalog's manufacturer, industry,
    // type and length predicates. Opaque bytes and control messages are never state.
    // Only selected field names are displayed. Proprietary layouts often also carry
    // reserved bits, data of unknown meaning, command fields or routing identifiers.
    sealed record Layout(VesselSystem System,params string[] Fields);
    static readonly Dictionary<string,Layout> layouts=new(StringComparer.Ordinal)
    {
        ["BEP Marine: CZone Channel State"]=new(VesselSystem.Switching),
        ["BEP Marine: CZone Circuit Status"]=new(VesselSystem.Switching,"Bitmap"),
        ["BEP Marine: CZone AC Output Interface status"]=new(VesselSystem.Switching),
        ["BEP Marine: CZone DC Output Interface status"]=new(VesselSystem.Switching),
        ["BEP Marine: CZone Control X Plus output status"]=new(VesselSystem.Switching),
        ["BEP Marine: CZone Alarm"]=new(VesselSystem.Switching,"Alarm Type","Severity Code","State Flag","Ack Flag"),
        ["Maretron: Switch Status Counter"]=new(VesselSystem.Switching,"Switch Status","OFF Counter","ON Counter","ERROR Counter"),
        ["Maretron: Switch Status Timer"]=new(VesselSystem.Switching,"Switch Status","Accumulated OFF Period","Accumulated ON Period","Accumulated ERROR Period"),
        ["Maretron: Switch Indicator Status"]=new(VesselSystem.Switching),
        ["Maretron: Proprietary DC Breaker Current"]=new(VesselSystem.Switching,"Breaker Current"),
        ["Maretron: Proprietary Temperature High Range"]=new(VesselSystem.Weather,"Actual Temperature","Set Temperature"),
        ["Seatalk: Pilot Heading"]=new(VesselSystem.Steering,"Heading True","Heading Magnetic"),
        ["Seatalk: Pilot Locked Heading"]=new(VesselSystem.Steering,"Target Heading True","Target Heading Magnetic"),
        ["Seatalk: Pilot Mode"]=new(VesselSystem.Steering,"Pilot Mode","Sub Mode"),
        ["Seatalk: Pilot Wind Datum"]=new(VesselSystem.Steering,"Wind Datum","Rolling Average Wind Angle"),
        ["SeaTalk: Node Statistics"]=new(VesselSystem.Electrical,"Node Voltage"),
        ["Garmin Autopilot: Mode State"]=new(VesselSystem.Steering,"Mode State"),
        ["Garmin Autopilot: Turn Angle Measured"]=new(VesselSystem.Steering,"Turn Angle Measured"),
        ["Garmin Autopilot: Rate of Turn"]=new(VesselSystem.Steering,"Rate of Turn"),
        ["Garmin Autopilot: System Voltage"]=new(VesselSystem.Electrical,"System Voltage"),
        ["Garmin Autopilot: Engine RPM A"]=new(VesselSystem.Propulsion,"Engine Speed"),
        ["Garmin Autopilot: Engine RPM B"]=new(VesselSystem.Propulsion,"Engine Speed"),
        ["Yamaha: Gear Status"]=new(VesselSystem.Transmission,"Neutral"),
        ["Furuno: Heave"]=new(VesselSystem.DepthSpeed,"Heave"),
        ["Furuno: NavPilot Status"]=new(VesselSystem.Steering,"Rudder Angle"),
        ["Navico: Depth Quality"]=new(VesselSystem.DepthSpeed,"Depth Quality"),
        ["Navico: Wireless Battery Status"]=new(VesselSystem.Batteries,"Battery Status","Battery Charge Status"),
        ["Airmar: Depth Quality Factor"]=new(VesselSystem.DepthSpeed,"Depth Quality Factor"),
        ["Airmar: Speed Pulse Count"]=new(VesselSystem.DepthSpeed,"Duration of interval","Number of pulses received"),
        ["Airmar: Device Information"]=new(VesselSystem.Electrical,"Internal Device Temperature","Supply Voltage"),
        ["Airmar: Additional Weather Data"]=new(VesselSystem.Weather,"Apparent Windchill Temperature","True Windchill Temperature","Dewpoint"),
        ["Simnet: Pilot Mode"]=new(VesselSystem.Steering,"Mode"),
        ["Simnet: Autopilot Mode State"]=new(VesselSystem.Steering,"Mode Class","Mode","Flags"),
        ["Simnet: Autopilot Angle"]=new(VesselSystem.Steering,"Mode","Angle"),
        ["Mercury: Engine Telemetry, Low Speed"]=new(VesselSystem.Propulsion,"Malfunction Indicator","Engine State"),
        ["Mercury: Active Trim Status"]=new(VesselSystem.Propulsion,"Configuration Mode","Major Profile","Running Profile","Status Flags"),
        ["Sleipner: PPC820 Thruster Status"]=new(VesselSystem.Propulsion,"Status","Motor Voltage","Motor Current","Output Thrust"),
        ["Sleipner: PPC520 Thruster Status"]=new(VesselSystem.Propulsion,"Status","Motor Voltage","Motor Current","Output Thrust"),
        ["Sleipner: Thruster Status"]=new(VesselSystem.Propulsion,"State","Thrust")
    };
    static readonly HashSet<string> complete=Canboat.Defaults.ByPgn.Values.SelectMany(v=>v)
        .Where(d=>d.Source=="CANboat" && d.Complete && layouts.ContainsKey(d.Description))
        .Select(d=>d.Description).ToHashSet(StringComparer.Ordinal);
    internal static bool Uses(string description)=>layouts.ContainsKey(description);
    internal static bool Selector(string field)=>field is "ZCF Module ID" or "Dipswitch" or "Output Page" or
        "Indicator Number" or "Type" or "Instance" or "Device ID" or "Channel" or "Alarm Type" or "Device Number" or
        "Thruster Id" or "Controller Type" or "Unique Number" or "Engine Instance" or "Target Instance";

    internal static bool LightingSelector(int pgn,string field)=>(pgn,field) switch
    {
        (127500,"Connection ID") or (130561,"Zone Index") or (130562,"Scene Index") or
        (130563,"Device ID") or (130564,"Index of First Device") or (130565,"Sequence Index") or
        (130566,"Program ID")=>true,
        _=>false
    };

    internal static VesselSystem? Select(string name,string field,out bool tentative)
    {
        int split=name.IndexOf(" · ",StringComparison.Ordinal);
        tentative=false;
        if(split>=0) name=name[..split];
        if(!layouts.TryGetValue(name,out var layout)) return null;
        tentative=!complete.Contains(name);
        if(layout.Fields.Length!=0) return layout.Fields.Contains(field)?layout.System:null;
        return field.StartsWith("Channel ",StringComparison.Ordinal) &&
                (field.EndsWith(" Mode",StringComparison.Ordinal) || field.EndsWith(" Value",StringComparison.Ordinal)) ||
            field.StartsWith("Output ",StringComparison.Ordinal) &&
                (field.Contains(" Current",StringComparison.Ordinal) || field.Contains(" Level",StringComparison.Ordinal)) ||
            field.EndsWith("] Indicator Status",StringComparison.Ordinal) ? layout.System:null;
    }
}

public sealed record CircuitChange(MarineValue Before,MarineValue After);
public sealed class CircuitMonitor
{
    readonly Dictionary<string,MarineValue> previous=[];
    readonly Queue<CircuitChange> changes=[];
    public IEnumerable<CircuitChange> Changes=>changes.Reverse();
    public void Clear(){previous.Clear();changes.Clear();}
    public void Interrupt(string network)
    {
        foreach(var v in previous.Values.Where(v=>v.Network==network).ToArray()) previous.Remove(v.Id);
    }
    public void Observe(IEnumerable<MarineValue> readings)
    {
        foreach(var v in readings.Where(s=>s.System==VesselSystem.Switching && (s.Metric=="switch.state" ||
            s.Label.EndsWith(" Mode",StringComparison.Ordinal) || s.Label.EndsWith(" Value",StringComparison.Ordinal) ||
            s.Label.Contains(" Level",StringComparison.Ordinal) || s.Label.EndsWith("] Indicator Status",StringComparison.Ordinal) ||
            s.Label is "Bitmap" or "Zone Enabled" or "Enabled" or "State Flag")))
        {
            previous.TryGetValue(v.Id,out var prior);
            if(prior!=null && prior.Sequence>v.Sequence) continue;
            if(v.Stale || v.Validity!=FieldValidity.Valid){previous.Remove(v.Id);continue;}
            if(prior!=null && prior.Sequence<v.Sequence && v.Utc>=prior.Utc &&
                prior.Network==v.Network && (v.Text!=prior.Text || v.Value!=prior.Value))
            {
                changes.Enqueue(new(prior,v));if(changes.Count>1024) changes.Dequeue();
            }
            if(previous.Count>=4096 && !previous.ContainsKey(v.Id)) previous.Remove(previous.Keys.First());
            previous[v.Id]=v;
        }
    }
}
