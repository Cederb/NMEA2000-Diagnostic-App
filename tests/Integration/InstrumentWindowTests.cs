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

internal static class InstrumentWindowTests
{
    internal static void Run()
    {
        var path=CreateExample();
        using var form=MarineCentre.Desktop(false);
        form.ShowInTaskbar=false;form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-27000,-27000);
        Exception? error=null;
        form.Shown+=(_,_)=>form.BeginInvoke(new Action(async()=>{
            try {await Workflow(form,path);}
            catch(Exception e){error=e;}
            finally {form.Close();}
        }));
        Application.Run(form);
        if(error!=null)throw new Exception("Panel workflow",error);
    }
    static string CreateExample()
    {
        string folder=Directory.CreateDirectory(Path.Combine(Runner.OutputDirectory,"panel-"+Guid.NewGuid().ToString("N"))).FullName;
        string path=Path.Combine(folder,"Incident.marine");
        using(var writer=new MarineWriter(path))
        {
            foreach(var p in VesselFaultExample.Build(true))writer.Append(p);
            writer.ExpectMedia(3);
            using var media=new FlightCompanion(path,writer.RunId,0,0);
            var normal=VesselFaultExampleTests.Display(126,false);
            var low=VesselFaultExampleTests.Display(92,true);
            for(int i=0;i<80;i++)
            {
                var t=VesselFaultExample.Start.AddMilliseconds(8000+i*100);
                var pcm=new byte[3200];
                if(i is 43 or 44 or 47 or 48)
                    for(int j=0;j<1600;j++)BitConverter.TryWriteBytes(pcm.AsSpan(j*2),(short)(8000*Math.Sin(j*Math.PI*880/8000)));
                media.Write(new(MediaKind.Video,i+1,t,100,i is >=42 and <67?low:normal));
                media.Write(new(MediaKind.Audio,i+1,t,100,pcm));
            }
            media.Complete();
        }
        var profile=InstrumentRegion.Example.Single(r=>r.Kind=="digits");
        var save=Path.Combine(folder,"meter.json");
        PanelMeasurement.SaveProfile(save,profile);
        Check(PanelMeasurement.ReadProfile(save)==profile,"Calibration round trip");
        bool collision=false;
        try{PanelMeasurement.SaveProfile(save,profile);}catch(IOException){collision=true;}
        Check(collision&&!File.ReadAllText(save).Contains("Bridge"),"Overwrite or profile disclosure");
        var info=MarineArchive.Inspect(path);
        using var source=MediaArchive.Open(path,info.RunId)!;
        DateTime from=VesselFaultExample.Start.AddSeconds(9),through=from.AddSeconds(5);
        var readings=InstrumentReader.Scan(source,profile,from,through,default);
        var study=StudySlice.Build(VesselFaultExample.Build(true).Where(p=>p.Utc>=from&&p.Utc<=through));
        var signal=study.Run.Signals.Single(v=>v.Metric=="battery.voltage"&&v.Network=="Bridge");
        var pairs=PanelMeasurement.Compare(readings,profile,study,signal,.1,default);
        Check(pairs.FirstDelayMs==200&&pairs.Rows.Count(x=>x.Note.StartsWith("Outside tolerance"))==2&&
            pairs.Rows.Count(x=>x.Error=="0")==49,"Visual step response "+pairs.Summary);
        var incomplete=PanelMeasurement.Compare(readings with {Gaps=1},profile,study,signal,.1,default);
        Check(incomplete.FirstDelayMs==null,"Delay claimed across missing media");
        var stopped=PanelMeasurement.Compare(readings,profile,study with {Truncated=true},signal,.1,default);
        Check(stopped.FirstDelayMs==null&&stopped.Rows.All(x=>x.Error=="—"),"Unreliable bus evidence");
        return path;
    }
    static async Task Workflow(MarineCentre form,string path)
    {
        static T Find<T>(Control parent,string name) where T:Control=>(T)parent.Controls.Find(name,true).Single();
        async Task Until(Func<bool> done,string reason)
        {
            var watch=Stopwatch.StartNew();
            while(!done()&&watch.Elapsed.TotalSeconds<15)await Task.Delay(45);
            Check(done(),reason+" · "+Find<Label>(form,"fleetStatus").Text);
        }
        var camera=new MediaDevice(MediaKind.Video,"Generated panel","fixture");
        var image=VesselFaultExampleTests.Display(126,false);
        form.StartMedia([camera],false,0,0,async (_,clock,emit,token)=>{
            for(int n=1;!token.IsCancellationRequested;n++)
            {
                emit(new(MediaKind.Video,n,clock.UtcNow,100,image));
                await Task.Delay(100,token);
            }
        });
        await Until(()=>form.MediaSource?.Track(MediaKind.Video)?.Count>1,"Synthetic live camera");
        form.OpenInstruments();
        Form Panel()=>form.OwnedForms.Single(f=>f.Name=="panelWindow");
        var live=Panel();live.Location=new(-26000,-26000);
        Find<Button>(live,"panelExample").PerformClick();
        await Until(()=>Find<Label>(live,"panelCurrent").Text.Contains("%"),"Live dial");
        Check(form.SharedTracks()==null,"Unintended stream grant");
        await form.StopMediaAsync();
        await Until(()=>live.IsDisposed,"Stopped preview retained panel");
        form.OpenRecordingPaths([path]);
        await Until(()=>Find<Button>(form,"fleetOpen").Enabled&&form.MediaSource is MediaArchive,"Open instrument recording");
        form.MoveTo(14d/30);
        await Until(()=>Find<Button>(form,"fleetOpen").Enabled,"Seek before inspection");
        form.OpenInstruments();
        var view=Panel();view.Location=new(-26000,-26000);
        Button Button(string id)=>Find<Button>(view,"panel"+id);
        var kind=Find<ComboBox>(view,"panelKind");kind.SelectedIndex=1;
        Button("Example").PerformClick();
        var table=Find<DataGridView>(view,"panelResults");
        await Until(()=>Find<Label>(view,"panelCurrent").Text.Contains("%"),"Seven-segment preview");
        Button("Scan").PerformClick();
        await Until(()=>Button("Scan").Enabled,"Measurement incomplete");
        var text=Find<Label>(view,"panelSummary").Text;
        Check(text.Contains("200 ms")&&table.Rows.Count>=50,"Missing measured transition "+text);
        int target=table.Rows.Cast<DataGridViewRow>().First(r=>r.Cells[5].Value is string note&&note.Contains("Reached target")).Index;
        table.FirstDisplayedScrollingRowIndex=target-2;table.CurrentCell=table.Rows[target].Cells[0];
        VesselWorkspaceTests.Render(view,"preview65-panel");
        kind.SelectedIndex=6;
        Button("Example").PerformClick();Button("Scan").PerformClick();
        await Until(()=>Button("Scan").Enabled,"Alarm analysis incomplete");
        Check(table.Rows.Count==2&&Find<Label>(view,"panelSummary").Text.Contains("400 ms"),"Alarm intervals "+Find<Label>(view,"panelSummary").Text);
        view.Close();
    }
}
