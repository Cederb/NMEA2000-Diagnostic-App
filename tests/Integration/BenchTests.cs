using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Windows.Forms;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class BenchTests
{
    static void Reject(Action action)
    {
        try{action();}catch(Exception e) when(e is IOException or ArgumentException or InvalidOperationException or OperationCanceledException){return;}
        throw new Exception("Expected rejection");
    }
    internal static void Run()
    {
        Scenario();Channels();Hardware();Agent();Screen(false);Screen(true);Inspect();
    }
    static void Scenario()
    {
        var spec=BenchSpec.Example();
        var plan=BenchPlan.Compile(spec);
        var trace=BenchTrace.Simulate(plan,default);
        Check(trace.Checks.Length==6 && trace.Checks.All(x=>x.Outcome=="Pass"),"Six RPM checks");
        Check(trace.PeakPercent>trace.AveragePercent && trace.Pgns.Contains(126996),"Traffic preview");
        var first=plan.Messages[0];var dynamic=plan.Messages[1];
        Check(Convert.ToHexString(first.Payload)=="00800CE80300FFFF","Independent rapid vector");
        Check(BenchMessage.Read(dynamic.Payload,5)==35515&&BenchMessage.Read(dynamic.Payload,7)==1380,"Temperature and voltage");
        var recording=BenchRecording.Read(trace.Tape);
        Check(recording.Tracks.Length==1 && recording.Tracks[0].Samples.Length==360 && recording.Incomplete==0,"Transport round trip");
        var run=new MarineRun();var replay=new FleetReplay(trace.Tape);
        replay.Advance(run,replay.Start.AddSeconds(17));
        Check(run.Signals.Any(v=>v.Metric=="engine.rpm"&&v.Value==3000&&v.Network==BenchTrace.Bus)&&
            run.Signals.Any(v=>v.Metric=="engine.rpm"&&v.Value==3000&&v.Network==BenchTrace.Bridge)&&
            run.Signals.Any(v=>v.Metric=="engine.lowOilPressure"&&v.Alarm),"Live decoder and virtual gateway");
        var demo=MarineExample.Create();
        var tracks=BenchRecording.Read(demo);
        Check(tracks.Tracks.Length==2,"Filter non-engine traffic");
        var hybrid=BenchPlan.Compile(new([new(5,1500)],"hybrid","starboard",1,16),tracks);
        Check(hybrid.Messages.Length==20 && hybrid.Messages.All(m=>m.Payload[0]==1) &&
            hybrid.Messages.Where(m=>m.Pgn==127488).All(m=>m.Rpm==1500) &&
            hybrid.Messages.Where(m=>m.Pgn==127489).All(m=>m.Payload[20]==6&&m.Evidence.Length==4),"Hybrid override preserved warnings");
        Check(tracks.Tracks[0].Samples[0].Bytes[0]==0,"Recording changed");
        long remove=tracks.Tracks[0].Samples.First(s=>s.Pgn==127489).Frames[2];
        var broken=BenchRecording.Read(demo.Where(p=>p.Network!="Backbone"||p.Sequence!=remove));
        Check(broken.Incomplete>0 && broken.Tracks[0].Samples.Length==tracks.Tracks[0].Samples.Length-1,"Partial report discarded");
        var twin=BenchPlan.Compile(new([new(2,0,2000,SecondRpm:700),new(2,Gap:true),new(2,Unavailable:true),new(2,800)],
            Engine:"both",GatewayOffset:-200));
        Check(twin.Messages[0].Rpm==0&&twin.Messages.Where(m=>m.Pgn==127488&&m.Instance==0&&m.Step==0).Last().Rpm==2000&&
            twin.Messages.Where(m=>m.Step==0&&m.Instance==1&&m.Pgn==127488).All(m=>m.Rpm==700),"Twin ramp");
        var trial=BenchTrace.Simulate(twin,default);
        Check(trial.Checks.Count(x=>x.Outcome=="Fail")==4 && trial.Checks.Count(x=>x.Outcome=="Inconclusive")==4,"Dropout and unavailable");
        var discover=BenchTrace.Simulate(BenchPlan.Compile(new([new(5)],"discovery")),default);
        Check(discover.Checks.Length==3&&discover.Checks.All(x=>x.Outcome=="Pass")&&!discover.Pgns.Contains(127488),"Discovery");
        Reject(()=>BenchPlan.Compile(new([new(1,-1)])));
        Reject(()=>BenchPlan.Compile(new([new(1,EndRpm:5)])));
        Reject(()=>BenchPlan.Compile(new([new(1,3,Gap:true)])));
        Reject(()=>BenchPlan.Compile(new([new(1)],"recorded"),null));
        Reject(()=>BenchPlan.Compile(new([new(1)],"recorded",Start:100),tracks));
        Reject(()=>BenchPlan.Compile(spec,null,new(true)));
        var work=new BenchWorkspace();work.Prepare(spec with{Target="panel"},null,default);
        string id=work.Plan!.Id;
        Reject(()=>work.Start(id,"x",false,false,false,default));
        work.Preview(id,default);work.Start(id,"x",false,false,false,default);
        Check(work.Results().All(x=>x.Outcome=="Awaiting visual check"),"Unobserved panel");
        work.Observe(1,0,805);work.Observe(2,0,1200);
        Check(work.Results()[0].Outcome=="Pass"&&work.Results()[1].Outcome=="Fail","Manual comparison");
        Reject(()=>work.Observe(1,0,800));
    }

    static void Channels()
    {
        BenchTrace Trial(BenchChannel[] fields)=>BenchTrace.Simulate(BenchPlan.Compile(new([new(5)],"signals",Channels:fields)),default);
        var nav=Trial(BenchChannels.Preset(0));
        var run=new MarineRun();var replay=new FleetReplay(nav.Tape);
        replay.Advance(run,replay.End);
        Check(nav.Checks.All(c=>c.Outcome=="Pass") && nav.Checks.Length==10,"Autopilot input checks");
        foreach(string metric in new[]{"navigation.heading","navigation.cog","navigation.sog","navigation.latitude","navigation.longitude","wind.angle","wind.speed"})
            Check(run.Signals.Any(v=>v.Metric==metric&&v.Value!=null),"Missing "+metric);
        Check(!nav.Pgns.Contains(127488)&&!nav.Pgns.Contains(127237),"Unexpected engine or command data");
        Check(nav.Tape.Count(p=>Header.Decode(p.CanId!.Value,true)!.Pgn==129026)==20,"COG cadence");
        var first=nav.Tape.First(p=>Header.Decode(p.CanId!.Value,true)!.Pgn==127250);
        Check(Math.Abs(BenchMessage.Read(first.Data,1)*BenchChannels.Degrees-350)<.01,"Heading scale");
        var bearing=BenchChannels.Preset(0)[0];
        Check(bearing.Value(2400,5000)<10,"Bearing did not wrap north");
        var raw=new BenchChannel("Pressure","can11",256,0,16,-12.5,null,"bar",.1,Signed:true,BigEndian:true);
        var rawTest=Trial([raw,new("State","can11",256,16,4,3)]);
        Check(rawTest.Tape.Length==50&&!rawTest.Tape[0].Extended&&Convert.ToHexString(rawTest.Tape[0].Data)=="FF83F3FFFFFFFFFF","Raw packing");
        var original=BenchRecording.Read(rawTest.Tape);
        var overlay=BenchPlan.Compile(new([new(5)],"signals",Channels:[raw with{Wave="recorded"},new("Override","can11",256,16,4,7)]),original);
        var replaced=BenchTrace.Simulate(overlay,default);
        Check(replaced.Tape.Length==50&&replaced.Tape[2].Data[2]==0xf7&&rawTest.Tape[2].Data[2]==0xf3
            &&replaced.Checks[0].Observed==-12.5,"Recorded field + independent edit");
        var longTest=Trial([new("Late byte","n2k",130821,1760,8,42,Length:223,PeriodMs:1000)]);
        Check(longTest.Tape.Count(p=>Header.Decode(p.CanId!.Value,true)!.Pgn==130821)==160,"Custom fast packet");
        var j=Trial(BenchChannels.Preset(6));var engine=new MarineRun();var cursor=new FleetReplay(j.Tape);
        cursor.Advance(engine,cursor.End);
        Check(engine.Signals.Any(v=>v.Metric=="engine.rpm"&&v.Value==2300),"Virtual J1939 engine");
        foreach(int i in new[]{3,4,5,7})Check(Trial(BenchChannels.Preset(i)).Checks.All(c=>c.Outcome=="Pass"),"Preset "+i);
        Reject(()=>Trial([raw,raw with{Name="Overlap"}]));
        Reject(()=>Trial([raw with{Id=2048}]));
        Reject(()=>Trial([raw with{From=-99999}]));
        Reject(()=>Trial([raw with{Length=9}]));
        Reject(()=>Trial([raw with{Scale=0}]));
        var w=new BenchWorkspace();w.Prepare(new([new(2)],"signals",Target:"panel",Channels:[raw]),null,default);
        w.Preview(w.Plan!.Id,default);
        Reject(()=>w.Approve(new("unqualified",202,90,1,()=>new Wire()),w.Plan.Id,false));
    }
    sealed class Wire : IBenchLink
    {
        public bool Healthy {get;set;}=true;
        public bool Respond=true;
        public readonly Queue<BenchRx> Packets=[];
        public int Ms,Count;
        public void Begin(string fixture,int duration){}
        public IEnumerable<BenchRx> Read(){while(Packets.Count>0)yield return Packets.Dequeue();}
        public void Submit(uint id,byte[] payload)
        {
            Count++;
            var parser=new WaveshareParser();
            parser.Feed(WaveshareBenchLink.Packet(id,payload),p=>{
                Check(p.Extended&&!p.Remote&&p.CanId==id&&p.Data.SequenceEqual(payload),"USB framing");
                if(Respond)Packets.Enqueue(new(Count,Ms,p.CanId,p.Data));
            });
        }
        public bool AbortAndVerifyIdle()=>true;
        public void Dispose(){}
    }
    static void Hardware()
    {
        var node=new BenchNode(200,BenchNode.VirtualName,"Test",true);
        node.Claim(0);Check(!node.Ready(249)&&node.Ready(250),"Address settling");
        Reject(()=>node.Request(300,82,127488));
        node.Receive(300,0x18eeffc8,new byte[8]);
        Check(node.Contested&&!node.Ready(300),"Contested address");
        Reject(()=>WaveshareBenchLink.Packet(0x19f11255,[0]));
        var plan=BenchPlan.Compile(new([new(2,900)],Target:"panel"));
        var wire=new Wire();
        var fixture=new BenchStation("fixture",201,82,BenchNode.VirtualName+4,()=>wire);
        var driver=new BenchScheduler(plan,fixture,wire);
        driver.Begin();
        for(int ms=0;ms<=2500;ms++){wire.Ms=ms;if(driver.Tick(ms,default))break;}
        Check(driver.Confirmed==38 && driver.Dropped==0 && driver.Confirmed==driver.Submitted,"Loopback independent confirmations");
        BenchScheduler Start(Wire w)
        {
            var sut=new BenchScheduler(plan,fixture,w);sut.Begin();sut.Tick(0,default);return sut;
        }
        var missed=Start(new(){Respond=false});Reject(()=>missed.Tick(31,default));
        var echo=new Wire{Respond=false};var unverified=Start(echo);
        echo.Packets.Enqueue(new(1,1,0x18eeffc9,new byte[8],true));unverified.Tick(1,default);
        Reject(()=>unverified.Tick(31,default));
        var source=new Wire();var extra=Start(source);
        source.Packets.Enqueue(new(2,1,0x18eeff03,new byte[8]));Reject(()=>extra.Tick(1,default));
        var overload=new Wire();var busy=Start(overload);
        for(int i=2;i<=31;i++)overload.Packets.Enqueue(new(i,1,0x18eeff52,new byte[8]));
        Reject(()=>busy.Tick(1,default));
        var duplicate=new Wire();var conflict=Start(duplicate);
        duplicate.Packets.Enqueue(new(2,1,0x18eeffc9,new byte[8]));Reject(()=>conflict.Tick(1,default));
        var broken=new Wire();var fault=Start(broken);broken.Healthy=false;Reject(()=>fault.Tick(2,default));
        var slow=Start(new());Reject(()=>slow.Tick(101,default));
        var late=new Wire();var skip=Start(late);
        for(int ms=1;ms<=540;ms++){if(ms is >=500 and <540)continue;late.Ms=ms;skip.Tick(ms,default);}
        Check(skip.Dropped==5,"Do not replay missed bursts");
        var stop=new Wire();var midway=Start(stop);
        for(int ms=1;ms<=502;ms++){stop.Ms=ms;midway.Tick(ms,default);}
        int before=stop.Count;Reject(()=>midway.Tick(504,new(true)));Check(before==stop.Count,"Cancel mid-transfer");
        var w=new BenchWorkspace();w.Prepare(plan.Spec,null,default);
        string id=w.Plan!.Id;w.Preview(id,default);
        Reject(()=>w.Start(id,"a",true,true,true,default));
        Reject(()=>w.Approve(fixture,id,true));w.CanDelegate=true;
        w.Approve(fixture,id,true);w.Revoke();Reject(()=>w.Start(id,"a",true,true,true,default));
        w.Approve(fixture,id,true);w.Prepare(plan.Spec,null,default);
        Reject(()=>w.Start(id,"a",true,true,true,default));
        Check(!w.Status().Approved && BenchStation.Qualified.Length==0,"No saved approval or qualified hardware");
    }

    static void Agent()
    {
        var s=new AgentSession(new([]));
        AgentReply Call(string method,object args)=>s.Execute(new("bench_"+method,JsonSerializer.SerializeToElement(args)),default);
        string runId=s.RunId;
        Check(!Call("capabilities",new{}).Failed,"Capabilities");
        Check(Call("prepare",new{runId,mode="synthetic",steps=new[]{new{seconds=5,payload="ff"}}}).Failed,"Unknown raw override");
        Check(Call("prepare",new{runId,mode="synthetic",steps=new[]{new{seconds=5,rpm=9000}}}).Failed,"Bad range");
        var reply=Call("prepare",new{runId,mode="synthetic",steps=new[]{new{seconds=3,rpm=1200}}});
        Check(!reply.Failed,"Prepare");
        string planId=s.Bench.Plan!.Id;
        Check(!Call("preview",new{runId,planId}).Failed,"Preview");
        Check(Call("run",new{runId,planId,executionId="one",output="physical"}).Failed,"Offline cannot transmit");
        var request=new{runId,planId,executionId="one",paced=true};
        Check(!Call("run",request).Failed&&!Call("run",request).Failed&&s.Bench.Running,"Idempotent");
        var referenced=new{runId,planId,executionId="one"};
        Check(!Call("stop",referenced).Failed&&!Call("stop",referenced).Failed&&!s.Bench.Running,"Stop");
        Check(Call("run",new{runId,planId,executionId="two"}).Failed,"No second run");
        var signals=Call("prepare",new{runId,mode="signals",preset="Autopilot inputs",steps=new[]{new{seconds=4}}});
        Check(!signals.Failed&&s.Bench.Plan!.Spec.Channels?.Length==10,"MCP preset");
        var custom=Call("prepare",new{runId,mode="signals",steps=new[]{new{seconds=2}},
            channels=new[]{new{name="Fuel",format="n2k",id=127505,bit=8,width=16,from=15,to=80,scale=.004}}});
        Check(!custom.Failed&&s.Bench.Plan!.Spec.Channels?.Single().From==15,"MCP custom signals");
        Check(Call("prepare",new{runId,mode="signals",steps=new[]{new{seconds=2}},
            channels=new[]{new{name="Fuel",format="n2k",id=127505,bit=8,width=16,from=15,wave="recorded"}}}).Failed,"Private capture required");
        var reader=new AgentSession(new([]),new MarineRun());
        Check(reader.Execute(new("bench_prepare",JsonSerializer.SerializeToElement(new{runId=reader.RunId,mode="synthetic",
            steps=new[]{new{seconds=2}}})),default).Failed,"Read-only desktop");
    }

    static void Inspect()
    {
        using var owner=new MarineCentre(ViewStyle.For(false),"Virtual test",
            ()=>new(Guid.Empty,1,"nmea2000",DateTime.UnixEpoch,AnalysisSnapshot.Empty,"Idle"))
            {ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(-27000,-27000)};
        owner.StartAt("bench");
        Exception? error=null;
        owner.Shown+=(_,_)=>owner.BeginInvoke(new Action(()=>
        {
            try{Exercise(owner);}catch(Exception ex){error=ex;}
            finally{owner.Close();}
        }));
        Application.Run(owner);
        if(error!=null)throw new Exception("Bench handoff",error);
    }
    static void Exercise(MarineCentre owner)
    {
        var window=owner.OwnedForms.OfType<BenchForm>().Single();
        Console.WriteLine("Bench handoff · run");
        ((Button)window.Controls.Find("benchRun",true).Single()).PerformClick();
        ((Button)window.Controls.Find("benchInspect",true).Single()).PerformClick();
        Console.WriteLine("Bench handoff · inspect");
        Application.DoEvents();
        Check(window.IsDisposed && owner.Controls.Find("fleetTitle",true).Single().Text.Contains("Gateways"),"Inspect virtual trace in Marine");
        using var recorded=new BenchForm(ViewStyle.For(false),new(),BenchRecording.Read(MarineExample.Create()),()=>{},()=>{},_=>{})
            {ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(-27000,-27000)};
        Console.WriteLine("Bench handoff · recording");
        recorded.Show();Application.DoEvents();
        Check(recorded.Controls.Find("benchNotice",true).Single().Text.Contains("excluded"),"Recorded preview");
        Console.WriteLine("Bench handoff · close");
        recorded.Close();
    }
    static void Screen(bool dark)
    {
        var workspace=new BenchWorkspace();
        using var form=new BenchForm(ViewStyle.For(dark),workspace,null,()=>{},()=>{},_=>{})
            {ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(-27000,-27000)};
        form.Show();Application.DoEvents();
        Button Button(string id)=>(Button)form.Controls.Find("bench"+id,true).Single();
        void Capture(string name)
        {
            Application.DoEvents();
            using var image=new Bitmap(form.Width,form.Height);
            form.DrawToBitmap(image,new Rectangle(Point.Empty,form.Size));
            image.Save(Path.Combine(Runner.OutputDirectory,"bench-"+name+(dark?"-dark":"")+".png"),ImageFormat.Png);
            foreach(string id in new[]{"Preview","Run","Stop","Inspect","Save"})
            {
                var control=Button(id);
                Check(control.Visible&&form.ClientRectangle.Contains(form.RectangleToClient(control.RectangleToScreen(control.ClientRectangle))),"Visible "+id);
            }
        }
        Capture("scenario");
        Check(workspace.Trace?.Checks.Length==6&&!Button("Physical").Enabled,"Desktop defaults");
        Button("Run").PerformClick();Capture("results");
        Check(workspace.Results().Length==6,"Results page");
        form.ClientSize=new(form.Px(950),form.Px(615));
        Button("Gap").PerformClick();Button("Preview").PerformClick();Capture("compact");
        Check(workspace.Plan?.Spec.Steps.Length==4,"Ramp preset");
        Button("Add").PerformClick();
        var table=(DataGridView)form.Controls.Find("benchSteps",true).Single();
        Check(table.RowCount==5,"Single new step");
        form.ClientSize=new(form.Px(1180),form.Px(740));
        Button("Nav").PerformClick();Capture("signals");
        Check(workspace.Plan?.Spec.Channels?.Length==10,"Autopilot input preset");
        Button("Run").PerformClick();Capture("sensors");
        Check(workspace.Results().Length==10,"Sensor readback");
        form.Close();
    }
}
