using System;
using System.IO;
using System.Linq;
using System.Threading;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class VesselBaselineTests
{
    internal static void Run()
    {
        var healthy=StudySlice.Build(VesselFaultExample.Build(false));
        var packetSet=VesselFaultExample.Build(true);
        var changed=StudySlice.Build(packetSet);
        var sample=VesselBaseline.Create(healthy);
        string folder=Directory.CreateDirectory(Path.Combine(Runner.OutputDirectory,"baseline64")).FullName;
        string path=Path.Combine(folder,"reference.baseline.json");
        sample.Save(path);
        var saved=VesselBaseline.Load(path);
        Check(saved.Summary==sample.Summary&&saved.Inputs.Length==3&&saved.Links.Length>=1&&
            saved.Channels.Any(c=>c.Id.Field.Contains("/190/"))&&saved.Channels.Any(c=>c.Id.Metric=="IIHDT"),
            "Missing baseline CAN, SPN, serial or gateway relationship.");
        Check(saved.Compare(healthy).Length==0,"Identical reference changed.");
        var findings=saved.Compare(changed);
        Console.WriteLine("Vessel example · "+string.Join(", ",findings.Select(d=>d.Kind)));
        Check(findings.Any(f=>f.Kind=="baseline_firmware"&&f.Observation.Contains("1.5"))&&
            findings.Any(f=>f.Kind=="baseline_range"&&f.Observation.Contains("battery.voltage"))&&
            findings.Any(f=>f.Kind=="baseline_cadence"&&f.Observation.Contains("127250"))&&
            findings.Any(f=>f.Kind=="baseline_skew"&&f.Observation.Contains("150")),
            "Firmware, packet interval, voltage range or gateway offset missed.");
        Check(findings.All(f=>f.Evidence.All(e=>packetSet.Any(p=>p.Network==e.Network&&p.Sequence==e.Sequence&&p.Utc==e.Utc))),
            "An evidence reference points outside the current run.");
        var product=findings.First(f=>f.Kind=="baseline_firmware").Evidence[0];
        var frame=packetSet.Single(p=>p.Network==product.Network&&p.Sequence==product.Sequence);
        Check(Header.Decode(frame.CanId!.Value,true)?.Pgn==126996,"Firmware finding points to an unrelated address claim.");
        var partial=StudySlice.Build(packetSet.Where(p=>p.Network!="Gateway"),truncated:true);
        var weaker=saved.Compare(partial);
        Check(weaker.Any(f=>f.Kind=="baseline_coverage")&&weaker.All(f=>f.Confidence=="Low"&&f.Kind!="baseline_missing"),
            "Truncated scan treated as complete.");
        var noBattery=StudySlice.Build(packetSet.Where(p=>p.Network!="Bridge"||(p.CanId&255)!=36));
        Check(saved.Compare(noBattery).Any(f=>f.Kind=="baseline_missing"),"Absent sender in covered input.");
        try{saved.Save(path);throw new Exception("Overwrote private reference");}catch(IOException){}
        string invalid=Path.Combine(folder,"bad.json");
        File.WriteAllText(invalid,File.ReadAllText(path).Replace("\"Version\":1","\"Version\":9"));
        try{VesselBaseline.Load(invalid);throw new Exception("Unknown baseline accepted");}catch(InvalidDataException){}
        try{saved.Compare(changed,new CancellationToken(true));throw new Exception("Ignored cancellation");}catch(OperationCanceledException){}
    }
}
