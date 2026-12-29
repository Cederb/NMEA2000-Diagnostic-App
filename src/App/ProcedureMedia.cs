using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace Nmea.Diagnostics;

internal static class ProcedureMedia
{
    internal static ProcedurePlan Example()
    {
        var regions=InstrumentRegion.Example;
        return new(1,"Panel response to a supply drop",null,new("Bridge",0,30000,"pgn=127508"),[
            new("signal",12000,13000,"value",9.2,.1,"battery.voltage","V","Bridge",Note:"Supply drop"),
            new("visual",12000,13000,"value",9.2,.1,Region:regions[1],Note:"Panel digits"),
            new("visual",12000,13000,"value",1,0,Region:regions[2],Note:"Warning light on"),
            new("audio",12000,13500,"alarm",0,0,FrequencyHz:880,Note:"Audible warning"),
            new("signal",14500,15500,"value",12.6,.1,"battery.voltage","V","Bridge",Note:"Supply recovered"),
            new("visual",14500,15500,"value",12.6,.2,Region:regions[0],Note:"Voltage dial"),
            new("visual",14500,15500,"value",0,0,Region:regions[2],Note:"Warning light off"),
            new("audio",14500,15500,"silence",0,0,FrequencyHz:880,Note:"Warning stopped")]);
    }
    internal static void Validate(ProcedureCheck check)
    {
        if(check.StartMs<0||check.EndMs<=check.StartMs||check.EndMs-check.StartMs>(check.Kind=="visual"?30000:60000))
            throw new ArgumentException("Choose a positive interval up to 30 seconds for video or 60 for audio.");
        if(!double.IsFinite(check.Expected)||!double.IsFinite(check.Tolerance)||check.Tolerance<0||
            !double.IsFinite(check.Threshold)||check.Threshold is <.001 or >1||
            check.Signal!=""||check.Network!=""||check.Metric!=""||check.Unit!="")
            throw new ArgumentException("Check the measurement limits and leave bus selectors empty for media.");
        if(check.Kind=="visual")
        {
            if(check.Region==null||check.Rule!="value"||check.FrequencyHz!=null)
                throw new ArgumentException("Choose a camera calibration and a value target.");
            check.Region.Validate();
            if(check.Region.Kind=="lamp"&&(check.Expected is not (0 or 1)||check.Tolerance!=0))
                throw new ArgumentException("Use 1 for on or 0 for off and zero tolerance for a warning light.");
            if(check.Region.Kind is "brightness" or "display"&&check.Expected is <0 or >1)
                throw new ArgumentException("Use normalized brightness from 0 to 1.");
            return;
        }
        if(check.Kind!="audio"||check.Rule is not ("alarm" or "silence")||check.Region!=null||
            check.EndMs-check.StartMs<100||check.FrequencyHz is {} f&&(!double.IsFinite(f)||f is <30 or >7900))
            throw new ArgumentException("Check for a sound or silence over at least 100 ms. Optional frequency is 30–7900 Hz.");
    }

    // The caller supplies one authorized source. Never discover devices or
    // request a broader grant when a track is unavailable.
    internal static EquipmentVerdict Evaluate(IMediaSource? source,ProcedureCheck check,DateTime from,DateTime through,
        CancellationToken cancel=default,Func<bool>? allowed=null)
    {
        Validate(check);
        bool Access()
        {
            cancel.ThrowIfCancellationRequested();
            if(allowed?.Invoke()==false)throw new UnauthorizedAccessException("Media access ended.");
            return true;
        }
        Access();
        var kind=check.Kind=="visual"?MediaKind.Video:MediaKind.Audio;
        EquipmentVerdict Unknown(string reason,int count=0)=>new("Inconclusive",reason,null,null,null,count);
        try
        {
            var result=source?.Track(kind) switch{
                null=>Unknown(kind==MediaKind.Video?"No authorized camera samples.":"No authorized microphone samples."),
                {Incomplete:true}=>Unknown("The selected media track is incomplete."),
                _=>kind==MediaKind.Video?Picture(source!,check,from,through,cancel,Access):Sound(source!,check,from,through,cancel,Access)
            };
            Access();
            return result;
        }
        catch(Exception e)when(e is InvalidDataException or IOException or ObjectDisposedException or ArgumentException)
        {
            Access();
            return Unknown("Media unavailable. Check track coverage, timing, image size and calibration.");
        }
    }
    static EquipmentVerdict Picture(IMediaSource source,ProcedureCheck check,DateTime from,DateTime through,CancellationToken cancel,Func<bool> valid)
    {
        var scan=InstrumentReader.Scan(source,check.Region!,from,through,cancel,valid);
        int n=scan.Readings.Length;
        if(n==0||scan.Gaps>0||scan.Truncated)
            return new("Inconclusive","Incomplete camera coverage.",null,null,null,n);
        var readings=scan.Readings.Where(x=>x.Reliable&&x.Confidence>=.7&&x.Value.HasValue).ToArray();
        var hit=readings.FirstOrDefault(x=>Math.Abs(x.Value!.Value-check.Expected)<=check.Tolerance);
        if(hit==null&&readings.Length<n)
            return new("Inconclusive","Check calibration, contrast and camera angle.",null,null,null,n);
        var seen=hit??readings[^1];
        return new(hit==null?"Fail":"Pass",(hit==null?"Camera target not reached.":"Camera target reached.")+$" Confidence {seen.Confidence:P0}.",
            seen.Value,seen.Utc,seen.Sequence,n);
    }
    static EquipmentVerdict Sound(IMediaSource source,ProcedureCheck check,DateTime from,DateTime through,CancellationToken cancel,Func<bool> valid)
    {
        // Procedure windows end one tick before the first excluded instant.
        // Sound accepts whole 100 ms PCM blocks up to the exclusive boundary.
        var end=through.AddTicks(1);
        var scan=InstrumentReader.Sound(source,from,end,check.Threshold,check.FrequencyHz,cancel,valid);
        int n=scan.Blocks;
        if(n==0||scan.Gaps>0||scan.Truncated)
            return new("Inconclusive","Incomplete microphone coverage.",null,null,null,n);
        bool alarm=check.Rule=="alarm";
        var pulse=scan.Pulses.FirstOrDefault(p=>!p.Partial);
        if(pulse!=null)
            return new(alarm?"Pass":"Fail",$"Sound detected for {pulse.DurationMs} ms. Peak {pulse.Peak:P0}.",
                pulse.FrequencyHz,pulse.Utc,pulse.Sequence,n);
        if(scan.Pulses.Length>0||n*100<(end-from).TotalMilliseconds-1)
            return new("Inconclusive","Clipped or partial sound, or window cuts through a microphone block.",null,null,null,n);
        return new(alarm?"Fail":"Pass","No matching sound in complete microphone blocks.",null,null,null,n);
    }
}
