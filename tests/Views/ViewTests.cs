using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal static class ViewTests
{
    private static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException(reason);
    }

    private static void TestSeries()
    {
        var series = new SampleHistory(1000000);
        for (int i = 0; i < 1000000; i++)
            series.Append(new(i,i == 19995 ? 1450 : i == 40540 ? double.NaN : 2,i==88511));
        var sw = Stopwatch.StartNew();
        var draw = series.Reduce(0,999999,777);
        Console.WriteLine($"Plot 1M → {draw.Count} points in {sw.Elapsed.TotalMilliseconds:N1} ms");
        Check(draw.Count <= 777*4 && draw.Any(p => p.Value == 1450), "Plot reduction dropped a spike.");
        Check(draw.Any(p => p.Gap && p.Time is >40000 and <43000) &&
            draw.Any(p => p.Gap && p.Time is >87000 and <91000), "Plot bridged an outage.");
        Check(series.Nearest(40540) == null && series.Nearest(19995)?.Value == 1450, "Inaccurate plot cursor.");
        sw.Restart();
        var slice = series.Reduce(19500,20500,777);
        Console.WriteLine($"Zoom 1K → {slice.Count} points in {sw.Elapsed.TotalMilliseconds:N1} ms");
        Check(slice.All(x => x.Time is >=19500 and <=20500), "Pan/zoom bounds.");
        series.Append(new(1000001,12));
        Check(series.Count == 1000000 && series.Evicted == 1 && series[0].Time == 1, "Plot history exceeded bound.");
        Check(Math.Abs(DisplayUnit.For("K",true).Transform(273.15)) < .000001 &&
              DisplayUnit.For("K",false).Transform(273.15) == 273.15, "Unit conversion changed raw data.");
    }

    // Exercise the real grid HWND. During a resize a docked table may briefly have no viewport.
    private static void ResizeSequence(Form form, DiagnosticViews views, AnalysisSnapshot sample,
        Guid session, DateTime utc, Action<string> capture)
    {
        var rows = Enumerable.Range(1,32).ToArray();
        var populated = sample with
        {
            Measurements = rows.Select(i => sample.Measurements[0] with
            {
                Key = sample.Measurements[0].Key with { Instance = i }
            }).ToArray(),
            Findings = rows.Select(i => sample.Findings[0] with { Id = i, LastSequence = i }).ToArray()
        };
        T Get<T>(string name) where T : Control => (T)form.Controls.Find(name,true).Single();
        void SizePage(int width, int height)
        {
            var page = Get<Control>(views.ActiveView);
            form.ClientSize = new Size(width, height + form.ClientSize.Height - page.Height);
            Application.DoEvents();
            if (page.Height != height) form.Height += height - page.Height;
            Application.DoEvents();
        }
        void VisitAll()
        {
            foreach (var name in new[] { "overview","devices","sources","pgns","streams","values","plots","traffic","health" })
                views.Navigate(name);
            Application.DoEvents();
        }
        void CheckViewport(int target)
        {
            foreach (var name in new[] { "traffic","values","health","devices","streams","sources","pgns" })
            {
                views.Navigate(name);
                Application.DoEvents();
                var table = Get<DataGridView>(name+"Table");
                var tools = Get<FlowLayoutPanel>(name+"Tools");
                foreach (Control c in tools.Controls)
                    Check(!c.Visible || tools.ClientRectangle.Contains(c.Bounds),
                        $"{name} clipped {c.Name} {c.Bounds} in {tools.ClientRectangle}");
                if (name != "traffic" && name != "values") continue;
                Check(tools.Height < 60 || form.DeviceDpi > 144,$"{name} commands wrapped to {tools.Height}px.");
                int complete = table.DisplayedRowCount(false);
                Console.WriteLine($"{name}, {table.Parent!.Size}, {table.Size}, {complete} complete rows");
                Check(table.RowCount >= 20 && complete >= target,$"Too few rows in {name}.");
                if (name == "traffic")
                {
                    var payload = table.GetCellDisplayRectangle(table.Columns["Payload (hex)"]!.Index,0,true);
                    Check(payload.Width >= TextRenderer.MeasureText("AA AA AA AA AA AA AA AA",
                        table.Columns["Payload (hex)"]!.DefaultCellStyle.Font).Width,"Payload clipped.");
                }
                capture($"{name}-{form.ClientSize.Width}");
            }
        }
        foreach (var data in new[] { AnalysisSnapshot.Empty, populated })
        {
            views.Apply(data,session,1,utc,true);
            SizePage(926,388);
            VisitAll();
            if (data.TotalFrames > 0) CheckViewport(5);
            SizePage(1076,448);
            VisitAll();
            if (data.TotalFrames > 0) CheckViewport(8);
            SizePage(1296,588);
            VisitAll();
            SizePage(926,388);
            VisitAll();
        }
        views.Navigate("traffic");
        var grid = Get<DataGridView>("trafficTable");
        Get<TextBox>("pgn").Text = "127250";
        Get<Button>("applyFilter").PerformClick();
        var header = new DataGridViewCellMouseEventArgs(0,-1,2,2,new MouseEventArgs(MouseButtons.Left,1,2,2,0));
        typeof(DataGridView).GetMethod("OnColumnHeaderMouseClick",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(grid,[header]);
        SizePage(926,70);
        Check(grid.DisplayedRowCount(false) == 0,"Test did not reach zero viewport.");
        views.Navigate("health");
        views.Evidence(372);
        views.Apply(populated,session,1,utc,true);
        SizePage(1076,448);
        Check(grid.CurrentCell?.Value?.ToString() == "372" && grid.CurrentCell.Displayed,
            "Resize lost the selected evidence in a filtered sorted replay.");

        Get<TextBox>("source").Text = "15";
        Get<TextBox>("destination").Text = "global";
        Get<TextBox>("pattern").Text = "27";
        Get<Button>("applyFilter").PerformClick();
        Get<Button>("pin").PerformClick();
        Get<Button>("freeze").PerformClick();
        Get<TextBox>("pattern").Text = "EE"; // Draft differs from the active filter.
        grid.FirstDisplayedScrollingRowIndex = 368;
        int savedTop = grid.FirstDisplayedScrollingRowIndex;
        var shifted = sample with
        {
            TotalFrames = 1000,
            RawFrames = sample.RawFrames.Select(f => new Frame(session,500+f.Sequence,utc,500+f.Sequence,
                f.Context,0x09F11223,true,false,f.Dlc,f.Data.AsSpan())).ToArray(),
            Findings = [sample.Findings[0] with { LastSequence = 700 }]
        };
        views.Navigate("overview");
        views.Apply(shifted,session,1,utc,true);
        views.ShowFinding(shifted.Findings[0].Id);
        Get<Button>("goFrame").PerformClick();
        Check(views.ActiveView == "traffic" && !views.Frozen && grid.CurrentCell?.Value?.ToString()=="700",
            "Frozen filtered cache concealed the target.");
        Get<Button>("resetFilter").PerformClick();
        Get<Button>("pin").PerformClick();
        Get<CheckBox>("follow").Checked = true;
        typeof(DataGridView).GetMethod("OnColumnHeaderMouseClick",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(grid,[header]);
        Check(views.TryNavigate(Keys.Alt | Keys.Left) && views.ActiveView == "health" && views.Frozen,
            "Back did not restore the frozen target.");
        views.GoBack();
        Check(views.ActiveView == "overview","Investigation route did not return to Overview.");
        views.Navigate("traffic");
        Application.DoEvents();
        Check(grid.RowCount == 500 && grid.CurrentCell?.Value?.ToString()=="372" &&
            grid.FirstDisplayedScrollingRowIndex == savedTop &&
            grid.Columns[0].HeaderCell.SortGlyphDirection == SortOrder.Ascending &&
            !Get<CheckBox>("follow").Checked && Get<TextBox>("source").Text=="15" &&
            Get<TextBox>("pattern").Text=="EE" && Get<Label>("trafficSummary").Text.Contains("Pinned #372"),
            "Back lost the frozen cache, selection, pin, cursor, sort, draft or active filters.");
        views.Navigate("overview");
        views.ShowFinding(shifted.Findings[0].Id);
        views.Apply(AnalysisSnapshot.Empty,session,2,utc,true);
        Check(!views.Frozen && !views.TryNavigate(Keys.Alt | Keys.Left),
            "A new generation revived the investigation.");
    }

    internal static void Run()
    {
        TestSeries();
        var session = Guid.NewGuid();
        var utc = new DateTime(2026,1,1,10,12,16,DateTimeKind.Utc);
        Frame Stamp(int i,int address = 15) => new Frame(session,i,utc.AddMilliseconds(i),i,
            new AdapterContext("TEST"),0x09F11200u+(uint)address,true,false,8,[1,(byte)i,0x27,0xFF,0x7F,0xFF,0x7F,0xFC]);
        var rule = FrameFilter.Parse("127250","15","global","09F1120F","27 FF",1,1,false);
        Check(rule.Accepts(Stamp(5)) && !rule.Accepts(Stamp(6,35)), "Filter addressing.");
        Check(!(rule with { Exclude = true }).Accepts(Stamp(5)), "Filter exclusion.");
        Check(FrameRow.Project([Stamp(5),Stamp(4,35),Stamp(3)])[0].Changes == "2","Payload difference crossed streams.");
        var key = new StreamKey(15,1,127250,null,null,"True");
        var measure = new Measurement(key,new("Heading",10000,8,16,false,1,"rad",FieldValidity.Valid),
            utc,210,1,1,1,210,4,[4],"01 10 27 FF 7F FF 7F FC");
        var device = new DeviceSnapshot(15,1,"0xC007060504030201","Test Marine",32,"Navigation","Compass",0,1,0,4,true,123,
            "Reference sensor","100","1.3","Bow",1,utc,utc,utc,210,224,true,[15],[127250],[127250],[]);
        var snapshot = AnalysisSnapshot.Empty with
        {
            TotalFrames=500, FramesPerSecond=100, BusLoadPercent=6.32, ActiveSources=1, LastFrameAgeMs=10,
            RawFrames=Enumerable.Range(1,500).Select(i => Stamp(i)).Reverse().ToArray(),
            Pgns=[new(127250,"Vessel heading",500,500,15,8,utc,100,[15,35])],
            Sources=[new(15,221,127250,utc,4210,false,device.NameHex,1),new(35,279,127250,utc,120,true,"",2)],
            Devices=[device], Streams=[new(key,500,5,210,200,400,12,.3,1000,4)],
            Measurements=[measure],
            Findings=[new(1,"Stream stale",Severity.Warning,FindingState.Active,key,utc,utc,1,
                "No heading updates from source 15.","Inspect the sensor's power supply.",4,4,4210,1000,"ms")]
        };
        using var form = new Form
        {
            ShowInTaskbar=false, StartPosition=FormStartPosition.Manual, Location=new Point(-30000,-30000),
            ClientSize=new Size(1100,540), AutoScaleMode=AutoScaleMode.Dpi
        };
        var views = new DiagnosticViews();
        var replay = new ReplayBar();
        form.Controls.AddRange([views,replay]);
        form.Show();
        Application.DoEvents();
        Console.WriteLine("Off-screen view tests at " + form.DeviceDpi + " DPI");
        T Get<T>(string name) where T : Control => (T)form.Controls.Find(name,true).Single();
        void Capture(string name)
        {
            Application.DoEvents();
            var arg = Runner.OutputDirectory;
            using var bitmap = new Bitmap(form.Width,form.Height);
            form.DrawToBitmap(bitmap,new Rectangle(Point.Empty,form.Size));
            bitmap.Save(Path.Combine(arg,"view-"+name+".png"),ImageFormat.Png);
        }
        double target = -1;
        string? command = null;
        replay.Command += c => command = c;
        replay.Seek += t => target = t;
        replay.Apply(20,120,false,1,"sample.csv");
        Get<Button>("stepRecord").PerformClick();
        Check(command == "step" && target == -1, "Programmatic seek or disabled step.");
        views.Apply(snapshot,session,1,utc.AddSeconds(1),true,"sample.csv");
        Capture("overview");
        foreach (var name in new[] {"health","devices","sources","pgns","streams","values","plots","traffic"})
        {
            views.Navigate(name);
            Check(Get<Control>(name).Visible, "Hidden page " + name);
            if (name != "plots") Check(Get<DataGridView>(name+"Table").RowCount>0, "Missing rows in "+name);
            Capture(name);
        }
        var grid = Get<DataGridView>("trafficTable");
        var button = Get<Button>("freeze");
        grid.CurrentCell = grid[0,6];
        var updates = Enumerable.Range(1,16).Select(pass => snapshot with
        {
            TotalFrames = 500 + pass,
            RawFrames = Enumerable.Range(pass+1,500).Select(i=>Stamp(i)).Reverse().ToArray()
        }).ToArray();
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < 16; ++i)
        {
            views.Apply(updates[i],session,1,utc.AddSeconds(1+i),true);
            grid.Update();
        }
        Console.WriteLine($"500 retained rows, 16 updates mean {watch.Elapsed.TotalMilliseconds/16:N1} ms");
        Check(grid.CurrentCell?.RowIndex == 22 && grid.CurrentCell.Value?.ToString() == "494", "Selection moved.");
        Get<TextBox>("pgn").Text = "bad";
        Get<Button>("applyFilter").PerformClick();
        Check(grid.Rows.Count == 500 && Get<Label>("trafficSummary").Text.Contains("retained"), "Bad filter discarded rows.");
        Get<TextBox>("pgn").Text="127250";
        Get<Button>("applyFilter").PerformClick();
        button.PerformClick();
        var more = snapshot with { TotalFrames=1100, RawFrames=Enumerable.Range(601,500).Select(i=>Stamp(i)).Reverse().ToArray() };
        views.Apply(more,session,1,utc.AddSeconds(25),true);
        Check(grid[0,22].Value?.ToString() == "494" && views.Data.TotalFrames == 1100, "Frozen display changed.");
        button.PerformClick();
        Check(grid[0,0].Value?.ToString()=="1100" && Get<Label>("trafficSummary").Text.Contains("expired"), "Resume did not detect expiry.");
        views.Navigate("health");
        Get<Button>("goFrame").PerformClick();
        Check(views.ActiveView == "traffic" && Get<Label>("trafficSummary").Text.Contains("#4 expired"), "Lost evidence reference.");
        views.Apply(more,session,1,utc.AddSeconds(26),true);
        Check(grid.CurrentCell == null && !Get<Button>("copy").Enabled &&
            Get<TextBox>("trafficDetails").Text.Contains("#4"), "Expired evidence silently selected a different frame.");
        long requested = -1;
        views.FrameRequested += id => requested = id;
        form.ClientSize = new Size(1600,650);
        Application.DoEvents();
        Get<Button>("findFrame").PerformClick();
        Check(requested == 4,"Expired replay lookup did not request the exact sequence.");
        grid.CurrentCell = grid[0,2];
        Check(!Get<Button>("findFrame").Visible,"Find in CSV remained visible after selection changed.");
        Check(Get<Button>("copy").Enabled && !Get<Label>("trafficSummary").Text.Contains("expired"),
            "Explicit selection did not restore frame inspection.");
        var columns = views.ColumnVisibility();
        columns["traffic/Frame"] = false;
        views.RestoreColumnVisibility(columns);
        views.Evidence(700);
        views.Apply(more,session,1,utc.AddSeconds(27),true);
        Check(!grid.Columns[0].Visible && grid.CurrentCell?.RowIndex == 400 && grid.FirstDisplayedScrollingRowIndex > 0 &&
            !Get<CheckBox>("follow").Checked, "Hidden key column or follow displaced evidence.");
        views.RestoreColumnVisibility(columns.ToDictionary(x => x.Key,x => false));
        Check(grid.Columns.GetColumnCount(DataGridViewElementStates.Visible)==1, "Profile hid every column.");
        views.RestoreColumnVisibility(null);
        Check(grid.Columns.Cast<DataGridViewColumn>().All(c => c.Visible == ((FastTable)grid).DefaultVisible(c)) &&
            grid.Columns["Frame"]!.Visible && !grid.Columns["Prio"]!.Visible, "Reset did not restore compact defaults.");
        views.Navigate("values");
        Get<ComboBox>("Value units").SelectedIndex = 1;
        Check(!views.PlotNautical && Get<DataGridView>("valuesTable")[1,0].Value?.ToString() == "1 rad",
            "Paused units diverged between plot and inspector.");
        views.Apply(more with { Measurements=[measure with { Field=measure.Field with { Validity=FieldValidity.Unavailable, Value=null } }] },
            session,1,utc.AddSeconds(28),true);
        Check(Get<DataGridView>("valuesTable")[1,0].Value?.ToString() == "—", "Invalid value presented as current.");
        views.Apply(more with { Measurements=[measure with { Field=measure.Field with
            { Key="Name",Unit="",Value=null,IsText=true,Meaning="TEST SHIP" } }] },session,1,utc.AddSeconds(28),true);
        Check(Get<DataGridView>("valuesTable")[1,0].Value?.ToString()=="TEST SHIP" && !Get<Button>("plotField").Enabled,
            "Text field hidden or offered a numeric plot.");
        views.Apply(more,session,1,utc.AddSeconds(28),true);
        Check(Get<Button>("plotField").Enabled, "Numeric field plot did not recover.");
        views.Navigate("devices");
        Get<Button>("deviceFindings").PerformClick();
        Check(views.ActiveView == "health" && Get<Label>("healthSummary").Text.Contains("Source 15"), "Device finding link.");
        form.ClientSize = new Size(1600,650);
        Application.DoEvents();
        Get<Button>("goDevice").PerformClick();
        Check(views.ActiveView == "devices","Finding device link.");
        views.RestoreColumnWidths(new System.Collections.Generic.Dictionary<string,int>
        {
            ["devices/Addr"] = 102, ["devices/Activity"] = int.MaxValue, ["other/view"] = 9999
        });
        var savedWidths = views.ColumnWidths();
        Check(savedWidths["devices/Addr"]==102 && savedWidths["devices/Activity"]<1200 &&
            !savedWidths.ContainsKey("other/view"),"Profile column bounds or DPI.");
        views.Apply(more with { Devices=[device with { Address=35, Epoch=2 }] },session,1,utc.AddSeconds(29),true);
        Check(Get<DataGridView>("devicesTable").CurrentCell?.Value?.ToString()=="35","Moved device selection lost.");
        views.SetPreferences(true,false);
        replay.SetTheme(true);
        form.ClientSize = new Size(1240,670);
        Capture("dark");
        views.Apply(AnalysisSnapshot.Empty,session,2,utc,true);
        views.Apply(more,session,1,utc,true);
        views.Navigate("traffic");
        Check(grid.RowCount == 0,"Delayed old generation repopulated view.");
        views.Apply(AnalysisSnapshot.Empty,Guid.NewGuid(),0,utc);
        views.Apply(more,session,3,utc,true);
        Check(grid.RowCount == 0,"Delayed old session repopulated view.");

        var chartSession = Guid.NewGuid();
        views.Apply(snapshot,chartSession,0,utc,seconds:100);
        views.Plot(PlotPage.FieldId(measure));
        var picker = Get<ComboBox>("Plot field");
        var trace = (PlotPage.Trace)picker.SelectedItem!;
        var gap = snapshot with { Events=[new(chartSession,utc,50,Severity.Warning,"Loss","Gap",IsGap:true)] };
        views.Apply(gap,chartSession,0,utc.AddHours(-2),seconds:100.25);
        Check(trace.Samples.Count == 2 && double.IsNaN(trace.Samples[1].Value) && trace.Samples[1].Time == .25,
            "Host gap replayed an old measurement or followed wall time.");
        views.Apply(gap with { Measurements=[measure with { Sequence=5 }] },chartSession,0,utc.AddHours(2),seconds:100.5);
        Check(trace.Samples[2].Gap && trace.Samples[2].Time == .5, "Post-gap continuity fabricated.");
        views.Apply(gap with { Measurements=[measure with { Sequence=6 }] },chartSession,0,utc.AddHours(3),seconds:102.5);
        Check(trace.Samples[3].Gap && trace.Samples.Nearest(1.5) == null, "Per-stream timeout ignored.");
        views.Apply(gap with { Events=[gap.Events[0] with { Sequence=4 }] },chartSession,1,utc,seconds:105);
        views.Plot(PlotPage.FieldId(measure));
        Check(double.IsNaN(((PlotPage.Trace)picker.SelectedItem!).Samples[0].Value),
            "First visible snapshot presented retained pre-gap data as a fresh chart series.");
        var many = Enumerable.Range(1,140).Select(i => measure with {Key=key with {Instance=i}}).ToArray();
        views.Apply(snapshot with { Measurements=many },chartSession,2,utc,seconds:111);
        views.Plot(PlotPage.FieldId(many[^1]));
        Check(picker.Items.Count == 128 && ((PlotPage.Trace)picker.SelectedItem!).Id == PlotPage.FieldId(many[^1]),
            "Requested plot was silently replaced at the series limit.");
        ResizeSequence(form,views,snapshot,Guid.NewGuid(),utc,Capture);
        form.Close();
    }
}
