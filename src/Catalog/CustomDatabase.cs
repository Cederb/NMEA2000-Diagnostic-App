using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using static Nmea.Diagnostics.Canboat;

namespace Nmea.Diagnostics;

/// <summary>A bounded, data-only overlay. Parsing builds a candidate snapshot without changing
/// the live catalog. The desktop publishes it only between sessions, after a successful write.</summary>
public sealed class CustomDatabase
{
    private sealed record Document
    {
        public required int Version { get; init; }
        public required Layout[] PGNs { get; init; }
    }

    private sealed record Layout
    {
        public required int PGN { get; init; }
        public required string Id { get; init; }
        public required string Description { get; init; }
        public required string Type { get; init; }
        public required int Length { get; init; }
        public required Signal[] Fields { get; init; }
        public string Notes { get; init; } = "";
    }

    private sealed record Signal
    {
        public required string Name { get; init; }
        public required int BitOffset { get; init; }
        public required int BitLength { get; init; }
        public string Kind { get; init; } = "Number";
        public string Unit { get; init; } = "";
        public bool Signed { get; init; }
        public bool Key { get; init; }
        public double Resolution { get; init; } = 1;
        public double Offset { get; init; }
        public double? RangeMin { get; init; }
        public double? RangeMax { get; init; }
        public ulong? Match { get; init; }
        public ulong? UnknownValue { get; init; }
        public ulong? OutOfRangeValue { get; init; }
        public ulong? ReservedValue { get; init; }
        public Dictionary<ulong,string>? Labels { get; init; }
    }

    private const int MaxBytes = 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        MaxDepth = 12, AllowDuplicateProperties = false, RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData),"NmeaDiagnostics","custom-pgns.json");
    public string Revision { get; }
    public IReadOnlyList<CatalogEntry> Entries { get; }
    private readonly byte[] json;
    private readonly Catalog catalog;

    public static CustomDatabase Read(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length is < 1 or > MaxBytes)
            throw new InvalidDataException("Choose a nonempty JSON file up to 1 MiB.");
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return new(bytes);
    }

    public static CustomDatabase Parse(string content) => new(Encoding.UTF8.GetBytes(content));

    private CustomDatabase(byte[] bytes)
    {
        if (bytes.Length > MaxBytes) throw new InvalidDataException("Database exceeds 1 MiB.");
        json = bytes;
        ReadOnlySpan<byte> data = bytes;
        if (data.StartsWith(Encoding.UTF8.Preamble)) data = data[Encoding.UTF8.Preamble.Length..];
        var doc = JsonSerializer.Deserialize<Document>(data,Options);
        if (doc is not { Version:1, PGNs.Length: >= 1 and <= 256 })
            throw new InvalidDataException("Expected Version 1 with 1 to 256 definitions in PGNs.");

        var ids = Defaults.Entries.Select(e=>e.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var definitions = new List<Definition>();
        foreach (var layout in doc.PGNs)
        {
            if (layout == null) throw new InvalidDataException("Null definition.");
            var d = Compile(layout);
            if (!ids.Add(d.Id)) throw Error(layout,"duplicate definition ID");
            var peers = definitions.Where(x=>x.PGN==d.PGN).ToArray();
            if (peers.Length >= 64) throw Error(layout,"more than 64 variants for this PGN");
            foreach (var existing in (Defaults.ByPgn.GetValueOrDefault(d.PGN) ?? []).Concat(peers))
            {
                if (existing.Source=="Reference") continue;
                if (existing.Type!=d.Type) throw Error(layout,$"transport differs from {existing.Id}");
                if (!Overlaps(d,existing)) continue;
                // A custom layout can refine a completely opaque manufacturer record
                // only when it also requires all its existing match bits.
                if (existing.Source=="CANboat" && !existing.Interpretable && Restricts(d,existing)) continue;
                throw Error(layout,$"wire layout overlaps {existing.Id}");
            }
            definitions.Add(d);
        }
        Revision = Convert.ToHexString(SHA256.HashData(json))[..12];
        Entries = Array.AsReadOnly(definitions.Select(Describe).ToArray());
        catalog = Combine(this,definitions.ToArray());
    }

    private static InvalidDataException Error(Layout d,string reason) =>
        new($"PGN {d.PGN} ({d.Id}) · {reason}.");

    private static bool Good(string? value, int limit, bool empty = false) =>
        value != null && value.Length <= limit && (empty || !string.IsNullOrWhiteSpace(value)) &&
        !value.Any(c => char.IsControl(c) || c == '|');

    private static Definition Compile(Layout d)
    {
        if (d.PGN is < 1 or > 0x3FFFF || ((d.PGN >> 8 & 255)<240 && (d.PGN & 255)!=0))
            throw Error(d,"invalid PGN or nonzero destination byte in an addressed PGN");
        if (PgnCatalog.Native(d.PGN) || d.PGN is 59392 or 59904 or 60160 or 60416 or 60928 or 126464 or 126993 or 126996 or 126998)
            throw Error(d,"a specialized decoder owns this PGN");
        if (!Good(d.Id,64) || !d.Id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-') ||
            !Good(d.Description,120) || !Good(d.Notes,500,true))
            throw Error(d,"check the ID, description and notes");
        if (d.Type is not ("Single" or "Fast") || d.Length < 1 || d.Length > (d.Type=="Single"?8:223))
            throw Error(d,"use Single with 1–8 bytes or Fast with 1–223 assembled bytes");
        if (d.Fields is not { Length: >=1 and <=128 } || d.Fields.Any(f=>f==null))
            throw Error(d,"expected 1 to 128 fields");

        int position = 0;
        var fields = new List<Field>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Gap(int next)
        {
            if (next > position)
                fields.Add(new() { Order=fields.Count+1, FieldType="RESERVED", BitOffset=position, BitLength=next-position });
        }
        foreach (var f in d.Fields.OrderBy(f=>f.BitOffset))
        {
            if (!Good(f.Name,72) || !names.Add(f.Name) || !Good(f.Unit,20,true))
                throw Error(d,"invalid field name, duplicate name or invalid unit");
            if (f.BitOffset<position || f.BitLength<1 || f.BitLength>d.Length*8 || f.BitOffset>d.Length*8-f.BitLength)
                throw Error(d,$"{f.Name} overlaps another field or exceeds the message");
            bool text = f.Kind=="Text", floating = f.Kind=="Float";
            if (f.Kind is not ("Number" or "Float" or "Text") ||
                (text && (f.BitOffset%8!=0 || f.BitLength%8!=0)) ||
                (floating && f.BitLength!=32) || (!text && f.BitLength>64))
                throw Error(d,$"{f.Name} requires Number (1–64 bits), Float (32 bits) or byte-aligned Text");

            ulong max = ulong.MaxValue >> (64-Math.Min(f.BitLength,64));
            var codes = new[]{f.UnknownValue,f.OutOfRangeValue,f.ReservedValue}.OfType<ulong>().ToArray();
            if (codes.Any(c=>c>max) || codes.Distinct().Count()!=codes.Length || f.Match>max ||
                f.Labels is {} labels && (labels.Count is 0 or >256 ||
                    labels.Any(l=>l.Key>max || codes.Contains(l.Key) || !Good(l.Value,96))))
                throw Error(d,$"{f.Name} has invalid or conflicting raw codes");
            bool scaled = f.Resolution!=1 || f.Offset!=0;
            if (!double.IsFinite(f.Resolution) || f.Resolution==0 || !double.IsFinite(f.Offset) ||
                !double.IsFinite(max*Math.Abs(f.Resolution)+Math.Abs(f.Offset)) || f.RangeMin>f.RangeMax ||
                f.RangeMin is double min && !double.IsFinite(min) || f.RangeMax is double high && !double.IsFinite(high))
                throw Error(d,$"{f.Name} has invalid scaling or range");
            if ((text || floating) && (f.Match!=null || scaled || f.Signed || f.Labels!=null || codes.Length>0) ||
                text && (f.RangeMin!=null || f.RangeMax!=null || f.Unit!="") ||
                f.Match!=null && (f.Key || f.Signed || scaled || f.Labels!=null || codes.Length>0 ||
                    f.RangeMin!=null || f.RangeMax!=null || f.Unit!="") ||
                f.Labels!=null && (scaled || f.Signed))
                throw Error(d,$"{f.Name} has incompatible field options");

            Gap(f.BitOffset);
            fields.Add(new() {
                Order=fields.Count+1, Id="custom"+fields.Count, Name=f.Name, BitOffset=f.BitOffset,
                BitLength=f.BitLength, Match=f.Match, PartOfPrimaryKey=f.Key, Resolution=f.Resolution,
                Signed=f.Signed, SignedWithOffset=f.Signed, Offset=f.Offset, Unit=f.Unit, RangeMin=f.RangeMin, RangeMax=f.RangeMax,
                UnknownValue=f.UnknownValue, OutOfRangeValue=f.OutOfRangeValue, ReservedValue=f.ReservedValue,
                Labels=f.Labels, FieldType=text?"STRING_FIX":floating?"FLOAT":f.Labels!=null?"LOOKUP":"NUMBER"
            });
            position = f.BitOffset+f.BitLength;
        }
        Gap(d.Length*8);
        var result = new Definition {
            PGN=d.PGN, Id=d.Id, Source="Custom", Description=d.Description, Explanation=d.Notes,
            Type=d.Type, Length=d.Length, Fields=fields.ToArray(), Matches=fields.Where(f=>f.Match!=null).ToArray()
        };
        if (!result.Interpretable) throw Error(d,"at least one field must be a value");
        return result;
    }

    // Compare wire bits, so slicing one selector into several fields cannot evade collision checks.
    private static IEnumerable<(int Bit, bool Set)> Conditions(Definition d)
    {
        foreach (var f in d.Matches)
            for (int i=0;i<f.BitLength;i++) yield return (f.BitOffset+i,(f.Match!.Value & (1UL<<i))!=0);
    }
    internal static bool Overlaps(Definition a, Definition b)
    {
        if (a.PGN!=b.PGN || (a.MinLength??a.Length)>b.Length || (b.MinLength??b.Length)>a.Length) return false;
        var bits = Conditions(a).ToDictionary(c=>c.Bit,c=>c.Set);
        return Conditions(b).All(c=>!bits.TryGetValue(c.Bit,out bool value) || value==c.Set);
    }
    private static bool Restricts(Definition a, Definition b) => !Conditions(b).Except(Conditions(a)).Any();

    public string Json => Encoding.UTF8.GetString(json).TrimStart('\uFEFF');
    public void Export(string path) => File.WriteAllBytes(path,json);

    public static void LoadInstalled(string path)
    {
        var next = File.Exists(path) ? Read(path).catalog : Defaults;
        Use(next);
    }

    public static void Install(CustomDatabase? next, string path)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        if (next == null) File.Delete(path);
        else
        {
            string temp = Path.Combine(directory,$".pgn-{Guid.NewGuid():N}.tmp");
            try
            {
                using (var file = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    file.Write(next.json);
                    file.Flush(true);
                }
                File.Move(temp,path,overwrite:true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        Use(next?.catalog ?? Defaults);
    }
}
