using System;
using System.Collections.Generic;
using System.Linq;
using static Nmea.Diagnostics.ProtocolTrace;

namespace Nmea.Diagnostics;

internal static class ReportTests
{
    internal static void Run()
    {
        var trace=new ProtocolTrace();
        trace.Send(0x18EEFF0F,"01020304050607C0");
        trace.Send(0x09F1120F,"011027FF7FFF7FFC");
        var device=trace.Current.Devices.Single() with { Serial="PRIVATE-987", Model="<script>GPS</script>" };
        var snapshot=trace.Current with { Devices=[device], Events=[new(Session,Start,0,Severity.Error,"Fault","C:/Users/sensitive")] };
        var profile=new VesselProfile { Name="Vessel-UNIQUE" };
        var redacted=DiagnosticReport.Render(snapshot,"Replay",profile,Start,comparison:["SECRET-DIFF"]);
        var full=DiagnosticReport.Render(snapshot,"Replay",profile,Start,true);
        Require(!new[]{"SECRET-DIFF","Vessel-UNIQUE","PRIVATE-987","sensitive","GPS",device.NameHex,"<script>"}.Any(redacted.Contains),"Redaction");
        Require(full.Contains("PRIVATE-987") && full.Contains("&lt;script&gt;GPS") && !full.Contains("<script>"),"HTML encoding");
        Require(full.Contains("First to last frame") && DiagnosticReport.Preview(full).Contains("<script>GPS</script>")
            && !DiagnosticReport.Preview(redacted).Contains("PRIVATE-987"),"Preview mismatched report");
        ReusedAddress();
        PrivacyAndCoverage();
    }

    static void PrivacyAndCoverage()
    {
        var t=new ProtocolTrace();
        t.Send(0x09F1120F,"011027FF7FFF7FFC");
        var sample=t.Current.Measurements.First();
        const double latitude=57.1234567;
        var data=t.Current with
        {
            Measurements=[sample with { Field=sample.Field with { Key="Latitude", Value=latitude } }],
            Events=[new(Session,Start,0,Severity.Error,"SECRET-TYPE","SECRET-TEXT")],
            Findings=[new(1,"SECRET-RULE",Severity.Error,FindingState.Active,sample.Key,Start,Start,1,
                "SECRET-FINDING","SECRET-CHECK",1,1,latitude,1,"deg")]
        };
        var status=new RecordingStatus(RecordingState.Failed,"SECRET-PATH",7,5,1,10,"SECRET-WRITER");
        var live=new ReportCoverage(DriverErrors:2,Writer:status,ArchiveSaved:2,ArchiveFailed:true);
        var profile=new VesselProfile { UseUtc=false };
        string Text(bool full) => DiagnosticReport.Preview(DiagnosticReport.Render(data,"SECRET-INPUT",profile,
            Start,full,"SECRET-QUALITY",["SECRET-COMPARISON"],live));
        var clean=Text(false);
        Require(!clean.Contains("SECRET") && !clean.Contains(latitude.ToString("R")) && !clean.Contains("Latitude"),
            "Redacted report exposed planted values or free text");
        Require(clean.Contains("CSV writer · Failed") && clean.Contains("Archive · Failed") &&
            clean.Contains("Driver errors 2") && clean.Contains("Local"),"Writer failure or local time omitted");
        var full=Text(true);
        Require(full.Contains("Latitude") && full.Contains(latitude.ToString("R")) && full.Contains("SECRET-COMPARISON") &&
            full.Contains("SECRET-WRITER"),"Private preview lost evidence");
        var replay=DiagnosticReport.Preview(DiagnosticReport.Render(data,"Replay",new(),Start,
            coverage:new(20,1,12,3,2,1)));
        Require(replay.Contains("1 of 20 frames") && replay.Contains("2 import warnings") &&
            replay.Contains("capture gap incidents 1") && replay.Contains("UTC"),"Replay coverage or time basis missing");
    }

    static void ReusedAddress()
    {
        var t = new ProtocolTrace(new(MissingAfterMs:new Dictionary<int,int>{{127250,500}}));
        t.Send(0x18EEFF20,"01020304050607C0");
        t.Send(0x09F11220,"011027FF7FFF7FFC");
        t.Tick(500);
        t.Send(0x18EEFF21,"01020304050607C0");
        t.Send(0x18EEFF20,"02020304050607C0");
        t.Send(0x09F11220,"011027FF7FFF7FFD");
        t.Send(0x18EA2120,"14F001");
        var report = DiagnosticReport.Preview(DiagnosticReport.Render(t.Current,"Replay",new(),t.UtcNow));
        Require(report.Contains("Historical source 1 / 127250 / — / True / Global") &&
            report.Contains("Source 1 / 127250 / — / Magnetic / Global") &&
            !report.Contains("Source 1 / 127250 / — / True / Global"),
            "Current owner inherited the previous occupant's finding");
        Require(report.Contains("Target 1") && !report.Contains("0xC007060504030201"),
            "Redaction leaked private identity or lost the target distinction");
        var identifiable = DiagnosticReport.Preview(DiagnosticReport.Render(t.Current,"Replay",new(),t.UtcNow,true));
        Require(identifiable.Contains("32 · historical binding 1") && identifiable.Contains("32 · binding 3"),
            "Private report does not differentiate old and new address bindings");
    }
}
