using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nmea.Diagnostics;

// Portable procedure descriptions contain no output destinations, grants,
// media sources or file paths. Supply every recording separately on each run.
internal sealed record ProcedurePlan(int Version,string Title,EquipmentPlan? Sequence,ProcedureReplay? Replay,ProcedureCheck[] Checks);
internal sealed record ProcedurePatch(long Sequence,int Offset,string Hex);
internal sealed record ProcedureReplay(string Network,int StartMs,int LengthMs,string Filter="",int? Address=null,double Speed=1,
    ProcedurePatch[]? Patches=null);
internal sealed record ProcedureCheck(string Kind,int StartMs,int EndMs,string Rule,double Expected,double Tolerance,
    string Metric="",string Unit="",string Network="",string Signal="",InstrumentRegion? Region=null,
    double? FrequencyHz=null,double Threshold=.1,string Note="");
internal sealed record ProcedureTrace(ProcedurePlan Plan,MarinePacket[] Tape,DateTime Start,int DurationMs,int Skipped,string Id);
internal sealed record ProcedureResult(ProcedureCheck Check,EquipmentVerdict Verdict,string Network,string Signal);
internal sealed record ProcedureReport(string Id,DateTime Start,int DurationMs,bool Simulated,ProcedureResult[] Results)
{
    public string Outcome=>Results.Any(x=>x.Verdict.Outcome=="Fail")?"Fail":
        Results.Length>0&&Results.All(x=>x.Verdict.Outcome=="Pass")?"Pass":"Inconclusive";
}

internal static partial class Procedures
{
    internal const int MaximumChecks=64,MaximumJson=256*1024;
    static readonly JsonSerializerOptions json=new(JsonSerializerDefaults.Web)
    {
        WriteIndented=true,MaxDepth=12,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters=true,AllowDuplicateProperties=false
    };
    internal static ProcedurePlan Preset(int index=0)=>From(EquipmentTest.Preset(index),EquipmentTest.Presets[index]);
    internal static ProcedurePlan From(EquipmentPlan sequence,string title)
    {
        EquipmentTest.Validate(sequence);
        int start=0;
        var checks=new List<ProcedureCheck>();
        foreach(var step in sequence.Steps)
        {
            var c=EquipmentTest.Channel(step);
            checks.Add(new("signal",start,start+step.DeadlineMs,step.Rule,step.Expected,step.Tolerance,
                Metric:c.Metric,Unit:c.Unit,Note:step.Note));
            start+=step.Seconds*1000;
        }
        var plan=new ProcedurePlan(1,title,sequence,null,checks.ToArray());
        Validate(plan);
        return plan;
    }
    static int Duration(ProcedurePlan plan)=>plan.Sequence is {} sequence?
        sequence.Steps.Sum(x=>x.Seconds)*1000:(int)Math.Ceiling(plan.Replay!.LengthMs/plan.Replay.Speed);

    static Func<MarinePacket,bool>[] Filters(string text)=>
        text.Trim().Split(' ',StringSplitOptions.RemoveEmptyEntries).Select(OutputPlan.ParseSelector).ToArray();
    internal static void Validate(ProcedurePlan plan)
    {
        static bool Text(string? value,int n)=>value!=null&&value.Length<=n&&!value.Any(char.IsControl);
        if(plan==null||plan.Version!=1||!Text(plan.Title,96)||string.IsNullOrWhiteSpace(plan.Title)||
            plan.Checks is not {Length:>0 and <=MaximumChecks}||(plan.Sequence==null)==(plan.Replay==null))
            throw new ArgumentException("Choose a title, one sequence or replay, and 1–64 checks in a version 1 procedure.");
        if(plan.Sequence is {} sequence)EquipmentTest.Validate(sequence);
        if(plan.Replay is {} replay)
        {
            if(!Text(replay.Network,64)||string.IsNullOrWhiteSpace(replay.Network)||replay.Network.Contains('|')||
                replay.StartMs<0||replay.LengthMs is <1 or >OutputPlan.MaximumMs||!Text(replay.Filter,256)||
                replay.Address is <0 or >253||!double.IsFinite(replay.Speed)||replay.Speed is <.1 or >5||
                replay.Patches?.Length>64)
                throw new ArgumentException("Check the network, replay window, CAN changes and speed (0.1–5×).");
            Filters(replay.Filter);
            var modified=new HashSet<long>();
            foreach(var patch in replay.Patches??[])
            {
                if(patch==null||patch.Sequence<1||patch.Offset is <0 or >=64||!modified.Add(patch.Sequence)||
                    string.IsNullOrEmpty(patch.Hex)||patch.Hex.Length%2!=0||patch.Hex.Length>(64-patch.Offset)*2||
                    !patch.Hex.All(char.IsAsciiHexDigit))
                    throw new ArgumentException("Use one hexadecimal byte replacement per source sequence within its CAN payload.");
            }
        }
        int duration=Duration(plan);
        if(duration>OutputPlan.MaximumMs)throw new ArgumentException("Keep the scheduled duration within 120 seconds.");
        foreach(var c in plan.Checks)
        {
            if(c==null||c.StartMs<0||c.StartMs>=c.EndMs||c.EndMs>duration||
                !double.IsFinite(c.Expected)||!double.IsFinite(c.Tolerance)||c.Tolerance<0||
                !Text(c.Note,160)||!Text(c.Network,64)||!Text(c.Metric,256)||!Text(c.Unit,64)||!Text(c.Signal,1024)||
                !double.IsFinite(c.Threshold)||!double.IsFinite(c.FrequencyHz??0))
                throw new ArgumentException("Check each response interval, number, unit and signal description.");
            if(c.Kind=="signal")
            {
                if(!EquipmentTest.Rules.Contains(c.Rule)||c.Region!=null||c.FrequencyHz!=null||
                    string.IsNullOrWhiteSpace(c.Metric)&&string.IsNullOrWhiteSpace(c.Signal))
                    throw new ArgumentException("A signal check needs a metric or signal identifier and a valid response rule.");
            }
            else
            {
                if(c.Kind is not ("visual" or "audio")||c.Metric!=""||c.Unit!=""||c.Network!=""||c.Signal!="")
                    throw new ArgumentException("Choose a signal, visual or audio check with matching fields.");
                ProcedureMedia.Validate(c);
            }
        }
    }

    internal static ProcedurePlan Parse(string text)
    {
        if(text==null||Encoding.UTF8.GetByteCount(text)>MaximumJson)
            throw new InvalidDataException("A procedure cannot exceed 256 KiB.");
        var plan=JsonSerializer.Deserialize<ProcedurePlan>(text,json)??throw new InvalidDataException("Missing procedure.");
        Validate(plan);
        return plan;
    }
    internal static ProcedurePlan Load(string path)
    {
        using var input=File.OpenRead(path);
        if(input.Length>MaximumJson)throw new InvalidDataException("A procedure cannot exceed 256 KiB.");
        using var reader=new StreamReader(input,new UTF8Encoding(false,true));
        return Parse(reader.ReadToEnd());
    }
    internal static string Serialize(ProcedurePlan plan)
    {
        Validate(plan);
        var text=JsonSerializer.Serialize(plan,json);
        if(Encoding.UTF8.GetByteCount(text)>MaximumJson)throw new InvalidDataException("A procedure cannot exceed 256 KiB.");
        return text;
    }
    internal static void Save(string path,ProcedurePlan plan)=>Write(path,Serialize(plan));
    internal static void Export(string path,ProcedureReport report)=>Write(path,JsonSerializer.Serialize(report,json));
    static void Write(string path,string text)
    {
        using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        output.Write(Encoding.UTF8.GetBytes(text));
    }
}
