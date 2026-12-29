using System;
using System.Collections.Generic;

namespace Nmea.Diagnostics;

public enum VesselSystem
{
    Propulsion, Transmission, Electrical, Batteries, Tanks, Navigation,
    Weather, DepthSpeed, Steering, Ais, Switching, Generators, Other
}

// Id identifies one signal on the current bus. Metric is the common, protocol-neutral key.
// EquipmentId joins measurements to the equipment register. Only confirmed identifiers
// may survive a change of session.
public sealed record MarineValue(
    string Id, VesselSystem System, string Metric, string Label,
    string EquipmentId, string Source, string Protocol, string Unit,
    double? Value, string? Text, double? Minimum, double? Maximum,
    double AgeSeconds, bool Stale, FieldValidity Validity, bool Alarm,
    DateTime Utc, long Sequence)
{
    // Populated only by the multi-network workspace. A local sequence is unique inside this network.
    public string Network { get; init; }="";
    public int? Address { get; init; }
    public int? Instance { get; init; }
    public int? Pgn { get; init; }
    public int? Spn { get; init; }
    // Empty for status, enumerations and other signals with no numeric limits.
    public string LimitId { get; init; }="";
    public bool Tentative { get; init; }
    public bool LimitAlert { get; init; }
    public string Definition { get; init; }="";
    public string RawHex { get; init; }="";
    public IReadOnlyList<long> Frames { get; init; }=[];
    public string Display=>Text??(Value.HasValue ? $"{Format(Value)} {Unit}".Trim() : Validity.ToString());
    public string Format(double? value)
    {
        if(value is not double number) return "—";
        if(Metric is "navigation.latitude" or "navigation.longitude" or "ais.latitude" or "ais.longitude")
            return number.ToString("0.#######");
        int decimals=Unit switch
        {
            "°" or "deg" or "°/s" or "%" or "rpm" or "h" or "L" or "L/h" or "mV" => 1,
            "°C" or "kPa" or "kn" or "m" or "V" or "A" or "Hz" or "kW" or "kWh" or "Ah" => 2,
            _ => 3
        };
        // Avoid displaying an actual nonzero reading as zero on low-range sensors.
        if(number!=0 && Math.Round(number,decimals)==0) return number.ToString("G3");
        return number.ToString(decimals switch { 1=>"0.#",2=>"0.##",_=>"0.###" });
    }
}
