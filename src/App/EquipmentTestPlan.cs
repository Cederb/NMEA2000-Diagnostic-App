using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace Nmea.Diagnostics;

internal sealed record EquipmentStep(string Stimulus,int Seconds,double? From,double? To,string Rule,double Expected,
    double Tolerance,int DeadlineMs,string Note="");
internal sealed record EquipmentPlan(int Version,EquipmentStep[] Steps);
internal sealed record EquipmentResult(EquipmentStep Step,EquipmentVerdict Verdict,DateTime Start,string Unit,string Source)
{
    internal string Evidence()
    {
        var v=Verdict;
        var target=Step.Rule=="value"?$"{Step.Expected:G6} ± {Step.Tolerance:G6} {Unit}":Step.Rule;
        var actual=v.Observed.HasValue&&Unit!="flags"?$" · {v.Observed:G6} {Unit}":"";
        var delay=v.ObservedUtc is DateTime time?$" · {(time-Start).TotalMilliseconds:N0} ms · #{v.Sequence}":"";
        return $"{Source} · {target} within {Step.DeadlineMs} ms{actual}{delay} · {v.Reason}";
    }
}

internal static partial class EquipmentTest
{
    internal sealed record Input(string Name,string Metric,string Unit,double Max,int Preset=-1,int Field=0);
    internal static readonly Input[] Inputs=[
        new("Engine rpm","engine.rpm","rpm",8000),
        new("Coolant °C","engine.coolantTemp","°C",150),
        new("Oil kPa","engine.oilPressure","kPa",1500),
        new("Hot warning","engine.overTemperature","",1),
        new("Low oil warning","engine.lowOilPressure","",1),
        new("Heading °","navigation.heading","°",360,1),
        new("Wind angle °","wind.angle","°",360,2),
        new("Wind speed kn","wind.speed","kn",100,2,1),
        new("Depth m","depth.depth","m",10000,3),
        new("Battery V","battery.voltage","V",300,4,1),
        new("Tank %","tank.level","%",100,5,1),
        new("J1939 rpm","engine.rpm","rpm",8000,6)
    ];
    internal static readonly string[] Presets=["Engine panel","Navigation & wind","Power & tanks","J1939 engine"];
    internal static EquipmentPlan Preset(int index)
    {
        EquipmentStep Step(int input,double? value,double? end=null,string rule="value",double tolerance=1,string note="")=>
            new(Inputs[input].Name,3,value,end,rule,end??value??0,tolerance,3000,note);
        return new(1,index switch {
            0=>[Step(0,0,tolerance:20),Step(0,800,tolerance:25),Step(0,800,3000,tolerance:50),
                Step(3,1,rule:"alarm",note:"Check temperature warning"),Step(4,1,rule:"alarm",note:"Check oil alarm"),
                Step(0,null,rule:"silence",note:"Check loss of data indication"),Step(0,800,tolerance:25)],
            1=>[Step(5,15),Step(5,15,90),Step(6,40,65),Step(7,8,18),Step(5,90,25)],
            2=>[Step(9,12.4,tolerance:.1),Step(9,14.4,tolerance:.1),Step(10,95),Step(10,10)],
            3=>[Step(11,800,tolerance:20),Step(11,800,2500,tolerance:25),Step(11,1000,tolerance:20)],
            _=>throw new ArgumentException("Select a preset.")
        });
    }
    internal static Input Channel(EquipmentStep s)=>Inputs.FirstOrDefault(c=>c.Name==s.Stimulus)??
        throw new ArgumentException("Select a stimulus.");
    internal static void Validate(EquipmentPlan plan)
    {
        if(plan.Version!=1 || plan.Steps is not {Length:>0 and <=24})throw new ArgumentException("Use 1–24 steps in a version 1 sequence.");
        int seconds=0;
        for(int i=0;i<plan.Steps.Length;i++)
        {
            var step=plan.Steps[i]??throw new ArgumentException("Missing step.");
            var c=Channel(step);
            bool Invalid(double? value)=>value is double x&&(!double.IsFinite(x)||x<0||x>c.Max||
                (c.Name=="Engine rpm"||c.Max==1)&&x!=Math.Truncate(x));
            void Error(string text)=>throw new ArgumentException($"Step {i+1} · {text}");
            if(step.Seconds is <1 or >60 || step.DeadlineMs<1 || step.DeadlineMs>step.Seconds*1000)
                Error("Use 1–60 seconds and a positive deadline within the step.");
            if(!Rules.Contains(step.Rule)||!double.IsFinite(step.Expected)||!double.IsFinite(step.Tolerance)||step.Tolerance<0 ||
                step.Note==null||step.Note.Length>160||step.Note.Any(char.IsControl))
                Error("Check the rule, expected reading, tolerance and note (160 characters).");
            if(Invalid(step.From)||Invalid(step.To))Error($"Use 0–{c.Max} {c.Unit} for {c.Name}. Use whole numbers for engine rpm and warning flags.");
            if(step.To!=null&&(step.From==null||c.Preset==-1&&c.Name!="Engine rpm"))
                Error("Ramps require a start and a numeric channel that supports ramps.");
            if(step.From==null&&step.Rule is not ("silence" or "manual"))Error("Enter a starting value or choose silence.");
            seconds+=step.Seconds;
        }
        if(seconds>180)throw new ArgumentException("Keep the full sequence within 180 seconds.");
    }
    static readonly JsonSerializerOptions json=new(JsonSerializerDefaults.Web){WriteIndented=true,MaxDepth=8,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,RespectRequiredConstructorParameters=true};
    internal static void Save(string path,EquipmentPlan plan)
    {
        Validate(plan);
        using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        JsonSerializer.Serialize(output,plan,json);
    }
    internal static EquipmentPlan Load(string path)
    {
        using var input=File.OpenRead(path);
        if(input.Length>65536)throw new InvalidDataException("A test definition cannot exceed 64 KiB.");
        var plan=JsonSerializer.Deserialize<EquipmentPlan>(input,json)??throw new InvalidDataException("Missing sequence.");
        Validate(plan);
        return plan;
    }

    // Run each timed stimulus through the same virtual CAN encoder as the bench.
    // Strip simulator management traffic and rebase the virtual clock and per-bus sequence.
    internal static MarinePacket[] Simulate(EquipmentPlan plan,CancellationToken cancel)
    {
        Validate(plan);
        List<MarinePacket> tape=[];
        Dictionary<string,long> sequences=[];
        int elapsed=0;
        foreach(var step in plan.Steps)
        {
            cancel.ThrowIfCancellationRequested();
            var c=Channel(step);
            if(step.From is double value)
            {
                BenchSpec spec;
                int pgn;
                if(c.Preset>=0)
                {
                    var fields=BenchChannels.Preset(c.Preset);
                    var field=fields[c.Field];
                    pgn=field.Id;
                    for(int n=0;n<fields.Length;n++)fields[n]=fields[n] with { To=null,CycleMs=0,Wave="ramp",PeriodMs=100 };
                    fields[c.Field]=fields[c.Field] with {From=value,To=step.To,Wave=c.Unit=="°"?"bearing":"ramp"};
                    spec=new([new(step.Seconds)],Mode:"signals",Channels:fields.Where(x=>x.Id==field.Id).ToArray());
                }
                else
                {
                    pgn=c.Name=="Engine rpm"?127488:127489;
                    BenchStep s=c.Name switch {
                        "Engine rpm"=>new(step.Seconds,(int)value,(int?)step.To),
                        "Coolant °C"=>new(step.Seconds,CoolantC:value),
                        "Oil kPa"=>new(step.Seconds,OilKpa:value),
                        "Hot warning"=>new(step.Seconds,Hot:value==1,CoolantC:value==1?105:82),
                        _=>new(step.Seconds,LowOil:value==1,OilKpa:value==1?25:400)};
                    spec=new([s],Target:"panel");
                }
                var trace=BenchTrace.Simulate(BenchPlan.Compile(spec,null,cancel),cancel);
                foreach(var p in trace.Tape)
                {
                    if(p.CanId is not uint id || Header.Decode(id,true)?.Pgn!=pgn)continue;
                    sequences[p.Network]=sequences.GetValueOrDefault(p.Network)+1;
                    tape.Add(p with {Utc=p.Utc.AddMilliseconds(elapsed-500),Sequence=sequences[p.Network]});
                }
            }
            elapsed+=step.Seconds*1000;
        }
        return tape.ToArray();
    }

    // Decode an independent packet stream so transient alarms and the start of
    // a response survive the main display's refresh interval and history limits.
    internal const int Limit=12000;
    internal static EquipmentResult[] Observe(EquipmentPlan plan,MarineRun isolated,IEnumerable<MarinePacket> rows,
        DateTime start,DateTime end,MarineValue? selected,bool virtualRun,CancellationToken cancel)
    {
        Validate(plan);
        var until=start.AddSeconds(plan.Steps.Sum(x=>x.Seconds));
        var columns=plan.Steps.Select(s=>Channel(s).Metric).ToHashSet();
        List<MarineValue> seen=[];
        List<(string Network,DateTime Utc)> gaps=[];
        Dictionary<string,DateTime> first=[],last=[];
        Dictionary<string,long> prior=[];
        int total=0;
        foreach(var p in rows)
        {
            cancel.ThrowIfCancellationRequested();
            if(p.Utc<start||selected!=null&&selected.Network!=p.Network)continue;
            if(p.Utc>=until)break;
            if(++total>Limit)throw new ArgumentException("More than 12,000 packets. Select a response signal or use a shorter test.");
            if(prior.TryGetValue(p.Network,out var seq)&&p.Sequence!=seq+1)gaps.Add((p.Network,p.Utc));
            prior[p.Network]=p.Sequence;
            first.TryAdd(p.Network,p.Utc);
            last[p.Network]=p.Utc;
            var wire=isolated.AcceptPacket(p);
            if(p.Gap!=null||wire.Rejected){gaps.Add((p.Network,p.Utc));continue;}
            if(p.CanId is uint id && p.Protocol is "nmea2000" or "j1939" && selected?.Pgn is int pg &&
                Header.Decode(id,p.Extended)?.Pgn!=pg)continue;
            isolated.Publish(p.Utc);
            foreach(var v in isolated.Signals)
                if(v.Network==p.Network&&v.Sequence==p.Sequence&&(selected==null?columns.Contains(v.Metric):v.Id==selected.Id))
                    seen.Add(v);
        }
        var results=new List<EquipmentResult>();
        foreach(var s in plan.Steps)
        {
            var channel=Channel(s);
            var stop=start.AddMilliseconds(s.DeadlineMs).AddTicks(-1);
            var candidates=seen.Where(v=>selected!=null||v.Metric==channel.Metric&&
                (!virtualRun||v.Protocol==(channel.Preset==6?"j1939":"nmea2000"))).ToArray();
            var window=candidates.Where(x=>x.Utc>=start&&x.Utc<=stop).ToArray();
            var representative=selected??window.FirstOrDefault()??candidates.LastOrDefault(x=>x.Utc<start);
            string network=representative?.Network??"";
            bool gap=gaps.Any(g=>(network==""||network==g.Network)&&g.Utc>=start&&g.Utc<=stop);
            bool covered=end>=stop&&(virtualRun||first.ContainsKey(network));
            // An empty window without an established signal and a continuing
            // input cannot prove silence. Require evidence on both sides.
            if(!virtualRun&&s.Rule=="silence"&&window.Length==0)
                covered&=candidates.Any(x=>x.Utc<start)&&last.GetValueOrDefault(network)>=stop;
            var verdict=Evaluate(window,start,stop,s.Rule,s.Expected,s.Tolerance,covered,gap);
            results.Add(new(s,verdict,start,representative?.Unit??channel.Unit,network==""?channel.Name:network+" · "+(representative?.Metric??channel.Metric)));
            start=start.AddSeconds(s.Seconds);
        }
        return results.ToArray();
    }
}
