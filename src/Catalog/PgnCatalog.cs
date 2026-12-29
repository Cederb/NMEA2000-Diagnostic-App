using System.Collections.Generic;
using System.Linq;

namespace Nmea.Diagnostics;

/// <summary>Offline labels including v1.1 names. Only classified messages enter decoders.</summary>
public static class PgnCatalog
{
    public static string Version => Canboat.Current.Stamp;
    private static readonly Dictionary<int, string> Names = new()
    {
        [59392] = "ISO Acknowledgement",
        [59904] = "ISO Request",
        [60160] = "ISO Transport Protocol - Data Transfer",
        [60416] = "ISO Transport Protocol - Connection Management",
        [60928] = "ISO Address Claim",
        [61184] = "ISO Proprietary A",
        [65240] = "ISO Commanded Address",
        [126208] = "NMEA Request/Command/Acknowledge Group Function",
        [126464] = "PGN List",
        [126720] = "Proprietary Fast Packet",
        [126992] = "System Time",
        [126993] = "Heartbeat",
        [126996] = "Product Information",
        [126998] = "Configuration Information",
        [127237] = "Heading/Track Control",
        [127245] = "Rudder",
        [127250] = "Vessel Heading",
        [127251] = "Rate of Turn",
        [127257] = "Attitude",
        [127258] = "Magnetic Variation",
        [127488] = "Engine Parameters - Rapid Update",
        [127489] = "Engine Parameters - Dynamic",
        [127493] = "Transmission Parameters - Dynamic",
        [127497] = "Trip Parameters - Engine",
        [127498] = "Engine Parameters - Static",
        [127501] = "Binary Switch Bank Status",
        [127502] = "Switch Bank Control",
        [127505] = "Fluid Level",
        [127506] = "DC Detailed Status",
        [127507] = "Charger Status",
        [127508] = "Battery Status",
        [127509] = "Inverter Status",
        [127513] = "Battery Configuration Status",
        [128000] = "Nautical Leeway",
        [128259] = "Speed",
        [128267] = "Water Depth",
        [128275] = "Distance Log",
        [128793] = "Instrument Backlight Synchronization",
        [129025] = "Position - Rapid Update",
        [129026] = "COG & SOG - Rapid Update",
        [129029] = "GNSS Position Data",
        [129033] = "Time & Date",
        [129038] = "AIS Class A Position Report",
        [129039] = "AIS Class B Position Report",
        [129040] = "AIS Class B Extended Position Report",
        [129041] = "AIS Aids to Navigation",
        [129044] = "Datum",
        [129283] = "Cross Track Error",
        [129284] = "Navigation Data",
        [129285] = "Navigation Route/WP Information",
        [129539] = "GNSS DOPs",
        [129540] = "GNSS Satellites in View",
        [129545] = "GNSS RAIM Output",
        [129794] = "AIS Class A Static and Voyage Data",
        [129798] = "AIS SAR Aircraft Position Report",
        [129802] = "AIS Safety Related Broadcast",
        [129808] = "DSC Call Information",
        [129809] = "AIS Class B Static Data Part A",
        [129810] = "AIS Class B Static Data Part B",
        [130306] = "Wind Data",
        [130310] = "Environmental Parameters",
        [130311] = "Environmental Parameters",
        [130312] = "Temperature",
        [130313] = "Humidity",
        [130314] = "Actual Pressure",
        [130315] = "Set Pressure",
        [130316] = "Temperature - Extended Range",
        [130577] = "Direction Data",
        [130578] = "Vessel Speed Components",
    };

    public static string Name(int pgn) => Name(pgn, Canboat.Current);

    internal static string Name(int pgn, Canboat.Catalog catalog)
    {
        if (Names.TryGetValue(pgn, out var label)) return label;
        var variants = catalog.Variants(pgn);
        return variants.Length switch
        {
            0 => "",
            1 => variants[0].Description,
            _ => $"Multiple definitions ({variants.Length})"
        };
    }

    public static string Coverage(int pgn) => Coverage(pgn,Canboat.Current);
    internal static string Coverage(int pgn, Canboat.Catalog catalog) => pgn switch
    {
        60160 or 60416 => "Transport",
        59392 or 59904 or 60928 or 126464 or 126993 or 126996 or 126998 => "Management",
        _ when Native(pgn) => "Sensor",
        _ when catalog.Variants(pgn) is { Length: > 0 } variants =>
            variants[0].Source == "Reference" ? "Unverified" :
            variants.All(v => v.Source == "Custom") ? "Custom" :
            variants.Any(v => v.Source != "CANboat" && v.Source != "Reference") ? "Mixed" :
            variants.Any(v => v.Interpretable) ? "CANboat" : "Raw layout",
        _ when Names.ContainsKey(pgn) => "Label only",
        _ => "Unknown"
    };

    internal static bool Native(int pgn) => pgn is 127250 or 128259 or 128267 or 129025 or 129026
        or 129029 or 127488 or 127489 or 127505 or 127508 or 130306 or 130312 or 130314;

    internal static bool IsFast(int pgn, Canboat.Catalog? catalog = null) =>
        (catalog ?? Canboat.Current).Variants(pgn) is [{ Type: "Fast" }, ..];
    internal static bool IsSingle(int pgn, Canboat.Catalog? catalog = null) => pgn is not (60160 or 60416)
        && (catalog ?? Canboat.Current).Variants(pgn) is [{ Type: "Single" }, ..];

    // Do not infer deadlines from proprietary variants, commands or on-demand messages.
    public static int? NominalMs(int pgn) => pgn switch
    {
        127250 or 129025 or 127488 or 130306 => 100,
        129026 => 250, 127489 => 500, 128259 or 128267 or 129029 => 1000,
        127508 => 1500, 130312 or 130314 => 2000, 127505 => 2500, 126993 => 60000,
        126992 or 127245 or 127251 or 127257 or 127258 or 127493 or 127497 or 127506
            or 127507 or 127509 or 128275 or 129033 or 129283 or 129284 or 129539 or 129540
            or 130310 or 130311 or 130313 or 130316 or 130577 or 130578 => Canboat.Variants(pgn)[0].TransmissionInterval,
        _ => null
    };

    public static string Manufacturer(int code) => Canboat.Lookup("MANUFACTURER_CODE", (ulong)code)
        ?? code.ToString(System.Globalization.CultureInfo.InvariantCulture);

    internal static string Class(int value) => value switch
    {
        25 => "Inter/Intranetwork", 40 => "Steering and control", 50 => "Propulsion",
        60 => "Navigation", 75 => "Sensor communication", 80 => "Instrumentation",
        85 => "External environment", 90 => "Internal environment",
        _ => Canboat.Lookup("DEVICE_CLASS",(ulong)value) ?? value.ToString(System.Globalization.CultureInfo.InvariantCulture)
    };

    internal static string Function(int deviceClass, int function) => (deviceClass, function) switch
    {
        (60, 130) => "Depth", (60, 140) => "Ownship attitude", (60, 145) => "GNSS",
        (60, 170) => "Integrated navigation", (85, 130) => "Atmospheric", (50, 140) => "Engine",
        _ => Canboat.Indirect("DEVICE_FUNCTION",(ulong)deviceClass,(ulong)function)
             ?? function.ToString(System.Globalization.CultureInfo.InvariantCulture)
    };
}
