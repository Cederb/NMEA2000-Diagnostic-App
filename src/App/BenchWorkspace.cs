using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

internal sealed record BenchProgress(string? PlanId,string? ExecutionId,string State,string Output,int ElapsedMs,
    int DurationMs,int Submitted,int Confirmed,int Dropped,string? Fault,bool Approved);
internal sealed class BenchWorkspace
{
    internal BenchPlan? Plan {get;private set;}
    internal BenchTrace? Trace {get;private set;}
    internal int Revision {get;private set;}
    internal string? Execution {get;private set;}
    string state="Empty",output="virtual";
    readonly Stopwatch clock=new();
    readonly Dictionary<(int,int,string),BenchCheck> visual=[];
    BenchStation? station;
    long expiry,keepAlive;
    bool remote;
    CancellationTokenSource? halt;
    Task? worker;
    volatile string? fault;
    volatile bool stopped;
    volatile int submitted,confirmed,dropped;
    BenchCheck[] hardwareChecks=[];
    MarinePacket[] hardwareTrace=[];
    internal bool Running=>Status().State is "Running" or "Stopping";
    internal bool Physical=>output=="physical";
    internal bool CanDelegate {get;set;}
    internal void Prepare(BenchSpec spec,BenchRecording? recording,CancellationToken cancel)
    {
        if(Running)throw new InvalidOperationException("Stop the current test first.");
        var plan=BenchPlan.Compile(spec,recording,cancel);
        cancel.ThrowIfCancellationRequested();
        Reset();Plan=plan;state="Prepared";Revision++;
    }
    internal void Reset()
    {
        Stop();
        if(worker is {IsCompleted:false})return;
        Plan=null;Trace=null;Execution=null;state="Empty";output="virtual";worker=null;
        visual.Clear();clock.Reset();fault=null;submitted=confirmed=dropped=0;
        halt?.Dispose();halt=null;hardwareTrace=[];hardwareChecks=[];Revision++;
    }
    internal BenchPlan Require(string? id)=>Plan!=null && Plan.Id==id?Plan:
        throw new InvalidOperationException("Plan changed. Prepare a scenario or check bench_status.");
    internal BenchTrace Preview(string? id,CancellationToken cancel)
    {
        var plan=Require(id);
        if(Trace!=null)return Trace;
        var trace=BenchTrace.Simulate(plan,cancel);
        cancel.ThrowIfCancellationRequested();
        Trace=trace;state="Previewed";Revision++;
        return trace;
    }
    internal void Approve(BenchStation fixture,string id,bool forAgent)
    {
        var plan=Require(id);
        if(forAgent && !CanDelegate)throw new InvalidOperationException("Share with a controlling client first.");
        if(Trace==null || Execution!=null || plan.Spec.Channels is {Length:>0} || plan.Spec.Mode=="signals" ||
            plan.Spec.Target!="panel" && plan.Spec.Mode!="discovery" ||
            plan.Spec.GatewayOffset!=0 || Trace.PeakPercent>20 ||
            plan.Messages.Any(m=>m.Rpm>8000))
            throw new InvalidOperationException("Preview a bounded panel or discovery test first.");
        station=fixture;expiry=Environment.TickCount64+30000;remote=forAgent;Revision++;
    }
    internal void Revoke()
    {
        station=null;expiry=0;
        if(remote && worker is {IsCompleted:false})Stop();
    }
    internal BenchProgress Start(string? id,string key,bool paced,bool physical,bool agent,CancellationToken cancel)
    {
        var plan=Require(id);
        if(Execution!=null)
        {
            if(Execution==key && physical==Physical)return Status();
            throw new InvalidOperationException("One execution per plan. Prepare another plan to repeat.");
        }
        if(Trace==null)throw new InvalidOperationException("Preview the plan before running.");
        if(physical && (!Approved || agent!=remote))
            throw new InvalidOperationException("A qualified fixture and one matching local approval are required.");
        cancel.ThrowIfCancellationRequested();
        var binding=station;
        station=null;Execution=key;output=physical?"physical":"virtual";
        state=physical||paced?"Running":"Completed";Revision++;
        if(physical)
        {
            if(binding==null)throw new InvalidOperationException("No fixture.");
            keepAlive=Environment.TickCount64;stopped=false;
            halt=new();
            var token=halt.Token;
            worker=Task.Run(()=>Drive(plan,binding,token));
        }
        else if(paced)clock.Restart();
        return Status();
    }
    void Drive(BenchPlan plan,BenchStation binding,CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            using var link=binding.Open();
            var run=new BenchScheduler(plan,binding,link);
            try
            {
                token.ThrowIfCancellationRequested();
                run.Begin();clock.Restart();
                while(true)
                {
                    if(remote&&Environment.TickCount64-Interlocked.Read(ref keepAlive)>4000)
                        throw new IOException("Agent lease expired.");
                    bool complete=run.Tick((int)clock.ElapsedMilliseconds,token);
                    submitted=run.Submitted;confirmed=run.Confirmed;dropped=run.Dropped;
                    if(complete)break;
                    Thread.Sleep(1);
                }
            }
            finally
            {
                clock.Stop();
                bool idle=link.AbortAndVerifyIdle();
                hardwareChecks=run.Checks;hardwareTrace=run.Evidence;
                if(!idle)throw new IOException("Stop unverified.");
            }
        }
        catch(OperationCanceledException){stopped=true;}
        catch(Exception){fault="Bench fault or idle state unverified. Isolate the fixture and inspect the monitor.";}
    }
    bool Approved=>station!=null && Environment.TickCount64<expiry;
    internal BenchProgress Status(bool renew=false)
    {
        if(renew && remote)Interlocked.Exchange(ref keepAlive,Environment.TickCount64);
        int total=Plan==null?0:Plan.DurationMs+500;
        int ms=(int)Math.Min(total,clock.ElapsedMilliseconds);
        if(state is "Running" or "Stopping")
        {
            if(Physical && worker?.IsCompleted==true)
            {state=fault!=null?"Faulted":stopped||state=="Stopping"?"Stopped":"Completed";Revision++;}
            else if(!Physical && ms>=total){clock.Stop();state="Completed";Revision++;}
        }
        if(state=="Completed")ms=total;
        int samples=!Physical && Execution!=null && Trace!=null?
            Trace.Tape.Count(p=>p.Network==BenchTrace.Bus && (p.CanId&255)==200 &&
                (p.Utc-BenchTrace.Epoch).TotalMilliseconds<=ms):0;
        return new(Plan?.Id,Execution,state,output,ms,total,Physical?submitted:samples,
            Physical?confirmed:0,dropped,fault,Approved);
    }
    internal object[] CurrentReadings(BenchProgress now)
    {
        if(Plan==null||Execution==null||now.ElapsedMs<500)return [];
        int at=now.ElapsedMs-500;
        var samples=Plan.Messages.Where(m=>m.Ms<=at && at-m.Ms<=(m.Pgn==127488?600:1000))
            .GroupBy(m=>m.Instance);
        var engines=samples.Select(g=>
        {
            var speed=g.LastOrDefault(m=>m.Pgn==127488);
            var dyn=g.LastOrDefault(m=>m.Pgn==127489);
            double? Number(int index,double scale,int invalid=65533)
            {
                if(dyn==null)return null;
                int raw=BenchMessage.Read(dyn.Payload,index);
                return raw>=invalid?null:raw*scale;
            }
            return (object)new{instance=g.Key,rpm=speed?.Rpm,rpmMs=speed?.Ms,dynamicMs=dyn?.Ms,
                oilKpa=Number(1,.1),coolantC=Number(5,.01)-273.15,volts=Number(7,.01,32765),
                lowOil=dyn==null?(bool?)null:(dyn.Payload[20]&4)!=0,hot=dyn==null?(bool?)null:(dyn.Payload[20]&2)!=0};
        }).ToArray();
        if(Plan.Spec.Channels is not {Length:>0} fields)return engines;
        var step=Plan.Spec.Steps.FirstOrDefault(s=>{if(at<s.Seconds*1000)return true;at-=s.Seconds*1000;return false;});
        if(step==null||step.Gap)return engines;
        int ms=now.ElapsedMs-500;
        var channels=fields.Select(f=>(object)new{signal=f.Name,f.Unit,f.Format,f.Id,
            value=step.Unavailable||f.Wave=="recorded"?(double?)null:f.Value(ms-ms%f.PeriodMs,Plan.DurationMs),f.Wave});
        return [..engines,..channels];
    }
    internal void Stop()
    {
        station=null;
        if(state is not ("Running" or "Stopping"))return;
        if(Physical){halt?.Cancel();state="Stopping";}
        else {clock.Stop();state="Stopped";}
        Revision++;
    }
    internal BenchCheck[] Results()
    {
        var now=Status();
        if(Trace==null||Execution==null)return [];
        if(Physical && now.State!="Completed")return [];
        if(Physical && Plan!.Spec.Mode=="discovery")return hardwareChecks;
        return Trace.Checks.Where(c=>c.EndMs<=now.ElapsedMs).Select(c=>
        {
            if(visual.TryGetValue((c.Step,c.Instance,c.Check),out var observation))return observation;
            if(Physical)return c with {SourcePacket=null,TargetPacket=null,
                Outcome=dropped==0&&c.Expected!=null?"Awaiting visual check":"Inconclusive"};
            return c;
        }).ToArray();
    }
    internal void Observe(int step,int instance,double rpm,string check="Engine speed")
    {
        if(!double.IsFinite(rpm)||Status().State!="Completed")
            throw new ArgumentException("Enter a finite reading for a completed step.");
        var row=Results().Single(c=>c.Step==step&&c.Instance==instance&&c.Check==check);
        if(row.Expected==null || row.Outcome!="Awaiting visual check")
            throw new InvalidOperationException("Select an unchecked panel reading.");
        double error=Math.Abs(row.Expected.Value-rpm);
        double tolerance=row.Network==null?Plan!.Spec.Tolerance:Plan!.Spec.Channels!.Single(c=>c.Name==check).Tolerance;
        if(row.Unit=="°")error=Math.Abs(Math.IEEERemainder(error,360));
        visual[(step,instance,check)]=row with {Observed=rpm,MaxError=error,ObservedUtc=DateTime.UtcNow,Samples=1,
            Channel=Physical?"Operator · panel":"Operator · rehearsal",Outcome=error<=tolerance?"Pass":"Fail"};
        Revision++;
    }
    internal MarinePacket[] Tape()
    {
        if(Status().State!="Completed")throw new InvalidOperationException("Complete the test before opening evidence.");
        return Physical?hardwareTrace:Trace!.Tape;
    }
}
