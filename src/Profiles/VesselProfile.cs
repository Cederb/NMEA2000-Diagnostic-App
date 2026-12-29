using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Nmea.Diagnostics;

public sealed record VesselProfile
{
    public int Version { get; init; } = 1;
    public string Name { get; init; } = "Default";
    public string LastPort { get; init; } = "";
    public Dictionary<string,int> ColumnWidths { get; init; } = new();
    public Dictionary<string,bool> ColumnVisibility { get; init; } = new();
    public bool Dark { get; init; }
    public bool UseUtc { get; init; } = true;
    public string BaselinePath { get; init; } = "";
    public string[] Watchlist { get; init; } = [];
    public bool Nautical { get; init; } = true;
    public int InactiveSeconds { get; init; } = 10;
    public int RawCapacity { get; init; } = 500;
    public int HighLoad { get; init; } = 80;
    public bool LearnCadence { get; init; }
    public int HeadingDifferenceDegrees { get; init; } = 15;
    public int RecoveryMs { get; init; } = 1000;
    public Dictionary<int,int> Deadlines { get; init; } = new();
    public Dictionary<string,string> Aliases { get; init; } = new();
    public int SegmentMinutes { get; init; }
    public int PreEventSeconds { get; init; }
    public int RecordingBudgetMb { get; init; } = 512;
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"NmeaDiagnostics","profile.json");

    public AnalysisOptions Options() => new(InactiveSeconds * 1000,RawCapacity,
        MissingAfterMs:new Dictionary<int,int>(Deadlines),HighLoadPercent:HighLoad,LearnCadence:LearnCadence,
        HeadingDifferenceDegrees:HeadingDifferenceDegrees,RecoveryMs:RecoveryMs);

    public void Check()
    {
        if (Version != 1 || string.IsNullOrWhiteSpace(Name) || Name.Length > 100 || LastPort == null ||
            InactiveSeconds is <1 or >3600 || HighLoad is <1 or >100 || RawCapacity is <100 or >20000 ||
            Deadlines == null || Aliases == null || ColumnWidths == null || ColumnVisibility == null || PreEventSeconds is <0 or >120 ||
            HeadingDifferenceDegrees is <1 or >180 || RecoveryMs is <100 or >60000 ||
            SegmentMinutes is <0 or >1440 || RecordingBudgetMb is <1 or >100000)
            throw new InvalidDataException("Invalid or unsupported vessel profile.");
        if (BaselinePath == null || BaselinePath.Length > 32767 || BaselinePath.IndexOfAny(['\0','\r','\n']) >= 0 ||
            Watchlist == null || Watchlist.Length > 24)
            throw new InvalidDataException("Invalid baseline or signal list.");
        foreach (var signal in Watchlist)
            if (string.IsNullOrWhiteSpace(signal) || signal.Length > 240 || signal.IndexOfAny(['\0','\r','\n']) >= 0)
                throw new InvalidDataException("Invalid watched signal.");
        foreach (var (pgn,deadline) in Deadlines)
            if (pgn is <0 or >262143 || deadline is <10 or >86400000) throw new InvalidDataException("Invalid PGN or timeout.");
        foreach (var (id,value) in Aliases)
            if (id.Length!=18 || !id.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ||
                !ulong.TryParse(id.AsSpan(2),System.Globalization.NumberStyles.HexNumber,null,out _) || string.IsNullOrWhiteSpace(value) || value.Length>100)
                throw new InvalidDataException("Use a full hexadecimal NAME and a short label.");
    }

    public static VesselProfile Load(string path)
    {
        if (new FileInfo(path).Length > 1048576) throw new InvalidDataException("Profile is too large.");
        var profile = JsonSerializer.Deserialize<VesselProfile>(File.ReadAllText(path)) ?? throw new InvalidDataException("Empty profile.");
        profile.Check();
        var canonical=new Dictionary<string,string>();
        foreach(var pair in profile.Aliases)
            if(!canonical.TryAdd("0x"+pair.Key[2..].ToUpperInvariant(),pair.Value))
                throw new InvalidDataException("A device NAME has more than one alias.");
        return profile with { Aliases=canonical };
    }

    public void Save(string path)
    {
        Check();
        OutputFiles.Write(path, writer => writer.Write(JsonSerializer.Serialize(this,new JsonSerializerOptions { WriteIndented = true })));
    }
}

public static class OutputFiles
{
    public static void Write(string path,Action<StreamWriter> write, params string[] protectedPaths)
    {
        path = Path.GetFullPath(path);
        foreach (var source in protectedPaths)
            if (!string.IsNullOrWhiteSpace(source) && string.Equals(Path.GetFullPath(source),path,StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose a different file to preserve your original recording.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using (var writer = new StreamWriter(stream,new System.Text.UTF8Encoding(false))) write(writer);
            File.Move(temporary,path,true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
