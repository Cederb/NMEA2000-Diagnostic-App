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

internal static class StudyTests
{
    internal static void Run()
    {
        var clean=VesselFaultExample.Build(false);
        var reference=VesselBaseline.Create(StudySlice.Build(clean));
        var path=Path.Combine(Runner.OutputDirectory,"Normal.baseline.json");
        reference.Save(path);
        reference=VesselBaseline.Load(path);
        var packets=VesselFaultExample.Build(true);
        var replay=new FleetReplay(packets);
        var run=new MarineRun();
        var cursor=replay.Start.AddSeconds(12);
        replay.Advance(run,cursor);
        long was=replay.Position;
        var source=StudySource.Capture(run,replay);
        var check=source.Scan(default);
        var faults=FaultCorrelation.Analyze(check);
        var changes=reference.Compare(check);
        Check(check.Frames.Length==packets.Length&&check.Gaps==0&&!check.Truncated&&check.Run.Inputs.Length>=3,"Expected whole multi-network scan");
        Check(faults.Any(f=>f.Kind=="supply_disturbance"&&f.Evidence.Length>=2)&&changes.Length>0,
            "Expected correlated disturbance and baseline changes · "+string.Join(",",faults.Select(f=>f.Kind)));
        Check(faults.SelectMany(f=>f.Evidence).All(e=>packets.Any(p=>p.Network==e.Network&&p.Sequence==e.Sequence)),
            "No packet for fault evidence");
        Check(replay.Position==was&&run.Now==cursor,"Background scan moved replay");
        Check(source.Scan(default,cursor,cursor.AddSeconds(1)).Frames.All(f=>f.Packet.Utc>=cursor&&f.Packet.Utc<=cursor.AddSeconds(1)),
            "Failed to isolate scan range");
        using var cts=new CancellationTokenSource();cts.Cancel();
        try{source.Scan(cts.Token);throw new Exception("Ignored cancellation");}catch(OperationCanceledException){}
        Check(StudySource.Capture(run,null).Scan(default).Live,"Live snapshot missing");
        var file=Path.Combine(Runner.OutputDirectory,"Incident.marine");
        using(var output=new MarineWriter(file))
        {
            foreach(var p in packets)output.Append(p);
            output.FinishAsync().GetAwaiter().GetResult();
        }
        using var form=MarineCentre.Desktop(false);
        form.ShowInTaskbar=false;form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-27000,-27000);
        Exception? error=null;
        form.Shown+=(_,_)=>form.BeginInvoke(new Action(async()=>{
            try{await Exercise(form,file,cursor,reference);}
            catch(Exception e){error=e;}
            finally{form.Close();}
        }));
        Application.Run(form);
        if(error!=null)throw new Exception("Fault investigation",error);
    }
    static async Task Exercise(MarineCentre form,string file,DateTime cursor,VesselBaseline reference)
    {
        static T Get<T>(Control parent,string name) where T:Control=>(T)parent.Controls.Find(name,true).Single();
        async Task Until(Func<bool> done,string reason)
        {
            var watch=Stopwatch.StartNew();
            while(!done()&&watch.Elapsed.TotalSeconds<25)await Task.Delay(40);
            Check(done(),reason+" · "+Get<Label>(form,"fleetStatus").Text);
        }
        form.OpenRecordingPaths([file],cursor:cursor,investigate:true);
        MarineCentre.StudyWindow? Dialog()=>form.OwnedForms.OfType<MarineCentre.StudyWindow>().SingleOrDefault();
        await Until(()=>Dialog()!=null,"Opening investigation");
        var view=Dialog()!;view.Location=new Point(-27000,-27000);
        var grid=Get<DataGridView>(view,"studyFindings");
        await Until(()=>grid.Rows.Count>0&&Get<Button>(view,"studyLoad").Enabled,"Analyzing example");
        Check(Get<ListBox>(view,"studyEvidence").Items.Count>1,"Evidence missing");
        VesselWorkspaceTests.Render(view,"preview63-investigation");
        await view.Compare(reference);
        Check(grid.Rows.Count>0&&Get<ComboBox>(view,"studyFilter").SelectedIndex==2,"Changes view empty");
        VesselWorkspaceTests.Render(view,"preview64-baseline");
        Get<ComboBox>(view,"studyFilter").SelectedIndex=1;
        Get<Button>(view,"studyGo").PerformClick();
        await Until(()=>form.OwnedForms.Any(f=>f.Name=="diagnosticTimeline"),"Evidence navigation");
        form.StartExample(false);
        await Until(()=>view.IsDisposed,"Investigation retained after source switch");
    }
}
