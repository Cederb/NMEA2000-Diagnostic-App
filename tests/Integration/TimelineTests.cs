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

internal static class TimelineTests
{
    internal static void Run()
    {
        var path=Path.Combine(Runner.OutputDirectory,"Heading-delay","Heading.marine");
        if(!File.Exists(path))path=MediaGaugeExample.Create();
        var tape=FleetReplay.Open([path],false,default);
        var original=new MarineRun();
        tape.Advance(original,tape.Start);
        using(var cancel=new CancellationTokenSource())
        {
            cancel.Cancel();
            try {DiagnosticTimeline.Read(tape,original.ForReplay(),null,cancel.Token);throw new IOException("Cancellation ignored.");}
            catch(OperationCanceledException){}
        }
        var media=new MediaRing();
        media.Push(new(MediaKind.Audio,1,tape.Start,100,new byte[3200]));
        var index=DiagnosticTimeline.Read(tape,original.ForReplay(),media,default);
        Check(index.Count==121&&index.Traffic.Sum()==121&&index.Time(1)==tape.End&&index.Time(-.1)==tape.Start,"Timeline index");
        Check(index.Audio[0]==0&&double.IsNaN(index.Audio[^1]),"Audio gaps must be blank");
        Check(original.Now==tape.Start&&tape.Position==1,"Indexing moved the operator cursor");
        var heading=index.Tracks.Values.First(t=>t.Signal.Metric=="navigation.heading");
        Check(heading.Points.Count==121&&Math.Abs(heading.Points[45].Value-90)<.1,"Heading samples");
        var angle=new TimelineTrack(heading.Signal);
        angle.Add(heading.Signal with {Sequence=1,Value=359},5);
        angle.Add(heading.Signal with {Sequence=2,Value=1},5);
        Check(angle.Points[1].Break,"Wrapped heading connected");
        using var form=MarineCentre.Desktop(false);
        form.ShowInTaskbar=false;form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-27000,-27000);
        Exception? error=null;
        form.Shown+=(_,_)=>form.BeginInvoke(new Action(async()=>{
            try {await Exercise(form,path);}
            catch(Exception e){error=e;}
            finally {form.Close();}
        }));
        Application.Run(form);
        if(error!=null)throw new Exception("Diagnostic timeline",error);
    }

    static async Task Exercise(MarineCentre form,string path)
    {
        static T Find<T>(Control parent,string name) where T:Control=>(T)parent.Controls.Find(name,true).Single();
        async Task Until(Func<bool> done,string reason)
        {
            var watch=Stopwatch.StartNew();
            while(!done()&&watch.Elapsed.TotalSeconds<18)await Task.Delay(35);
            Check(done(),reason+" · "+Find<Label>(form,"fleetStatus").Text);
        }
        bool Ready()=>Find<Button>(form,"fleetOpen").Enabled;
        var start=MediaGaugeExample.Start;
        form.OpenRecordingPaths([path],cursor:start.AddMilliseconds(4500));
        await Until(()=>Ready()&&form.MediaSource is MediaArchive,"Open camera fixture");
        Find<Button>(form,"fleetTimeline").PerformClick();
        var view=form.OwnedForms.Single(f=>f.Name=="diagnosticTimeline");
        view.Location=new(-26000,-26000);
        var chart=Find<TimelineCanvas>(view,"timelineChart");
        await Until(()=>chart.Data!=null&&Find<PictureBox>(view,"timelineFrame").Image!=null,"Missing chart or camera");
        Check(chart.CursorTime==start.AddMilliseconds(4500)&&chart.Data!.Audio.Max()>.15&&Find<Button>(view,"timelineListen").Enabled,"Waveform or cursor");
        Check(Find<Button>(view,"timelineBookmark").Enabled,"Local bookmark disabled");
        Find<Button>(view,"timelineA").PerformClick();
        for(int i=1;i<=3;i++)
        {
            Find<Button>(view,"timelineForward").PerformClick();
            await Until(()=>Ready()&&chart.CursorTime==start.AddMilliseconds(4500+i*100),"Step");
        }
        Find<Button>(view,"timelineB").PerformClick();
        Check(Find<Label>(view,"timelineDifference").Text.Contains("300 ms"),"Measurement cursors");
        var rate=Find<ComboBox>(view,"timelineSpeed");rate.SelectedIndex=0;
        Check(Find<ComboBox>(form,"fleetRate").SelectedIndex==0,"Speed sync");
        await Task.Delay(240);
        VesselWorkspaceTests.Render(view,"preview56-timeline");
        Find<Button>(view,"timelineInspect").PerformClick();
        Check(!view.Visible&&Find<Label>(form,"fleetTitle").Text.Contains("Traffic"),"Packet shortcut");
        form.OpenTimeline();
        Check(view.Visible&&chart.A==start.AddMilliseconds(4500),"Return lost measurement");
        form.StartExample(false);
        await Until(()=>Ready()&&view.IsDisposed,"Old source retained its timeline");
        form.OpenTimeline();
        view=form.OwnedForms.Single(f=>f.Name=="diagnosticTimeline");
        view.Location=new(-26000,-26000);view.Size=view.MinimumSize;
        chart=Find<TimelineCanvas>(view,"timelineChart");
        await Until(()=>chart.Data!=null,"Index demo");
        Check(chart.Tracks.Length>=2&&chart.Markers.Length>0&&!Find<Button>(view,"timelineBookmark").Enabled,"Missing incident samples");
        VesselWorkspaceTests.Render(view,"preview56-events");
        form.MoveTo(0);
        await Until(()=>Ready()&&chart.CursorTime==chart.Data!.Start,"Main seek not reflected");
        var next=chart.Markers.First(m=>m.Utc>chart.CursorTime);
        Find<Button>(view,"timelineNext").PerformClick();
        await Until(()=>Ready()&&chart.CursorTime==next.Utc,"Event seek");
        view.Close();
    }
}
