using System;
using System.Buffers.Binary;

namespace Nmea.Diagnostics;

public sealed record ParsedPacket(uint CanId, bool Extended, bool Remote, int Dlc, byte[] Data, CanFrameFlags Flags = CanFrameFlags.None);
public sealed record ParserIssue(string Code, string Reason, int SkippedBytes);

/// <summary>Variable length USB-CAN-A packets. The unverified case of non-zero remote DLC
/// follows the legacy adapter framing (DLC bytes on the serial link). Remote data is raw only.</summary>
public sealed class WaveshareParser
{
    private readonly byte[] _carry = new byte[15];
    public int BufferedBytes { get; private set; }

    public void Reset() => BufferedBytes = 0;

    public void Feed(ReadOnlySpan<byte> bytes, Action<ParsedPacket> accept, Action<ParserIssue>? reject = null)
    {
        ArgumentNullException.ThrowIfNull(accept);
        while (true)
        {
            if (BufferedBytes == 0)
            {
                if (bytes.IsEmpty) return;
                int start = bytes.IndexOf((byte)0xAA);
                if (start < 0) start = bytes.Length;
                if (start > 0) reject?.Invoke(new("Noise", "Discarded bytes before packet start.", start));
                bytes = bytes[start..];
                if (bytes.IsEmpty) return;
            }

            // Only fill what the current candidate needs. After a reject the suffix may
            // already contain one or more complete packets, even with no new input.
            if (!Fill(ref bytes, 2)) return;
            byte type = _carry[1];
            int dlc = type & 15;
            bool extended = (type & 32) != 0;
            bool remote = (type & 16) != 0;
            if ((type & 0xC0) != 0xC0 || dlc > 8)
            {
                Reject("Header", $"Invalid Waveshare type or DLC 0x{type:X2}.", reject);
                continue;
            }

            int idSize = extended ? 4 : 2;
            if (!Fill(ref bytes, 2 + idSize)) return;
            uint id = extended ? BinaryPrimitives.ReadUInt32LittleEndian(_carry.AsSpan(2))
                : BinaryPrimitives.ReadUInt16LittleEndian(_carry.AsSpan(2));
            if (id > (extended ? 0x1FFFFFFFu : 0x7FFu))
            {
                Reject("Identifier", $"CAN identifier 0x{id:X8} exceeds frame width.", reject);
                continue;
            }

            int length = 3 + idSize + dlc;
            if (!Fill(ref bytes, length)) return;
            if (_carry[length - 1] != 0x55)
            {
                Reject("Terminator", "Missing Waveshare packet terminator.", reject);
                continue;
            }
            byte[] data = _carry.AsSpan(2 + idSize, dlc).ToArray();
            Discard(length, reject);
            accept(new(id, extended, remote, dlc, data));
        }
    }

    private bool Fill(ref ReadOnlySpan<byte> bytes, int required)
    {
        if (BufferedBytes >= required) return true;
        int available = Math.Min(bytes.Length, required - BufferedBytes);
        bytes[..available].CopyTo(_carry.AsSpan(BufferedBytes));
        BufferedBytes += available;
        bytes = bytes[available..];
        return BufferedBytes == required;
    }

    private void Reject(string code, string reason, Action<ParserIssue>? reject)
    {
        // Bytes already known to belong to a rejected candidate are accounted for
        // by that rejection, without also labelling them as unrelated leading noise.
        int skipped = 1;
        while (skipped < BufferedBytes && _carry[skipped] != 0xAA) ++skipped;
        Discard(skipped, reject);
        reject?.Invoke(new(code, reason, skipped));
    }

    private void Discard(int consumed, Action<ParserIssue>? reject)
    {
        int position = consumed;
        while (position < BufferedBytes && _carry[position] != 0xAA) ++position;
        if (position > consumed) reject?.Invoke(new("Noise", "Lost synchronization.", position - consumed));
        BufferedBytes -= position;
        if (BufferedBytes != 0) _carry.AsSpan(position, BufferedBytes).CopyTo(_carry);
    }
}
