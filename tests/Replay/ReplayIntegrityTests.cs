using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using static Nmea.Diagnostics.ProtocolTrace;

namespace Nmea.Diagnostics;

internal static class ReplayIntegrityTests
{
    private static readonly byte[] Heading = Convert.FromHexString("011027FF7FFF7FFC");
    private static readonly byte[] Name = Convert.FromHexString("01020304050607C0");

    internal static void Run()
    {
        CalendarBounds();
        SeekCancellation();
        BoundariesAndGaps();
        ComparableEvidence();
    }

    private static string Row(double elapsed, uint id = 0x09F1120F, byte[]? data = null, DateTime? utc = null)
    {
        var bytes = data ?? Heading;
        var frame = new Frame(Session,1,utc ?? Start.AddSeconds(elapsed),0,new("SIM"),id,true,false,bytes.Length,bytes);
        return CsvRecorder.FormatRow(frame,elapsed,"");
    }

    private static LogInfo Log(string name, params string[] rows)
    {
        string path = Path.Combine(ReplayTests.Folder,name+".csv");
        File.WriteAllLines(path,new[] { CsvRecorder.HeaderLine }.Concat(rows));
        return TrafficLog.Inspect(path);
    }

    private static void CalendarBounds()
    {
        string timeOnly = Row(0).Replace("2026-01-01T00:00:00.0000000Z","12:00:00");
        var bad = Log("calendar",timeOnly,Row(3,utc:DateTime.UnixEpoch.AddYears(-1969)),
            Row(0,utc:DateTime.MaxValue.AddSeconds(-1)),Row(5,utc:DateTime.MaxValue));
        Require(bad.WarningCount == 3 && bad.Count == 1 && bad.Duration == 0,"Invalid virtual clock accepted");
        using var replay = new ReplayTimeline(bad,c=>new NetworkAnalysis(c));
        var last = replay.Advance(bad.Duration);
        Require(last.AtEnd && last.Analysis.TotalFrames==1 && last.Analysis.Events.Any(e=>e.IsGap),
            "Calendar overflow was not isolated as a gap");
        string offset = Row(0).Replace("2026-01-01T00:00:00.0000000Z","2026-01-01T01:00:00+01:00");
        var valid = Log("utc-offset",offset);
        Require(valid.StartUtc == Start && valid.Count == 1, "UTC offset parsing");
    }

    // Trigger cancellation inside Accept, after the reader has advanced beyond its
    // last published row. Three input frames intentionally share exactly one instant.
    private sealed class Interrupt(IClock clock, Action<Frame> callback) : IAnalysisSession
    {
        private readonly NetworkAnalysis core = new(clock);
        public void Accept(Frame frame) { core.Accept(frame); callback(frame); }
        public void Observe(Observation observation) => core.Observe(observation);
        public void Tick(long ticks) => core.Tick(ticks);
        public void Reset(ResetReason reason) => core.Reset(reason);
        public AnalysisSnapshot Snapshot() => core.Snapshot();
    }

    private static void SeekCancellation()
    {
        var info = Log("cancel-live",Row(0),Row(0),Row(0),Row(1),Row(2));
        using var cancellation = new CancellationTokenSource();
        using var player = new ReplayTimeline(info,c=>new Interrupt(c,f=>
        {
            if (f.Sequence==4) cancellation.Cancel();
        }));
        player.Advance(0,step:true);
        Require(player.Advance(0,step:true).Analysis.TotalFrames==2,"Initial tied steps");
        try
        {
            player.Advance(info.Duration,seek:true,token:cancellation.Token);
            throw new InvalidOperationException("Mid-seek cancellation ignored");
        }
        catch (OperationCanceledException) { }
        var resumed=player.Advance(0,step:true);
        Require(resumed.Ticks==0 && resumed.Analysis.TotalFrames==3 && resumed.Analysis.RawFrames[0].Sequence==3,
            "Step after cancellation lost its committed position");
    }

    private static void BoundariesAndGaps()
    {
        var options = new AnalysisOptions(MissingAfterMs:new Dictionary<int,int>{{127250,500}});
        var silence = Log("replay-age",Row(0),Row(1));
        using var timeline = new ReplayTimeline(silence,c=>new NetworkAnalysis(c,options));
        var before = timeline.Advance(499*TimeSpan.TicksPerMillisecond);
        Require(before.Analysis.LastFrameAgeMs==499 && before.Analysis.Findings.Count==0,"Sub-tick replay projection");
        var due = timeline.Advance(500*TimeSpan.TicksPerMillisecond);
        Require(due.Analysis.Findings.Single().Code=="MissingStream","Deadline changed with seek granularity");
        var packet = Packets(new byte[134]).Select((part,i)=>Row(i*.01,0x19F0140F,part)).ToArray();
        // Put the second fragment after the 100 ms rate warm-up, but before the
        // assembly timeout. Closing the input must preserve its measured rate.
        var cut = Log("partial-eof",Packets(new byte[134]).Take(2)
            .Select((part,i)=>Row(i*.2,0x19F0140F,part)).ToArray());
        using var eof = new ReplayTimeline(cut,c=>new NetworkAnalysis(c));
        Require(eof.Advance(0).Analysis.FailedTransfers==0,"Pre-EOF discarded a pending packet");
        var final = eof.Advance(cut.Duration);
        Require(final.AtEnd && final.Analysis is { FailedTransfers:1, TotalFrames:2, FramesPerSecond:10 }
            && eof.Advance(cut.Duration).Analysis.FailedTransfers==1,"EOF lost, double-counted or cleared the last transfer");
        var broken = Log("mid-packet-gap",[packet[0],"missing,fields",..packet[1..]]);
        using var damaged = new ReplayTimeline(broken,c=>new NetworkAnalysis(c));
        Require(damaged.Advance(broken.Duration).Analysis.CompletedMessages==0,"Assembled across a gap");
        var output = Path.Combine(ReplayTests.Folder,"preserve-existing.csv");
        File.WriteAllText(output,"prior contents");
        try
        {
            LogTools.ExportRange(output,broken,0,broken.Seconds,default);
            throw new InvalidOperationException("Skipped a gap and joined unrelated fragments");
        }
        catch (InvalidDataException) { }
        Require(File.ReadAllText(output)=="prior contents","Failed export changed its destination");
        Require(LogTools.ExportRange(output,broken,.10,.12,default)==3,"An earlier unrelated gap blocked a later export");
        var truncated = Log("trailing-damage",Row(0),Row(1),"\"unfinished");
        try
        {
            LogTools.ExportRange(output,truncated,0,1,default);
            throw new InvalidOperationException("Silently dropped a truncated row");
        }
        catch (InvalidDataException) { }
    }

    private static void ComparableEvidence()
    {
        var early = Log("early",Row(0,0x18EEFF0F,Name),Row(10));
        var late = Log("late",Row(60,0x18EEFF0F,Name),Row(80));
        Require(late.FirstTicks==60*TimeSpan.TicksPerSecond,"Original segment offset lost");
        var none = LogTools.Compare(early,late,new(),default);
        Require(none.Count==1 && none[0].Contains("No common"),"Inferred device changes in disjoint recordings");
        var sparse = Log("sparse",Row(0),Row(90));
        Require(LogTools.Compare(sparse,late,new(),default).Single().Contains("No comparable"),
            "No frames within the overlap");
        var all = Log("whole",Row(0,0x18EEFF0F,Name),Row(1),Row(2),Row(60),Row(70),Row(80));
        var overlap = LogTools.Compare(all,late,new(),default);
        Require(overlap[0].Contains("3 → 2 raw frames") && overlap.Any(x=>x.Contains("PGN 127250")) &&
            !overlap.Any(x=>x.Contains("observed only")), "Earlier frames inflated comparison or earlier NAME was lost");
    }
}
