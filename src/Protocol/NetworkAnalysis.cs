using System;
using System.Collections.Generic;
using System.Linq;

namespace Nmea.Diagnostics;

/// <summary>One ordered session for both live and recorded inputs. Mutate exclusively on the
/// session worker. Snapshot returns detached values for UI consumers.</summary>
public sealed class NetworkAnalysis : IAnalysisSession, IFindingSource
{
    // A replay/capture and its snapshots keep the same schema throughout their lifetime.
    private readonly Canboat.Catalog catalog = Canboat.Current;
    private readonly IClock clock;
    private readonly AnalysisOptions options;
    private readonly long frequency;
    private readonly double ms;
    private long start, now, total, completed, failed;
    private bool connected;
    private long? last;
    private DateTime? firstFrameUtc;
    private Guid? session;
    private readonly RateWindow traffic = new();
    private readonly Queue<Frame> raw = [];
    private readonly Queue<Observation> events = [];
    private readonly Dictionary<int, PgnTraffic> pgns = [];
    private readonly Dictionary<StreamKey, StreamTraffic> streams = [];
    private readonly DeviceRegistry devices;
    private readonly MessageAssembler assembler;
    private readonly Incidents incidents;

    public NetworkAnalysis(IClock clock, AnalysisOptions? options = null)
    {
        this.clock = clock;
        this.options = options == null ? new() : options with
        {
            MissingAfterMs = options.MissingAfterMs == null ? null : new Dictionary<int, int>(options.MissingAfterMs)
        };
        frequency = clock.Frequency;
        if (frequency <= 0 || this.options.RawCapacity < 1 || this.options.InactiveAfterMs <= 0 ||
            this.options.TransferTimeoutMs <= 0 || this.options.RecoveryMs < 0)
            throw new ArgumentOutOfRangeException(nameof(options));
        ms = 1000d / frequency;
        incidents = new(clock, this.options);
        assembler = new((long)Math.Ceiling(this.options.TransferTimeoutMs / ms), Failed);
        devices = new(Retire, DeviceEvent);
        Reset(ResetReason.Connect);
    }

    // Invoked on the analysis worker, including incidents resolved between UI refreshes.
    public event Action<Finding>? FindingOpened
    {
        add => incidents.Opened += value;
        remove => incidents.Opened -= value;
    }

    // Optional consumer on a private replay worker. No sample queues on the capture path.
    internal event Action<StreamKey,FieldValue[],Frame,double?>? Decoded;
    internal event Action<long>? InputGap;
    StreamKey? lastReading;
    long lastReadingSequence;

    // A recorder probe needs the message just completed, including reassembled
    // frames. Avoid copying all raw packets, PGNs, devices and unrelated readings.
    internal IReadOnlyList<MarineValue> Fresh(long sequence)
    {
        if(lastReadingSequence!=sequence || lastReading is not {} key ||
            !streams.TryGetValue(key,out var stream))return [];
        var values=new List<Measurement>();
        var rate=stream.Snapshot(now,frequency,connected?Seconds:0,values);
        if(values.Count==0)return [];
        var binding=devices.Current(key.Source,key.Epoch);
        var source=new SourceSnapshot(key.Source,0,key.Pgn,values[0].Utc,0,true,binding?.Identity?.Hex??"",key.Epoch);
        return MarineMeasurements.Project(AnalysisSnapshot.Empty with
            {Measurements=values,Streams=[rate],Sources=[source]},"nmea2000");
    }

    public void EndOfInput() => assembler.Discard("Recording ended before the transfer finished.");

    private void Retire(int address, long epoch)
    {
        assembler.Discard("Source binding changed.", address);
        foreach (var key in streams.Keys)
            if (key.Epoch == epoch) streams.Remove(key);
        incidents.Invalidate(epoch);
    }

    private void DeviceEvent(Frame frame, string code, string reason)
    {
        bool conflict = code == "PossibleConflict";
        Event(frame, code, reason, conflict || code is "IdentityEvicted" or "ObservedLimit" ? Severity.Warning : Severity.Info);
        if (conflict)
            incidents.Raise(code, new(frame.Header!.Source, devices.Epoch(frame.Header.Source), 60928,
                frame.Header.Destination, null, ""), reason, "Inspect both NAMEs and subsequent address claims.", frame.Sequence);
    }

    private void Failed(Frame frame, string reason)
    {
        failed++;
        Event(frame, "IncompleteTransfer", reason, Severity.Warning);
        var header=frame.Header!;
        int target=header.Pgn;
        // A transport failure references its original announcement. Match the same
        // logical PGN and sender on recovery, even for directed transfers.
        if (header.Pgn==60416 && frame.Data.Length==8 && frame.Data[0] is 16 or 32)
            target=frame.Data[5] | (frame.Data[6]<<8) | (frame.Data[7]<<16);
        if (!incidents.HasGap)
            incidents.Raise("IncompleteTransfer", new(header.Source, devices.Epoch(header.Source), target,
                header.Destination, null, ""), reason, "Inspect fragment order and capture health.", frame.Sequence);
    }

    private void Event(Frame f, string code, string why, Severity severity) =>
        Log(new(f.SessionId, clock.UtcNow, now, severity, code, why, f.Sequence));

    private void Log(Observation observation)
    {
        if (events.Count == 512) events.Dequeue();
        events.Enqueue(observation);
    }

    public void Observe(Observation observation)
    {
        now = Math.Max(now, observation.Ticks);
        Log(observation);
        if (observation.IsGap)
        {
            InputGap?.Invoke(now);
            assembler.Discard("Capture gap.");
            devices.ForgetChannelTypes();
            foreach (var stream in streams.Values) stream.OnGap();
            incidents.Gap(observation.Reason, observation.Sequence);
        }
    }

    public void Reset(ResetReason reason)
    {
        now = clock.Ticks;
        assembler.Discard(reason.ToString());
        if (reason == ResetReason.Gap)
        {
            devices.ForgetChannelTypes();
            if (!incidents.HasGap)
            {
                foreach (var stream in streams.Values) stream.OnGap();
                incidents.Gap("Unknown continuity after an input gap.", null);
            }
            return;
        }
        start = now;
        traffic.Clear();
        if (reason == ResetReason.Disconnect)
        {
            connected = false;
            incidents.Invalidate();
            return;
        }
        connected = true;
        last = null;
        firstFrameUtc = null;
        session = null;
        total = completed = failed = 0;
        pgns.Clear();
        streams.Clear();
        devices.Clear();
        incidents.Clear();
        raw.Clear();
        events.Clear();
    }

    internal static int EstimateBits(Frame f) =>
        ((f.Extended ? 67 : 47) * 12 + (f.Remote ? 0 : f.Dlc * 96) + 9) / 10;

    private PgnTraffic Pgn(int pgn, Frame f)
    {
        if (pgns.TryGetValue(pgn, out var item)) return item;
        if (pgns.Count >= 4096)
        {
            pgns.Remove(pgns.Keys.First());
            Event(f, "PgnLimit", "PGN capacity reached. An old aggregate was discarded.", Severity.Warning);
        }
        return pgns[pgn] = new(pgn, catalog);
    }

    public void Accept(Frame frame)
    {
        if (session != null && session != frame.SessionId) Reset(ResetReason.Connect);
        session = frame.SessionId;
        firstFrameUtc ??= frame.Utc;
        now = Math.Max(now, frame.Ticks);
        last = now;
        incidents.Traffic(now);
        total++;
        if (raw.Count == options.RawCapacity) raw.Dequeue();
        raw.Enqueue(frame);
        traffic.Add(now, EstimateBits(frame), frequency);
        assembler.Expire(now);
        if (frame.Header is not { } h) return;
        Pgn(h.Pgn, frame).Update(frame);
        if (frame.Remote || h.Source >= 254) return;

        try
        {
            var claim = h.Pgn == 60928 ? (AddressClaim?)ManagementDecoder.Decode(h.Pgn, frame.Data.AsSpan()) : null;
            Binding owner = devices.Traffic(frame, claim, (long)Math.Ceiling(options.InactiveAfterMs / ms));
            Message? message;
            if (PgnCatalog.IsSingle(h.Pgn,catalog))
                message = new(h, owner.Epoch, frame, frame.Data, [frame.Sequence], EstimateBits(frame), TransferKind.Single);
            else if (PgnCatalog.IsFast(h.Pgn,catalog)) message = assembler.Fast(frame, owner.Epoch);
            else if (h.Pgn is 60160 or 60416) message = assembler.Iso(frame, owner.Epoch);
            else return;
            if (message != null) Process(message);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            Event(frame, "InvalidPayload", ex.Message, Severity.Warning);
        }
    }

    private void Process(Message message)
    {
        var h = message.Header;
        var f = message.Last;
        var management = ManagementDecoder.Decode(h.Pgn, message.Data.AsSpan());
        SensorReading reading = new(null, "", []);
        if (management == null && catalog.Variants(h.Pgn) is [{ Type: not "Unverified" }, ..] && h.Pgn is not (60160 or 60416))
            reading = PgnCatalog.Native(h.Pgn) ? SensorDecoder.Decode(h.Pgn, message.Data.AsSpan())
                : CanboatDecoder.Decode(h.Pgn, message.Data.AsSpan(), catalog, h.Destination);
        else if (management is Request request)
            Event(f, "ISO", request.Response == null ? $"Requested PGN {request.Target}." :
                $"Acknowledgement {request.Response} for PGN {request.Target}.", Severity.Info);
        else if (management != null) devices.Metadata(h.Source, message.Epoch, management);

        if (reading.VictronRegister.HasValue || h.Pgn==127501)
        {
            VictronDevice.Apply(devices.Current(h.Source,message.Epoch),h,reading);
            if (reading.VictronRegister==2 && reading.Fields[^1].Raw>=0x8000)
                Event(f,"VictronNack",$"VREG 0x{reading.Fields[^2].Raw:X4} · {reading.Fields[^1].Meaning}",Severity.Warning);
        }

        completed++;
        Pgn(h.Pgn, f).UpdateMessage(message, management != null || (reading.Fields.Length > 0 && !reading.Opaque),
            reading.Partial || (management == null && reading.Fields.Length == 0));
        var key = new StreamKey(h.Source, message.Epoch, h.Pgn, h.Destination, reading.Instance, reading.Reference);
        if (!streams.TryGetValue(key, out var stream))
        {
            if (streams.Count >= 2048)
            {
                var old = streams.MinBy(x => x.Value.LastTicks).Key;
                streams.Remove(old);
                Event(f, "StreamLimit", "Evicted oldest inactive stream.", Severity.Warning);
            }
            streams[key] = stream = new(key);
        }
        stream.Update(message, reading.Fields, frequency, options);
        lastReading=key;
        lastReadingSequence=f.Sequence;
        Decoded?.Invoke(key,reading.Fields,f,stream.Deadline);
        incidents.Healthy("MissingStream", key, now);
        incidents.Healthy("IncompleteTransfer", new(h.Source, message.Epoch, h.Pgn, h.Destination, null, ""), now);
        if (management is AddressClaim)
            incidents.Healthy("PossibleConflict", key, now);
        if (incidents.HasGap) return;
        if (reading.Fields.FirstOrDefault(x => x.Validity is FieldValidity.Error or FieldValidity.Unknown) is { } bad)
            incidents.Raise("InvalidMeasurement", key, $"{bad.Key} reports {bad.Validity}.",
                "Check the raw field and sensor status.", f.Sequence);
        else incidents.Healthy("InvalidMeasurement", key, now);
    }

    // Opening frames can have microsecond spacing within one USB batch.
    // Wait for a measurable interval before projecting them into a rate.
    private double Seconds => now-start < frequency/10d ? 0 : Math.Min((now-start)/(double)frequency,5);
    private double Load => Seconds > 0 ? traffic.Bits / Seconds / 2500d : 0;

    public void Tick(long ticks)
    {
        now = Math.Max(now, ticks);
        traffic.Trim(now - 5 * frequency);
        assembler.Expire(now);
        if (connected) incidents.Tick(now, Load, Seconds, streams.Values);
    }

    // Replay can display a point between scheduled analysis ticks. Project age
    // and expire rate buckets without moving the diagnostics schedule.
    public AnalysisSnapshot SnapshotAt(long ticks)
    {
        long saved=now;
        try
        {
            now=Math.Max(now,ticks);
            traffic.Trim(now-5*frequency);
            return Snapshot();
        }
        finally { now=saved; }
    }

    public AnalysisSnapshot Snapshot()
    {
        var values = new List<Measurement>();
        var sources = devices.Sources(now, ms, options.InactiveAfterMs, connected);
        var rates = streams.Values.Select(x => x.Snapshot(now, frequency, connected ? Seconds : 0, values)).ToArray();
        return new(total, completed, failed, Seconds > 0 ? traffic.Count / Seconds : 0, Load,
            sources.Count(x => x.Active), options.InactiveAfterMs, (now - last) * ms,
            raw.Reverse().ToArray(), sources,
            pgns.OrderBy(x => x.Key).Select(x => x.Value.Snapshot(now, ms)).ToArray(),
            devices.Devices(now, ms, options.InactiveAfterMs, connected), rates, values.ToArray(),
            incidents.Snapshot(), events.Reverse().ToArray()) { FirstFrameUtc=firstFrameUtc, CatalogVersion=catalog.Stamp };
    }
}
