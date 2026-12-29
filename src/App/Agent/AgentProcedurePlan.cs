using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Nmea.Diagnostics;

internal sealed partial class AgentSession
{
    static bool Has(AgentCall call,string key)=>call.Arguments.TryGetProperty(key,out _);
    static double NumberOr(AgentCall c,string key,double fallback)=>Has(c,key)?c.Number(key):fallback;
    static double? OptionalNumber(AgentCall c,string key)=>Has(c,key)?c.Number(key):null;
    static void CheckValueRule(AgentCall row)
    {
        bool numeric=row.Get("rule")=="value";
        if(numeric!=Has(row,"expected")||numeric!=Has(row,"tolerance"))
            throw new ArgumentException("Supply expected and tolerance together for the value rule only.");
    }
    string LocalProcedureNetwork(string? reference)
    {
        if(reference==null)return "";
        return Run.Inputs.FirstOrDefault(i=>Network(i.Network)==reference)?.Network??throw new KeyNotFoundException();
    }

    ProcedureCheck Criterion(JsonElement item)
    {
        var row=new AgentCall("criterion",item);
        CheckValueRule(row);
        string kind=row.Get("kind")!,rule=row.Get("rule")!;
        var check=new ProcedureCheck(kind,row.Int("startMs"),row.Int("endMs"),rule,
            NumberOr(row,"expected",0),NumberOr(row,"tolerance",0));
        bool visual=item.EnumerateObject().Any(p=>p.Name is "region" or "x" or "y" or "width" or "height" or
            "minimum" or "maximum" or "angleFrom" or "angleTo" or "digits" or "decimals" or "dark");
        if(kind!="visual"&&(visual||Has(row,"preset"))||kind!="audio"&&Has(row,"frequencyHz"))
            throw new ArgumentException("Use only calibration fields for this observation type.");
        if(kind=="signal")
        {
            if(Has(row,"threshold"))throw new ArgumentException("Threshold applies to camera and sound checks.");
            var value=row.Get("signal") is {} reference?FindSignal(reference)??throw new KeyNotFoundException():null;
            var network=LocalProcedureNetwork(row.Get("network"));
            string metric=row.Get("metric")??value?.Metric??"",unit=row.Get("unit")??value?.Unit??"";
            if(metric.Length==0||value!=null&&(value.Metric!=metric||value.Unit!=unit||network!=""&&network!=value.Network))
                throw new ArgumentException("Choose a signal or a compatible metric, unit and optional network.");
            if(!Private&&(!allowed.Contains(metric)||!units.Contains(unit)))throw new UnauthorizedAccessException();
            return check with {Signal=value?.Id??"",Network=value?.Network??network,Metric=metric,Unit=unit};
        }
        if(Has(row,"signal")||Has(row,"metric")||Has(row,"unit")||Has(row,"network"))
            throw new ArgumentException("Omit bus selectors for media checks.");
        if(kind=="audio")return check with {FrequencyHz=OptionalNumber(row,"frequencyHz"),Threshold=NumberOr(row,"threshold",.1)};
        InstrumentRegion region;
        if(row.Get("preset") is {} example)
        {
            if(visual||Has(row,"threshold"))throw new ArgumentException("Choose a demonstration preset or explicit pixel calibration.");
            region=InstrumentRegion.Example.Single(r=>r.Kind==example);
        }
        else
        {
            if(row.Get("region") is not {} which||!Has(row,"x")||!Has(row,"y")||!Has(row,"width")||!Has(row,"height"))
                throw new ArgumentException("Specify a region, x, y, width and height in original camera pixels.");
            region=new(which,row.Int("x"),row.Int("y"),row.Int("width"),row.Int("height"),
                NumberOr(row,"minimum",0),NumberOr(row,"maximum",100),NumberOr(row,"angleFrom",-135),NumberOr(row,"angleTo",135),
                row.Int("digits",3),row.Int("decimals",1),row.Flag("dark"),NumberOr(row,"threshold",.4));
        }
        return check with {Region=region};
    }
    static EquipmentStep Stimulus(JsonElement item)
    {
        var step=new AgentCall("stimulus",item);
        CheckValueRule(step);
        if(step.Get("rule")=="silence"&&(Has(step,"from")||Has(step,"to")))
            throw new ArgumentException("Omit from and to for a quiet step.");
        int seconds=step.Int("seconds");
        return new(step.Get("stimulus")!,seconds,OptionalNumber(step,"from"),OptionalNumber(step,"to"),
            step.Get("rule")!,NumberOr(step,"expected",0),NumberOr(step,"tolerance",0),step.Int("deadlineMs",1000*seconds));
    }
    ProcedurePlan ReadProcedure(AgentCall call)
    {
        bool replay=Has(call,"network");
        if(new[]{"preset","stimuli","network"}.Count(k=>Has(call,k))!=1||
            !replay&&new[]{"startMs","lengthMs","speed","filter","address","edits"}.Any(k=>Has(call,k)))
            throw new ArgumentException("Choose exactly one preset, stimuli array or private recording network.");
        if(replay&&(!Private||Replay==null))throw new UnauthorizedAccessException();
        var checks=call.Arguments.TryGetProperty("expectations",out var selected)?
            selected.EnumerateArray().Select(Criterion).ToArray():null;
        if(replay)
        {
            if(checks==null||!Has(call,"lengthMs"))throw new ArgumentException("Replay requires lengthMs and expectations.");
            ProcedurePatch[]? edits=call.Arguments.TryGetProperty("edits",out var replacements)?
                replacements.EnumerateArray().Select(x=>{
                    var edit=new AgentCall("patch",x);
                    return new ProcedurePatch(edit.Sequence,edit.Int("offset"),edit.Get("hex")!);
                }).ToArray():null;
            int start=call.Int("startMs"),length=call.Int("lengthMs");
            if(start>(Replay!.End-Replay.Start).TotalMilliseconds)
                throw new ArgumentException("Choose an offset within the open recording.");
            var source=new ProcedureReplay(LocalProcedureNetwork(call.Get("network")),start,length,call.Get("filter")??"",
                Has(call,"address")?call.Int("address"):null,NumberOr(call,"speed",1),edits);
            return new(1,"MCP replay",null,source,checks);
        }
        var plan=call.Get("preset") is {} name?Procedures.Preset(name switch{"panel"=>0,"navigation"=>1,"power"=>2,"j1939"=>3,_=>-1}):
            Procedures.From(new(1,call.Arguments.GetProperty("stimuli").EnumerateArray().Select(Stimulus).ToArray()),"MCP sequence");
        return checks==null?plan:plan with {Checks=checks};
    }
}
