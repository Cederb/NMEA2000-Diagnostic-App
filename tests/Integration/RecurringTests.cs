using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class RecurringTests
{
    static DateTime T(int ms)=>VesselFaultExample.Start.AddMilliseconds(ms);
    static string Write(string root,string name,IEnumerable<MarinePacket> packets)
    {
        string path=Path.Combine(root,name+".marine");
        using var output=new MarineWriter(path,151,1024*1024);
        foreach(var p in packets)output.Append(p);
        return path;
    }
    sealed class Progress(CancellationTokenSource c):IProgress<HistoryProgress>
    {
        public void Report(HistoryProgress p){if(p.Rows>0)c.Cancel();}
    }
    internal static void Run()
    {
        string root=Directory.CreateDirectory(Path.Combine(Runner.OutputDirectory,"recurring")).FullName;
        var fixture=VesselFaultExample.Build(true);
        var once=Write(root,"event1",fixture);
        var twice=Write(root,"event2",fixture.Select(p=>p with {Utc=p.Utc.AddDays(1)}));
        var index=HistoryIndex.Build([once,twice],root);
        var report=RecurringFaults.Analyze(index);
        Check(report.Rows==fixture.Length*2&&report.Gaps==0&&report.Rejected==0&&!report.Limited,"Recurring event coverage");
        Check(report.Patterns.Any(p=>p.Kind=="alarm")&&report.Patterns.Any(p=>p.Kind=="repeated_claim")&&
            report.Patterns.Any(p=>p.Kind=="heading_pause"),"Missing recurring observations: "+string.Join(",",report.Patterns.Select(p=>p.Kind)));
        var supply=report.Patterns.Single(p=>p.Kind=="supply_disturbance"&&p.Events[0].Evidence.Any(e=>e.Key=="metric:battery.voltage"));
        Check(supply.Count==2&&supply.Recordings==2&&supply.First==T(12000)&&supply.Last==T(12000).AddDays(1),"Distinct recordings");
        foreach(var item in supply.Events)
        {
            Check(!item.Uncertain&&item.Evidence.Any(e=>e.Key=="claim")&&item.Evidence.Count(e=>e.Key=="pgn:127250")==2,"Missing temporal context");
            foreach(var h in item.Evidence)
            {
                var packet=index.Resolve(h);
                Check(packet.Network==h.Network&&packet.Sequence==h.Sequence&&h.Recording==item.Recording,"Wrong evidence provenance");
                var reference=new StudyEvidence(h.Utc,h.Network,h.Sequence,"Packet");
                Check(index.Locate(h.Recording,reference)?.Offset==h.Offset,"Study-to-history lookup");
            }
        }
        Check(RecurringFaults.Analyze(index,new(Minimum:3)).Patterns.Length==0,"Minimum occurrences");
        using var stop=new CancellationTokenSource();
        bool canceled=false;
        try{RecurringFaults.Analyze(index,null,stop.Token,new Progress(stop));}catch(OperationCanceledException){canceled=true;}
        Check(canceled,"Cancellation while analyzing");
        var narrow=RecurringFaults.Analyze(index,new(index.Recordings[0].Id,T(11900),T(12600),1));
        Check(narrow.Rows==fixture.Count(p=>p.Utc>=T(11900)&&p.Utc<=T(12600))&&
            narrow.Patterns.All(p=>p.Events.All(e=>e.Evidence.All(h=>h.Utc>=T(11900)&&h.Utc<=T(12600)))),"UTC filter");
        var broken=Write(root,"boundary",fixture.Select(p=>p.Utc==T(13100)&&p.Network=="Bridge"?
            p with {Data=[],Gap="lost"}:p.Utc==T(12000)?p with {ClockNote="test"}:p));
        var cut=RecurringFaults.Analyze(HistoryIndex.Build([broken],root),new(Minimum:1));
        Check(cut.Gaps>0&&cut.Uncertain>0&&cut.Patterns.All(p=>p.Confidence=="Low")&&
            !cut.Patterns.Any(p=>p.Kind is "repeated_claim" or "heading_pause"),"Crossed discontinuity or trusted uncertain timestamps");
        var healthy=VesselFaultExample.Build(false);
        var baseline=RecurringFaults.Analyze(HistoryIndex.Build([Write(root,"healthy",healthy)],root),new(Minimum:1));
        Check(!baseline.Patterns.Any(p=>p.Kind is "supply_disturbance" or "startup_events" or "sensor_drift" or "gateway_loss"),
            "Healthy example has fault associations");
        var pause=Write(root,"gateway",healthy.Where(p=>p.Network!="Gateway"||p.Utc<T(11000)||p.Utc>=T(16000)));
        var isolated=RecurringFaults.Analyze(HistoryIndex.Build([pause],root),new(Minimum:1));
        Check(isolated.Patterns.SingleOrDefault(p=>p.Kind=="gateway_loss")?.Count==1&&isolated.Patterns.All(p=>p.Kind!="heading_pause"),
            "Serial pause misclassified: "+string.Join(",",isolated.Patterns.Select(p=>p.Kind)));
        var rpm=Write(root,"rpm",Rpm());
        var speed=RecurringFaults.Analyze(HistoryIndex.Build([rpm],root),new(Minimum:1));
        Check(speed.Patterns.Any(p=>p.Kind=="startup_events")&&speed.Patterns.Any(p=>p.Kind=="sensor_drift")&&
            speed.Patterns.Any(p=>p.Kind=="sensor_difference"),"RPM findings: "+string.Join(",",speed.Patterns.Select(p=>p.Kind)));
    }
    static IEnumerable<MarinePacket> Rpm()
    {
        for(int i=1;i<=16;i++)
        {
            foreach(var name in new[]{"Port","Replay"})
            {
                byte[] data=[0,160,169,0,0,255,255,255];
                int n=i<=2?0:1000+(name=="Port"?(i-3)*20:0);
                BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(3),(ushort)(n*8));
                yield return new(name,"j1939",i,T(i*1000),data){CanId=0x0cf00400};
            }
            byte[] battery=[0,236,4,0,0,72,115,45];
            if(i==3)BinaryPrimitives.WriteUInt16LittleEndian(battery.AsSpan(1),920);
            yield return new("Power","nmea2000",i,T(i*1000+15),battery){CanId=0x09f21424};
        }
    }
}
