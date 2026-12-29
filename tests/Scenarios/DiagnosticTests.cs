using System;
using System.Collections.Generic;
using System.Linq;
using static Nmea.Diagnostics.ProtocolTrace;

namespace Nmea.Diagnostics;

internal static class DiagnosticTests
{
    internal static void Run()
    {
        Require(HeadingSequence().SequenceEqual(HeadingSequence()), "Incident lifecycle is not deterministic");
        HeadingReferences();
        Cadence();
        StaleRate();
        var t = new ProtocolTrace();
        t.Send(0x19F2140F, "002E05E0FF307501");
        t.Send(0x19F2140F, "01B004E0FF307501");
        t.Tick(100);
        t.Send(0x19F2140F, "00FF7FE0FF307501");
        var voltage = t.Current.Measurements.Single(x=>x.Key.Instance == 0 && x.Field.Key == "Voltage");
        Require(voltage.Field.Validity == FieldValidity.Unavailable && voltage.Field.Value == null &&
            voltage.LastValidAgeMs == 100 && voltage.LastValidValue == 13.26 && voltage.Minimum == 13.26, "NA became zero");
        t.Send(0x19F2140F, "000005E0FF307501");
        Require(t.Current.Streams.Count == 2 && t.Current.Streams.Single(x=>x.Key.Instance==1).Count==1 &&
            t.Current.Measurements.Single(x=>x.Key.Instance == 0 && x.Field.Key == "Voltage").Minimum == 12.8,
            "Battery streams or extrema mixed");
        var payload = new byte[43];
        payload[33] = 9;
        var fragments = Packets(payload).ToArray();
        t.Analysis.Accept(t.Raw(0x0DF80523, fragments[0]));
        t.Analysis.Observe(new(Session, t.UtcNow, t.Ticks, Severity.Error, "Serial.Overrun", "No continuity", IsGap:true));
        Require(t.Current.FailedTransfers == 1 && t.Current.Findings.Single(x=>x.State==FindingState.Active).Code == "CaptureGap",
            "Incomplete GNSS primary fault");
        t.Tick(200);
        foreach (var b in fragments) t.Analysis.Accept(t.Raw(0x0DF80523,b));
        Require(t.Current.Measurements.Single(x=>x.Field.Key=="Satellites") is {Field.Value:9, FrameSequences.Count:7},
            "GNSS message did not recover");
        t.Tick(1200);
        Require(t.Current.Findings.Any(x=>x.Code == "CaptureGap" && x.State==FindingState.Resolved),
            "No gap resolution");
        t.Analysis.Reset(ResetReason.Disconnect);
        t.Analysis.Reset(ResetReason.Connect);
        t.Tick(1500);
        Require(t.Current is {TotalFrames:0, FramesPerSecond:0, ActiveSources:0, Measurements.Count:0}, "Disconnect reset");
    }

    private static void HeadingReferences()
    {
        var t = new ProtocolTrace();
        for (int i=0; i<=12; i++)
        {
            t.Ticks = i*100;
            t.Send(0x09F1120F,"010000FF7FFF7FFC");
            t.Send(0x09F11223,"011027FF7FFF7FFD");
            t.Tick(t.Ticks);
        }
        Require(!t.Current.Findings.Any(), "Magnetic and true headings compared");
        for (int i=13; i<=26; i++)
        {
            t.Ticks = i*100;
            t.Send(0x09F1120F,"010000FF7FFF7FFC");
            t.Send(0x09F11223,"011027FF7FFF7FFC");
            t.Tick(t.Ticks);
        }
        Require(t.Current.Findings.Any(x=>x.Code=="HeadingDifference" && x.Observed is > 57 and < 58),
            "Persistent difference missing");
        for (int i=27; i<=40; i++)
        {
            t.Ticks = i*100;
            t.Send(0x09F1120F,"010000FF7FFF7FFC");
            t.Send(0x09F11223,"0130F5FF7FFF7FFC");
            t.Tick(t.Ticks);
        }
        Require(t.Current.Findings.Any(x=>x.Code=="HeadingDifference" && x.State==FindingState.Resolved),
            "Wrap across north treated as disagreement");
    }

    private static void Cadence()
    {
        var t = new ProtocolTrace(new(LearnCadence:true));
        for (int i=0; i<=12; i++)
        {
            t.Ticks = i*200;
            t.Send(0x09F1120F,"011027FF7FFF7FFC");
            t.Send(0x18EEFF20,"0102030405060708");
        }
        t.Tick(3400);
        Require(t.Current.Findings.Single() is {Code:"MissingStream",Threshold:1000,Stream.Source:15},
            "Learned cadence or on-demand suppression");
        var learned=t.Current.Streams.Single(s=>s.Key.Pgn==127250);
        Require(learned.IntervalCount==12 && learned.DeadlineSource.StartsWith("Learned"),"Missing timing evidence");
        t.Analysis.Observe(new(Session,t.UtcNow,t.Ticks,Severity.Warning,"Serial.Overrun","Input gap",IsGap:true));
        Require(t.Current.Streams.All(x=>x.MissingAfterMs==null), "Learned deadline survived a gap");
        var burst=new ProtocolTrace();
        burst.Ticks=1;
        burst.Send(0x09F1120F,"011027FF7FFF7FFC");
        Require(burst.Current.FramesPerSecond==0 && burst.Current.BusLoadPercent==0 && burst.Current.Streams.Single().Hertz==0,
            "An opening USB batch was extrapolated across a second");
    }

    private static void StaleRate()
    {
        var t=new ProtocolTrace(new AnalysisOptions(InactiveAfterMs:1000));
        for(int i=0;i<20;i++)
        {
            t.Ticks=i*10;
            t.Send(0x09F1120F,"011027FF7FFF7FFC");
        }
        t.Tick(200);
        Require(t.Current.Findings.Any(f=>f.Code=="RapidStream" && f.State==FindingState.Active),"Missing rate anomaly");
        t.Tick(2000);
        Require(!t.Current.Findings.Any(f=>f.Code=="RapidStream" && f.State==FindingState.Active),"Old rapid stream persisted during outage");
    }

    private static Finding[] HeadingSequence()
    {
        var t = new ProtocolTrace(new(InactiveAfterMs:1000, RecoveryMs:200,
            MissingAfterMs:new Dictionary<int,int> { [127250]=500 }));
        void Heading(int source) => t.Send((uint)(0x09F11200+source), "011027FF7FFF7FFC");
        Heading(15);
        Heading(35);
        t.Tick(400);
        Heading(35);
        t.Tick(499);
        Require(t.Current.Findings.Count == 0, "Early missing stream alert");
        t.Tick(500);
        var first = t.Current.Findings.Single();
        Require(first is {Stream.Source:15, Code:"MissingStream", FirstSequence:1, Threshold:500}
            && first.FirstUtc == Start.AddMilliseconds(500), "Deadline source or evidence");
        for (int i=600; i<=120000; i+=100)
        {
            t.Tick(i);
            Heading(35);
        }
        Require(t.Current.ActiveSources==1 && t.Current.Findings.Single().Id==first.Id, "One source masked another");
        Require(t.Current.Findings.Single().Count==1, "Repeated ticks counted as fresh evidence");
        Heading(15);
        t.Tick(120200);
        Require(t.Current.Findings.Single().State == FindingState.Resolved, "Missing stream persisted");
        t.Tick(120400);
        Heading(35);
        t.Tick(120500);
        Require(t.Current.Findings.Single(x=>x.State==FindingState.Active).Id != first.Id, "Recurrence");
        t.Analysis.Observe(new(Session,t.UtcNow,t.Ticks,Severity.Error,"Serial.Overrun","Input gap",IsGap:true));
        t.Tick(122000);
        Require(t.Current.Findings.Single(x=>x.State==FindingState.Active).Code=="CaptureGap" &&
            t.Current.Findings.Count(x=>x.State==FindingState.Indeterminate)==1, "Q15 capture gap suppression");
        return t.Current.Findings.ToArray();
    }
}
