using System;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

public interface IClock
{
    DateTime UtcNow { get; }
    long Ticks { get; }
    long Frequency { get; }
}

public sealed class SystemClock : IClock
{
    public static SystemClock Instance { get; } = new();
    public DateTime UtcNow => DateTime.UtcNow;
    public long Ticks => Stopwatch.GetTimestamp();
    public long Frequency => Stopwatch.Frequency;
}

[Flags]
public enum CanFrameFlags : byte { None = 0, Fd = 1, BitRateSwitch = 2, ErrorStateIndicator = 4 }

public static class CanFd
{
    private static ReadOnlySpan<byte> Sizes => [0,1,2,3,4,5,6,7,8,12,16,20,24,32,48,64];
    public static int Length(int dlc) => (uint)dlc < 16 ? Sizes[dlc] : -1;
    public static int Code(int length) => (uint)length <= 64 ? Sizes.IndexOf((byte)length) : -1;
    public static bool Valid(CanSettings? can, CanFrameFlags flags) =>
        can is { Profile:"raw", Bus.DataKbps:2000 or 5000 } && ((int)flags & ~7)==0 && flags.HasFlag(CanFrameFlags.Fd);
}

public enum CanMode { Silent, Normal, Gateway }
public enum ResetReason { Connect, Clear, Disconnect, Seek, Gap }
public enum Severity { Info, Warning, Error }
public enum CaptureState { Disconnected, Connecting, Connected, Faulted, Reconnecting, Closing, Closed }
public enum RecordingState { Idle, Recording, Stopping, Saved, Incomplete, Failed }

public sealed record AdapterContext(string Port, int Baud = 2000000, CanMode Mode = CanMode.Silent)
{
    // Null retains the NMEA 2000 defaults and the original CSV schema.
    public CanSettings? Can { get; init; }
}

/// <summary>Null destination means global (PDU2). An addressed 255 remains numeric.</summary>
public sealed record Header(int Priority, int Pgn, int Source, int? Destination)
{
    public static Header? Decode(uint canId, bool extended)
    {
        if (canId > (extended ? 0x1FFFFFFFu : 0x7FFu))
            throw new ArgumentOutOfRangeException(nameof(canId), "CAN identifier exceeds its frame width.");
        if (!extended) return null;
        int pgn = (int)((canId >> 8) & 0x3FFFF);
        bool addressed = ((pgn >> 8) & 0xFF) < 240;
        return new((int)(canId >> 26), addressed ? pgn & ~255 : pgn,
            (int)(canId & 255), addressed ? pgn & 255 : null);
    }
}

/// <summary>Raw evidence is keyed by (SessionId, Sequence). Ticks use the session's IClock.
/// Remote packets can have a nonzero DLC without payload. They never convey a measurement.</summary>
public sealed class Frame
{
    public Guid SessionId { get; }
    public long Sequence { get; }
    public DateTime Utc { get; }
    public long Ticks { get; }
    public AdapterContext Context { get; }
    public uint CanId { get; }
    public bool Extended { get; }
    public bool Remote { get; }
    public int Dlc { get; }
    public CanFrameFlags Flags { get; }
    public bool IsFd => Flags.HasFlag(CanFrameFlags.Fd);
    public ImmutableArray<byte> Data { get; }
    public Header? Header { get; }

    public Frame(Guid sessionId, long sequence, DateTime utc, long ticks, AdapterContext context,
        uint canId, bool extended, bool remote, int dlc, ReadOnlySpan<byte> data, CanFrameFlags flags = CanFrameFlags.None)
    {
        ArgumentNullException.ThrowIfNull(context);
        Flags = flags;
        if (flags != CanFrameFlags.None)
        {
            if (remote || !CanFd.Valid(context.Can, flags) || CanFd.Length(dlc) != data.Length)
                throw new ArgumentException("Expected a raw CAN FD data frame with matching DLC and data rate.");
        }
        else if ((uint)dlc > 8 || (dlc != data.Length && !(remote && data.IsEmpty)))
            throw new ArgumentException("Expected 0 to 8 bytes matching the CAN DLC.", nameof(dlc));
        SessionId = sessionId;
        Sequence = sequence;
        Utc = utc.Kind switch
        {
            DateTimeKind.Local => utc.ToUniversalTime(),
            DateTimeKind.Unspecified => DateTime.SpecifyKind(utc, DateTimeKind.Utc),
            _ => utc
        };
        Ticks = ticks;
        Context = context;
        CanId = canId;
        Extended = extended;
        Remote = remote;
        Dlc = dlc;
        if (context.Can == null) Header = Header.Decode(canId, extended);
        else if (canId > (extended ? 0x1FFFFFFFu : 0x7FFu))
            throw new ArgumentOutOfRangeException(nameof(canId), "CAN identifier exceeds its frame width.");
        Data = ImmutableArray.Create(data);
    }
}

public sealed record Observation(Guid SessionId, DateTime Utc, long Ticks, Severity Severity,
    string Code, string Reason, long? Sequence = null, long? Count = null,
    bool IsGap = false, int? NativeError = null);

[Flags]
public enum SerialErrors : uint
{
    None = 0, Overflow = 1, Overrun = 2, Parity = 4, Framing = 8, Break = 16
}

public readonly record struct ReceiveStatus(int QueuedBytes, SerialErrors Errors = SerialErrors.None,
    int? NativeError = null);

/// <summary>Calls are serialized on one worker. Implementations use finite reads, report a
/// failed query even with zero queued bytes and make Close/Dispose idempotent.</summary>
public interface IFrameSource : IDisposable
{
    string? DeviceIdentity => null;
    string? AdapterDetails => null;
    void Open(AdapterContext context);
    ReceiveStatus Query();
    int Read(byte[] buffer, int count);
    void Close();
}

public interface IConfigurableSource
{
    void Configure(CanMode mode);
}

public interface IAnalysisSession
{
    void Accept(Frame frame);
    void Observe(Observation observation);
    void Tick(long ticks);
    void Reset(ResetReason reason);
    AnalysisSnapshot Snapshot();

    // A replay can stop between periodic Tick deadlines. Protocols owning
    // incomplete transfers can report them exactly once at the input boundary.
    AnalysisSnapshot SnapshotAt(long ticks) => Snapshot();
    void EndOfInput() { }
}

public interface IFindingSource
{
    event Action<Finding>? FindingOpened;
}

public readonly record struct CommandResult(bool Success, string Message);
public sealed record RecordingStatus(RecordingState State, string Path, long Accepted,
    long Written, long Rejected, double ElapsedSeconds, string? Error)
{
    public long Pending => Accepted - Written;
    public static RecordingStatus Idle { get; } = new(RecordingState.Idle, "", 0, 0, 0, 0, null);
}

/// <summary>One instance per file. RequestStop closes admission. Completion includes final flush.</summary>
public interface IRecorder : IAsyncDisposable
{
    RecordingStatus Status { get; }
    bool TryEnqueue(Frame frame);
    void RequestStop();
    Task<RecordingStatus> Completion { get; }
}

/// <summary>Immutable published view. Generation advances at connect and clear.
/// Sequence does not reset at clear. A successful configuration write is unverified on this adapter.</summary>
public sealed record SessionSnapshot(Guid SessionId, long Generation, long Sequence, DateTime Utc,
    long Ticks, AdapterContext Context, CaptureState State, AnalysisSnapshot Analysis,
    RecordingStatus Recording, string? LastFault, long DecodeErrors, long NoiseBytes, long DriverErrors,
    int BufferedBytes, bool ModeUncertain)
{
    public int QueuedBytes { get; init; }
    public int CommandBacklog { get; init; }
    public double LastBatchMilliseconds { get; init; }
    public string? DeviceIdentity { get; init; }
    public string? AdapterDetails { get; init; }
    public DateTime? LastConfigurationUtc { get; init; }
    public bool TrafficObserved => Sequence > 0;
}
