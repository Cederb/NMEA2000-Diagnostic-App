using System;
using System.IO;
using System.Linq;
using static Nmea.Diagnostics.ProtocolTrace;

namespace Nmea.Diagnostics;

internal static class DecoderReplayTests
{
    internal static void Run()
    {
        var t=new ProtocolTrace();
        void Packet(int pgn,string hex)
        {
            CanboatTests.Send(t,pgn,Convert.FromHexString(hex));
            t.Tick(t.Ticks+100);
        }
        Packet(127257,"01F0D8E80318FCFF");
        Packet(127245,"02FA1027F0D8FFFF");
        Packet(127493,"01FE0000000000FF");
        Packet(127501,"0301FFFFFFFFFFFF");
        Packet(127506,"010200605A0A0019006400");
        Packet(127507,"010211F10300");
        Packet(127513,"00D2116400FF6462");
        Packet(129033,"010010270000C4FF");
        Packet(129283,"01C09CFFFFFFFFFF");
        Packet(129540,"01FC02031027204EAC0D6079FEFF0203F0D8204EAC0D6079FEFF22");
        Packet(129809,"1815CD5B075445535420534849500000000000000000000000");
        Packet(130313,"010100D430FF7FFF");
        Packet(130316,"010100E09304B80B");
        Packet(65280,"3F9F18FCFFFFFFFF");
        Packet(130824,"7D990B201027");
        Packet(127506,"010200605A0A001900");
        Packet(127506,"010200605A0A0019006300");
        var path=Path.Combine(Runner.OutputDirectory,"decoder-tour.csv");
        File.WriteAllLines(path,[CsvRecorder.HeaderLine,..t.Current.RawFrames.OrderBy(f=>f.Sequence)
            .Select(f=>CsvRecorder.FormatRow(f,f.Ticks/1000d,PgnCatalog.Name(f.Header!.Pgn)))]);
        var info=TrafficLog.Inspect(path,strict:true);
        using var player=new ReplayTimeline(info,c=>new NetworkAnalysis(c));
        var state=player.Advance(info.Duration).Analysis;
        Require(state.CompletedMessages==17 && state.Pgns.Count==15 && state.FailedTransfers==0 &&
            state.Measurements.Select(m=>m.Field).SequenceEqual(t.Current.Measurements.Select(m=>m.Field)),
            "Replay decoding differs from capture");
        var dc=state.Measurements.Single(m=>m.Field.Key=="Remaining capacity");
        var span=RecordedInterval.Read(info,new(),dc.Key,dc.Field.Key,info.Duration);
        Require(span.Samples.Count==2 && span.Samples[1].BreakBefore && span.Samples[1].Field.Value==99,
            "Trend incorrectly bridged omitted capacity");
        var report=DiagnosticReport.Render(state,"Replay",new(),Start);
        var full=DiagnosticReport.Render(state,"Replay",new(),Start,true);
        Require(!report.Contains("123456789") && !report.Contains("TEST SHIP") &&
            full.Contains("TEST SHIP") && full.Contains("123456789") && full.Contains("Reverse"),
            "AIS privacy or private report text");
        player.Advance(0,seek:true);
        var again=player.Advance(info.Duration).Analysis;
        Require(again.Measurements.Select(m=>m.Field).SequenceEqual(state.Measurements.Select(m=>m.Field)),
            "Seek changed catalog readings");
    }
}
