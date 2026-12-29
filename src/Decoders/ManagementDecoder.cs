using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace Nmea.Diagnostics;

internal abstract record Management;
internal sealed record AddressClaim(ulong Name) : Management
{
    internal string Hex => $"0x{Name:X16}";
    internal int Unique => (int)(Name & 0x1FFFFF);
    internal int Manufacturer => (int)(Name >> 21 & 2047);
    internal int DeviceInstance => (int)(Name >> 32 & 7);
    internal int FunctionInstance => (int)(Name >> 35 & 31);
    internal int Function => (int)(Name >> 40 & 255);
    internal int Class => (int)(Name >> 49 & 127);
    internal int SystemInstance => (int)(Name >> 56 & 15);
    internal int Industry => (int)(Name >> 60 & 7);
    internal bool Arbitrary => Name >> 63 != 0;
}
internal sealed record Product(string Model, string Firmware, string Revision, string Serial) : Management;
internal sealed record Configuration(string Installation) : Management;
internal sealed record Advertisement(bool Transmit, int[] Pgns) : Management;
internal sealed record Heartbeat(ushort Offset, byte Counter, byte Status) : Management;
internal sealed record Request(int Target, int? Response) : Management;

internal static class ManagementDecoder
{
    private static readonly UnicodeEncoding Utf16 = new(false, false, true);

    internal static Management? Decode(int pgn, ReadOnlySpan<byte> b) => pgn switch
    {
        60928 when b.Length == 8 => new AddressClaim(BinaryPrimitives.ReadUInt64LittleEndian(b)),
        126993 when b.Length == 8 => new Heartbeat(BinaryPrimitives.ReadUInt16LittleEndian(b), b[2], b[3]),
        126996 when b.Length is >= 132 and <= 134 => new Product(
            Text(b.Slice(4,32)), Text(b.Slice(36,32)), Text(b.Slice(68,32)), Text(b.Slice(100,32))),
        126998 when b.Length >= 2 => ConfigurationInfo(b),
        126464 when b.Length % 3 == 1 && b[0] <= 1 => ParseAdvertisement(b),
        59904 when b.Length == 3 => new Request(Target(b), null),
        59392 when b.Length == 8 => new Request(Target(b[5..]), b[0]),
        60928 or 126993 or 126996 or 126998 or 126464 or 59904 or 59392 =>
            throw new FormatException($"Invalid management PGN {pgn}, length {b.Length}."),
        _ => null
    };

    internal static int Target(ReadOnlySpan<byte> data) =>
        data[2] > 3 ? throw new FormatException("Invalid target PGN.") : data[0] | data[1] << 8 | data[2] << 16;

    private static Advertisement ParseAdvertisement(ReadOnlySpan<byte> b)
    {
        var list = new int[b.Length / 3];
        for (int i = 0; i < list.Length; i++) list[i] = Target(b[(1 + 3*i)..]);
        return new(b[0] == 0, list);
    }

    private static string Text(ReadOnlySpan<byte> bytes)
    {
        int length = bytes.IndexOfAny((byte)0, (byte)255);
        if (length >= 0) bytes = bytes[..length];
        foreach (byte value in bytes)
            if (value is < 32 or > 126) throw new FormatException("Invalid ASCII in product string.");
        return Encoding.ASCII.GetString(bytes).TrimEnd(' ', '@');
    }

    private static Configuration ConfigurationInfo(ReadOnlySpan<byte> bytes)
    {
        var fields = new List<string>(3);
        for (int i = 0; i < 3 && !bytes.IsEmpty; i++)
        {
            if (bytes[0] == 255) break;
            int n = bytes[0];
            if (n < 2 || n > bytes.Length) throw new FormatException("Invalid installation string length.");
            var field = bytes[2..n];
            string text = bytes[1] switch
            {
                1 => Text(field),
                0 => Utf16.GetString(field).TrimEnd('\0', ' ', '\uFFFF'),
                _ => throw new FormatException("Unknown installation string encoding.")
            };
            if (text.Length != 0) fields.Add(text);
            bytes = bytes[n..];
        }
        foreach (byte value in bytes)
            if (value != 255) throw new FormatException("Invalid installation string padding.");
        return new(string.Join(" / ", fields));
    }
}
