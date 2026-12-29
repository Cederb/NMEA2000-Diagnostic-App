using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace Nmea.Diagnostics;

internal enum TransferKind { Single, Fast, Iso }
internal sealed record Message(Header Header, long Epoch, Frame Last, ImmutableArray<byte> Data,
    ImmutableArray<long> Sequences, int Bits, TransferKind Transport);

/// <summary>Session-local passive observer. No transmitter, retransmission or speculative joins.</summary>
internal sealed class MessageAssembler(long timeoutTicks, Action<Frame, string> failure)
{
    private readonly record struct Key(int Source, int? Destination, int Pgn, int Sequence);
    private sealed class Transfer(Frame first, Header header, long epoch, int target, int length, bool directed)
    {
        internal readonly Frame First = first;
        internal readonly long Epoch = epoch;
        internal readonly int Target = target;
        internal readonly byte[] Data = new byte[length];
        internal readonly List<long> Evidence = [];
        internal readonly bool Directed = directed;
        internal int Used, Next = 1, Bits, Granted;
        internal Frame Last = first;

        internal void Include(Frame frame)
        {
            Evidence.Add(frame.Sequence);
            Bits += NetworkAnalysis.EstimateBits(frame);
            Last = frame;
        }

        internal bool Copy(ReadOnlySpan<byte> bytes, int width)
        {
            int take = Math.Min(width, Data.Length - Used);
            if (bytes.Length < take) return false;
            bytes[..take].CopyTo(Data.AsSpan(Used));
            Used += take;
            return true;
        }

        internal Message Complete(TransferKind kind) =>
            new(header with { Pgn = Target }, Epoch, Last, ImmutableArray.CreateRange(Data),
                Evidence.ToImmutableArray(), Bits, kind);
    }

    private readonly Dictionary<Key, Transfer> pending = [];
    // Missing a fragment invalidates the whole transfer. Subsequent trailing fragments
    // should not turn one failure into dozens of independent incidents.
    private readonly Dictionary<Key, long> rejected = [];
    private const int Capacity = 128;

    internal void Discard(string why, int? address = null)
    {
        foreach (var (key, state) in pending)
            if (address == null || address == key.Source || address == key.Destination)
                Drop(key, state.First, why);
    }

    internal void Expire(long now)
    {
        foreach (var (key, time) in rejected)
            if (now - time >= timeoutTicks) rejected.Remove(key);
        foreach (var (key, state) in pending)
            if (now - state.Last.Ticks >= timeoutTicks)
            {
                Drop(key, state.First, $"Timed out waiting for fragment {state.Next}.");
                rejected[key] = now;
            }
    }

    private Message? Drop(Key key, Frame frame, string why)
    {
        if (rejected.Count >= Capacity) rejected.Remove(rejected.Keys.First());
        rejected[key] = frame.Ticks;
        if (pending.Remove(key, out var old))
        {
            rejected[key] = Math.Max(frame.Ticks, old.Last.Ticks);
            frame = old.First;
        }
        failure(frame, why);
        return null;
    }

    private Transfer Begin(Key key, Frame f, long epoch, int target, int length, bool directed = false, Header? header = null)
    {
        if (pending.ContainsKey(key)) Drop(key, f, "New transfer replaced an incomplete one.");
        rejected.Remove(key);
        if (pending.Count == Capacity)
            Drop(pending.MinBy(x => x.Value.Last.Ticks).Key, f, "Transfer capacity reached.");
        var state = pending[key] = new(f, header ?? f.Header!, epoch, target, length, directed);
        state.Include(f);
        return state;
    }

    internal Message? Fast(Frame f, long epoch)
    {
        var h = f.Header!;
        var bytes = f.Data.AsSpan();
        if (bytes.IsEmpty) { failure(f, "Missing fast packet index."); return null; }
        int index = bytes[0] & 31;
        var key = new Key(h.Source, h.Destination, h.Pgn, bytes[0] >> 5);
        pending.TryGetValue(key, out var state);
        if (state != null && state.Epoch == epoch && index == state.Next - 1
            && state.Last.Data.AsSpan().SequenceEqual(bytes)) return null;
        if (index == 0)
        {
            if (bytes.Length < 2 || bytes[1] is 0 or > 223)
                return Drop(key, f, "Invalid fast packet length.");
            state = Begin(key, f, epoch, h.Pgn, bytes[1]);
            if (!state.Copy(bytes[2..], 6)) return Drop(key, f, "Short first fragment.");
        }
        else
        {
            if (state == null) return rejected.ContainsKey(key) ? null : Drop(key, f, $"Orphan fast packet fragment {index}.");
            if (state.Epoch != epoch || index != state.Next)
                return Drop(key, f, $"Expected fast packet fragment {state.Next}, saw {index}.");
            if (!state.Copy(bytes[1..], 7)) return Drop(key, f, "Short continuation fragment.");
            state.Next++;
            state.Include(f);
        }
        if (state.Used < state.Data.Length) return null;
        pending.Remove(key);
        return state.Complete(TransferKind.Fast);
    }

    // J1939 sessions pass their own parsed identifier. Raw frames retain no NMEA metadata.
    internal Message? Iso(Frame f, long epoch, Header? identifier = null)
    {
        var h = identifier ?? f.Header!;
        var b = f.Data.AsSpan();
        int destination = h.Destination!.Value;
        var key = new Key(h.Source, destination, 0, 0);
        if (b.Length != 8) return Drop(key, f, "Short ISO transport frame.");
        if (h.Pgn == 60160)
        {
            if (!pending.TryGetValue(key, out var transfer))
                return rejected.ContainsKey(key) ? null : Drop(key, f, "Orphan ISO data.");
            if (b[0] == transfer.Next - 1 && ((transfer.Last.CanId >> 16) & 0x3FF) == (60160 >> 8) &&
                transfer.Last.Data.AsSpan().SequenceEqual(b)) return null;
            if (transfer.Epoch != epoch || transfer.Next != b[0] || transfer.Used == transfer.Data.Length)
                return Drop(key, f, $"Expected ISO packet {transfer.Next}, saw {b[0]}.");
            if (transfer.Directed && --transfer.Granted < 0) return Drop(key, f, "ISO data outside CTS grant.");
            transfer.Copy(b[1..], 7);
            transfer.Next++;
            transfer.Include(f);
            if (transfer.Directed || transfer.Used < transfer.Data.Length) return null;
            pending.Remove(key);
            return transfer.Complete(TransferKind.Iso);
        }

        int target = b[5] | (b[6] << 8) | (b[7] << 16);
        int size = b[1] | (b[2] << 8);
        if (b[0] is 16 or 32)
        {
            if (target > 0x3FFFF || size is < 9 or > 1785 || (size + 6) / 7 != b[3]
                || (destination == 255) != (b[0] == 32))
                return Drop(key, f, "Invalid ISO announcement.");
            Begin(key, f, epoch, target, size, b[0] == 16, h);
            return null;
        }
        var reverse = new Key(destination, h.Source, 0, 0);
        if (b[0] == 255 && pending.TryGetValue(key, out var original) && original.Target == target)
            return Drop(key, f, $"ISO transfer aborted ({b[1]}).");
        if (!pending.TryGetValue(reverse, out var state) || !state.Directed || state.Target != target)
        {
            failure(f, "Unmatched ISO control frame.");
            return null;
        }
        if (b[0] == 17)
        {
            if (b[1] > 0 && b[2] != state.Next) return Drop(reverse, f, "Unexpected ISO CTS sequence.");
            state.Granted = b[1];
            // Repeated waits never grow the evidence list indefinitely.
            if (state.Evidence.Count >= 512) return Drop(reverse, f, "ISO control limit reached.");
            state.Include(f);
            return null;
        }
        if (b[0] != 19 || size != state.Data.Length || size != state.Used || b[3] != state.Next - 1)
            return Drop(reverse, f, b[0] == 255 ? $"ISO transfer aborted ({b[1]})." : "Bad ISO acknowledgment.");
        state.Include(f);
        pending.Remove(reverse);
        return state.Complete(TransferKind.Iso);
    }
}
