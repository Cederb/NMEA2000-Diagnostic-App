using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using static Nmea.Diagnostics.ProtocolTrace;

namespace Nmea.Diagnostics;

/// <summary>Exercise the independent oracle through the same parser and analysis route as live input.</summary>
internal static class SerialFixtureTests
{
    internal static void Run()
    {
        using var oracle = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"Fixtures","SerialCases.json")));
        var cases = oracle.RootElement.GetProperty("scenarios").EnumerateArray()
            .ToDictionary(x => x.GetProperty("id").GetString()!);
        foreach (var mode in new[] { CanMode.Silent, CanMode.Normal })
        {
            string key = mode.ToString().ToLowerInvariant();
            Require(Convert.ToHexString(WaveshareSource.Configuration(mode)) == cases["Q03"].GetProperty(key).GetString(),
                "Adapter configuration differs from independent oracle");
        }

        var q4 = cases["Q04"];
        var bytes = Convert.FromHexString(q4.GetProperty("bytes").GetString()!);
        foreach (var split in q4.GetProperty("splitAfter").EnumerateArray())
        {
            var input = new Wire();
            input.Feed(bytes.AsSpan(0,split.GetInt32()));
            Require(input.Trace.Current.TotalFrames == 0, "Partial claim");
            input.Feed(bytes.AsSpan(split.GetInt32()));
            var snap = input.Trace.Current;
            var expected = q4.GetProperty("expected");
            Require(snap.TotalFrames == expected.GetProperty("frames").GetInt32() &&
                snap.RawFrames.Single().CanId.ToString("X8") == expected.GetProperty("id").GetString() &&
                snap.Devices.Single().NameHex == "0x" + expected.GetProperty("name").GetString() &&
                snap.RawFrames.Single().Header == new Header(6,60928,32,255), "Split claim mismatch");
        }

        var q5 = cases["Q05"];
        var wire = new Wire();
        wire.Feed(q5.GetProperty("packets").EnumerateArray().SelectMany(x =>
            Convert.FromHexString(x[0].GetString()!)).ToArray());
        var rawIds = q5.GetProperty("expected").GetProperty("rawIds").EnumerateArray().Select(x=>x.GetString());
        var after = wire.Trace.Current;
        Require(after.RawFrames.Reverse().Select(x=>x.CanId.ToString("X8")).SequenceEqual(rawIds) &&
            after.RawFrames[0].Data.AsSpan().SequenceEqual(Convert.FromHexString("00FFAA55")) &&
            after.Devices.All(x=>x.ClaimCount==0) && after.RawFrames[2].Remote, "Q05 recovery and raw retention");
        Require(new[]{"Noise","Identifier","Header","Terminator"}.All(wire.Issues.Contains),
            "Q05 rejection reasons");

        var a = RunScenario(1);
        var b = RunScenario(15);
        Require(a.SequenceEqual(b), "Changing chunk size changed the incident log");
    }

    private static Finding[] RunScenario(int chunkSize)
    {
        var wire = new Wire { Width = chunkSize };
        var t = wire.Trace;
        var heading = Convert.FromHexString("011027FF7FFF7FFC");
        wire.Send(0x09F1120F,heading);
        for (int i=0; i<=1200; i++)
        {
            t.Ticks = i*100;
            wire.Send(0x09F11223,heading);
            t.Tick(t.Ticks);
        }
        Require(t.Current.Findings.Single() is {Code:"MissingStream", Stream.Source:15} &&
            t.Current.ActiveSources == 1, "D05 missed the lost heading publisher");
        wire.Send(0x09F1120F,heading);
        t.Tick(120100);
        Require(t.Current.Findings.Single().State==FindingState.Resolved,"D05 fresh heading");
        var name = Convert.FromHexString("0102A31CA59178C1");
        wire.Send(0x18EEFF20,name);
        var product = new byte[134];
        Encoding.ASCII.GetBytes("SYNTHETIC GPS").CopyTo(product,4);
        foreach (var fragment in Packets(product)) wire.Send(0x19F01420,fragment);
        wire.Send(0x18EEFF21,name);
        wire.Send(0x18EEFF20,Convert.FromHexString("0202030405060708"));
        Require(t.Current.Devices.Single(x=>x.Address==33).Model=="SYNTHETIC GPS" &&
            t.Current.Devices.Single(x=>x.Address==32).Model=="", "D05 stale product");
        foreach (var data in new[]{"002E05E0FF307501","01B004E0FF307501","00FF7FE0FF307501","000005E0FF307501"})
            wire.Send(0x19F2140F,Convert.FromHexString(data));
        Require(t.Current.Measurements.Single(x=>x.Key.Instance==0 && x.Field.Key=="Voltage").Minimum==12.8,
            "D05 unavailable voltage became zero");
        var gnss = new byte[43];
        gnss[33] = 9;
        wire.Send(0x0DF80523,Packets(gnss).First());
        t.Analysis.Observe(new(Session,t.UtcNow,t.Ticks,Severity.Warning,"Serial.Overrun","Input gap",IsGap:true));
        foreach (var fragment in Packets(gnss)) wire.Send(0x0DF80523,fragment);
        Require(t.Current.FailedTransfers==1 && t.Current.Measurements.Single(x=>x.Field.Key=="Satellites").Field.Value==9,
            "D05 GNSS recovery");
        var history=t.Current.Findings.ToArray();
        t.Analysis.Reset(ResetReason.Disconnect);
        t.Analysis.Reset(ResetReason.Connect);
        t.Tick(120200);
        Require(t.Current is {TotalFrames:0, ActiveSources:0, FramesPerSecond:0, BusLoadPercent:0}, "D05 session carryover");
        return history;
    }

    private sealed class Wire
    {
        private readonly WaveshareParser parser = new();
        internal readonly ProtocolTrace Trace = new(new(InactiveAfterMs:1000, RecoveryMs:100,
            MissingAfterMs:new Dictionary<int,int> { [127250]=500 }));
        internal readonly HashSet<string> Issues = [];
        internal int Width = 15;

        internal void Feed(ReadOnlySpan<byte> bytes) => parser.Feed(bytes,
            packet => Trace.Analysis.Accept(Trace.Raw(packet.CanId, packet.Data, packet.Remote)),
            issue => Issues.Add(issue.Code));

        internal void Send(uint id, byte[] payload)
        {
            Span<byte> packet = stackalloc byte[15];
            packet[0] = 0xAA;
            packet[1] = 0xE8;
            BinaryPrimitives.WriteUInt32LittleEndian(packet[2..6],id);
            payload.CopyTo(packet[6..14]);
            packet[14] = 0x55;
            for (int i=0; i<packet.Length; i+=Width) Feed(packet.Slice(i,Width));
        }
    }
}
