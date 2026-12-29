using System;
using System.IO;
using System.Linq;
using static Nmea.Diagnostics.ProtocolTrace;

namespace Nmea.Diagnostics;

internal static class ExtensionReplayTests
{
    internal static void Run()
    {
        string output=Runner.OutputDirectory;
        string path=Path.Combine(output,"extension-tour.csv");
        string installed=Path.Combine(output,"example-installed.json");
        var example=CustomDatabase.Parse(MainForm.ExampleDatabase);
        example.Export(Path.Combine(output,"custom-pgn-example.json"));
        var t=new ProtocolTrace();
        void Packet(int pgn,int source,string bytes)
        {
            uint id=(uint)(0x18000000 | pgn<<8 | source | ((pgn>>8&255)<240 ? 0xFF00 : 0));
            byte[] data=Convert.FromHexString(bytes);
            if (PgnCatalog.IsFast(pgn))
                foreach (var part in Packets(data)) t.Analysis.Accept(t.Raw(id,part));
            else t.Analysis.Accept(t.Raw(id,data));
            t.Tick(t.Ticks+150);
        }
        Packet(61184,31,"E598101704041403");
        Packet(126720,31,"E5981017040400A7FF00004841");
        Packet(126720,31,"E5986C07020219000102030405060708090A0B0C0D");
        Packet(130820,44,"A39909400306C4");
        Packet(130822,45,"139900021880000034120000000000000000000000000000");
        Packet(130830,51,"9098FA");
        Packet(130816,51,"90984000000000070000000000000000000000");
        Packet(128793,60,"0001020304050607"); // Deliberately opaque, not a purported layout.
        Packet(130999,63,"FF9A022E0901FFFF");
        Packet(130999,63,"FF9A02380901FFFF");
        File.WriteAllLines(path,[CsvRecorder.HeaderLine,..t.Current.RawFrames.OrderBy(f=>f.Sequence)
            .Select(f=>CsvRecorder.FormatRow(f,f.Ticks/1000d,PgnCatalog.Name(f.Header!.Pgn)))]);
        var info=TrafficLog.Inspect(path,strict:true);
        AnalysisSnapshot Replay()
        {
            using var player=new ReplayTimeline(info,c=>new NetworkAnalysis(c));
            var state=player.Advance(info.Duration).Analysis;
            player.Advance(0,seek:true);
            var again=player.Advance(info.Duration).Analysis;
            Require(again.Measurements.Select(m=>m.Field).SequenceEqual(state.Measurements.Select(m=>m.Field)),
                "Replay seek did not reproduce custom measurements");
            return state;
        }
        var standard=Replay();
        Require(standard.CompletedMessages==7 && standard.FailedTransfers==0 &&
            standard.Streams.All(s=>s.Key.Reference.StartsWith("Experimental")) &&
            standard.Pgns.Single(p=>p.Pgn==128793).Support=="Unverified" &&
            standard.Pgns.Single(p=>p.Pgn==130999).Support=="Unknown","Unexpected base decode");
        try
        {
            CustomDatabase.Install(example,installed);
            var extended=Replay();
            Require(extended.CompletedMessages==9 && extended.Measurements.Any(m=>
                m.Key.Pgn==130999 && m.Field.Key=="Temperature" && Math.Abs(m.Field.Value!.Value-23.6)<1e-8) &&
                extended.Measurements.Any(m=>m.Field.Meaning=="On" && m.Key.Pgn==130999),"Custom replay values");
            var report=DiagnosticReport.Render(extended,"Replay",new(),Start);
            Require(report.Contains(example.Revision) && !report.Contains("demoCabinMonitor") &&
                !report.Contains("Synthetic cabin monitor"),"Custom report metadata or privacy");
        }
        finally { CustomDatabase.Install(null,installed); }
        Require(Replay().CompletedMessages==7,"Restore changed the recording");
    }
}
