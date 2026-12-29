using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class ProcedureWindowTests
{
    internal static void Run()
    {
        string path=CreateExample();
        TestMedia(path);
        using var form=MarineCentre.Desktop(false);
        form.ShowInTaskbar=false;form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-27000,-27000);
        Exception? error=null;
        form.Shown+=(_,_)=>form.BeginInvoke(new Action(async()=>{
            try {await Workflow(form,path);}
            catch(Exception e){error=e;}
            finally {form.Close();}
        }));
        Application.Run(form);
        if(error!=null)throw new Exception("Procedure workflow",error);
    }
    static string CreateExample()
    {
        var folder=Directory.CreateDirectory(Path.Combine(Runner.OutputDirectory,"procedures-"+Guid.NewGuid().ToString("N"))).FullName;
        var path=Path.Combine(folder,"Incident.marine");
        using var writer=new MarineWriter(path);
        foreach(var p in VesselFaultExample.Build(true))writer.Append(p);
        writer.ExpectMedia(3);
        using var media=new FlightCompanion(path,writer.RunId,0,0);
        var normal=VesselFaultExampleTests.Display(126,false);
        var warning=VesselFaultExampleTests.Display(92,true);
        var dimming=VesselFaultExampleTests.Display(92,false);
        var restoring=VesselFaultExampleTests.Display(126,true);
        for(int i=0;i<60;i++)
        {
            int ms=11000+i*100;
            var utc=VesselFaultExample.Start.AddMilliseconds(ms);
            var pcm=new byte[3200];
            if(ms is 12300 or 12400 or 12700 or 12800)
                for(int n=0;n<1600;n++)BitConverter.TryWriteBytes(pcm.AsSpan(n*2),(short)(8000*Math.Sin(Math.PI*880*n/8000)));
            var image=ms switch{12200=>dimming,14700=>restoring,>=12300 and <14700=>warning,_=>normal};
            media.Write(new(MediaKind.Video,i+1,utc,100,image));
            media.Write(new(MediaKind.Audio,i+1,utc,100,pcm));
        }
        media.Complete();
        return path;
    }
    static void TestMedia(string path)
    {
        var archive=MarineArchive.Inspect(path);
        using var source=MediaArchive.Open(path,archive.RunId)!;
        var plan=ProcedureMedia.Example();
        var trace=Procedures.Prepare(plan,VesselFaultExample.Build(true));
        Check(Procedures.Simulate(trace).Results.All(r=>r.Verdict.Outcome==(r.Check.Kind=="signal"?"Pass":"Inconclusive")),
            "Rehearsal claims a physical measurement.");
        var start=VesselFaultExample.Start;
        EquipmentVerdict Read(ProcedureCheck c,IMediaSource? media,Func<bool>? allowed=null)=>ProcedureMedia.Evaluate(media,c,
            start.AddMilliseconds(c.StartMs),start.AddMilliseconds(c.EndMs).AddTicks(-1),default,allowed);
        var live=new ProcedureMediaBuffer(source,start,plan.Checks);live.Collect();
        foreach(var c in plan.Checks.Where(c=>c.Kind!="signal"))
        {
            var result=Read(c,live);
            Check(result.Outcome=="Pass",$"{c.Note} · {result.Reason}");
            Check(Read(c,null).Outcome=="Inconclusive","Missing media reported a conclusive outcome.");
        }
        var lamp=plan.Checks[2];
        var sound=plan.Checks[3];
        Check(Read(lamp with {Expected=0,StartMs=12500},source).Outcome=="Fail","Unexpected warning lamp");
        Check(Read(sound with {FrequencyHz=1900},source).Outcome=="Fail","Frequency mismatch");
        Check(Read(sound with {Rule="silence"},source).Outcome=="Fail","False silence");
        Check(Read(sound with {StartMs=12300,EndMs=12500},source).Outcome=="Inconclusive","Partial alarm pulse");
        int calls=0;
        try{Read(lamp,source,()=>++calls<4);throw new Exception("Revocation ignored.");}
        catch(UnauthorizedAccessException){}
        try{ProcedureMedia.Validate(lamp with {Expected=3});throw new Exception("Invalid lamp target");}
        catch(ArgumentException){}
        try{ProcedureMedia.Validate(sound with {FrequencyHz=8000});throw new Exception("Invalid frequency");}
        catch(ArgumentException){}
        try{ProcedureMedia.Evaluate(source,lamp,start,start.AddMilliseconds(10),new CancellationToken(true));throw new Exception("Ignored cancellation");}
        catch(OperationCanceledException){}
    }
    static async Task Workflow(MarineCentre form,string path)
    {
        form.OpenRecordingPaths([path]);
        var timer=Stopwatch.StartNew();
        while((form.MediaSource==null||!form.Controls.Find("fleetOpen",true).Single().Enabled)&&timer.ElapsedMilliseconds<25000)await Task.Delay(50);
        Check(form.MediaSource is MediaArchive,"Open instrument recording");
        form.OpenEquipmentTest();
        var editor=form.OwnedForms.OfType<MarineCentre.EquipmentTestWindow>().Single();
        Check(editor.Controls.Find("equipmentProcedure",true).Single().Enabled,"Workshop entry missing");
        using var view=new MarineCentre.EquipmentTestWindow.ProcedureWindow(editor)
        {ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(-27000,-27000)};
        view.Show(editor);
        T Find<T>(string id)where T:Control=>(T)view.Controls.Find("procedure"+id,true).Single();
        Button Button(string id)=>Find<Button>(id);
        string Info()=>Find<Label>("Status").Text;
        Check(!Button("Stage").Enabled&&!Button("Observe").Enabled,"Stale output or check");
        Button("Rehearse").PerformClick();await view.Work;
        Check(view.Report is {Simulated:true,Outcome:"Pass"}&&Button("Stage").Enabled,Info());
        Button("Example").PerformClick();
        var media=Find<CheckBox>("Media");
        Check(!media.Checked&&!Button("Stage").Enabled,"Changing plan retained stage or media permission");
        Button("Rehearse").PerformClick();await view.Work;
        Check(view.Report is {Simulated:true,Outcome:"Inconclusive"}&&view.Trace!.Skipped>0,Info());
        media.Checked=true;
        Button("Observe").PerformClick();await view.Work;
        var result=view.Report;
        Check(result?.Outcome=="Pass",Info()+" "+string.Join(" · ",(result?.Results??[]).Where(x=>x.Verdict.Outcome!="Pass").Select(x=>x.Check.Note+" "+x.Verdict.Reason)));
        Check(result!.Simulated&&result.Results[3].Verdict.ObservedUtc==VesselFaultExample.Start.AddMilliseconds(12300)&&
            result.Results[1].Verdict.ObservedUtc==VesselFaultExample.Start.AddMilliseconds(12200),"Wrong alarm timing or simulation label");
        Check(form.SharedTracks()==null,"Local review created an agent grant.");
        var grid=Find<DataGridView>("Rows");grid.CurrentCell=grid[0,3];
        Check(Find<Label>("Detail").Text.Contains("Microphone"),"Stale measurement after row selection");
        VesselWorkspaceTests.Render(view,"preview71-procedure");
        Button("Attach").PerformClick();Check(!Button("Attach").Enabled,"Duplicate service entry");
        Find<TextBox>("Title").Text="Edited";
        Check(view.Report==null&&!Button("Stage").Enabled&&!Button("Export").Enabled,"Stale evidence after edit");
        view.Close();editor.Close();
    }
}
