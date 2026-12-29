using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal static class DesktopTests
{
    internal static void Run()
    {
        string output=Runner.OutputDirectory;
        using var form=new MainForm(loadSettings:false,customDatabasePath:Path.Combine(output,"ui-pgns.json")) {
            ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(-27000,-27000)
        };
        Exception? failure=null;
        form.Shown+=(_,_)=>form.BeginInvoke(new Action(()=>
        {
            try { Exercise(form,output); }
            catch(Exception e) { failure=e; }
            finally { form.Close(); }
        }));
        Application.Run(form);
        if (failure!=null) throw new InvalidOperationException("Desktop workflow failed", failure);
        if (!form.IsDisposed) throw new Exception("Form did not close");
    }

    static void Exercise(MainForm form,string output)
    {
        var views=(DiagnosticViews)form.Controls.Find("diagnosticViews",true).Single();
        Button Button(string name) => (Button)form.Controls.Find(name,true).Single();
        void Spin(Func<bool> done,string reason,int limit=10)
        {
            var sw=Stopwatch.StartNew();
            while(!done() && sw.Elapsed.TotalSeconds<limit) { Application.DoEvents(); Thread.Sleep(10); }
            if (!done()) throw new InvalidOperationException(reason);
        }
        void Render(string name)
        {
            Application.DoEvents();
            using var image=new Bitmap(form.Width,form.Height);
            form.DrawToBitmap(image,new Rectangle(Point.Empty,form.Size));
            image.Save(Path.Combine(output,"app-"+name+".png"),ImageFormat.Png);
        }
        form.Size=new(1320,840);
        Render("start");
        using (var catalog=form.CatalogDialog())
        {
            catalog.Show(form);
            Application.DoEvents();
            var grid=(DataGridView)catalog.Controls.Find("catalogTable",true).Single();
            var search=(TextBox)catalog.Controls.Find("catalogSearch",true).Single();
            var details=(TextBox)catalog.Controls.Find("catalogDetails",true).Single();
            if(grid.RowCount!=717) throw new Exception("Offline catalog entries missing");
            search.Text="130824";
            Application.DoEvents();
            if(grid.RowCount!=3 || !details.Text.Contains("Manufacturer Code") || grid.Height<form.Font.Height*3)
                throw new Exception("Catalog variant filter, details or layout");
            using var image=new Bitmap(catalog.Width,catalog.Height);
            catalog.DrawToBitmap(image,new Rectangle(Point.Empty,catalog.Size));
            image.Save(Path.Combine(output,"catalog.png"),ImageFormat.Png);
            search.Text="No matching PGNs here";
            if(grid.RowCount!=0) throw new Exception("Empty catalog search");
            search.Text="Peukert";
            if(grid.RowCount==0) throw new Exception("Field search failed");
            search.Clear();
            var source=(ComboBox)catalog.Controls.Find("Catalog source",true).Single();
            source.SelectedItem="Victron";
            if(grid.RowCount!=245) throw new Exception("Victron register index");
            search.Text="EDDA";
            if(grid.RowCount!=1 || !details.Text.Contains("66 99 DA ED")) throw new Exception("VREG search");
            search.Text="Channel";
            Application.DoEvents();
            using var victron=new Bitmap(catalog.Width,catalog.Height);
            catalog.DrawToBitmap(victron,new Rectangle(Point.Empty,catalog.Size));
            victron.Save(Path.Combine(output,"victron.png"),ImageFormat.Png);
            search.Clear();
            source.SelectedItem="Community";
            if(grid.RowCount!=61) throw new Exception("Experimental catalog filter");
            using var community=new Bitmap(catalog.Width,catalog.Height);
            catalog.DrawToBitmap(community,new Rectangle(Point.Empty,catalog.Size));
            community.Save(Path.Combine(output,"community.png"),ImageFormat.Png);
            source.SelectedItem="Reference";
            search.Text="Illumination level";
            if(grid.RowCount!=1 || !details.Text.Contains("Unverified") || !details.Text.Contains("wire positions unverified") ||
                !details.Text.Contains("6 Light status") || !details.Text.Contains("Raw frames only"))
                throw new Exception("Backlight reference");
            using var backlight=new Bitmap(catalog.Width,catalog.Height);
            catalog.DrawToBitmap(backlight,new Rectangle(Point.Empty,catalog.Size));
            backlight.Save(Path.Combine(output,"backlight.png"),ImageFormat.Png);
            catalog.Close();
        }
        var databasePath=Path.Combine(output,"ui-pgns.json");
        using(var database=form.DatabaseDialog())
        {
            database.Show(form);
            Application.DoEvents();
            Button Action(string id)=>(Button)database.Controls.Find(id,true).Single();
            var editor=(TextBox)database.Controls.Find("databaseEditor",true).Single();
            var status=(TextBox)database.Controls.Find("databaseResult",true).Single();
            Action("exampleDatabase").PerformClick();
            if(!Action("applyDatabase").Enabled || !status.Text.Contains("130999")) throw new Exception("Example validation");
            using var image=new Bitmap(database.Width,database.Height);
            database.DrawToBitmap(image,new Rectangle(Point.Empty,database.Size));
            image.Save(Path.Combine(output,"custom.png"),ImageFormat.Png);
            editor.Text=editor.Text.Replace("130999","127250");
            Action("validateDatabase").PerformClick();
            if(Action("applyDatabase").Enabled || !status.Text.Contains("specialized")) throw new Exception("Conflicting database");
            Action("exampleDatabase").PerformClick();
            Action("applyDatabase").PerformClick();
            database.Close();
        }
        try
        {
            if(Canboat.Custom?.Entries.Count!=1 || !File.Exists(databasePath)) throw new Exception("Custom file not applied");
            using var catalog=form.CatalogDialog("demoCabinMonitor");
            catalog.Show(form);
            Application.DoEvents();
            if(((DataGridView)catalog.Controls.Find("catalogTable",true).Single()).RowCount!=1)
                throw new Exception("Installed example not searchable");
            catalog.Close();
        }
        finally { CustomDatabase.Install(null,databasePath); }
        form.Destinations().Single(d=>d.Title=="NMEA 2000 demo").Open();
        Spin(()=>views.Data.Measurements.Count>0 && views.Data.Devices.Count>=4,"Demo failed.");
        if(views.Data.Devices.Count(d=>!string.IsNullOrEmpty(d.Model))<4) throw new Exception("Demo product messages not assembled");
        Spin(()=>new[]{127257,127506,130313,130316}.All(id=>views.Data.Measurements.Any(m=>m.Key.Pgn==id)),
            "Demo catalog readings missing");
        using (var locked=form.DatabaseDialog())
        {
            locked.Show(form);
            ((Button)locked.Controls.Find("exampleDatabase",true).Single()).PerformClick();
            if(locked.Controls.Find("applyDatabase",true).Single().Enabled) throw new Exception("Live decoder change offered");
            locked.Close();
        }
        Render("demo");
        using (var dialog=new ProfileDialog(new VesselProfile(),views.Data)
            { ShowInTaskbar=false, StartPosition=FormStartPosition.Manual, Location=new Point(-27000,-27000) })
        {
            dialog.Show(form);
            Application.DoEvents();
            using var image=new Bitmap(dialog.Width,dialog.Height);
            dialog.DrawToBitmap(image,new Rectangle(Point.Empty,dialog.Size));
            image.Save(Path.Combine(output,"app-settings.png"),ImageFormat.Png);
            dialog.Close();
        }
        views.Navigate("devices");
        Render("inventory");
        views.Navigate("values");
        Render("values");
        // Recreate the resize/Health failure against the full shell, including
        // the additional replay bar. Measure only fully visible data rows.
        void CheckLayouts(string mode)
        {
            foreach(var size in new[]{new Size(1100,700),new Size(1320,840),new Size(950,640),new Size(1100,700)})
            {
                form.Size=size;
                foreach(var page in new[]{"overview","devices","sources","pgns","streams","values","plots","traffic","health"})
                {
                    views.Navigate(page);
                    Application.DoEvents();
                    var nav=(FlowLayoutPanel)form.Controls.Find("diagnosticNavigation",true).Single();
                    foreach(Control control in nav.Controls)
                        if(control.Visible && !nav.ClientRectangle.Contains(control.Bounds))
                            throw new Exception($"Nav overflow {control.Name} · {control.Bounds} in {nav.ClientRectangle}");
                    if(page!="values" && page!="traffic") continue;
                    var grid=(DataGridView)views.Controls.Find(page+"Table",true).Single();
                    int full=grid.DisplayedRowCount(false);
                    int target=size.Width==950?5:8;
                    Console.WriteLine($"Layout {mode} {form.DeviceDpi} DPI {size.Width} {page} {grid.Width}×{grid.Height} · {full}/{grid.RowCount} complete");
                    if(size.Width<=1100) Render($"{mode}-{size.Width}-{page}");
                    if(form.DeviceDpi<=144 && full<Math.Min(target,grid.RowCount))
                        throw new Exception($"Only {full} full {page} rows at {size} ({mode}).");
                }
            }
        }
        CheckLayouts("demo");
        views.Navigate("traffic");
        form.Size=new(form.Px(1230),840);
        Application.DoEvents();
        var divider=(Splitter)views.Controls.Find("trafficDetailsDivider",true).Single();
        if(views.Width>=form.Px(1180))
        {
            if(!divider.Visible || divider.Dock!=DockStyle.Right) throw new Exception("Wide details unavailable");
            var detail=(TextBox)views.Controls.Find("trafficDetails",true).Single();
            int original=detail.Width;
            divider.SplitPosition=original+form.Px(40);
            Application.DoEvents();
            Render("wide");
            if(detail.Width<=original) throw new Exception("Details could not be resized");
        }
        form.Size=new(1100,700);
        if(divider.Visible) throw new Exception("Wide details retained on narrow display");
        views.Navigate("overview");
        using(var coverage=form.CoverageDialog(views.Data))
        {
            coverage.Show(form);
            Application.DoEvents();
            var grid=(DataGridView)coverage.Controls.Find("coverageTable",true).Single();
            if(grid.RowCount==0) throw new Exception("No PGN counts in decoder coverage");
            coverage.Close();
        }
        if (Environment.GetCommandLineArgs().Contains("--load"))
        {
            bool Missed(Finding f) => f.Code=="MissingStream" && f.Stream is { Source:15,Pgn:127250 };
            views.Navigate("health");
            Spin(()=>views.Data.Findings.Any(f=>Missed(f) && f.State==FindingState.Active),"Missing heading alert did not open",22);
            if(views.Data.Findings.Any(f=>f.Code=="MissingStream" && f.Stream?.Source==35 && f.State==FindingState.Active))
                throw new Exception("Unaffected source flagged");
            views.Navigate("overview");
            Render("incident");
            var issue=views.Data.Findings.First(f=>Missed(f) && f.State==FindingState.Active);
            Button("openFinding"+issue.Id).PerformClick();
            if(views.ActiveView!="health") throw new Exception("Overview did not open the selected finding");
            Render("health");
            Button("goFrame").PerformClick();
            var traffic=(DataGridView)views.Controls.Find("trafficTable",true).Single();
            if(views.ActiveView!="traffic" || traffic.CurrentRow?.Cells[0].Value?.ToString()!=issue.LastSequence?.ToString())
                throw new Exception("Demo selected the wrong source's frame");
            Render("evidence");
            Button("back").PerformClick();
            if(views.ActiveView!="health") throw new Exception("Back did not restore the selected finding");
            Button("back").PerformClick();
            if(views.ActiveView!="overview") throw new Exception("Back did not restore Overview");
            Spin(()=>views.Data.Findings.Any(f=>Missed(f) && f.State==FindingState.Resolved),"Missing heading did not recover",20);
            Console.WriteLine("Desktop Demo reported source 15 missing and recovered while source 35 continued.");
        }
        views.Navigate("overview");
        foreach(var size in new[]{new Size(1240,820),new Size(1100,700)})
        {
            form.Size=size;
            Render(size.Width==1100?"small":"medium");
            foreach(string name in new[]{"connect","openLog","settings","tools","clear","refreshPorts","report","record"})
            {
                var button=Button(name);
                if(button.Visible && !button.Parent!.ClientRectangle.Contains(button.Bounds)) throw new Exception("Toolbar clipped "+name);
            }
        }
        Button("connect").PerformClick();
        Spin(()=>Button("openLog").Enabled,"Demo failed to disconnect.");
        string example=Path.Combine(output,"sample.csv");
        LogTools.ExportSelection(example,views.Data.RawFrames);
        var open=form.OpenPath(example);
        Spin(()=>open.IsCompleted,"Opening offline file stalled.");
        open.GetAwaiter().GetResult();
        Spin(()=>views.Replay&&views.Data.TotalFrames==1,"Step on open");
        Button("stepRecord").PerformClick();
        Spin(()=>views.Data.TotalFrames==2,"Step did not advance one record");
        Render("replay");
        Button("closeReplay").PerformClick();
        Spin(()=>!views.Replay,"Replay close");
        string populated=Path.Combine(output,"layout.csv");
        var fixture=new ProtocolTrace();
        File.WriteAllLines(populated,new[]{CsvRecorder.HeaderLine}.Concat(Enumerable.Range(1,48).Select(i=>{
            fixture.Ticks=i*10;
            return CsvRecorder.FormatRow(fixture.Raw(0x19F21440,[(byte)(i%12),(byte)(i==25?0xcf:0x15),5,0xd0,0xff,0xaf,0x73,0x96]),i*.01,"Battery Status");
        })));
        var read=form.OpenPath(populated);
        Spin(()=>read.IsCompleted,"Opening layout replay");
        read.GetAwaiter().GetResult();
        Button("playPause").PerformClick();
        Spin(()=>views.Data.TotalFrames==48,"Playback of 48 frames failed");
        CheckLayouts("replay");
        using(var nearby=form.FrameContext(views.Data.RawFrames.Reverse().ToArray(),16,0))
        {
            nearby.Show(form);
            Application.DoEvents();
            var grid=(DataGridView)nearby.Controls.Find("frameContextTable",true).Single();
            if(grid.CurrentCell?.Value?.ToString()!="16" || views.Data.TotalFrames!=48)
                throw new Exception("Recovered the wrong row from the recording");
            nearby.Close();
        }
        var signal=views.Data.Measurements.First();
        var span=RecordedInterval.Read(TrafficLog.Inspect(populated),new(),signal.Key,signal.Field.Key,0);
        using(var inspect=form.SampleDialog(span,signal))
        {
            inspect.Show(form);
            Application.DoEvents();
            var grid=(DataGridView)inspect.Controls.Find("recordedTable",true).Single();
            if(grid.RowCount!=4) throw new Exception("Recorded samples not isolated to one battery instance");
            using var image=new Bitmap(inspect.Width,inspect.Height);
            inspect.DrawToBitmap(image,new Rectangle(Point.Empty,inspect.Size));
            image.Save(Path.Combine(output,"app-samples.png"),ImageFormat.Png);
            inspect.Close();
        }
        views.Navigate("traffic");
        ((TextBox)views.Controls.Find("source",true).Single()).Text="64";
        Button("applyFilter").PerformClick();
        Button("freeze").PerformClick();
        Button("pin").PerformClick();
        views.Navigate("health");
        views.Evidence(8);
        if(views.ActiveView!="traffic" || ((CheckBox)views.Controls.Find("follow",true).Single()).Checked)
            throw new Exception("Failed evidence jump");
        if(!views.TryNavigate(Keys.Alt|Keys.Left) || views.ActiveView!="health") throw new Exception("Back failed");
        views.Navigate("traffic");
        if(!views.Frozen || !((CheckBox)views.Controls.Find("follow",true).Single()).Checked ||
            ((TextBox)views.Controls.Find("source",true).Single()).Text!="64" || Button("pin").Text!="Unpin")
            throw new Exception("Back lost table context");
        Button("closeReplay").PerformClick();
        Spin(()=>!views.Replay,"Replay close");
        if (views.Replay) throw new Exception("Replay remained active");
        var victronReplay=form.OpenPath(VictronReplayTests.Example(output));
        Spin(()=>victronReplay.IsCompleted,"Opening Victron replay");
        victronReplay.GetAwaiter().GetResult();
        Button("playPause").PerformClick();
        Spin(()=>views.Data.CompletedMessages==25,"Victron playback");
        views.Navigate("values");
        form.Size=new(1320,840);
        Application.DoEvents();
        var values=(DataGridView)views.Controls.Find("valuesTable",true).Single();
        var cells=values.Rows.Cast<DataGridViewRow>()
            .Where(r=>r.Cells[0].Value?.ToString()?.StartsWith("Cell voltage")==true).ToArray();
        if(cells.Length!=2 || cells[0].Cells[0].Value?.ToString()==cells[1].Cells[0].Value?.ToString())
            throw new Exception("Missing Victron cell distinctions in Live data");
        values.CurrentCell=cells[0].Cells[0];
        values.FirstDisplayedScrollingRowIndex=cells[0].Index;
        Render("victron");
        Button("closeReplay").PerformClick();
        Spin(()=>!views.Replay,"Victron replay close");
        Console.WriteLine($"Desktop integration and renders in {output}");
    }
}
