using System;
using System.Linq;
using System.Collections.Generic;

namespace Nmea.Diagnostics;

internal readonly record struct SensorReading(int? Instance, string Reference, FieldValue[] Fields)
{
    internal bool Partial { get; init; }
    internal bool Opaque { get; init; }
    internal int? VictronRegister { get; init; }
}

/// <summary>Little-endian wire bits, prior to display conversion. Signed NA is the positive
/// maximum, so the all-ones value of a signed measurement can legitimately mean -1.</summary>
internal static class SensorDecoder
{
    internal static FieldValue Read(ReadOnlySpan<byte> data, string key, int bit, int width, double scale,
        string unit, bool signed = false, double min = double.NegativeInfinity,
        double max = double.PositiveInfinity, bool flags = false)
    {
        if (bit < 0 || width is < 1 or > 64 || scale <= 0) throw new ArgumentOutOfRangeException(nameof(bit));
        if (bit > data.Length * 8 - width)
            return new(key, 0, bit, width, signed, null, unit, FieldValidity.Truncated);

        ulong raw = Bits(data, bit, width);
        ulong mask = ulong.MaxValue >> (64 - width);
        ulong na = signed ? mask >> 1 : mask;
        double value = signed ? (long)(raw << (64-width)) >> (64-width) : (double)raw;
        value *= scale;
        FieldValidity status = flags ? FieldValidity.Valid
            : raw == na ? FieldValidity.Unavailable
            : width >= 4 && raw == na - 1 ? FieldValidity.Error
            : width >= 8 && raw == na - 2 ? FieldValidity.Reserved
            : value < min || value > max ? FieldValidity.Unknown : FieldValidity.Valid;
        return new(key, raw, bit, width, signed, status == FieldValidity.Valid ? value : null, unit, status);
    }

    internal static ulong Bits(ReadOnlySpan<byte> data, int bit, int width)
    {
        ulong raw = 0;
        for (int i = 0; i < width; i += 8)
        {
            int offset = bit + i;
            int word = data[offset / 8];
            if ((offset & 7) != 0 && offset / 8 + 1 < data.Length)
                word |= data[offset / 8 + 1] << 8;
            raw |= (ulong)((word >> (offset & 7)) & 255) << i;
        }
        return raw & (ulong.MaxValue >> (64 - width));
    }

    private static int? Instance(byte b) => b <= 252 ? b : null;
    private static string Compass(int b) => (b & 3) switch
    {
        0 => "True", 1 => "Magnetic", 2 => "Error", _ => "Unavailable"
    };

    internal static SensorReading Decode(int pgn, ReadOnlySpan<byte> b)
    {
        if (!PgnCatalog.Native(pgn)) return CanboatDecoder.Decode(pgn, b);
        int length = pgn switch { 127489 => 26, 129029 => 43, _ => 8 };
        if (b.Length < length || b.Length != length + (pgn == 129029 && b[42] < 253 ? b[42] * 4 : 0))
            throw new FormatException($"Invalid payload length or repeat count for PGN {pgn} ({b.Length} bytes).");
        SensorReading reading = pgn switch
        {
            127250 => new(null, Compass(b[7]), [
                Read(b, "Heading", 8, 16, .0001, "rad", max: Math.Tau),
                Read(b, "Deviation", 24, 16, .0001, "rad", true, -Math.PI, Math.PI),
                Read(b, "Variation", 40, 16, .0001, "rad", true, -Math.PI, Math.PI)]),
            128259 => new(null, $"Water sensor {b[5]}", [
                Read(b, "Speed through water", 8, 16, .01, "m/s"),
                Read(b, "Speed over ground", 24, 16, .01, "m/s"),
                Read(b, "Speed direction", 48, 4, 1, "")]),
            128267 => new(null, "Transducer", [
                Read(b, "Depth", 8, 32, .01, "m"), Read(b, "Offset", 40, 16, .001, "m", true),
                Read(b, "Range", 56, 8, 10, "m")]),
            129025 => new(null, "", [
                Read(b, "Latitude", 0, 32, 1e-7, "°", true, -90, 90),
                Read(b, "Longitude", 32, 32, 1e-7, "°", true, -180, 180)]),
            129026 => new(null, Compass(b[1]), [
                Read(b, "Course over ground", 16, 16, .0001, "rad", max: Math.Tau),
                Read(b, "Speed over ground", 32, 16, .01, "m/s")]),
            129029 => new(null, "GNSS", [
                Read(b, "Latitude", 56, 64, 1e-16, "°", true, -90, 90),
                Read(b, "Longitude", 120, 64, 1e-16, "°", true, -180, 180),
                Read(b, "Altitude", 184, 64, 1e-6, "m", true),
                Read(b, "Fix method", 252, 4, 1, "", max: 8),
                Read(b, "Satellites", 264, 8, 1, ""),
                Read(b, "HDOP", 272, 16, .01, "", true),
                Read(b, "PDOP", 288, 16, .01, "", true),
                Read(b, "Geoidal separation", 304, 32, .01, "m", true)]),
            127488 => new(Instance(b[0]), "Engine", [
                Read(b, "Engine speed", 8, 16, .25, "rpm"),
                Read(b, "Boost pressure", 24, 16, 100, "Pa"), Read(b, "Trim", 40, 8, 1, "%", true)]),
            127489 => new(Instance(b[0]), "Engine", [
                Read(b, "Oil pressure", 8, 16, 100, "Pa"), Read(b, "Oil temperature", 24, 16, .1, "K"),
                Read(b, "Coolant temperature", 40, 16, .01, "K"),
                Read(b, "Alternator voltage", 56, 16, .01, "V", true),
                Read(b, "Fuel rate", 72, 16, .1, "L/h", true), Read(b, "Run time", 88, 32, 1, "s"),
                Read(b, "Coolant pressure", 120, 16, 100, "Pa"),
                Read(b, "Fuel pressure", 136, 16, 1000, "Pa"),
                Read(b, "Status 1", 160, 16, 1, "flags", flags: true) with
                    { Meaning = Canboat.Flags("ENGINE_STATUS_1", Bits(b,160,16)) },
                Read(b, "Status 2", 176, 16, 1, "flags", flags: true) with
                    { Meaning = Canboat.Flags("ENGINE_STATUS_2", Bits(b,176,16)) },
                Read(b, "Check engine", 160, 1, 1, "flags", flags: true),
                Read(b, "Over temperature", 161, 1, 1, "flags", flags: true),
                Read(b, "Low oil pressure", 162, 1, 1, "flags", flags: true),
                Read(b, "Load", 192, 8, 1, "%", true), Read(b, "Torque", 200, 8, 1, "%", true)]),
            127505 => new((b[0] & 15) <= 13 ? b[0] & 15 : null, $"Fluid {b[0] >> 4}", [
                Read(b, "Level", 8, 16, .004, "%", true), Read(b, "Capacity", 24, 32, .1, "L")]),
            127508 => new(Instance(b[0]), "Battery", [
                Read(b, "Voltage", 8, 16, .01, "V", true),
                Read(b, "Current", 24, 16, .1, "A", true),
                Read(b, "Temperature", 40, 16, .01, "K")]),
            130306 => new(null, (b[5] & 7) switch
            {
                0 => "True north", 1 => "Magnetic north", 2 => "Apparent",
                3 => "True boat", 4 => "True water", _ => $"Wind {b[5] & 7}"
            }, [Read(b, "Wind speed", 8, 16, .01, "m/s"),
                Read(b, "Wind angle", 24, 16, .0001, "rad", max: Math.Tau)]),
            130312 => new(Instance(b[1]), $"Temperature source {b[2]}", [
                Read(b, "Temperature", 24, 16, .01, "K"), Read(b, "Set point", 40, 16, .01, "K")]),
            130314 => new(Instance(b[1]), $"Pressure source {b[2]}", [
                Read(b, "Pressure", 24, 32, .1, "Pa", true)]),
            _ => throw new ArgumentOutOfRangeException(nameof(pgn))
        };
        if (pgn != 129029) return reading;

        // Preserve the established signal names, signed 64-bit sentinels and watchlist keys.
        // The catalog adds the timestamp, GNSS type, integrity and repeating station fields.
        var gnss = CanboatDecoder.Decode(pgn,b);
        return reading with { Fields = [..reading.Fields, ..gnss.Fields.Where(f =>
            f.BitOffset is 8 or 24 or 248 or 256 or >= 336)] };
    }
}
