using System;
using System.Collections.Generic;
using System.Linq;

namespace Nmea.Diagnostics;

internal sealed class PgnTraffic(int pgn, Canboat.Catalog catalog)
{
    private readonly string label=PgnCatalog.Name(pgn,catalog), support=PgnCatalog.Coverage(pgn,catalog);
    internal long Frames, Messages;
    private readonly Dictionary<int,long> sources = [];
    private readonly Dictionary<int,long> interpreted = [], limited = [];
    private int source, length;
    private long ticks;
    private DateTime utc;

    internal void Update(Frame frame)
    {
        Frames++;
        source = frame.Header!.Source;
        sources[source]=sources.GetValueOrDefault(source)+1;
        length = frame.Dlc;
        ticks = frame.Ticks;
        utc = frame.Utc;
    }

    internal void UpdateMessage(Message message, bool decoded, bool partial)
    {
        Messages++;
        int address = message.Header.Source;
        if (decoded) interpreted[address] = interpreted.GetValueOrDefault(address) + 1;
        if (partial) limited[address] = limited.GetValueOrDefault(address) + 1;
        if (message.Transport != TransferKind.Iso) return;
        // Transport envelopes already counted their own raw frames. This PGN may
        // have no direct frames and the final control frame can be a peer's ACK.
        sources.TryAdd(source=message.Header.Source,0);
        length=message.Data.Length;
        ticks=message.Last.Ticks;
        utc=message.Last.Utc;
    }

    internal PgnSnapshot Snapshot(long now, double unit)
    {
        var addresses=sources.Keys.Order().ToArray();
        return new(pgn, label, Frames, Messages, source, length, utc,
            (now - ticks) * unit, addresses) {
                Support=support,
                SourceFrames=Array.ConvertAll(addresses,i=>sources[i]),
                DecodedMessages=Array.ConvertAll(addresses,i=>interpreted.GetValueOrDefault(i)),
                LimitedMessages=Array.ConvertAll(addresses,i=>limited.GetValueOrDefault(i))
            };
    }
}

/// <summary>Coalesce bursts within 10 ms buckets when needed, cap storage even at a frozen clock.</summary>
internal sealed class RateWindow
{
    private readonly Queue<(long Time, long Count, long Bits)> buckets = [];
    internal long Bits { get; private set; }
    internal long Count { get; private set; }
    private long start, bucketCount, bucketBits;

    internal void Clear()
    {
        Count = Bits = bucketCount = bucketBits = 0;
        buckets.Clear();
    }

    internal void Add(long now, int bits, long frequency)
    {
        if (bucketCount > 0 && now - start >= Math.Max(1L, frequency / 100))
        {
            buckets.Enqueue((start, bucketCount, bucketBits));
            bucketCount = bucketBits = 0;
        }
        if (bucketCount == 0) start = now;
        bucketCount++;
        bucketBits += bits;
        Count++;
        Bits += bits;
        Trim(now - 5 * frequency);
    }

    internal void Trim(long lower)
    {
        while (buckets.TryPeek(out var b) && b.Time <= lower)
        {
            buckets.Dequeue();
            Bits -= b.Bits;
            Count -= b.Count;
        }
        if (bucketCount > 0 && start <= lower)
        {
            Bits -= bucketBits;
            Count -= bucketCount;
            bucketCount = bucketBits = 0;
        }
    }
}

internal sealed class StreamTraffic(StreamKey key)
{
    internal readonly RateWindow Rate = new();
    internal StreamKey Key => key;
    internal long Count, LastTicks, LastSequence;
    private double? mean, maximum, jitter;
    private double? deadline;
    private bool learned;
    private string deadlineSource="No expectation";
    private bool discontinuity;
    private long? previousLate;
    private int returns;
    internal double? Heading { get; private set; }
    internal double? Mean => mean;
    internal int Samples => intervals.Count;
    internal bool Intermittent { get; private set; }
    private readonly Queue<double> intervals = [];
    private readonly Dictionary<string, Sample> values = [];
    private sealed class Sample
    {
        internal required FieldValue Current;
        internal double? Min, Max, LastValid;
        internal long? LastValidTicks;
    }
    private Message? latest;

    internal double? Deadline => deadline;
    internal void OnGap()
    {
        intervals.Clear();
        Rate.Clear();
        discontinuity = true;
        mean = maximum = jitter = null;
        previousLate = null;
        returns = 0;
        Heading = null;
        Intermittent = false;
        if (learned)
        {
            deadline = null;
            deadlineSource = "Relearning after input gap";
            learned = false;
        }
    }

    internal void Update(Message message, FieldValue[] fields, long frequency, AnalysisOptions options)
    {
        long now = message.Last.Ticks;
        if (Count > 0 && !discontinuity)
        {
            double elapsed = (now - LastTicks) * 1000d / frequency;
            if (previousLate.HasValue && now - previousLate.Value > 60 * frequency)
            {
                returns = 0;
                Intermittent = false;
            }
            if (deadline.HasValue && elapsed >= deadline.Value)
            {
                previousLate = now;
                Intermittent = ++returns >= 3;
            }
            if (intervals.Count == 64) intervals.Dequeue();
            intervals.Enqueue(elapsed);
            double avg = intervals.Average();
            mean = avg;
            maximum = intervals.Max();
            jitter = Math.Sqrt(intervals.Sum(x => (x-avg)*(x-avg)) / intervals.Count);
        }
        discontinuity = false;
        if (options.MissingAfterMs?.TryGetValue(key.Pgn, out int limit) == true)
        {
            deadline = limit > 0 ? limit : null;
            deadlineSource=limit>0 ? "Profile" : "Disabled";
        }
        else if (intervals.Count >= 12 && mean > 0 && jitter < mean * .2 &&
            PgnCatalog.NominalMs(key.Pgn) is int nominal)
        {
            // A label alone is insufficient. Require twelve stable observations close to
            // nominal, or explicit opt-in before learning another installation's interval.
            if (Math.Abs(mean.Value - nominal) <= nominal * .2)
            {
                learned = true;
                deadline = 5 * nominal;
                deadlineSource = "Catalog, confirmed by stable intervals";
            }
            else if (options.LearnCadence)
            {
                learned = true;
                deadline = Math.Max(100, 5 * mean.Value);
                deadlineSource = "Learned from stable intervals";
            }
        }

        LastTicks = now;
        LastSequence = message.Last.Sequence;
        Rate.Add(now, message.Bits, frequency);
        Count++;
        latest = message;
        // Variable fields must never inherit the bytes or timestamp of a later message.
        if (values.Count > 0 && (key.Pgn == 129029 || !PgnCatalog.Native(key.Pgn)))
        {
            var present = fields.Select(f=>f.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var old in values.Keys)
                if (!present.Contains(old)) values.Remove(old);
        }
        foreach (var field in fields)
        {
            if (key.Pgn == 127250 && field.Key == "Heading") Heading = field.Value;
            if (!values.TryGetValue(field.Key, out var item))
                item = values[field.Key] = new Sample { Current = field };
            item.Current = field;
            if (field.Value is not double value) continue;
            item.Min = Math.Min(item.Min ?? value, value);
            item.Max = Math.Max(item.Max ?? value, value);
            item.LastValid = value;
            item.LastValidTicks = now;
        }
    }

    internal StreamSnapshot Snapshot(long now, long frequency, double windowSeconds, List<Measurement> readings)
    {
        double unit = 1000d / frequency, age = (now - LastTicks) * unit;
        Rate.Trim(now - 5 * frequency);
        if (latest != null && values.Count != 0)
        {
            string hex = Convert.ToHexString(latest.Data.AsSpan());
            foreach (var item in values.Values)
                readings.Add(new(key, item.Current, latest.Last.Utc, age, item.Min, item.Max, item.LastValid,
                    (now - item.LastValidTicks) * unit, LastSequence, latest.Sequences, hex));
        }
        return new(key, Count, windowSeconds > 0 ? Rate.Count / windowSeconds : 0, age, mean, maximum,
            jitter, windowSeconds > 0 ? Rate.Bits / windowSeconds / 2500 : 0, deadline, LastSequence)
            { DeadlineSource=deadlineSource, IntervalCount=intervals.Count };
    }
}
