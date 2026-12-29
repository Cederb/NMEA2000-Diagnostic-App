using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Nmea.Diagnostics;

public sealed record EngineMake(string Make,string Examples,string Evidence,int[] Codes,params string[] Aliases);
public sealed record EngineField(int? SPN,string Name,int BitOffset,int BitLength,double Resolution,
    double Offset,string? Unit,string? LookupEnumeration,string FieldType);
public sealed record EngineLayout(int PGN,string Description,bool Complete,EngineField[] Fields);

// CANboat ships separate J1939 and NMEA schemas. Keep their lookup tables isolated.
public static class J1939Catalog
{
    sealed record LookupValue(int Value,string Name);
    static readonly Dictionary<int,EngineLayout> layouts=new();
    static readonly Dictionary<string,Dictionary<int,string>> lookups=new();
    public static IReadOnlyDictionary<int,string> Manufacturers => lookups["J1939_MANUFACTURER_CODE"];
    public static IReadOnlyDictionary<int,string> Parameters => lookups["J1939_SPN"];
    public static IReadOnlyDictionary<int,EngineLayout> Layouts => layouts;
    public static string Version { get; }

    static J1939Catalog()
    {
        using var stream=typeof(J1939Catalog).Assembly.GetManifestResourceStream("canboat-j1939.json")
            ?? throw new InvalidDataException("Missing CANboat J1939 catalog.");
        using var doc=JsonDocument.Parse(stream);
        var root=doc.RootElement;
        Version=root.GetProperty("Version").GetString()!;
        foreach(var table in root.GetProperty("LookupEnumerations").EnumerateArray())
        {
            string key=table.GetProperty("Name").GetString()!;
            lookups.Add(key,table.GetProperty("EnumValues").Deserialize<LookupValue[]>()!
                .ToDictionary(item=>item.Value,item=>item.Name));
        }
        foreach(var item in root.GetProperty("PGNs").EnumerateArray())
        {
            int pgn=item.GetProperty("PGN").GetInt32();
            if(pgn is <61442 or >=65280 or 65226 or 65240) continue;
            var layout=item.Deserialize<EngineLayout>()!;
            var fields=layout.Fields.Where(f=>f.FieldType is "NUMBER" or "DURATION" or "LOOKUP" or "STRING_FIX")
                .Select(f=>Override(pgn,f)).Where(f=>f!=null).Cast<EngineField>().ToArray();
            if(fields.Any(f=>f.BitLength is <=0 or >32 || f.BitOffset<0 || f.BitOffset+f.BitLength>64))
                throw new InvalidDataException($"Invalid field in J1939 PGN {pgn}.");
            layouts.Add(pgn,layout with { Fields=fields, Complete=layout.Complete && pgn!=64777 });
        }
        foreach(var field in layouts.Values.SelectMany(l=>l.Fields))
            if(field.SPN is int spn) lookups["J1939_SPN"].TryAdd(spn,field.Name);
    }

    // Local corrections are applied to the parsed copy only. References in docs/J1939.md.
    static EngineField? Override(int pgn,EngineField f) => (pgn,f.BitOffset) switch
    {
        (64777,0) => null,
        (64777,32) => f with { SPN=5054,Resolution=0.001,Name="Total fuel used (high resolution)" },
        (61442,8) => f with { SPN=191,Resolution=0.125 },
        (61442,40) => f with { SPN=161,Resolution=0.125,Unit="rpm" },
        (65271,32) => f with { SPN=168 },
        (65269,0) => f with { SPN=108 },
        (65030,32) => f with { SPN=2436 },
        (65027,32) => f with { SPN=2437 },
        (65266,16 or 32) => f with { Unit="km/L" },
        (61444,24) => f with { Name="Engine speed" },
        _ => f
    };

    internal static string? EnumText(string table,int code) => lookups[table].GetValueOrDefault(code);
    public static bool IsEngineFrame(Frame frame) =>
        frame.Extended && !frame.Remote && frame.Dlc==8 && ((frame.CanId>>8)&0x3FFFF) is
            61443 or 61444 or 65253 or 65257 or 65262 or 65263 or 65266 or 65270 or 65226;
    public static string Description(int pgn) => layouts.TryGetValue(pgn,out var l) ? l.Description : pgn switch
    {
        59392=>"Acknowledgement",59904=>"Request",60928=>"Address claim",
        65226=>"DM1 · active faults",65227=>"DM2 · previous faults",65259=>"Component identification",
        65242=>"Software identification",61184 or >=65280 and <=65535=>"Proprietary · raw",
        _=>"Unknown · raw"
    };

    // Examples are reference points. Neither the NAME registrant nor an ECU family
    // implies a particular engine model. Recognize explicit make strings only.
    public static IReadOnlyList<EngineMake> Makes { get; } = Array.AsReadOnly<EngineMake>([
        new("Baudouin","WISE 10B / 15","ECU reference",[],"MOTEURS BAUDOUIN"),
        new("Caterpillar","C7, C9, C12, C18, C32","Marine gateway",[8],"CAT"),
        new("Cox Marine","V8 diesel outboard","Marine controls",[968],"COX","COX POWERTRAIN"),
        new("Cummins","QSL9, QSM11, QSX15, QSK","Marine gateway",[10,440],"CMMNS"),
        new("Detroit Diesel","DDEC III / IV, Series 60","Marine gateway",[14],"DDEC","DDC"),
        new("Deutz","EMR 2, 3, 4, 5","ECU reference",[]),
        new("Doosan","G2 EDC17","ECU reference",[1266],"HD HYUNDAI INFRACORE"),
        new("FNM","30HPE / 30HPEP","Marine interface",[]),
        new("FPT Industrial","EDC17CV41, MD1","ECU reference",[],"FPT"),
        new("Hatz","3H50 / 4H50, EDC17","ECU reference",[1351],"HATZ DIESEL"),
        new("Isuzu","4JJ1X, 4JJ1T, 6WG1X","ECU reference",[30]),
        new("Iveco","EDC7, NEF, Cursor, Vector","Marine gateway",[]),
        new("JCB","EcoMAX, DieselMax","ECU reference",[87]),
        new("John Deere","PowerTech, JDEC","Marine gateway",[33,77],"DEERE","JDEER"),
        new("Kohler","Marine gensets, KDI 3404","Marine genset",[85,654]),
        new("Kubota","KORD3","ECU reference",[416]),
        new("MAN","MMDS, EDC17, EMC","Marine gateway",[65]),
        new("MTU","Smart Connect, ECU8 / ECU9 only","ECU reference",[164]),
        new("Nanni","T4.180 EVO3","Marine interface",[],"NANNI DIESEL"),
        new("OXE Marine","OXE 200 HP outboard","Marine fault table",[679],"OXE","OXE DIESEL"),
        new("Perkins","ADEM3 / 4, EDC17","ECU reference",[93]),
        new("Scania","EMS, S6, S8","Marine gateway",[68]),
        new("SDEC","F20, F45","ECU reference",[706],"SHANGHAI DIESEL"),
        new("Steyr Motors","J1939 instrument generation","Marine interface",[912],"STEYR"),
        new("Volvo Penta","D12 marine, selected EMS variants","Marine interface",[174],"VOLVO PENTA AB","AB VOLVO PENTA"),
        new("Weichai","WISE 10B / 13 / 15","ECU reference",[702]),
        new("Yanmar","4JH, 4BY3, 6BY3, 6LY3, 8LV","Marine gateway",[172]),
        new("Yuchai United","YCGCU, YC-ECU","ECU reference",[],"YUCHAI")
    ]);

    public static EngineMake? Identify(string? make) => Makes.FirstOrDefault(m=>
        m.Make.Equals(make,StringComparison.OrdinalIgnoreCase) || m.Aliases.Contains(make,StringComparer.OrdinalIgnoreCase));
}
