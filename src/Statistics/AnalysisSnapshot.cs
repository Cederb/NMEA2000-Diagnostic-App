using System;
using System.Collections.Generic;

namespace Nmea.Diagnostics;

public sealed record AnalysisOptions(
    int InactiveAfterMs = 10000,
    int RawCapacity = 500,
    int TransferTimeoutMs = 1000,
    int RecoveryMs = 1000,
    IReadOnlyDictionary<int, int>? MissingAfterMs = null,
    double HighLoadPercent = 80,
    bool LearnCadence = false,
    int HeadingDifferenceDegrees = 15);

public sealed record AnalysisSnapshot(
    long TotalFrames, long CompletedMessages, long FailedTransfers,
    double FramesPerSecond, double BusLoadPercent,
    int ActiveSources, int InactiveAfterMs, double? LastFrameAgeMs,
    IReadOnlyList<Frame> RawFrames, IReadOnlyList<SourceSnapshot> Sources,
    IReadOnlyList<PgnSnapshot> Pgns, IReadOnlyList<DeviceSnapshot> Devices,
    IReadOnlyList<StreamSnapshot> Streams, IReadOnlyList<Measurement> Measurements,
    IReadOnlyList<Finding> Findings, IReadOnlyList<Observation> Events)
{
    public CanSnapshot? Can { get; init; }
    public DateTime? FirstFrameUtc { get; init; }
    public string? CatalogVersion { get; init; }
    public static AnalysisSnapshot Empty { get; } = new(0,0,0,0,0,0,10000,null,[],[],[],[],[],[],[],[]);
}

public sealed record SourceSnapshot(int Source, long Frames, int LastPgn, DateTime LastUtc,
    double AgeMs, bool Active, string NameHex, long Epoch);

public sealed record PgnSnapshot(int Pgn, string Description, long Frames, long Messages, int LastSource,
    int LastLength, DateTime LastUtc, double AgeMs, IReadOnlyList<int> Sources)
{
    public string? Support { get; init; }
    // Counts correspond to Sources in the same order. Addresses can change owners.
    public IReadOnlyList<long> SourceFrames { get; init; } = [];
    public IReadOnlyList<long> DecodedMessages { get; init; } = [];
    public IReadOnlyList<long> LimitedMessages { get; init; } = [];
}

public sealed record DeviceSnapshot(int? Address, long Epoch, string NameHex, string Manufacturer,
    int? ManufacturerCode, string DeviceClass, string Function, int? DeviceInstance, int? FunctionInstance,
    int? SystemInstance, int? Industry, bool? ArbitraryAddressCapable, int? UniqueNumber,
    string Model, string Serial, string Firmware, string Installation, long ClaimCount,
    DateTime FirstUtc, DateTime LastUtc, DateTime? LastClaimUtc, double AgeMs, double? ClaimAgeMs,
    bool Active, IReadOnlyList<int> AddressHistory, IReadOnlyList<int> ObservedPgns,
    IReadOnlyList<int> TransmittedPgns, IReadOnlyList<int> ReceivedPgns);

public readonly record struct StreamKey(int Source, long Epoch, int Pgn, int? Destination,
    int? Instance, string Reference);

public sealed record StreamSnapshot(StreamKey Key, long Count, double Hertz, double AgeMs,
    double? MeanIntervalMs, double? MaxIntervalMs, double? JitterMs, double BusLoadPercent,
    double? MissingAfterMs, long LastSequence)
{
    public string DeadlineSource { get; init; } = "No expectation";
    public int IntervalCount { get; init; }
}

public enum FieldValidity { Valid, Unavailable, Error, Reserved, Unknown, Truncated }
public sealed record FieldValue(string Key, ulong Raw, int BitOffset, int BitLength, bool Signed,
    double? Value, string Unit, FieldValidity Validity)
{
    public string? Meaning { get; init; }
    public bool IsText { get; init; }
    // Optional short discriminators for dense tables. Stream identity and raw evidence stay intact.
    public string? DisplayContext { get; init; }
}

public sealed record Measurement(StreamKey Key, FieldValue Field, DateTime Utc, double AgeMs,
    double? Minimum, double? Maximum, double? LastValidValue, double? LastValidAgeMs,
    long Sequence, IReadOnlyList<long> FrameSequences, string RawHex);

public enum FindingState { Active, Resolved, Indeterminate }
public sealed record Finding(long Id, string Code, Severity Severity, FindingState State, StreamKey? Stream,
    DateTime FirstUtc, DateTime LastUtc, long Count, string Reason, string NextCheck,
    long? FirstSequence, long? LastSequence, double? Observed, double? Threshold, string Unit);
