using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace Nmea.Diagnostics;

internal sealed record PanelRow(DateTime Utc,string Observed,string Quality,string Expected,string Error,string Note);
internal sealed record PanelResult(string Summary,PanelRow[] Rows,double? FirstDelayMs=null);

// A profile contains one local pixel calibration. Camera names, sample data,
// network identifiers and access permissions never enter the document.
internal static class PanelMeasurement
{
    static readonly JsonSerializerOptions format=new(){
        PropertyNamingPolicy=JsonNamingPolicy.CamelCase,AllowDuplicateProperties=false,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,MaxDepth=3,WriteIndented=true};
    internal static InstrumentRegion ReadProfile(string path)
    {
        using var file=File.OpenRead(path);
        if(file.Length>8192)throw new InvalidDataException("Choose a calibration file up to 8 KiB.");
        byte[] bytes=new byte[file.Length];file.ReadExactly(bytes);
        var region=JsonSerializer.Deserialize<InstrumentRegion>(Encoding.UTF8.GetString(bytes).TrimStart('\ufeff'),format)
            ??throw new InvalidDataException("Choose a panel calibration.");
        region.Validate();return region;
    }
    internal static void SaveProfile(string path,InstrumentRegion region)
    {
        region.Validate();var data=JsonSerializer.SerializeToUtf8Bytes(region,format);
        using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write);stream.Write(data);
    }
    internal static string Number(double? n)=>n.HasValue?(Math.Abs(n.Value)<.0005?"0":n.Value.ToString("0.###",CultureInfo.CurrentCulture)):"—";
    internal static string Display(InstrumentReading reading)=>reading.Text is {Length:>0} label?label:Number(reading.Value);
    internal static PanelResult Audio(AlarmScan scan)
    {
        var rows=scan.Pulses.Select(p=>new PanelRow(p.Utc,$"{Number(p.FrequencyHz)} Hz",p.Partial?"Partial":"Observed",
            $"{p.DurationMs} ms",$"{p.Peak:P1}",$"Audio block {p.Sequence}")).ToArray();
        return new($"{rows.Length} pulses · {scan.Blocks} blocks · peak {scan.Peak:P1} · repeat {Number(scan.RepeatMs)} ms"+
            $" · {scan.Gaps} gaps"+(scan.Truncated?" · partial":"")+" · 100 ms blocks",rows);
    }
    internal static PanelResult Compare(InstrumentScan scan,InstrumentRegion region,StudySlice? study,
        MarineValue? selected,double tolerance,CancellationToken cancel)
    {
        bool numeric=region.Kind is "digits" or "dial" or "ocr";
        bool comparing=numeric&&selected!=null;
        var pairs=new List<PanelRow>();
        var bus=new List<MarineValue>();
        int count=0,suspect=0;
        double? delay=null,largest=null;
        if(comparing&&study!=null&&selected is {} chosen)
        {
            // A short scan can start after a NAME claim. Resolve the same field on
            // the selected packet before accepting a different local epoch ID.
            var candidates=study.Frames.Where(f=>f.Packet.Network==chosen.Network)
                .SelectMany(f=>f.Values).Where(v=>v.Network==chosen.Network&&v.Metric==chosen.Metric&&v.Unit==chosen.Unit).ToList();
            var anchor=candidates.Where(v=>v.Sequence==chosen.Sequence&&v.Utc==chosen.Utc&&v.Protocol==chosen.Protocol&&
                v.Address==chosen.Address&&v.Instance==chosen.Instance&&v.Pgn==chosen.Pgn&&v.Spn==chosen.Spn&&v.Definition==chosen.Definition).Take(2).ToArray();
            string identity=anchor.Length==1?anchor[0].Id:chosen.Id;
            bus.AddRange(candidates.Where(v=>v.Id==identity));
        }
        bool incomplete=comparing&&(study==null||study.Truncated||study.Rejected>0||study.Gaps>0);
        bool timing=comparing&&!incomplete&&study!.Uncertain==0&&!scan.Truncated&&scan.Gaps==0;
        int index=-1;
        MarineValue? lastBus=null,step=null;
        InstrumentReading? previous=null;
        static bool Valid(MarineValue? b)=>b is {Value:double n,Stale:false,Tentative:false,Validity:FieldValidity.Valid}&&double.IsFinite(n);
        foreach(var m in scan.Readings)
        {
            cancel.ThrowIfCancellationRequested();
            string expected="—",error="—",note=m.Note;
            if(comparing&&!incomplete)
            {
                while(index+1<bus.Count&&bus[index+1].Utc<=m.Utc)
                {
                    var next=bus[++index];
                    if(!Valid(next))step=null;
                    // Accept one observed transition only when the image first
                    // agreed with a recent pre-change reading of this same signal.
                    else if(Valid(lastBus)&&Math.Abs(next.Value!.Value-lastBus!.Value!.Value)>2*tolerance)
                    {
                        bool aligned=previous is {Reliable:true,Value:double p}&&
                            previous.Utc<=next.Utc&&(next.Utc-previous.Utc).TotalMilliseconds<=250&&
                            (next.Utc-lastBus.Utc).TotalMilliseconds<=1000&&Math.Abs(p-lastBus.Value.Value)<=tolerance;
                        step=timing&&aligned?next:null;
                    }
                    else if(step!=null&&Math.Abs(next.Value!.Value-step.Value!.Value)>tolerance)step=null;
                    lastBus=next;
                }
                if(Valid(lastBus)&&(m.Utc-lastBus!.Utc).TotalMilliseconds<=1000)
                {
                    expected=$"{Number(lastBus.Value)} {lastBus.Unit} · #{lastBus.Sequence}";
                    if(m.Reliable&&m.Value is double reading&&double.IsFinite(reading))
                    {
                        double difference=reading-lastBus.Value!.Value;
                        if(Math.Abs(difference)<1e-12)difference=0;
                        error=Number(difference);count++;largest=Math.Max(largest??0,Math.Abs(difference));
                        if(Math.Abs(difference)>tolerance){suspect++;note="Outside tolerance · "+note;}
                        else if(step!=null&&(m.Utc-step.Utc).TotalMilliseconds<=2000&&Math.Abs(reading-step.Value!.Value)<=tolerance)
                        {
                            var ms=(m.Utc-step.Utc).TotalMilliseconds;
                            delay??=ms;
                            note=$"Reached target after {ms:F0} ms · packet #{step.Sequence}";
                            step=null;
                        }
                    }
                    else step=null;
                }
                else step=null;
            }
            pairs.Add(new PanelRow(m.Utc,Display(m),$"{(m.Reliable?"":"Check · ")}{m.Confidence:P0}",expected,error,note));
            previous=m;
        }
        string details=$"{scan.Reliable}/{pairs.Count} reliable · {scan.Gaps} gaps"+(scan.Truncated?" · partial":"");
        if(comparing)
            details+=incomplete?" · Packet coverage incomplete, comparison unavailable.":
                $" · {count} paired · {suspect} outside ±{Number(tolerance)} · max error {Number(largest)} {selected!.Unit}"+
                (delay.HasValue?$" · first response {delay:F0} ms":timing?" · no verified step":" · timing uncertain");
        else if(region.Kind=="display")details+=$" · still {scan.LongestStillMs} ms · {scan.BlankIntervals} blank · {scan.Restarts} possible restarts";
        else details+=$" · range {Number(scan.Minimum)} to {Number(scan.Maximum)}";
        return new(details,pairs.ToArray(),delay);
    }
}
