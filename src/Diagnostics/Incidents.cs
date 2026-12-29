using System;
using System.Collections.Generic;
using System.Linq;

namespace Nmea.Diagnostics;

internal sealed class Incidents(IClock clock, AnalysisOptions options)
{
    private readonly Dictionary<(string Code, StreamKey? Key), Finding> active = [];
    private readonly Dictionary<(string Code, StreamKey? Key), long> recovering = [];
    private readonly Queue<Finding> history = [];
    private long serial;
    private long? fresh;
    private bool gap;
    internal bool HasGap => gap;
    internal event Action<Finding>? Opened;
    private readonly Dictionary<string, (StreamKey A, StreamKey B, long Since)> comparisons = [];

    internal void Clear()
    {
        active.Clear();
        history.Clear();
        recovering.Clear();
        comparisons.Clear();
        serial = 0;
        gap = false;
        fresh = null;
    }

    private void Store(Finding finding)
    {
        if (history.Count >= 256) history.Dequeue();
        history.Enqueue(finding);
    }

    internal void Raise(string code, StreamKey? key, string reason, string check, long? seq,
        double? observed = null, double? threshold = null, string unit = "", Severity severity = Severity.Warning)
    {
        var id = (code, key);
        recovering.Remove(id);
        if (!active.TryGetValue(id, out var item))
        {
            if (active.Count >= 512) End(active.Keys.First(), FindingState.Indeterminate);
            active[id] = new(++serial, code, severity, FindingState.Active, key, clock.UtcNow, clock.UtcNow,
                1, reason, check, seq, seq, observed, threshold, unit);
            Opened?.Invoke(active[id]);
        }
        else
            active[id] = item with { Reason = reason, LastUtc = clock.UtcNow, LastSequence = seq,
                Observed = observed, Count = item.Count + (seq != null && item.LastSequence != seq ? 1 : 0) };
    }

    private void End((string Code, StreamKey? Key) id, FindingState state)
    {
        recovering.Remove(id);
        if (active.Remove(id, out var item)) Store(item with { State = state, LastUtc = clock.UtcNow });
    }

    internal void Invalidate(long? epoch = null)
    {
        foreach (var id in active.Keys)
            if (id.Key != null && (epoch == null || id.Key.Value.Epoch == epoch))
                End(id, FindingState.Indeterminate);
    }

    internal void Gap(string reason, long? sequence)
    {
        gap = true;
        comparisons.Clear();
        fresh = null;
        Invalidate();
        Raise("CaptureGap", null, reason, "Inspect input and adapter counters before judging sensors.",
            sequence, severity: Severity.Error);
    }

    internal void Traffic(long now)
    {
        if (gap) fresh ??= now;
    }

    internal void Healthy(string code, StreamKey? key, long now)
    {
        var id = (code, key);
        if (!active.ContainsKey(id)) return;
        if (!recovering.TryGetValue(id, out long since)) recovering[id] = since = now;
        if ((now - since) * 1000d / clock.Frequency >= options.RecoveryMs)
            End(id, FindingState.Resolved);
    }

    internal void Tick(long now, double load, double seconds, IEnumerable<StreamTraffic> streams)
    {
        if (gap)
        {
            if (fresh == null || (now - fresh.Value) * 1000d / clock.Frequency < options.RecoveryMs) return;
            End(("CaptureGap", null), FindingState.Resolved);
            gap = false;
        }
        // A successful transfer may be an on-demand product message. It does
        // not have to repeat to prove the recovery interval elapsed.
        foreach (var (id,since) in recovering)
            if (id.Code=="IncompleteTransfer" && (now-since)*1000d/clock.Frequency>=options.RecoveryMs)
                End(id,FindingState.Resolved);
        if (seconds >= 1 && load >= options.HighLoadPercent)
            Raise("HighLoad", null, $"Estimated bus utilization {load:F1}% over {seconds:F1} s.",
                "Check the highest-rate PGNs and serial queue.", null, load, options.HighLoadPercent, "%");
        else Healthy("HighLoad", null, now);

        // Compare only two matching, recent heading streams. Neither is assumed correct.
        CompareHeadings(now, streams, "True");
        CompareHeadings(now, streams, "Magnetic");
        foreach (var stream in streams)
        {
            var key = stream.Key;
            double age = (now - Math.Max(stream.LastTicks, fresh ?? long.MinValue)) * 1000d / clock.Frequency;
            bool stale = age >= Math.Min(stream.Deadline ?? double.PositiveInfinity,options.InactiveAfterMs);
            if (stale)
            {
                End(("RapidStream",key),FindingState.Indeterminate);
                End(("Intermittent",key),FindingState.Indeterminate);
            }
            if (!stale && stream.Intermittent)
                Raise("Intermittent", key, $"Repeated delayed returns of PGN {key.Pgn} from {key.Source}.",
                    "Check capture continuity and the configured deadline.", stream.LastSequence);
            else Healthy("Intermittent", key, now);
            if (!stale && stream.Samples >= 12 && stream.Mean is > 0 && PgnCatalog.NominalMs(key.Pgn) is int nominal &&
                stream.Mean < nominal / 5.0)
                Raise("RapidStream", key, $"PGN {key.Pgn} average interval {stream.Mean:F1} ms, nominal {nominal} ms.",
                    "Check the sender's configured update interval and any gateway duplication.", stream.LastSequence,
                    stream.Mean, nominal / 5d, "ms", Severity.Info);
            else Healthy("RapidStream", key, now);
            if (stream.Deadline is not double threshold) continue;
            if (age >= threshold)
                Raise("MissingStream", key, $"No PGN {key.Pgn} from {key.Source} for {age:F0} ms.",
                    "Check other PGNs from this source, then verify its expected transmit interval.",
                    stream.LastSequence, age, threshold, "ms");
            else Healthy("MissingStream", key, now);
        }
    }

    private void CompareHeadings(long now, IEnumerable<StreamTraffic> streams, string reference)
    {
        var pair = streams.Where(x => x.Key.Pgn == 127250 && x.Key.Reference == reference &&
            x.Heading.HasValue && (now - x.LastTicks) * 1000d / clock.Frequency < 500)
            .OrderBy(x => x.Key.Source).Take(3).ToArray();
        comparisons.TryGetValue(reference, out var previous);
        if (pair.Length != 2 || pair[0].Key != previous.A || pair[1].Key != previous.B)
        {
            if (comparisons.Remove(reference))
                End(("HeadingDifference", previous.A), FindingState.Indeterminate);
        }
        if (pair.Length != 2) return;
        var a = pair[0];
        var b = pair[1];
        double delta = Math.Abs(Math.IEEERemainder(a.Heading!.Value - b.Heading!.Value, Math.Tau)) * 180 / Math.PI;
        if (delta <= options.HeadingDifferenceDegrees)
        {
            Healthy("HeadingDifference", a.Key, now);
            comparisons[reference] = (a.Key, b.Key, now);
            return;
        }
        if (!comparisons.ContainsKey(reference))
            comparisons.Add(reference, (a.Key, b.Key, now));
        if (now - comparisons[reference].Since >= clock.Frequency)
            Raise("HeadingDifference", a.Key,
                $"{reference} heading differs by {delta:F1}° between source {a.Key.Source} and {b.Key.Source} (frame {b.LastSequence}).",
                "Confirm both instruments belong to the same vessel and use the same reference.",
                a.LastSequence, delta, options.HeadingDifferenceDegrees, "°", Severity.Info);
    }

    internal Finding[] Snapshot() => active.Values.Concat(history).OrderByDescending(x => x.Id).ToArray();
}
