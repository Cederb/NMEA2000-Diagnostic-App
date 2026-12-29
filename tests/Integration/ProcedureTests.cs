using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class ProcedureTests
{
    static DateTime At(int ms)=>BenchTrace.Epoch.AddMilliseconds(ms);
    static void Reject(Action action)
    {
        try{action();}catch(Exception e)when(e is InvalidOperationException or ArgumentException or IOException or
            InvalidDataException or FormatException or JsonException or OperationCanceledException){return;}
        throw new Exception("Procedure unexpectedly accepted.");
    }
    internal static void Run()
    {
        string root=Directory.CreateDirectory(Path.Combine(Runner.OutputDirectory,"procedures")).FullName;
        for(int i=0;i<EquipmentTest.Presets.Length;i++)
        {
            string file=Path.Combine(root,$"procedure{i}.json");
            var preset=Procedures.Preset(i);
            Procedures.Save(file,preset);
            Reject(()=>Procedures.Save(file,preset));
            var loaded=Procedures.Load(file);
            var trace=Procedures.Prepare(loaded);
            Check(Procedures.Prepare(preset).Id==trace.Id&&trace.Tape.Length>0,"Trace fingerprint or stimulus lost.");
            var report=Procedures.Simulate(trace);
            Check(report.Simulated&&report.Results.Length==loaded.Checks.Length,"Simulation omitted checks.");
            foreach(var r in report.Results)
                Check(r.Verdict.Outcome=="Pass",$"{r.Check.Metric} {r.Check.Expected} {r.Check.Unit} · {r.Verdict.Outcome} {r.Verdict.Reason}");
            Check(report.Outcome=="Pass","Pass aggregate");
            file=Path.Combine(root,$"result{i}.json");
            Procedures.Export(file,report);
            Reject(()=>Procedures.Export(file,report));
            Check(File.ReadAllText(file).Contains(report.Id),"Missing result binding.");
        }
        var ramp=new EquipmentPlan(1,[new("Engine rpm",2,0,2000,"value",2000,25,200)]);
        var plan=Procedures.From(ramp,"Early deadline");
        Check(Procedures.Simulate(Procedures.Prepare(plan)).Outcome=="Fail","Late target passed.");
        Reject(()=>Procedures.Prepare(plan,null,new CancellationToken(true)));
        Reject(()=>Procedures.Parse(Procedures.Serialize(plan).Replace("\"version\": 1","\"version\": 1,\"unknownGrant\":true")));
        Reject(()=>Procedures.Prepare(plan with {Checks=[]}));
        Reject(()=>Procedures.Prepare(plan with {Replay=new("Bridge",0,1000)}));
        Reject(()=>Procedures.Prepare(plan with {Checks=[plan.Checks[0] with {EndMs=3000}]}));
        Responses(plan);
        Replay();
    }
    static void Responses(ProcedurePlan original)
    {
        MarinePacket Line(int n,int when,string heading="15.0")
        {
            string body="IIHDT,"+heading+",T";
            return new("Compass","nmea0183",n,At(when),Encoding.ASCII.GetBytes("$"+body+"*"+SentenceDecoder.Checksum(body)));
        }
        var signal=new ProcedureCheck("signal",100,500,"value",15,.1,"navigation.heading","°","Compass");
        var plan=original with{Checks=[signal]};
        var t=Procedures.Prepare(plan);
        var rows=new[]{Line(1,99,"19.0"),Line(2,100),Line(3,500,"16.0")};
        var report=Procedures.Observe(t,rows,At(0),At(500));
        Check(!report.Simulated&&report.Outcome=="Pass"&&report.Results[0].Verdict.Sequence==2,"Independent response or inclusive start lost.");
        Check(Procedures.Observe(t,rows,At(0),At(499)).Outcome=="Inconclusive","Truncated observation");
        Check(Procedures.Observe(t,rows,At(0),At(500),visible:_=>false).Outcome=="Inconclusive","Unshared response leaked.");
        Check(Procedures.Observe(t,[rows[0],Line(3,100)],At(0),At(500)).Outcome=="Inconclusive","Dropped sequence.");
        Check(Procedures.Observe(t,[rows[1] with {ClockNote="clock reset"}],At(0),At(500)).Outcome=="Inconclusive","Uncertain clock.");
        Check(Procedures.Observe(t,[rows[1],rows[2] with {Utc=At(300),Gap="lost",Data=[]}],At(0),At(500)).Outcome=="Inconclusive","Capture gap.");
        var late=Procedures.Prepare(plan with {Checks=[signal with {Expected=16}]});
        Check(Procedures.Observe(late,rows,At(0),At(500)).Outcome=="Fail","Exclusive deadline.");
        var quiet=Procedures.Prepare(plan with {Checks=[signal with {Rule="silence"}]});
        Check(Procedures.Observe(quiet,[Line(1,0),Line(2,500)],At(0),At(500)).Outcome=="Pass","Known quiet period.");
        Check(Procedures.Observe(quiet,[Line(1,0)],At(0),At(500)).Outcome=="Inconclusive","Lost lane mistaken for silence.");
        Check(Procedures.Observe(quiet,[Line(1,0),Line(2,50) with {Gap="lost",Data=[]},Line(3,500)],At(0),At(500))
            .Outcome=="Inconclusive","Silence inferred from a signal preceding a capture gap.");
    }
    static void Replay()
    {
        var fixture=VesselFaultExample.Build(true);
        var clip=ProcedureMedia.Example();
        var run=Procedures.Prepare(clip,fixture);
        var preview=Procedures.Simulate(run);
        Check(preview.Outcome=="Inconclusive"&&preview.Results.Where(r=>r.Check.Kind=="signal").All(r=>r.Verdict.Outcome=="Pass"),
            "A media check needs independently observed media.");
        var checkedRun=Procedures.Observe(run,fixture,VesselFaultExample.Start,VesselFaultExample.Start.AddSeconds(30),media:(c,from,through)=>{
            Check(from==VesselFaultExample.Start.AddMilliseconds(c.StartMs)&&through.AddTicks(1)==VesselFaultExample.Start.AddMilliseconds(c.EndMs),
                "Media callback window");
            return new("Pass","Synthetic",c.Expected,from,1,1);
        });
        Check(checkedRun.Outcome=="Pass","Independent media combination");
        long sequence=run.Tape[0].Sequence;
        var replay=new ProcedureReplay("Bridge",0,2000,"pgn=127508",45,2,[new(sequence,1,"9803")]);
        var plan=clip with {Replay=replay,Checks=[new("signal",0,300,"value",9.2,.1,"battery.voltage","V")]};
        var trace=Procedures.Prepare(plan,fixture);
        Check(trace.Tape.Length==16&&trace.Skipped>0&&trace.DurationMs==1000&&(trace.Tape[0].CanId&255)==45&&
            trace.Tape[0].Data[1]==152&&run.Tape[0].Data[1]!=152&&Procedures.Simulate(trace).Outcome=="Pass","Filtered, patched or accelerated tape");
        Reject(()=>Procedures.Prepare(plan with {Replay=replay with {Patches=[new(sequence,7,"0000")]}},fixture));
        Reject(()=>Procedures.Prepare(plan with {Replay=replay with {Patches=[new(long.MaxValue,0,"00")]}},fixture));
        var target=new InputOptions("Procedure","nmea2000","Waveshare","COM38",0,2000000);
        var output=Procedures.BuildOutput(trace,target);
        Check(output.Skipped==trace.Skipped,"Review discarded replay exclusions.");
        Check(output.Steps.Count==trace.Tape.Length&&output.Steps[0].AtMs==200&&output.Steps[^1].AtMs==950,
            "Initial silence or replay schedule lost.");
        Reject(()=>new OutputApproval(output,output.Endpoint,false));
        Reject(()=>new OutputApproval(output,"wrong",true));
        var approval=new OutputApproval(output,output.Endpoint,true);
        Check(approval.Take()==output,"Wrong schedule approved");
        Reject(()=>approval.Take());
        trace.Tape[0].Data[1]=0;
        Reject(()=>Procedures.BuildOutput(trace,target));
        Check(output.Steps[0].Packet.Data[1]==152,"Mutable source changed reviewed bytes.");
    }
}
