using System;
using System.Collections.Generic;
using System.Threading;

namespace Nmea.Diagnostics;

public sealed class VirtualClock(DateTime origin) : IClock
{
    public DateTime UtcNow => origin.AddTicks(Ticks);
    public long Ticks { get; internal set; }
    public long Frequency => TimeSpan.TicksPerSecond;
}

public sealed record Playback(Guid SessionId, long Generation, long Ticks, DateTime Utc, bool AtEnd, AnalysisSnapshot Analysis)
{
    public long ConsumedRows { get; init; }
    public double Seconds => (double)Ticks / TimeSpan.TicksPerSecond;
}

// One caller at a time. Cancel the previous advance before scheduling another.
// A cancelled reader must be rebuilt before the next request can use it.
public sealed class ReplayTimeline : IDisposable
{
    readonly Func<IClock,IAnalysisSession> factory;
    readonly object sync = new();
    readonly Guid session = Guid.NewGuid();
    VirtualClock clock;
    IAnalysisSession analysis = null!;
    IEnumerator<LogRow>? rows;
    bool ended, invalid, disposed, boundaryReported;
    long generation;
    long nextTick, consumed, lastRowTicks;
    long committedRows, committedTicks;
    const long TickStep = TimeSpan.TicksPerMillisecond * 100;
    public LogInfo Info { get; }
    internal event Action<LogRow>? RowRead;
    internal event Action<Finding, long>? FindingOpened;

    public ReplayTimeline(LogInfo info, Func<IClock,IAnalysisSession> create)
    {
        Info = info;
        factory = create;
        clock = new(info.StartUtc);
        Reset();
    }

    // A detail window can sample history without moving the active replay cursor.
    public ReplayTimeline Fork() => new(Info,factory);

    void Reset()
    {
        rows?.Dispose();
        clock = new(Info.StartUtc);
        analysis = factory(clock);
        if (analysis is IFindingSource network)
            network.FindingOpened += finding => FindingOpened?.Invoke(finding, consumed);
        analysis.Reset(ResetReason.Seek);
        rows = TrafficLog.Read(Info.Path,session).GetEnumerator();
        ended = !rows.MoveNext();
        boundaryReported = false;
        consumed = lastRowTicks = 0;
        nextTick = TickStep;
        generation++;
        invalid = false;
    }

    void AdvanceClock(long to, CancellationToken token)
    {
        // Empty time preceding a range export has no sensor state to age.
        if (consumed == 0) nextTick = to - to % TickStep + TickStep;
        // Coalescing depends on the next recorded event, never on a UI seek/playback
        // destination. A single seek and many short advances visit the same deadlines.
        long nextEvent = ended ? Info.Duration : rows!.Current.Ticks;
        while (nextTick <= to)
        {
            token.ThrowIfCancellationRequested();
            clock.Ticks = nextTick;
            analysis.Tick(clock.Ticks);
            bool longSilence = nextEvent - nextTick > TimeSpan.TicksPerHour &&
                nextTick - lastRowTicks >= TimeSpan.TicksPerMinute;
            nextTick += longSilence ? TimeSpan.TicksPerMinute : TickStep;
        }
        clock.Ticks = to;
    }

    bool ConsumeRow(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var row = rows!.Current;
        AdvanceClock(row.Ticks, token);
        // A scheduled deadline can fire before the next row at the very same instant.
        // Record its old cursor. Events caused by this row must include the row itself.
        consumed++;
        RowRead?.Invoke(row);
        if (row.Warning is { } warning)
        {
            analysis.Observe(new(session,clock.UtcNow,clock.Ticks,Severity.Warning,"CSV",warning,IsGap:row.Gap));
            if (row.Gap) analysis.Reset(ResetReason.Gap);
        }
        if (row.Frame is { } frame) analysis.Accept(frame);
        lastRowTicks = row.Ticks;
        ended = !rows.MoveNext();
        return row.Frame != null;
    }

    public Playback Advance(long target, bool seek = false, bool step = false, CancellationToken token = default,
        long? throughRow = null)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            if (throughRow.HasValue && (!seek || step || throughRow < 0))
                throw new ArgumentException("An exact cursor requires a nonnegative seek position.",nameof(throughRow));
            token.ThrowIfCancellationRequested();
            target = Math.Clamp(target,0,Info.Duration);
            try
            {
                bool restorePosition = invalid && step && !seek;
                if (seek || invalid || (!step && target < clock.Ticks)) Reset();
                if (restorePosition)
                {
                    // A cancelled pass may have consumed an arbitrary prefix. Recreate
                    // the last published cursor by row count, including timestamp ties.
                    while (!ended && consumed < committedRows) ConsumeRow(token);
                    AdvanceClock(committedTicks, token);
                }
                while (!ended && (step || rows!.Current.Ticks <= target) && (throughRow==null || consumed<throughRow))
                {
                    if (ConsumeRow(token) && step) break;
                }
                if (!step) AdvanceClock(target,token);
                token.ThrowIfCancellationRequested();
                if (ended && !boundaryReported)
                {
                    analysis.EndOfInput();
                    boundaryReported = true;
                }
                var snapshot = analysis.SnapshotAt(clock.Ticks);
                token.ThrowIfCancellationRequested();
                committedRows = consumed;
                committedTicks = clock.Ticks;
                return new(session,generation,clock.Ticks,clock.UtcNow,ended,snapshot) { ConsumedRows=consumed };
            }
            catch { invalid = true; throw; }
        }
    }

    public void Dispose()
    {
        lock (sync) { disposed = true; rows?.Dispose(); }
    }
}
