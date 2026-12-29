using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using static Nmea.Diagnostics.ProtocolTrace;

namespace Nmea.Diagnostics;

internal static class ReplayNavigationTests
{
    internal static void Run()
    {
        using var form=new MainForm(loadSettings:false) {
            ShowInTaskbar=false, StartPosition=FormStartPosition.Manual, Location=new Point(-27000,-27000)
        };
        Exception? failure=null;
        form.Shown+=(_,_)=>form.BeginInvoke(new Action(()=>
        {
            try { Exercise(form); }
            catch(Exception e) { failure=e; }
            finally { form.Close(); }
        }));
        Application.Run(form);
        if (failure!=null) throw new InvalidOperationException("Replay navigation failed",failure);
    }

    static void Exercise(MainForm form)
    {
        var views=(DiagnosticViews)form.Controls.Find("diagnosticViews",true).Single();
        T Find<T>(string name) where T:Control => (T)form.Controls.Find(name,true).Single();
        void Spin(Func<bool> done,string reason)
        {
            var sw=Stopwatch.StartNew();
            while (!done() && sw.Elapsed.TotalSeconds<8) { Application.DoEvents(); Thread.Sleep(10); }
            Require(done(),reason);
        }
        string Claim(byte identity,double elapsed)
        {
            byte[] data=[identity,2,3,4,5,6,7,192];
            var f=new Frame(Session,1,Start.AddSeconds(elapsed),0,new("SIM"),0x18EEFF0F,true,false,8,data);
            return CsvRecorder.FormatRow(f,elapsed,"");
        }
        string path=Path.Combine(Runner.OutputDirectory,"marker-navigation.csv");
        File.WriteAllLines(path,[CsvRecorder.HeaderLine,Claim(1,0),Claim(2,.1),Claim(3,.1),"lost",Claim(3,.48)]);
        form.Size=new(950,640);
        var task=form.OpenPath(path);
        Spin(()=>task.IsCompleted,"Marker fixture failed to open");
        task.GetAwaiter().GetResult();
        var next=Find<Button>("nextFinding");
        var previous=Find<Button>("previousFinding");
        var gap=Find<Button>("nextGap");
        var bar=Find<ReplayBar>("replayBar");
        Spin(()=>next.Enabled && gap.Enabled,"No finding or gap markers");
        Require(bar.Height<=bar.Px(35)+1 && bar.ClientRectangle.Contains(next.Bounds) &&
            bar.ClientRectangle.Contains(Find<Button>("closeReplay").Bounds),"Replay controls do not fit the compact bar");
        Require(Find<Label>("replayTime").Text.Contains(form.DeviceDpi<=144?"480":"000"),"Short recordings lost subsecond precision");
        next.PerformClick();
        Spin(()=>views.ActiveView=="health" && views.Data.TotalFrames==2,"Next finding skipped a tied claim");
        var first=views.Data.Findings.Single(f=>f.Code=="PossibleConflict");
        next.PerformClick();
        Spin(()=>views.Data.TotalFrames==3 && views.Data.Findings.All(f=>f.Code!="CaptureGap"),"Tied claims were merged");
        previous.PerformClick();
        Spin(()=>views.Data.TotalFrames==2,"Previous finding did not restore the row prefix");
        gap.PerformClick();
        Spin(()=>views.Data.Findings.Any(f=>f.Code=="CaptureGap"),"Gap button failed to seek");
        Require(views.Data.TotalFrames==3,"Gap navigation consumed the next frame");
        using (var image=new Bitmap(form.Width,form.Height))
        {
            form.DrawToBitmap(image,new Rectangle(Point.Empty,form.Size));
            image.Save(Path.Combine(Runner.OutputDirectory,"app-replay-gap.png"),System.Drawing.Imaging.ImageFormat.Png);
        }
        views.Jump(first.FirstUtc,first.Id);
        Spin(()=>views.Data.TotalFrames==2,"Health jump lost its finding ID");
        using (var preview=form.ReportPreview(out var selection))
        {
            Offscreen(preview);
            var redacted=(RadioButton)preview.Controls.Find("redactedReport",true).Single();
            var identifiable=(RadioButton)preview.Controls.Find("privateReport",true).Single();
            var text=(TextBox)preview.Controls.Find("reportPreview",true).Single();
            string name=views.Data.Devices.First(d=>d.Address!=null).NameHex;
            Require(name.Length>0 && redacted.Checked && !selection().Private && !text.Text.Contains(name) &&
                text.Text.Contains("2 of 4 frames"),"Default report leaked identity or lost replay coverage");
            Render(preview,"app-report-redacted.png");
            identifiable.Checked=true;
            Require(selection().Private && text.Text.Contains(name) && selection().Html.Contains(name),"Private report does not match preview");
            redacted.Checked=true;
            Require(!selection().Private && !selection().Html.Contains(name),"Private data remained after switching back");
        }
        string clean=Path.Combine(Runner.OutputDirectory,"marker-clean.csv");
        File.WriteAllLines(clean,[CsvRecorder.HeaderLine,Claim(9,0),Claim(9,.3)]);
        var result=LogTools.CompareTrips(TrafficLog.Inspect(path),TrafficLog.Inspect(clean),new(),default);
        using(var compare=form.ComparisonDialog("A · Reference → B · Replay",result))
        {
            Offscreen(compare);
            var table=(DataGridView)compare.Controls.Find("tripComparison",true).Single();
            Require(table.RowCount>0 && table.Rows[0].Cells[0].Value?.ToString()=="Uncertain",
                "Comparison grid did not distinguish an interrupted trip");
            Render(compare,"app-comparison.png");
        }
        var replacement=form.OpenPath(clean);
        Spin(()=>replacement.IsCompleted,"Replacement recording failed to open");
        replacement.GetAwaiter().GetResult();
        Require(!next.Enabled && !previous.Enabled && !gap.Enabled && views.Data.Findings.Count==0,
            "Previous recording's finding index leaked into a different session");
        Find<Button>("closeReplay").PerformClick();
        Spin(()=>!views.Replay,"Replay close stalled");

        void Offscreen(Form dialog)
        {
            dialog.StartPosition=FormStartPosition.Manual;
            dialog.Location=new Point(-27000,-27000);
            dialog.Show(form);
            Application.DoEvents();
        }
        static void Render(Form dialog,string name)
        {
            using var image=new Bitmap(dialog.Width,dialog.Height);
            dialog.DrawToBitmap(image,new Rectangle(Point.Empty,dialog.Size));
            image.Save(Path.Combine(Runner.OutputDirectory,name),System.Drawing.Imaging.ImageFormat.Png);
        }
    }
}
