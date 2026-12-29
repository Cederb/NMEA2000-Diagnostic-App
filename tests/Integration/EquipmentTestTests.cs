using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class EquipmentTestTests
{
    static DateTime At(int ms)=>BenchTrace.Epoch.AddMilliseconds(ms);
    static MarineValue Value(int ms,double n)=>new("heading",VesselSystem.Navigation,"navigation.heading","Heading",
        "source","test","nmea0183","°",n,null,null,null,0,false,FieldValidity.Valid,false,At(ms),ms+1);
    static void Evaluator()
    {
        EquipmentVerdict CheckValue(string rule,params MarineValue[] samples)=>
            EquipmentTest.Evaluate(samples,At(0),At(1000),rule,359,2,true,false);
        Check(CheckValue("value",Value(1000,1)) is {Outcome:"Pass",Sequence:1001},"Wrapped heading deadline");
        Check(CheckValue("value",Value(1,10),Value(1001,359)).Outcome=="Fail","Late response");
        Check(CheckValue("value",Value(1,359) with {Tentative=true}).Outcome=="Inconclusive","Tentative signal");
        Check(CheckValue("value",Value(1,359) with {Stale=true}).Outcome=="Inconclusive","Stale signal");
        Check(CheckValue("value").Outcome=="Inconclusive","Missing response");
        Check(CheckValue("value",Value(1,359),Value(5,359) with {Id="second"}).Outcome=="Inconclusive","Ambiguous source");
        Check(CheckValue("alarm",Value(5,1) with {Alarm=true}).Outcome=="Pass","Active alarm");
        Check(CheckValue("clear",Value(5,1) with {LimitAlert=true}).Outcome=="Fail","Limit alert");
        Check(CheckValue("silence").Outcome=="Pass"&&CheckValue("silence",Value(1,0)).Outcome=="Fail","Silence");
        Check(CheckValue("manual").Outcome=="Pending","Manual observation required");
        Check(EquipmentTest.Evaluate([],At(0),At(1),"silence",0,0,false,false).Outcome=="Inconclusive","Silence without coverage");
        Check(EquipmentTest.Evaluate([Value(1,1)],At(0),At(1),"value",1,0,true,true).Outcome=="Inconclusive","Input loss");
    }
    static void Presets()
    {
        for(int i=0;i<EquipmentTest.Presets.Length;i++)
        {
            var plan=EquipmentTest.Preset(i);
            string file=Path.Combine(Runner.OutputDirectory,"sequence-"+i+".json");
            EquipmentTest.Save(file,plan);
            try{EquipmentTest.Save(file,plan);throw new Exception("Overwrote saved sequence");}catch(IOException){}
            var loaded=EquipmentTest.Load(file);
            Check(plan.Steps.SequenceEqual(loaded.Steps),"Sequence roundtrip");
            var tape=EquipmentTest.Simulate(loaded,default);
            var results=EquipmentTest.Observe(loaded,new(),tape,At(0),At(180000),null,true,default);
            foreach(var r in results)
                Check(r.Verdict.Outcome=="Pass",r.Step.Stimulus+" · "+r.Verdict.Outcome+" · "+r.Evidence());
            if(i==0)
            {
                var missed=plan.Steps[2] with{DeadlineMs=100};
                var late=new EquipmentPlan(1,[missed]);
                Check(EquipmentTest.Observe(late,new(),EquipmentTest.Simulate(late,default),At(0),At(4000),null,true,default)
                    [0].Verdict.Outcome=="Fail","Ramp passed early");
                var trace=Path.Combine(Runner.OutputDirectory,"virtual-equipment.marine");
                Check(MarineArchive.ExportRows(tape,trace,default).Packets==tape.Length,"Export trace");
                foreach(var invalid in new[]{missed with{DeadlineMs=3001},missed with{From=-1},missed with{Note="a\nb"},missed with{Tolerance=double.NaN}})
                {
                    try{EquipmentTest.Validate(new(1,[invalid]));throw new Exception("Invalid sequence accepted");}
                    catch(ArgumentException){}
                }
            }
        }
    }
    static void Observe()
    {
        string body="IIHDT,15.0,T";
        MarinePacket Line(int n)=>new("Compass","nmea0183",n,At(100*n),Encoding.ASCII.GetBytes("$"+body+"*"+SentenceDecoder.Checksum(body)));
        var step=EquipmentTest.Preset(1).Steps[0] with{Seconds=1,DeadlineMs=1000};
        var one=new EquipmentPlan(1,[step]);
        Check(EquipmentTest.Observe(one,new(),[Line(1)],At(0),At(400),null,false,default)[0].Verdict.Outcome=="Inconclusive","Truncated recording");
        Check(EquipmentTest.Observe(one,new(),[Line(1),Line(3)],At(0),At(1000),null,false,default)[0].Verdict.Outcome=="Inconclusive","Skipped sequence");
        var first=EquipmentTest.Observe(one,new(),[Line(1),Line(2)],At(0),At(1000),null,false,default)[0];
        Check(first.Verdict.Outcome=="Pass"&&first.Verdict.Sequence==1,"Cross-protocol observation · "+first.Evidence());
        using var cancel=new CancellationTokenSource();cancel.Cancel();
        try{EquipmentTest.Observe(one,new(),[Line(1)],At(0),At(1000),null,false,cancel.Token);throw new Exception("Ignored cancellation");}
        catch(OperationCanceledException){}
    }
    internal static void Run()
    {
        Evaluator();Presets();Observe();
        using var form=MarineCentre.Desktop(false);
        form.ShowInTaskbar=false;form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-27000,-27000);
        Exception? error=null;
        form.Shown+=(_,_)=>form.BeginInvoke(new Action(async()=>{
            try {await Exercise(form);}
            catch(Exception e){error=e;}
            finally {form.Close();}
        }));
        Application.Run(form);
        if(error!=null)throw new Exception("Equipment test editor",error);
    }
    static async Task Exercise(MarineCentre form)
    {
        form.OpenEquipmentTest();
        Form view=form.OwnedForms.Single(f=>f.Name=="equipmentTestWindow");
        T Find<T>(string name)where T:Control=>(T)view.Controls.Find("equipment"+name,true).Single();
        async Task Wait()
        {
            var timer=Stopwatch.StartNew();
            while(!Find<Button>("Simulate").Enabled&&timer.ElapsedMilliseconds<25000)await Task.Delay(50);
            Check(Find<Button>("Simulate").Enabled,Find<Label>("Summary").Text);
        }
        Check(!Find<Button>("Observe").Enabled,"No live input or replay");
        Find<Button>("Simulate").PerformClick();
        await Wait();
        var results=Find<DataGridView>("Results");
        Check(results.RowCount==7&&Find<Button>("Attach").Enabled&&Find<Button>("Export").Enabled,Find<Label>("Notice").Text);
        VesselWorkspaceTests.Render(view,"preview57-equipment");
        Find<Button>("Attach").PerformClick();
        Check(!Find<Button>("Attach").Enabled,"Duplicate report insertion");
        Find<Button>("Copy").PerformClick();
        Check(results.RowCount==0&&Find<DataGridView>("Steps").RowCount==8,"Edited rows retained stale results");
        view.Close();
        form.OpenRecordingPaths([Path.Combine(Runner.OutputDirectory,"virtual-equipment.marine")]);
        var timer=Stopwatch.StartNew();
        while(!form.Controls.Find("fleetOpen",true).Single().Enabled&&timer.ElapsedMilliseconds<20000)await Task.Delay(50);
        form.OpenEquipmentTest();view=form.OwnedForms.Single(f=>f.Name=="equipmentTestWindow");
        Check(Find<Button>("Observe").Enabled,"Replay check unavailable");
        Find<Button>("Observe").PerformClick();await Wait();
        results=Find<DataGridView>("Results");
        Check(results.RowCount==7&&results[2,0].Value?.ToString()=="Pass"&&results[2,6].Value?.ToString()=="Inconclusive",
            "Replay with truncated last window · "+Find<Label>("Notice").Text);
        Check(Find<Label>("Summary").Text.StartsWith("Simulated replay")&&Find<Button>("Timeline").Enabled,
            "Virtual evidence in a recording lost its simulation label");
        view.Size=view.MinimumSize;
        await Task.Delay(100);
        VesselWorkspaceTests.Render(view,"preview57-replay");
        results.CurrentCell=results[0,2];
        Find<Button>("Timeline").PerformClick();
        timer.Restart();
        while(!form.OwnedForms.Any(f=>f.Name=="diagnosticTimeline")&&timer.ElapsedMilliseconds<15000)await Task.Delay(50);
        var timeline=form.OwnedForms.Single(f=>f.Name=="diagnosticTimeline");
        timeline.Close();
        view.Close();
        int port;
        using(var lease=new UdpClient(new IPEndPoint(IPAddress.Loopback,0)))port=((IPEndPoint)lease.Client.LocalEndPoint!).Port;
        form.StartSingle(new("Instrument","nmea0183","UDP","127.0.0.1",port,0));
        var input=form.Connections.Single();
        timer.Restart();
        while(input.Status!="UDP listening"&&timer.ElapsedMilliseconds<8000)await Task.Delay(30);
        Check(input.Status=="UDP listening","UDP simulator");
        form.OpenEquipmentTest();view=form.OwnedForms.Single(f=>f.Name=="equipmentTestWindow");
        var grid=Find<DataGridView>("Steps");
        while(grid.RowCount>1)grid.Rows.RemoveAt(grid.RowCount-1);
        grid[0,0].Value="Heading °";grid[1,0].Value=1;grid[2,0].Value=15;grid[5,0].Value=15;grid[7,0].Value=1000;
        var observe=Find<Button>("Observe");
        observe.PerformClick();Find<Button>("Stop").PerformClick();
        await Wait();
        Check(!Find<Button>("Attach").Enabled,"Cancelled test published a result");
        observe.PerformClick();
        using var sender=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        string body="IIHDT,15.0,T";
        for(int i=0;i<5;i++)
        {
            await Task.Delay(90);
            await sender.SendAsync(Encoding.ASCII.GetBytes("$"+body+"*"+SentenceDecoder.Checksum(body)),new IPEndPoint(IPAddress.Loopback,port));
        }
        await Wait();
        results=Find<DataGridView>("Results");
        Check(results.RowCount==1&&results[2,0].Value?.ToString()=="Pass","Live passive check · "+Find<Label>("Notice").Text);
        view.Close();
        await form.StopConnection(input);
    }
}
