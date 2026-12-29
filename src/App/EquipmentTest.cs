using System;
using System.Collections.Generic;
using System.Linq;

namespace Nmea.Diagnostics;

internal sealed record EquipmentVerdict(string Outcome,string Reason,double? Observed,DateTime? ObservedUtc,long? Sequence,int Samples);

// One metric and one source per expectation. A successful value check means
// the target was reached by its deadline, not that it was held for the dwell.
internal static partial class EquipmentTest
{
    internal static readonly string[] Rules=["value","alarm","clear","silence","manual"];
    internal static EquipmentVerdict Evaluate(IEnumerable<MarineValue> samples,DateTime fromUtc,DateTime throughUtc,
        string rule,double expected,double tolerance,bool covered,bool gap)
    {
        if(fromUtc.Kind!=DateTimeKind.Utc||throughUtc.Kind!=DateTimeKind.Utc||fromUtc>throughUtc||
           !Rules.Contains(rule)||!double.IsFinite(expected)||!double.IsFinite(tolerance)||tolerance<0)
            throw new ArgumentException("Choose a valid rule, UTC window and nonnegative tolerance.");
        if(rule=="manual")return new("Pending","Record a visual observation.",null,null,null,0);
        var window=samples.Where(s=>s.Utc>=fromUtc&&s.Utc<=throughUtc).OrderBy(s=>s.Utc).ThenBy(s=>s.Sequence).ToArray();
        EquipmentVerdict Result(string outcome,string reason,MarineValue? v=null)=>
            new(outcome,reason,v?.Value is double x&&double.IsFinite(x)?x:null,v?.Utc,v?.Sequence,window.Length);
        if(gap)return Result("Inconclusive","Input loss or invalid packet in the check window.");
        if(!covered)return Result("Inconclusive","Evidence does not cover the full check window.");
        if(window.Select(s=>(s.Network,s.Id,s.Metric,s.Unit)).Distinct().Skip(1).Any())
            return Result("Inconclusive","More than one signal or unit. Select a single response.");
        if(rule=="silence")
            return window.Length==0?Result("Pass","No response updates during the monitored interval."):
                Result("Fail","Received a response during the quiet interval.",window[0]);
        if(window.Length==0)return Result("Inconclusive","No response sample before the deadline.");
        bool Valid(MarineValue s)=>s.Validity==FieldValidity.Valid&&!s.Stale&&!s.Tentative&&
            (rule!="value"||s.Value is double x&&double.IsFinite(x));
        bool Matches(MarineValue s)
        {
            if(rule!="value")return (s.Alarm||s.LimitAlert)==(rule=="alarm");
            double error=s.Value!.Value-expected;
            if(s.Unit=="°"&&s.Metric is "navigation.heading" or "navigation.magneticHeading" or "navigation.cog" or "wind.angle")
                error=Math.IEEERemainder(error,360d);
            return Math.Abs(error)<=tolerance;
        }
        var valid=window.Where(Valid).ToArray();
        if(valid.FirstOrDefault(Matches) is {} match)
            return Result("Pass",rule switch{"alarm"=>"Alarm active.","clear"=>"Alarm clear.",_=>"Target reached."},match);
        if(valid.Length!=window.Length)return Result("Inconclusive","Stale, tentative or invalid reading in the check window.");
        return Result("Fail",rule switch{"alarm"=>"No alarm observed.","clear"=>"Alarm remained active.",_=>"Target not reached by deadline."},valid[^1]);
    }
}
