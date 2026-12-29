using System;
using System.IO;
using System.Linq;
using static Nmea.Diagnostics.ProtocolTrace;

namespace Nmea.Diagnostics;

internal static class VictronReplayTests
{
    internal static string Example(string directory)
    {
        var t=new ProtocolTrace();
        void Packet(uint id,string hex)
        {
            t.Tick(t.Ticks+100);
            if ((id>>16&0x1FF)==0x1EF) VictronTests.Fast(t,Convert.FromHexString(hex),id);
            else t.Send(id,hex);
        }
        VictronTests.Product(t,"Lynx Shunt VE.Can");
        Packet(0x1CEF4020,"669901000201FFFF");
        Packet(0x1CEFFF40,"6699020100010203");
        Packet(0x1DEFFF40,"66990A01544553542D4C594E582D303100");
        Packet(0x1CEFFF40,"6699FFEE85FFFFFF");
        Packet(0x1CEFFF40,"6699FF0FDB21");
        Packet(0x19F20D40,"004004FFFFFFFFFF");
        Packet(0x1CEFFF41,"6699810300014501");
        Packet(0x1CEFFF41,"6699810300024901");
        Packet(0x1CEFFF42,"6699100278000000");
        Packet(0x1CEF4220,"6699140264000000");
        Packet(0x1CEFFF42,"6699140264000000");
        Packet(0x1CEFFF42,"6699100264000000");
        Packet(0x1CEFFF42,"669901020A000000");
        Packet(0x1CEFFF43,"6699DAED43000000");
        Packet(0x1CEFFF43,"6699DBED2EFB0000");
        Packet(0x1CEFFF44,"669906DF05020A04");
        Packet(0x1CEFFF44,"669907DF05090000");
        Packet(0x1CEFFF44,"669913DF059001E1");
        Packet(0x1DEFFF44,"669910DF05FE2EFBFFFF");
        Packet(0x1DEFFF44,"669910DF05FE40FBFFFF");
        Packet(0x1CEF4020,"66990100FECAFFFF");
        Packet(0x1CEF2040,"66990200FECA0080");
        Packet(0x1CEFFF45,"6699FECA11223344");
        string path=Path.Combine(directory,"victron-tour.csv");
        File.WriteAllLines(path,[CsvRecorder.HeaderLine,..t.Current.RawFrames.OrderBy(f=>f.Sequence)
            .Select(f=>CsvRecorder.FormatRow(f,f.Ticks/1000d,PgnCatalog.Name(f.Header!.Pgn)))]);
        return path;
    }

    internal static void Run()
    {
        string path=Example(Runner.OutputDirectory);
        var info=TrafficLog.Inspect(path,strict:true);
        using var player=new ReplayTimeline(info,c=>new NetworkAnalysis(c));
        var s=player.Advance(info.Duration).Analysis;
        Require(s.CompletedMessages==25 && s.FailedTransfers==0 && !s.Events.Any(e=>e.Code=="InvalidPayload") &&
            s.Devices.Single(d=>d.Address==64).Serial=="TEST-LYNX-01" &&
            s.Measurements.Any(m=>m.Field.Key=="Indicator6 · Fuse blown" && m.Field.Meaning=="On") &&
            s.Measurements.Count(m=>m.Field.Key=="Cell voltage")==2 && s.Events.Count(e=>e.Code=="VictronNack")==1,
            "Victron recording, identity, bank labels or NACK");
        var sample=s.Measurements.Single(m=>m.Field.Key=="Channel measurement");
        Require(sample.FrameSequences.Count==2 && sample.Minimum==-12.34 && Math.Abs(sample.Maximum!.Value+12.16)<1e-8,
            "Reassembled channel history");
        var redacted=DiagnosticReport.Render(s,"Replay",new(),Start);
        var full=DiagnosticReport.Render(s,"Replay",new(),Start,true);
        Require(!redacted.Contains("TEST-LYNX-01") && !redacted.Contains("Lynx Shunt") &&
            full.Contains("TEST-LYNX-01") && full.Contains("BMS connection lost") && redacted.Contains("Victron v24"),
            "Victron report privacy or catalog version");
        player.Advance(0,seek:true);
        var again=player.Advance(info.Duration).Analysis;
        Require(again.Measurements.Select(m=>(m.Key,m.Field)).SequenceEqual(s.Measurements.Select(m=>(m.Key,m.Field))),
            "Seek changed VREG identity or values");
        Console.WriteLine($"Victron replay · {s.TotalFrames} frames · {s.CompletedMessages} messages · {s.Measurements.Count} fields");
    }
}
