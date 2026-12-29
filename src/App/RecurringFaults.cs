using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using HistorySample=Nmea.Diagnostics.HistoryIndex.Sample;

namespace Nmea.Diagnostics;

internal sealed record RecurringOptions(string? Recording=null,DateTime? From=null,DateTime? Through=null,int Minimum=2);
internal sealed record RecurringReport(RecurringPattern[] Patterns,long Rows,long Gaps,long Uncertain,long Rejected,bool Limited);
internal sealed record RecurringPattern(string Kind,string Title,string Confidence,string Observation,string Alternative,string Next,
    int Count,int Recordings,DateTime First,DateTime Last,RecurringEvent[] Events);
internal sealed record RecurringEvent(string Recording,DateTime Utc,bool Uncertain,string Detail,HistoryHit[] Evidence);

// Every selected row is accounted for. The timeline visitor streams only the
// measurements needed here. Keep a small number of examples per recurring group.
internal sealed partial class RecurringFaults
{
    readonly record struct Source(string Network,string Protocol,string Key,int Reporter,byte Reference,ulong Name);
    readonly record struct Signature(string Kind,Source Left,Source Right,int Associated=0);
    sealed class Group
    {
        internal readonly List<RecurringEvent> Examples=[];
        internal int Count,Recordings;
        internal string? Previous;
        internal DateTime First,Last;
        internal bool Uncertain;
        internal void Add(RecurringEvent item)
        {
            if(Count++==0||item.Utc<First)First=item.Utc;
            if(item.Utc>Last)Last=item.Utc;
            if(item.Uncertain)Uncertain=true;
            if(Previous!=item.Recording){Previous=item.Recording;Recordings++;}
            if(Examples.Count<8)Examples.Add(item);
            else Examples[^1]=item;
        }
    }
    readonly Dictionary<Signature,Group> findings=[];
    bool limited;
    static bool Wanted(string key)=>key is "claim" or "metric:battery.voltage" or "metric:engine.alternatorVoltage"
        or "metric:electrical.voltage" or "metric:engine.rpm" or "metric:navigation.heading" or "metric:navigation.magneticHeading"
        or "pgn:127250"||key.StartsWith("alarm:",StringComparison.Ordinal);

    internal static RecurringReport Analyze(HistoryIndex index,RecurringOptions? options=null,CancellationToken cancel=default,
        IProgress<HistoryProgress>? progress=null)
    {
        cancel.ThrowIfCancellationRequested();
        var q=options??new();
        if(q.Minimum is <1 or >1000||q.From>q.Through||q.From is {Kind:not DateTimeKind.Utc}||q.Through is {Kind:not DateTimeKind.Utc})
            throw new ArgumentException("Choose an ordered UTC interval and a minimum of 1–1,000 occurrences.");
        var selected=index.Recordings.Where(r=>q.Recording==null||r.Id==q.Recording).ToArray();
        if(selected.Length==0)throw new ArgumentException("Choose a recording in this index.");
        var report=new RecurringFaults();
        long rows=0,gaps=0,rejected=0,uncertain=0,examined=0,total=selected.Sum(r=>r.Rows);
        for(int i=0;i<selected.Length;i++)
        {
            var r=selected[i];
            cancel.ThrowIfCancellationRequested();
            void Update(long n)=>progress?.Report(new(i+1,selected.Length,examined+n,total,"Checking recurring events"));
            Update(0);
            if(!(q.From>r.End||q.Through<r.Start))
            {
                report.limited|=r.Limited;
                var pass=new Pass(report,r,cancel);
                var coverage=index.Visit(r.Id,q.From,q.Through,Wanted,pass.Read,Update,cancel);
                pass.Finish();
                rows+=coverage.Rows;gaps+=coverage.Gaps;rejected+=coverage.Rejected;uncertain+=coverage.Uncertain;
            }
            examined+=r.Rows;
        }
        cancel.ThrowIfCancellationRequested();
        progress?.Report(new(selected.Length,selected.Length,total,total,"Ready"));
        var patterns=report.findings.Where(x=>x.Value.Count>=q.Minimum).Select(x=>Pattern(x.Key,x.Value))
            .OrderBy(p=>p.Kind is "supply_disturbance" or "startup_events" or "gateway_loss"?0:1)
            .ThenByDescending(p=>p.Count).ThenBy(p=>p.First).ThenBy(p=>p.Kind,StringComparer.Ordinal).ToArray();
        return new(patterns,rows,gaps,uncertain,rejected,report.limited);
    }

    static RecurringPattern Pattern(Signature key,Group group)
    {
        (string title,string confidence,string alternative,string next)=key.Kind switch
        {
            "supply_disturbance"=>("Supply drops near other events","Moderate",
                "The voltage may be from another circuit. Coincident load changes, network requests or a gateway restart are possible.",
                "Check the shared supply and compare with independent voltage logging at the affected equipment."),
            "voltage_drop"=>("Rapid voltage drops","Moderate",
                "Load changes, sensor scaling or an operating mode transition can change the reading.",
                "Compare the raw voltage field with a measurement at the equipment."),
            "startup_events"=>("Other events near an RPM rise","Low",
                "This could be a speed change, replay boundary or device wake-up instead of an engine start.",
                "Confirm engine state and compare the event times with the starter and supply logs."),
            "alarm"=>("Alert indications","Moderate",
                "An alert may have been active before the first observation or may reflect a configured limit.",
                "Check the reported status, acknowledgement and local indication."),
            "repeated_claim"=>("Repeated address claims","Moderate",
                "A request or ordinary address arbitration can produce another claim without a restart.",
                "Check earlier requests, the NAME and the sequence of returning traffic."),
            "heading_pause"=>("Heading updates paused and resumed","Moderate",
                "The reporting interval, address or input delivery rate may have changed.",
                "Inspect the heading source, other traffic and capture loss counters."),
            "gateway_loss"=>("Possible gap in translated heading","Low",
                "Similar readings do not establish forwarding. Filtering, delivery timing or receiver loss could explain the pause.",
                "Confirm the gateway mapping and compare traffic on both sides during the pause."),
            "sensor_drift"=>("Separation between readings increased","Low",
                "Different sensors, changing load, delayed measurements or calibration offsets can diverge.",
                "Check source, reference, response time and calibration against an independent instrument."),
            _=>("Comparable readings disagreed","Low",
                "Sources may describe different equipment, calibration or update times.",
                "Confirm source identity, units and reference before interpreting the difference.")
        };
        string observation=$"{group.Count:N0} occurrences across {group.Recordings:N0} recording(s). "+
            group.Examples[0].Detail+" Check for shared labels and address changes before identifying equipment.";
        if(group.Uncertain)observation+=" Recording coverage or timestamps are uncertain.";
        return new(key.Kind,title,group.Uncertain?"Low":confidence,observation,alternative,next,group.Count,
            group.Recordings,group.First,group.Last,group.Examples.OrderBy(e=>e.Utc).ToArray());
    }
    void Add(Signature key,DateTime when,bool unsure,string detail,params HistorySample[] points)
    {
        if(!findings.TryGetValue(key,out var group))
        {
            if(findings.Count>=256){limited=true;return;}
            findings[key]=group=new Group();
        }
        var evidence=points.Select(p=>p.Hit()).OrderBy(h=>h.Utc).ToArray();
        group.Add(new(evidence[0].Recording,when,unsure||evidence.Any(h=>h.Uncertain),detail,evidence));
    }
}
