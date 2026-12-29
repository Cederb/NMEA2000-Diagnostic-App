using System.Collections.Generic;

namespace Nmea.Diagnostics;

public sealed record CanReading(string Device, string Name, string Unit, double? Value, string? Text,
    int? Cell, bool? Alarm, Frame Evidence, double AgeSeconds = 0, double? Minimum = null, double? Maximum = null)
{
    public int? Pgn { get; init; }
    public int? Spn { get; init; }
    public bool Tentative { get; init; }
    public string? Definition { get; init; }
    public bool Stale => AgeSeconds >= 10;
    public string Display => Text ?? Value?.ToString(Definition==null?"0.###":"G9") ?? "—";
}

public sealed record CanMatch(string Profile, string Name, int Identifiers);
public sealed record CanSnapshot(IReadOnlyList<CanReading> Readings, IReadOnlyList<CanMatch> Matches,
    long Rejected, string? LastIssue, long Gaps)
{
    public IReadOnlyList<EngineSource> Engines { get; init; } = [];
}

public sealed record EngineSource(int Address, string Device, string? NameHex, int? ManufacturerCode,
    string? Manufacturer, string? Make, string? Model, string? Serial, string? Unit, string? Software,
    string? EngineFamily, IReadOnlyList<EngineGroup> Groups, EngineDiagnostics? Active, EngineDiagnostics? Previous)
{
    public string? AssignedMake { get; init; }
}

public sealed record EngineGroup(int Pgn, string Description, long Count, double AgeSeconds, long Sequence,
    int Length, string Frames);
public sealed record EngineDiagnostics(bool Historical, string Lamps, IReadOnlyList<EngineFault> Faults,
    double AgeSeconds, string Frames);
public sealed record EngineFault(int? Spn, string Parameter, int Fmi, string Meaning, int? Occurrences,
    string Raw);
