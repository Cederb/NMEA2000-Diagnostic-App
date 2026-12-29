using System;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace Nmea.Diagnostics;

internal sealed partial class AgentSession
{
    internal BenchWorkspace Bench {get;set;}=new();
    BenchRecording? recording;
    BenchRecording? Recording(CancellationToken token)=>recording??=Replay?.EngineTracks(token);
    static object Outcomes(BenchCheck[] checks)
    {
        int passed=checks.Count(c=>c.Outcome=="Pass"),failed=checks.Count(c=>c.Outcome=="Fail");
        return new{total=checks.Length,passed,failed,pending=checks.Length-passed-failed};
    }
    AgentReply BenchCommand(AgentCall call,CancellationToken cancel)
    {
        if(desktop && !control && call.Name!="bench_capabilities")return Denied();
        if(!Private && Bench.Plan?.Recorded.Count>0 && call.Name is not ("bench_stop" or "bench_capabilities" or "bench_prepare"))return Denied();
        string? planId=call.Get("planId"),key=call.Get("executionId");
        try
        {
            switch(call.Name)
            {
                case "bench_capabilities":
                    var tracks=control?Recording(cancel)?.Tracks:[];
                    return Result(new{canPrepare=control,physical=desktop&&control&&BenchStation.Qualified.Length>0,
                        reason=!control?"This desktop share is read-only.":!desktop?"Offline sessions are virtual only.":BenchStation.Qualified.Length==0?BenchStation.Hold:
                            "Local approval required for each execution.",
                        modes=new[]{"signals","synthetic","recorded","hybrid","discovery"},engines=new[]{"port","starboard","both"},
                        presets=BenchChannels.Presets,virtualFormats=new[]{"n2k","j1939","can11","can29"},maxFields=32,
                        targets=new[]{"gateway","panel"},maxSeconds=180,maxSteps=24,maxRpm=8000,
                        tracks=tracks?.Select(t=>new{track=t.Number,t.Instance,samples=t.Samples.Length,
                            firstMs=t.Samples[0].Ms,lastMs=t.Samples[^1].Ms,network=Network(t.Network),
                            address=Private?(int?)t.Address:null}),next=control?"Use runId with bench_prepare, bench_preview and bench_run.":"Read-only sharing. Use a separate offline session for virtual tests."});
                case "bench_prepare":
                    var spec=call.Arguments.Deserialize<BenchSpec>(AgentReply.Json)!;
                    if(call.Get("preset") is string preset)
                    {
                        if(spec.Channels!=null)throw new ArgumentException("Choose a preset or custom channels, not both.");
                        spec=spec with{Channels=BenchChannels.Preset(Array.IndexOf(BenchChannels.Presets,preset))};
                    }
                    if(!Private && spec.Channels?.Any(c=>c.Wave=="recorded")==true)return Denied();
                    Bench.Prepare(spec,spec.UsesRecording?Recording(cancel):null,cancel);
                    return Result(new{planId=Bench.Plan!.Id,version=1,seconds=Bench.Plan.DurationMs/1000,spec});
                case "bench_preview":
                    var plan=Bench.Require(planId);
                    var trace=Bench.Preview(planId,cancel);
                    return Result(new{planId,plan.Spec,durationMs=plan.DurationMs+500,trace.OutputFrames,trace.PeerFrames,
                        trace.AveragePercent,trace.PeakPercent,trace.Pgns,plan.Excluded,plan.Incomplete,
                        messages=plan.Messages.GroupBy(m=>m.Pgn).Select(g=>new{pgn=g.Key,reports=g.Count(),frames=g.Sum(m=>m.Frames)}),
                        checkCount=trace.Checks.Length,summary=Outcomes(trace.Checks),checksTruncated=trace.Checks.Length>64,checks=trace.Checks.Take(64),
                        scope="Virtual field checks validate encoding only. Inspect recorded packets separately. Panel readings require visual confirmation."});
                case "bench_status":
                    var now=Bench.Status(true);
                    var current=Bench.CurrentReadings(now);
                    return Result(new{now.PlanId,now.ExecutionId,now.State,now.Output,now.ElapsedMs,now.DurationMs,
                        now.Submitted,now.Confirmed,now.Dropped,now.Fault,now.Approved,
                        remainingMs=now.DurationMs-now.ElapsedMs,requested=current});
                case "bench_run":
                    bool hardware=call.Get("output")=="physical";
                    if(hardware&&(!desktop||BenchStation.Qualified.Length==0))return Denied();
                    return Result(Bench.Start(planId,key!,call.Flag("paced"),hardware,true,cancel));
                case "bench_stop":
                case "bench_results":
                    Bench.Require(planId);
                    if(Bench.Execution!=key)throw new InvalidOperationException("Check the execution identifier.");
                    if(call.Name=="bench_stop"){Bench.Stop();return Result(Bench.Status());}
                    // Preserve the ordinary result paging contract, including the final cursor.
                    var all=Bench.Results();
                    var checks=call.Flag("failedOnly")?all.Where(row=>row.Outcome=="Fail").ToArray():all;
                    int offset=call.Int("offset"),limit=call.Int("limit",12);
                    return Result(new{planId,executionId=key,progress=Bench.Status(),offset,summary=Outcomes(all),matched=checks.Length,
                        returned=Math.Clamp(checks.Length-offset,0,limit),hasMore=offset+limit<checks.Length,
                        nextOffset=offset+limit<checks.Length?(int?)(offset+limit):null,
                        items=checks.Skip(offset).Take(limit),packetScope=Bench.Physical?"Independent monitor":
                            "Virtual trace. Offline clients can open source bench, seek and inspect marine_packet."});
                default:return Denied();
            }
        }
        catch(Exception ex) when(ex is ArgumentException or InvalidOperationException)
        {return AgentReply.Error("bench_state",ex.Message);}
    }
}
