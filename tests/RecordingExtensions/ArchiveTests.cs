using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static Nmea.Diagnostics.ProtocolTrace;

namespace Nmea.Diagnostics;

public static class ArchiveTests
{
    public static void Run()
    {
        var clock=new ProtocolTrace();
        var profile=new VesselProfile{SegmentMinutes=1};
        var a=new EventArchive(ReplayTests.Folder,clock,profile);
        void Feed(int time)
        {
            clock.Ticks=time;
            a.Observe(clock.Raw(0x09F1120F,[(byte)(time/1000),0,1,2,3,4,5,6]));
        }
        void Close()=>a.DisposeAsync().AsTask().GetAwaiter().GetResult();
        int[] Rows() => Directory.GetFiles(a.DirectoryPath,"*.csv").Order()
            .SelectMany(file=>TrafficLog.Read(file,Session)).Select(r=>(int)r.Frame!.Data[0]).ToArray();
        Feed(0); Feed(59000); Feed(60000); Feed(60010); Feed(120000);
        Close();
        Require(a.Error==null && Directory.GetFiles(a.DirectoryPath,"*.csv").Length==3 &&
            Rows().SequenceEqual(new[]{0,59,60,60,120}),"rotation or row order");
        a=new EventArchive(ReplayTests.Folder,clock,profile with {PreEventSeconds=2});
        Feed(0); Feed(1000); Feed(2000); Feed(3000); a.Trigger("Alert");
        Feed(4000); a.Trigger("Repeat"); Feed(5000); Feed(6000); Feed(7000);
        Close();
        Require(a.Error==null && Rows().SequenceEqual(new[]{1,2,3,4,5,6}),"Overlapping windows");
        a=new EventArchive(ReplayTests.Folder,clock,profile with {PreEventSeconds=2},1);
        Feed(1000); Feed(1500); a.Trigger("Short"); Close();
        string manifest=File.ReadAllText(Path.Combine(a.DirectoryPath,"index.jsonl"));
        Require(manifest.Contains("\"preTruncated\":true") && manifest.Contains("\"postTruncated\":true"),"truncation invisible");
        a=new EventArchive(ReplayTests.Folder,clock,profile,sessionId:Session);
        Feed(1000);
        a.Observe(new Frame(Guid.NewGuid(),500,clock.UtcNow,clock.Ticks,new AdapterContext("NEW"),0x09F1120F,true,false,1,[1]));
        Feed(2000); Close();
        Require(Rows().SequenceEqual(new[]{1,2}),"reconnect leaked into earlier archive");
        a=new EventArchive(ReplayTests.Folder,clock,profile with {RecordingBudgetMb=1});
        for(int i=0;i<10000;i++) Feed(i);
        Close();
        Require(a.Saved>0 && a.Saved<10000 && a.Error!=null,"disk cap did not stop writer");
        WorkerIncident();
    }

    static void WorkerIncident()
    {
        var trace=new ProtocolTrace(new AnalysisOptions(RecoveryMs:0,MissingAfterMs:new Dictionary<int,int> { [127250]=500 }));
        var writer=new EventArchive(ReplayTests.Folder,trace,new VesselProfile{PreEventSeconds=2},sessionId:Session);
        var tap=new ArchiveSubscription();
        trace.Analysis.FindingOpened+=tap.FindingOpened;
        tap.Start(writer,Session);
        void Send(long ticks)
        {
            trace.Ticks=ticks;
            var frame=trace.Raw(0x09F1120F,[1,16,39,255,127,255,127,252]);
            tap.Observe(frame);
            trace.Analysis.Accept(frame);
        }
        // Open and resolve the incident without a single intervening UI snapshot.
        Send(0);
        trace.Tick(500);
        trace.Tick(505);
        Send(510);
        tap.Stop("Test stop");
        trace.Ticks=4000;
        Send(5000);
        writer.DisposeAsync().AsTask().GetAwaiter().GetResult();
        var manifest=File.ReadAllLines(Path.Combine(writer.DirectoryPath,"index.jsonl"));
        Require(writer.Saved==2 && writer.Error==null && manifest.Count(x=>x.Contains("MissingStream"))==1,
            "Short-lived incident missed, duplicated, or crossed the detach boundary");
        Require(manifest[^1].Contains("\"postTruncated\":true") && manifest[^1].Contains("\"stoppedAt\":510") &&
            manifest[^1].Contains("Test stop"),"Final flush time changed the capture stop time");
    }
}
