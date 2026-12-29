using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Nmea.Diagnostics;

// All entries, including range fallbacks and incomplete records, are available for inspection.
// Only explicit definitions enter the dispatch table. Never infer a packet type from a range.
public sealed record CatalogEntry(int Pgn, string Description, string Transport, string Size,
    string Status, string Fields, string Id, string Discriminators, string Notes, string Source);

public static class Canboat
{
    internal sealed class Definition
    {
        public int PGN { get; init; }
        public string Id { get; init; } = "";
        public string Description { get; init; } = "";
        public string? Explanation { get; init; }
        // Display-only field descriptions have no offsets and never enter the payload reader.
        internal string? ReferenceFields { get; init; }
        public string Type { get; init; } = "";
        public bool Complete { get; init; }
        public bool Fallback { get; init; }
        public string[] Missing { get; init; } = [];
        public int? Length { get; init; }
        public int? MinLength { get; init; }
        public int? TransmissionInterval { get; init; }
        public int RepeatingFieldSet1StartField { get; init; }
        public int RepeatingFieldSet1Size { get; init; }
        public int RepeatingFieldSet1CountField { get; init; }
        public int RepeatingFieldSet2StartField { get; init; }
        public int RepeatingFieldSet2Size { get; init; }
        public int RepeatingFieldSet2CountField { get; init; }
        public int RepeatingFieldSet2Parent { get; init; }
        public Field[] Fields { get; init; } = [];
        internal string Source { get; set; } = "CANboat";
        internal Field[] Matches { get; set; } = [];
        internal bool Interpretable => Fields.Any(f => !f.Match.HasValue &&
            f.FieldType is not ("RESERVED" or "SPARE" or "BINARY"));
        internal bool Fits(int length) => length >= (MinLength ?? Length) &&
            (!Length.HasValue || length <= Length);
    }

    internal sealed record Field
    {
        internal Dictionary<ulong,string>? Labels { get; init; }
        internal bool SignedWithOffset { get; init; }
        public int Order { get; init; }
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        public string FieldType { get; init; } = "";
        public int BitOffset { get; init; }
        public int BitLength { get; init; }
        public int BitLengthField { get; init; }
        public ulong? Match { get; init; }
        public bool PartOfPrimaryKey { get; init; }
        public string? Condition { get; init; }
        public string? Encoding { get; init; }
        public bool Signed { get; init; }
        public double Offset { get; init; }
        public double Resolution { get; init; } = 1;
        public string Unit { get; init; } = "";
        public double? RangeMin { get; init; }
        public double? RangeMax { get; init; }
        public ulong? UnknownValue { get; init; }
        public ulong? OutOfRangeValue { get; init; }
        public ulong? ReservedValue { get; init; }
        public string? LookupEnumeration { get; init; }
        public string? LookupBitEnumeration { get; init; }
        public string? LookupIndirectEnumeration { get; init; }
        public int LookupIndirectEnumerationFieldOrder { get; init; }
        public string? LookupFieldTypeEnumeration { get; init; }
        public int DynamicFieldLengthOverhead { get; init; }
        public int TrailingZeroIsDigitField { get; init; }
        public ulong TrailingZeroIsDigitValue { get; init; }
    }

    internal sealed class Catalog
    {
        internal readonly Dictionary<int,Definition[]> ByPgn;
        internal readonly IReadOnlyList<CatalogEntry> Entries;
        internal readonly int RawLayoutCount;
        internal readonly CustomDatabase? Custom;
        internal string Stamp => "CANboat " + Version + " + community 1 + Victron v24" +
            (Custom == null ? "" : $" + custom {Custom.Revision}");
        internal Definition[] Variants(int pgn) => ByPgn.GetValueOrDefault(pgn) ?? [];

        internal Catalog(Definition[] definitions, CustomDatabase? custom = null)
        {
            Custom = custom;
            ByPgn = definitions.Where(d => !d.Fallback).GroupBy(d => d.PGN).ToDictionary(g => g.Key, g => g.ToArray());
            RawLayoutCount = ByPgn.Values.Count(group => group.All(d => !d.Interpretable));
            Entries = Array.AsReadOnly(definitions.Select(Describe).OrderBy(d => d.Pgn).ToArray());
        }
    }

    private static readonly Definition[] builtIn;
    private static readonly Catalog defaults;
    private static volatile Catalog current;
    internal static Catalog Defaults => defaults;
    internal static Catalog Current => current;
    internal static Catalog Combine(CustomDatabase custom, Definition[] definitions) =>
        new([..builtIn.Where(d => d.Source != "Reference" || !definitions.Any(x => x.PGN == d.PGN)), ..definitions], custom);
    internal static void Use(Catalog catalog) => current = catalog;
    public static CustomDatabase? Custom => current.Custom;
    private static readonly Dictionary<(string,ulong),string> names = [];
    private static readonly Dictionary<(string,ulong,ulong),string> indirect = [];
    private static readonly Dictionary<string,(int Bit,string Label)[]> bits = [];
    private static readonly Dictionary<(string,ulong),Field> dynamicFields = [];
    internal static IEnumerable<(int Id, Field Spec)> VregScalars =>
        dynamicFields.Where(p=>p.Key.Item1=="VICTRON_VREG").Select(p=>((int)p.Key.Item2, p.Value));

    public static string Version { get; }
    public static string Notice { get; }
    public static IReadOnlyList<CatalogEntry> Entries => current.Entries;
    public static int PgnCount => current.ByPgn.Count;
    public static int RawLayoutCount => current.RawLayoutCount;
    internal static Definition[] Variants(int pgn) => current.Variants(pgn);
    internal static string? Lookup(string table, ulong value) => names.GetValueOrDefault((table,value));
    internal static string? Indirect(string table, ulong first, ulong second) =>
        indirect.GetValueOrDefault((table,first,second));
    internal static Field? Dynamic(string table, ulong value) => dynamicFields.GetValueOrDefault((table,value));
    internal static string? Flags(string table, ulong value)
    {
        if (!bits.TryGetValue(table, out var fields)) return null;
        List<string> labels = [];
        foreach (var (index,label) in fields)
            if ((value & (1UL << index)) != 0) labels.Add(label);
        return labels.Count == 0 ? null : string.Join(", ", labels);
    }

    static Canboat()
    {
        static Stream Resource(string name) => typeof(Canboat).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidDataException($"Missing catalog resource {name}.");
        using var source = Resource("canboat.json");
        using var document = JsonDocument.Parse(source);
        var root = document.RootElement;
        Version = root.GetProperty("Version").GetString()!;
        using var license = new StreamReader(Resource("Apache-2.0.txt"));
        using var additions = Resource("community.json");
        using var extension = JsonDocument.Parse(additions);
        var community = extension.RootElement;
        Notice = root.GetProperty("Copyright").GetString() + "\nCommunity data\n" +
            community.GetProperty("Source").GetString() + "\n" + community.GetProperty("Modifications").GetString() +
            "\n" + community.GetProperty("Copyright").GetString() + license.ReadToEnd();

        foreach (var t in root.GetProperty("LookupEnumerations").EnumerateArray()
            .Concat(community.GetProperty("LookupEnumerations").EnumerateArray()))
            foreach (var v in t.GetProperty("EnumValues").EnumerateArray())
                names[(t.GetProperty("Name").GetString()!,v.GetProperty("Value").GetUInt64())] =
                    v.GetProperty("Name").GetString()!;
        foreach (var t in root.GetProperty("LookupIndirectEnumerations").EnumerateArray())
            foreach (var v in t.GetProperty("EnumValues").EnumerateArray())
                indirect[(t.GetProperty("Name").GetString()!,v.GetProperty("Value1").GetUInt64(),
                    v.GetProperty("Value2").GetUInt64())] = v.GetProperty("Name").GetString()!;
        foreach (var t in root.GetProperty("LookupBitEnumerations").EnumerateArray())
            bits[t.GetProperty("Name").GetString()!] = t.GetProperty("EnumBitValues").EnumerateArray()
                .Select(v => (v.GetProperty("Bit").GetInt32(),v.GetProperty("Name").GetString()!)).ToArray();
        foreach (var t in root.GetProperty("LookupFieldTypeEnumerations").EnumerateArray())
            foreach (var v in t.GetProperty("EnumFieldTypeValues").EnumerateArray())
            {
                int width = int.Parse(v.GetProperty("Bits").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
                var field = v.Deserialize<Field>()!;
                ulong na = ulong.MaxValue >> (64 - width + (field.Signed ? 1 : 0));
                bool number = field.FieldType is "NUMBER" or "DURATION";
                dynamicFields[(t.GetProperty("Name").GetString()!,v.GetProperty("value").GetUInt64())] =
                    field with { Name = v.GetProperty("name").GetString()!, BitLength = width,
                        UnknownValue = number ? na : null, OutOfRangeValue = number ? na-1 : null,
                        ReservedValue = number ? na-2 : null };
            }

        var upstream = root.GetProperty("PGNs").Deserialize<Definition[]>()!;
        var extra = community.GetProperty("PGNs").Deserialize<Definition[]>()!;
        foreach (var d in extra) d.Source = "Community";
        // Both Victron transports use the same manufacturer, industry and register header.
        // Keep them in the dispatch table so imported layouts respect both sets of selectors.
        var single = upstream.Single(d=>d.Id=="victronVeCanRegister");
        var fast = new Definition {
            PGN=126720, Id="victronVeCanRegisterFast", Source="Victron", Type="Fast",
            MinLength=4, Length=223, Fields=single.Fields,
            Description="Victron VE.Can registers · fast packet",
            Explanation="VE.Can registers v24. Choose Victron in the source filter to browse registers. Unknown bodies remain hex."
        };
        builtIn = [..upstream, ..extra, fast, Backlight()];
        foreach (var d in builtIn) d.Matches = d.Fields.Where(f => f.Match.HasValue).ToArray();
        defaults = current = new Catalog(builtIn);
    }

    // Public PGN descriptions identify the message but omit the physical bit layout.
    // Keep an explicit reference entry until the installation has a verified definition.
    private static Definition Backlight() => new()
    {
        PGN = 128793, Id = "instrumentBacklightSynchronization", Source = "Reference",
        Description = "Instrument Backlight Synchronization", Type = "Unverified",
        ReferenceFields = "NMEA field order · All wire positions unverified\n" +
            "1 Zone identifier   ·   2 Illumination preset   ·   3 Configuration data   ·   4 Reserved\n" +
            "5 Illumination level   ·   6 Light status   ·   7 Reserved",
        Explanation = "Raw frames only. Import a verified layout to enable field decoding.\n" +
            "EmpirBus settings · Zones 1–252. Illumination 0–1000 in 0.1% steps. " +
            "Presets 1–6 cover unlit, night, dusk, day and two user settings.\n" +
            "Status indicators include normal, undetected, general, thermal or voltage fault, maintenance and overcurrent. " +
            "Controller settings do not specify CAN bit positions or status codes."
    };

    internal static CatalogEntry Describe(Definition d)
    {
        string size = d.Source == "Reference" ? "—" : d.Length == null ? $"{d.MinLength}+" :
            d.MinLength == null ? $"{d.Length}" : $"{d.MinLength}–{d.Length}";
        string status = d.Source == "Reference" ? "Unverified" : d.Source == "Custom" ? "Custom" :
            d.Source == "Victron" ? "Partial" : d.Source == "Community" ? "Experimental" :
            d.Fallback ? "Range" : !d.Interpretable ? "Raw layout" :
            d.Complete ? "Complete" : "Partial";
        string fields = d.ReferenceFields ?? string.Join(", ",d.Fields.Where(f => f.FieldType is not ("SPARE" or "RESERVED"))
            .Select(f => f.Name + (f.Unit.Length > 0 ? $" ({f.Unit})" : "") +
                (d.Source == "Custom" ? $" [{f.BitOffset}–{f.BitOffset+f.BitLength-1}]" : "")));
        string match = string.Join(", ",d.Matches.Select(f => $"{f.Name} = {f.Match}" +
            (f.LookupEnumeration != null && Lookup(f.LookupEnumeration,f.Match!.Value) is string name ? $" ({name})" : "")));
        if (d.Id=="victronVeCanRegister")
            return new(d.PGN,d.Description,d.Type,"4–8",status,fields,d.Id,match,
                "Enhanced with Victron VE.Can registers v24. Choose Victron in the source filter to browse registers. Unknown bodies remain hex.",d.Source);
        return new(d.PGN,d.Description,d.Type,size,status,fields,d.Id,match,
            (d.Missing.Length == 0 ? "" : "Missing in CANboat · " + string.Join(", ",d.Missing)) + (d.Explanation == null ? "" : "\n" + d.Explanation),d.Source);
    }
}
