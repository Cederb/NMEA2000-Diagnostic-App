using System;
using System.IO;
using System.Linq;
using System.Threading;
using static Nmea.Diagnostics.ProtocolTrace;

namespace Nmea.Diagnostics;

internal static class RecordedIntervalTests
{
    internal static void Run()
    {
        var path=Path.Combine(Runner.OutputDirectory,"recorded-samples.csv");
        var t=new ProtocolTrace();
        string Heading(long ms, ushort raw)
        {
            t.Ticks=ms;
            return CsvRecorder.FormatRow(t.Raw(0x09F1120F,[1,(byte)raw,(byte)(raw>>8),255,127,255,127,252]),ms/1000d,"");
        }
        File.WriteAllLines(path,[CsvRecorder.HeaderLine,Heading(10,10000),Heading(10,20000),Heading(11,10000),
            "broken,row",Heading(13,10000),Heading(1000,10000),Heading(1001,65535),Heading(1002,11000),Heading(31000,10000)]);
        var info=TrafficLog.Inspect(path);
        var options=new AnalysisOptions(MissingAfterMs:new System.Collections.Generic.Dictionary<int,int>{{127250,500}});
        using var player=new ReplayTimeline(info,c=>new NetworkAnalysis(c,options));
        var m=player.Advance(100000).Analysis.Measurements.Single(x=>x.Field.Key=="Heading");
        var span=RecordedInterval.Read(info,options,m.Key,"Heading",0);
        Require(span.Samples.Count==7 && span.Gaps==1 && span.Omitted==0,"Sample window or gap count");
        Require(span.Samples[1].Field.Value==2 && span.Samples[0].Ticks==span.Samples[1].Ticks &&
            span.Samples[1].Sequence==2,"A short excursion was lost");
        Require(!span.Samples[2].BreakBefore && span.Samples[3].BreakBefore && span.Samples[4].BreakBefore &&
            span.Samples[5].Field.Validity==FieldValidity.Unavailable && span.Samples[6].BreakBefore,"Continuity over invalid sample, gap or timeout");
        Require(player.Advance(0,step:true).Analysis.TotalFrames==3,"Separate sample pass moved the main cursor");
        Require(RecordedInterval.Read(info,options,m.Key with { Epoch=77 },"Heading",0).Samples.Count==0,"Crossed source ownership");
        try { RecordedInterval.Read(info,options,m.Key,"Heading",0,new CancellationToken(true)); throw new Exception("Cancellation ignored"); }
        catch(OperationCanceledException) { }
    }
}
