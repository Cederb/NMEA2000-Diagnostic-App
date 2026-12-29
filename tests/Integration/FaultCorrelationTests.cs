using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class FaultCorrelationTests
{
    static DateTime At(int ms)=>VesselFaultExample.Start.AddMilliseconds(ms);
    static MarinePacket Row(int ms,string net="Bridge",uint can=0x09F11228)=>new(net,"nmea2000",ms+1,At(ms),[0,92,61,255,127,255,127,252]){CanId=can};
    static StudyFrame Frame(int ms,double n,string network="A",bool tentative=false)
    {
        var p=Row(ms,network);
        var v=MarineInput.Scope(p.Network,MarineInput.Reading(p,VesselSystem.Navigation,"Heading","navigation.heading","Heading","°",n)) with {Tentative=tentative};
        return new(p,[v],false);
    }
    static StudyFinding[] Scan(StudyFrame[] frames,MarineRun? run=null)=>FaultCorrelation.Analyze(new(frames,run??new(),false,false));
    internal static void Run()
    {
        var normal=StudySlice.Build(VesselFaultExample.Build(false));
        var quiet=FaultCorrelation.Analyze(normal);
        Check(quiet.Length==0,"Unexpected baseline findings "+string.Join(",",quiet.Select(x=>x.Kind)));
        var incident=StudySlice.Build(VesselFaultExample.Build(true));
        var report=FaultCorrelation.Analyze(incident);
        Console.WriteLine("Synthetic supply interruption · "+string.Join(", ",report.Select(x=>x.Kind)));
        foreach(string expected in new[]{"supply_disturbance","alarm","alarm_recovery","stream_pause","repeated_claim"})
            Check(report.Any(x=>x.Kind==expected),"Missing "+expected);
        Check(report[0].Kind=="supply_disturbance"&&report[0].Confidence=="Moderate"&&report[0].Evidence.Length>=5,"Limited supply corroboration");
        var packets=incident.Frames.ToDictionary(x=>(x.Packet.Network,x.Packet.Sequence));
        Check(report.All(x=>x.Evidence.Length is >=1 and <=8&&x.Evidence.All(e=>packets.ContainsKey((e.Network,e.Sequence)))),"Unresolved references");
        Check(!report.Any(x=>x.Title.Contains("Bridge")||x.Next.Contains("Bridge")||x.Alternative.Contains("Bridge")),"Endpoint in shared summary");
        var cut=incident.Frames.Where(x=>x.Packet.Utc<At(12100)).Append(new(Row(12100,"Break") with {Gap="loss"},[],true))
            .Concat(incident.Frames.Where(x=>x.Packet.Utc>=At(12100))).ToArray();
        var split=Scan(cut);
        Check(split.Any(x=>x.Kind=="input_gap")&&!split.Any(x=>x.Kind=="supply_disturbance"),"Invalid inference across a gap");
        bool cancelled=false;
        try{FaultCorrelation.Analyze(incident,new CancellationToken(true));}
        catch(OperationCanceledException){cancelled=true;}
        Check(cancelled,"Cancellation ignored");
        var claims=new[]{Row(0,can:0x18eeff28),Row(50,can:0x18eeff28) with {Data=[1,2,3,4,5,6,7,8]}};
        Check(Scan(claims.Select(p=>new StudyFrame(p,[],false)).ToArray()).Any(x=>x.Kind=="address_conflict"),"Conflicting claim missed");
        var both=Enumerable.Range(0,8).SelectMany(i=>new[]{Frame(i*1000,359),Frame(i*1000+60,1+5*i,"B")}).ToArray();
        var separated=Scan(both);
        Check(separated.Any(x=>x.Kind=="sensor_difference")&&separated.Any(x=>x.Kind=="sensor_drift"),"Sensor drift missed");
        var tiny=Enumerable.Range(0,8).SelectMany(i=>new[]{Frame(i*1000,359),Frame(i*1000+60,1,"B")}).ToArray();
        Check(Scan(tiny).Length==0,"Angle wrap");
        var invalid=Enumerable.Range(0,8).SelectMany(i=>new[]{Frame(i*1000,359),Frame(i*1000+60,91,"B",true)}).ToArray();
        Check(Scan(invalid).Length==0,"Tentative reading compared");
        var owner=new MarineRun();
        var link=new GatewayPair(both[0].Values[0].Id,both[1].Values[0].Id,5,.25);
        owner.Diagnostics.Link(link);
        Check(Scan(both,owner).Any(x=>x.Kind=="gateway_difference"),"Configured link missed");
        owner.Diagnostics.Link(link with {MaxSkewSeconds=.02});
        Check(Scan(both,owner).Any(x=>x.Kind=="gateway_offset"),"Time displacement missed");
        var jitter=Enumerable.Range(0,30).Select(i=>new StudyFrame(Row(100*i+35*(i%2)),[],false)).ToArray();
        Check(Scan(jitter).Any(x=>x.Kind=="timing_jitter"),"Jitter missed");
        var load=Enumerable.Range(0,1600).Select(i=>new StudyFrame(Row(i*999/1600) with {Sequence=i+1},[],false)).ToArray();
        Check(Scan(load).Any(x=>x.Kind=="bus_load"),"CAN estimate missed");
    }
}
