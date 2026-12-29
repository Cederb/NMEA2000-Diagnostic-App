using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using static Nmea.Diagnostics.ProtocolTrace;

namespace Nmea.Diagnostics;

internal static class ReplayEvidenceTests
{
    static string Row(double elapsed,int address=15,bool claim=false,int identity=1)
    {
        byte[] data=claim?[(byte)identity,2,3,4,5,6,7,192]:Convert.FromHexString("011027FF7FFF7FFC");
        var f=new Frame(Session,1,Start.AddSeconds(elapsed),0,new("SIM"),
            (claim?0x18EEFF00u:0x09F11200u)+(uint)address,true,false,data.Length,data);
        return CsvRecorder.FormatRow(f,elapsed,"");
    }

    static LogInfo Log(string tag,params string[] rows)
    {
        var path=Path.Combine(ReplayTests.Folder,"evidence",tag+".csv");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllLines(path,[CsvRecorder.HeaderLine,..rows]);
        return TrafficLog.Inspect(path);
    }

    internal static void Run()
    {
        TiedFindings();
        Coverage();
        CompareIdentity();
    }

    static void TiedFindings()
    {
        var info=Log("ties",Row(0),Row(0,23),Row(.5),"missing",Row(.5,23),Row(.8));
        var options=new AnalysisOptions(MissingAfterMs:new Dictionary<int,int>{{127250,500}});
        var index=ReplayIndex.Build(info,options,default);
        Require(index.Total==3 && index.Gaps==1 && index.Markers[0].Rows==2 && index.Markers[1].Rows==2 &&
            index.Markers[2].Rows==4 && index.Markers[2].Gap,"Index lost deadline or capture gap at equal time");
        using var player=new ReplayTimeline(info,c=>new NetworkAnalysis(c,options));
        Playback Seek(ReplayMarker m) => player.Advance(m.Ticks,seek:true,throughRow:m.Rows);
        var before=Seek(index.Markers[0]);
        var first=before.Analysis.Findings.Single(f=>f.Id==index.Markers[0].Id);
        Require(ReplayIndex.Resolve(info,options,first,default)==index.Markers[0],"Health prefix lookup changed the marker");
        Require(index.Markers[0].Matches(before) && index.Markers[1].Matches(before) &&
            before.Analysis.TotalFrames==2 && index.Find(before,0,true)==1 && index.Find(before,1,false)==0,
            "Ambiguous from a tied timestamp");
        var gap=Seek(index.Markers[2]);
        Require(index.Markers[2].Matches(gap) && !index.Markers[1].Matches(gap) && gap.Analysis.TotalFrames==3 &&
            gap.Generation>before.Generation && index.Find(before,-1,true,true)==2,"Gap marker included a later row");
        Require(player.Advance(0,step:true).Analysis.TotalFrames==4,"Stepping from an exact marker skipped a tied frame");
        try { ReplayIndex.Build(info,options,new CancellationToken(true)); throw new Exception("Index cancellation ignored"); }
        catch(OperationCanceledException) { }
    }

    static void Coverage()
    {
        var source=Log("cut",Row(3),Row(4,23),Row(5),Row(17));
        var window=TrafficWindow.Inspect(source,-11,19,default);
        Require(window is {Clipped:true,CanSave:true,Start:3,End:17,Frames:4,Sources:2},"Clipped coverage incorrect");
        var saved=Path.Combine(ReplayTests.Folder,"incident.csv");
        LogTools.ExportRange(saved,source,window.Start,window.End,default);
        Require(TrafficLog.Read(saved,Session).Select(x=>x.Frame?.Header?.Source).Distinct().Count()==2,
            "Reopened incident lost a source");
        var damage=Log("damage",Row(1),"invalid",Row(4),Row(5));
        Require(!TrafficWindow.Inspect(damage,2,3,default).CanSave &&
            TrafficWindow.Inspect(damage,4.01,5,default).CanSave,"Gap coverage escaped or blocked unrelated rows");
        var segment=Log("traffic-0001",Row(0),Row(1),Row(2));
        var index=Path.Combine(Path.GetDirectoryName(segment.Path)!,"index.jsonl");
        File.WriteAllLines(index,[
            """{"version":1,"frequency":1000}""",
            """{"file":"traffic-0001.csv","firstSequence":1}""",
            """{"gap":true,"Ticks":3000,"preTruncated":true}""",
            """{"file":"traffic-0001.csv","rows":3,"lastSequence":3}""",
            """{"saved":3,"postTruncated":false,"error":null}"""]);
        Require(!TrafficWindow.Inspect(segment,0,2,default).CanSave,"Ignored archive gap");
        try { LogTools.ExportRange(saved,segment,0,2,default); throw new Exception("Raw export lost archive gap"); }
        catch(InvalidDataException) { }
        File.WriteAllText(index,File.ReadAllText(index).Replace("\"gap\":true","\"gap\":false"));
        var partial=TrafficWindow.Inspect(segment,0,2,default);
        Require(partial.CanSave && partial.Archive.Note.Contains("cut off"),"Truncated context was hidden");
    }

    static void CompareIdentity()
    {
        var a=Log("reference",Row(0,15,true),Row(1),Row(2));
        var b=Log("new",Row(0,20,true),Row(1,20),Row(2,20));
        var moved=LogTools.CompareTrips(a,b,new(),default);
        Require(moved.Changes.Count==1 && moved.Changes[0] is {Status:"Moved",AddressA:15,AddressB:20},
            "A move was mistaken for a device replacement");
        var fast=Log("fast",Row(0,15,true),Row(1),Row(1.5),Row(2));
        var delta=LogTools.CompareTrips(a,fast,new(),default).Changes.Single();
        Require(delta is {Status:"Changed",Before:1,After:1.5,Delta:.5} && delta.Stream.Contains("True"),
            "Comparison ignored stream reference or duration");
        var replacement=Log("replacement",Row(0,15,true,2),Row(1),Row(2));
        var changes=LogTools.CompareTrips(a,replacement,new(),default).Changes;
        Require(changes.Any(x=>x.Status=="New") && changes.Any(x=>x.Status=="Missing"),"Reused address conflated two NAMEs");
        var unknown=Log("unknown",Row(0),Row(1),Row(2));
        var damaged=Log("damaged",Row(0,15,true),Row(1),"missing",Row(2));
        foreach (var input in new[]{unknown,damaged})
        {
            var uncertain=LogTools.CompareTrips(a,input,new(),default).Changes;
            Require(uncertain.Count>0 && uncertain.All(x=>x.Status=="Uncertain"),"Unjustified match across missing evidence");
        }
    }
}
