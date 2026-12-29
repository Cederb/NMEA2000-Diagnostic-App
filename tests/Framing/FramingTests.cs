using System;
using System.Collections.Generic;
using System.Linq;

namespace Nmea.Diagnostics;

public static class FramingTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        byte[] claim = Convert.FromHexString("AAE820FFEE18010203040506070855");
        var parser = new WaveshareParser();
        var frames = new List<ParsedPacket>();
        var errors = new List<ParserIssue>();
        for (int split = 0; split <= claim.Length; ++split)
        {
            frames.Clear();
            parser.Feed(claim.AsSpan(0, split), frames.Add, errors.Add);
            if (split != claim.Length) Check(frames.Count == 0, "Partial frame escaped.");
            parser.Feed(claim.AsSpan(split), frames.Add, errors.Add);
            Check(frames.Count == 1 && frames[0].CanId == 0x18EEFF20 && frames[0].Extended &&
                !frames[0].Remote && BitConverter.ToUInt64(frames[0].Data) == 0x0807060504030201 &&
                parser.BufferedBytes == 0 && errors.Count == 0, "Split frame corrupted.");
        }

        byte[] malformed = Convert.FromHexString(
            "0001AAE9AA00AAE820FFEE38010203040506070855AAC0FF0855AAE820FFEE18010203040506070800");
        byte[] valid = Convert.FromHexString(
            "AAF820FFEE18010203040506070855AAE120FFEE180155AAC22301AA5555AAD0230155");
        byte[] stream = [..malformed, ..valid, ..claim];
        for (int split = 0; split <= stream.Length; ++split)
        {
            frames.Clear();
            errors.Clear();
            parser.Feed(stream.AsSpan(0, split), frames.Add, errors.Add);
            parser.Feed(stream.AsSpan(split), frames.Add, errors.Add);
            Check(frames.Count == 5 && frames[0].Remote && frames[1].Dlc == 1 &&
                !frames[2].Extended && frames[2].Data.SequenceEqual(new byte[] { 0xAA, 0x55 }) &&
                frames[3].Remote && frames[3].Dlc == 0 && frames[4].CanId == 0x18EEFF20,
                "Invalid candidate displaced valid traffic.");
            Check(errors.Sum(e => e.SkippedBytes) == malformed.Length &&
                errors.Count(e => e.Code == "Identifier") == 2 &&
                errors.Count(e => e.Code == "Header") == 2 &&
                errors.Count(e => e.Code == "Terminator") == 1,
                "Rejected candidate or skipped byte accounting incorrect.");
        }
        // The next packet's initial AA substitutes for a missing terminator.
        frames.Clear();
        parser.Feed([..claim[..^1], ..claim], frames.Add);
        Check(frames.Count == 1, "Could not resynchronize at the next header.");
        parser.Feed(new byte[1_000_000], frames.Add);
        parser.Feed(claim[..^1], frames.Add);
        Check(parser.BufferedBytes == 14 && frames.Count == 1, "Unbounded or incorrect carry.");
        parser.Reset();
        parser.Feed(claim[^1..], frames.Add);
        Check(frames.Count == 1 && parser.BufferedBytes == 0, "Partial packet crossed reset.");
    }
}
