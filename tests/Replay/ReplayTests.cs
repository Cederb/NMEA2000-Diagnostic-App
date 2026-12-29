using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using static Nmea.Diagnostics.ProtocolTrace;

namespace Nmea.Diagnostics;

internal static class ReplayTests
{
    internal static string Folder => Runner.OutputDirectory;
    internal static void Run()
    {
        var args = Environment.GetCommandLineArgs();
        int legacy = Array.IndexOf(args,"--legacy");
        if (legacy>=0) CheckLegacy(args[legacy+1]);
        var path = Path.Combine(Folder,"replay.csv");
        var t = new ProtocolTrace();
        var rows = new List<string>{CsvRecorder.HeaderLine};
        void Add(uint id,byte[] data,double elapsed,string description="")
        {
            t.Ticks=(long)(elapsed*1000);
            rows.Add(CsvRecorder.FormatRow(t.Raw(id,data),elapsed,description));
        }
        byte[] heading = [1,16,39,255,127,255,127,252];
        Add(0x18EEFF0F,[1,2,3,4,5,6,7,192],0,"Claim,\r\n\"sensor\"");
        Add(0x09F1120F,heading,0);
        Add(0x09F11223,heading,0);
        var packet = new byte[134];
        System.Text.Encoding.ASCII.GetBytes("Tideway").CopyTo(packet,4);
        int i=0;
        foreach (var b in Packets(packet)) Add(0x19F0140F,b,++i*0.01);
        Add(0x09F11223,heading,0.4);
        Add(0x09F11223,heading,0.8);
        Add(0x09F1120F,heading,1.3);
        File.WriteAllLines(path,rows);
        byte[] original=File.ReadAllBytes(path);
        var log=TrafficLog.Inspect(path,strict:true);
        Require(log.Count==rows.Count-1 && log.WarningCount==0 && log.Seconds==1.3,"CSV inspection");
        var options=new AnalysisOptions(RecoveryMs:200,MissingAfterMs:new Dictionary<int,int>{{127250,500}});
        using var player=new ReplayTimeline(log,c=>new NetworkAnalysis(c,options));
        Require(player.Advance(0,step:true).Analysis.TotalFrames==1,"one step");
        Require(player.Advance(0,step:true).Analysis.TotalFrames==2,"tied timestamps");
        var before=player.Advance(5000000);
        Require(before.Analysis.Devices.Any(d=>d.Model=="Tideway") && before.Analysis.Findings.Any(f=>f.Stream?.Source==15),"product and silence");
        var final=player.Advance(log.Duration);
        Require(final.AtEnd && final.Analysis.TotalFrames==log.Count,"end of log");
        var partial=player.Advance(600000,seek:true);
        Require(partial.Generation>final.Generation && !partial.Analysis.Devices.Any(d=>d.Model=="Tideway"),"partial transfer after seek");
        var rebuilt=player.Advance(log.Duration);
        Require(rebuilt.Analysis.Findings.SequenceEqual(final.Analysis.Findings) && rebuilt.Analysis.Devices.Any(d=>d.Model=="Tideway") &&
            rebuilt.Analysis.CompletedMessages==final.Analysis.CompletedMessages,"seek differs from linear replay");
        try { player.Advance(0,seek:true,token:new CancellationToken(true)); throw new Exception("Cancellation failed"); }
        catch(OperationCanceledException) { }
        string output=Path.Combine(Folder,"export.csv");
        Require(LogTools.ExportRange(output,log,0.4,0.8,default)==2 && TrafficLog.Inspect(output).Count==2,"range export");
        try { LogTools.ExportRange(path,log,0,1,default); throw new Exception("Source overwritten"); }
        catch (IOException) { }
        Require(File.ReadAllBytes(path).SequenceEqual(original),"source modified");
        string moved=Path.Combine(Folder,"moved.csv");
        var changed=rows.Select(s=>s.Replace("EEFF0F","EEFF10").Replace("F1120F","F11210").Replace("F0140F","F01410").Replace("\"15\",","\"16\","));
        File.WriteAllLines(moved,changed);
        Require(LogTools.Compare(log,TrafficLog.Inspect(moved),options,default).Any(x=>x.StartsWith("Moved")),"identity comparison");
        string broken=Path.Combine(Folder,"broken.csv");
        File.WriteAllLines(broken,[rows[0],rows[^1],rows[2].Replace("127250","99999"),rows[2],"too,few","\"unfinished"]);
        var bad=TrafficLog.Inspect(broken);
        Require(bad.WarningCount>=4 && bad.Count==3,"bad rows, time clamp and truncated capture");
        Require(TrafficLog.Read(broken,Session).Where(x=>x.Frame!=null).All(x=>x.Ticks==log.Duration),"clock regression");
        bool strictRejected=false;
        try { TrafficLog.Inspect(broken,strict:true); } catch(InvalidDataException) { strictRejected=true; }
        Require(strictRejected,"Strict mode accepted damage");
        File.WriteAllText(broken,rows[0]);
        Require(TrafficLog.Inspect(broken).Count==0,"Header only");
        File.WriteAllLines(broken,new[]{rows[0]}.Concat(Enumerable.Repeat(rows[2],20000)));
        Require(TrafficLog.Inspect(broken).Count==20000,"Streaming import");
        string external=Path.Combine(Folder,"external.csv");
        File.WriteAllLines(external,[rows[0],rows[2].Replace("SIM"," =1+1")]);
        var imported=TrafficLog.Read(external,Session).Single().Frame!;
        LogTools.ExportSelection(output,[imported],external);
        Require(TrafficLog.Read(output,Session).Single().Frame!.Context.Port=="' =1+1","Unsafe spreadsheet formula");
    }

    static void CheckLegacy(string folder)
    {
        string path=Path.Combine(folder,"traffic with spaces.csv");
        var original=File.ReadAllBytes(path);
        var log=TrafficLog.Inspect(path,strict:true);
        using var player=new ReplayTimeline(log,c=>new NetworkAnalysis(c));
        var data=player.Advance(log.Duration).Analysis;
        Require(log.Count==523 && data.TotalFrames==523 && data.RawFrames.Count==500,"v1.1 recording length");
        Require(data.RawFrames[0] is { Sequence:523, Remote:true, Extended:false, Dlc:0 } &&
            data.RawFrames[1].Header?.Pgn==61714 && data.RawFrames[1].Context.Mode==CanMode.Normal,
            "v1.1 replay lost context");
        // The PowerShell harness deliberately overwrites its header-only file on disconnect.
        string header=Path.Combine(Folder,"legacy-header.csv");
        File.WriteAllText(header,File.ReadLines(path).First()+Environment.NewLine);
        Require(TrafficLog.Inspect(Path.Combine(folder,"closing.csv"),strict:true).Count==1 &&
            TrafficLog.Inspect(Path.Combine(folder,"empty.csv"),strict:true).Count==1 &&
            TrafficLog.Inspect(header,strict:true).Count==0,"legacy close, disconnect or header-only file");
        Require(File.ReadAllBytes(path).SequenceEqual(original),"v1.1 original changed");
        string reexport=Path.Combine(Folder,"legacy-roundtrip.csv");
        Require(LogTools.ExportRange(reexport,log,0,log.Seconds,default)==523,"Legacy re-export");
        Console.WriteLine("Legacy 523 rows, close and disconnect files, and header-only example imported without warnings.");
    }
}
