using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal static class InvestigationTests
{
    private static void Check(bool success,string reason)
    {
        if (!success) throw new InvalidOperationException(reason);
    }

    internal static void Run()
    {
        using var form = new Form
        {
            ShowInTaskbar=false, StartPosition=FormStartPosition.Manual, Location=new Point(-30000,-30000),
            ClientSize=new Size(926,388), AutoScaleMode=AutoScaleMode.Dpi
        };
        var views = new DiagnosticViews();
        form.Controls.Add(views);
        form.Show();
        Application.DoEvents();
        T Get<T>(string name) where T : Control => (T)form.Controls.Find(name,true).Single();
        void Capture(string name)
        {
            Application.DoEvents();
            using var bitmap = new Bitmap(views.Width,views.Height);
            views.DrawToBitmap(bitmap,new Rectangle(Point.Empty,views.Size));
            bitmap.Save(Path.Combine(Runner.OutputDirectory,"investigate-"+name+".png"),ImageFormat.Png);
        }
        string? command = null;
        views.StartRequested += id => command = id;
        Capture("start");
        foreach (var (name,id) in new[]
        {
            ("startAdapter","adapter"),("openCsv","open"),("connectAdapter","connect"),
            ("startSettings","settings"),("startMarine","marine"),("startVessel","vessel"),
            ("startFiles","recordings"),("startEngines","engines"),("startBattery","battery"),
            ("startCatalog","catalog"),("startAgent","agent")
        })
        {
            var b = Get<Button>(name);
            Check(b.Visible && b.CanSelect && b.Bottom <= views.Height,"Unavailable start action " + name);
            b.PerformClick();
            Check(command == id,"Wrong start action " + name);
        }

        var session = Guid.NewGuid();
        var last = new DateTime(2026,1,1,10,12,16,DateTimeKind.Utc);
        var now = last.AddMilliseconds(710);
        Frame Stamp(int i,int address,int ms,byte flags = 0xFC) => new(session,i,last.AddMilliseconds(ms),ms,
            new AdapterContext("TEST"),0x09F11200u+(uint)address,true,false,8,[0x8B,0x85,0x7B,0xFF,0x7F,0xFF,0x7F,flags]);
        var key = new StreamKey(15,1,127250,null,null,"True");
        var heading = new Measurement(key,new("Heading",0x7B85,8,16,false,3.1621,"rad",FieldValidity.Valid),
            last,710,3,3.2,3.1621,710,75,[75],"8B 85 7B FF 7F FF 7F FC");
        var peer = heading with { Key = key with { Source=35,Epoch=3 }, AgeMs=10, Utc=now.AddMilliseconds(-10), Sequence=85 };
        var magnetic = peer with { Key = peer.Key with { Reference="Magnetic" } };
        var wind = peer with { Key = peer.Key with { Pgn=130306 }, Field=peer.Field with { Key="Wind angle" } };
        var device = new DeviceSnapshot(15,1,"0xC007060504030201","Test Marine",32,"Navigation","Compass",0,1,0,4,true,123,
            "Coastal GNSS","100","1.3","Bow",1,last,last,last,710,710,true,[15],[127250],[127250],[]);
        var overdue = new Finding(8,"MissingStream",Severity.Warning,FindingState.Active,key,now.AddMilliseconds(-109),now,1,
            "No PGN 127250 from 15 for 710 ms.","Check other PGNs from this source.",75,75,710,500,"ms");
        var position = overdue with { Id = 9,Stream=key with { Pgn=129025,Reference="" }, FirstSequence=76,LastSequence=76 };
        var data = AnalysisSnapshot.Empty with
        {
            TotalFrames=85,FramesPerSecond=100,BusLoadPercent=6.32,ActiveSources=2,LastFrameAgeMs=10,
            RawFrames=[..Enumerable.Range(1,7).Reverse().Select(i => Stamp(78+i,35,100*i)),
                Stamp(78,35,100,0xFD), Stamp(77,35,0), Stamp(75,15,0), Stamp(74,35,-40)],
            Devices=[device],Sources=[new(15,42,127250,last,710,true,device.NameHex,1),new(35,43,127250,now,10,true,"",3)],
            Measurements=[heading,peer,magnetic,wind],Streams=[new(key,42,5,710,200,400,12,.3,500,75)],
            Findings=[overdue,position],
            Events=[new(session,last,10,Severity.Info,"Connected","New session")]
        };
        void Apply(AnalysisSnapshot snapshot,long generation=1) =>
            views.Apply(snapshot,session,generation,now,true,"sample.csv",100);
        Apply(data);
        Capture("overview");
        var link = Get<Button>("openFinding8");
        Check(link.CanSelect && link.TabStop && link.AccessibleName!.Contains("Heading overdue · Coastal GNSS · Source 15"),
            "Missing exact heading link.");
        link.Focus();
        Apply(data with { Findings=[position with { Id=12 },overdue,position] });
        Check(Get<Button>("openFinding8") == link && link.Focused,"New alert reassigned or stole keyboard focus.");
        link.PerformClick();
        var details = Get<TextBox>("healthDetails");
        form.ClientSize = new Size(1076,448);
        Capture("health");
        Check(views.ActiveView == "health" && details.Visible && details.Text.Contains("Frame #75") &&
            details.Text.Contains("Source 35 sent 7 later heading frames") && details.Text.Contains("109 ms") &&
            details.Text.Contains("710 ms") && details.Text.Contains("500 ms") && details.Text.Contains($"{181.2:0.0}° true") &&
            details.Text.Contains("Next check") && details.Text.Contains("UTC"),"Incorrect incident evidence. " + details.Text);
        Get<Button>("goFrame").PerformClick();
        Check(Get<DataGridView>("trafficTable").CurrentCell?.Value?.ToString() == "75","Finding opened a different frame.");
        views.GoBack();
        Check(views.ActiveView == "health" && details.Text.Contains("Frame #75"),"Back lost exact selection.");
        Get<Button>("newestFinding").PerformClick();
        Check(details.Text.Contains("Frame #76"),"Newest did not select active finding.");
        views.ShowFinding(8);
        var gap = data with { Findings=[overdue with { State=FindingState.Indeterminate },
            overdue with { Id=19,Code="CaptureGap",Stream=null,Severity=Severity.Error }] };
        Apply(gap);
        Check(details.Text.Contains("unknown") && !details.Text.Contains("sent 7"),"Count crossed a gap.");
        Get<TextBox>("healthSearch").Text = "nobody";
        Check(Get<Label>("healthSummary").Text.Contains("Capture gap"),"Filtered capture warning.");
        views.ShowFinding(8);
        Apply(data with { Findings=[overdue with { State=FindingState.Resolved }], RawFrames=[],Devices=[],
            Measurements=[heading with { Sequence=99 }] });
        Check(details.Text.Contains("expired") && details.Text.Contains("NAME unknown") &&
            !details.Text.Contains($"{181.2:0.0}°"),"Old claim or newer reading attached to resolved evidence.");
        views.ShowFinding(999);
        Check(Get<DataGridView>("healthTable").CurrentCell == null && !Get<Button>("goFrame").Enabled,
            "Expired finding silently selected a different incident.");

        Apply(data);
        views.Navigate("values");
        var grid = Get<DataGridView>("valuesTable");
        var watch = Get<CheckBox>("watchOnly");
        var pin = Get<Button>("pinSignal");
        Check(grid["Value",0].Value?.ToString() == "—" && grid["Validity",0].Value?.ToString() == "Stale" &&
            grid["Last good",0].Value?.ToString() == $"{181.2:0.0}°","A stale value was displayed as current.");
        grid.CurrentCell = grid[0,0];
        pin.PerformClick();
        watch.Checked = true;
        Check(views.Watchlist.Count == 1 && grid.RowCount == 1,"Missing profile pin.");
        views.Locate("values",peer.Key);
        Check(!watch.Checked && grid.RowCount == 4,"Watchlist prevented a measurement jump.");
        views.GoBack();
        Check(watch.Checked && grid.RowCount == 1,"Measurement navigation lost watchlist state.");
        var moved = data with { Devices=[device with { Address=44,Epoch=12 }],
            Measurements=[heading,heading with { Key=key with { Source=44,Epoch=12 },AgeMs=15 }] };
        Apply(moved,2);
        Check(grid.RowCount == 1 && grid["Source",0].Value?.ToString() == "44","Pin matched reused address.");
        watch.Checked = false;
        grid.CurrentCell = grid[0,0];
        pin.PerformClick();
        watch.Checked = true;
        Check(views.Watchlist.Count == 1 && grid.RowCount == 2,"Anonymous pin entered profile.");
        Apply(moved,3);
        Check(grid.RowCount == 1,"Anonymous pin survived analysis reset.");

        Apply(data,4);
        views.Plot(PlotPage.FieldId(heading));
        var comparison = Get<ComboBox>("Compare field");
        Check(comparison.Items.Count == 2 && ((PlotPage.Trace)comparison.Items[1]!).Id == PlotPage.FieldId(peer),
            "Automatic comparison mixed quantities or references.");
        Measurement? exact = null;
        views.IntervalRequested += m => exact = m;
        form.ClientSize = new Size(1530,720);
        Get<Button>("plotInterval").PerformClick();
        Check(exact == heading,"Graph passed another signal for recorded detail.");
        views.Navigate("values");
        grid.CurrentCell = grid[0,0];
        Application.DoEvents();
        exact = null;
        Check(Get<Button>("fieldInterval").Visible,"Recorded detail still in overflow at expanded width.");
        Get<Button>("fieldInterval").PerformClick();
        Check(exact == heading,"Live data passed another signal for recorded detail.");
        var samples = new SampleHistory(16);
        samples.Append(new(1,1));
        samples.Append(new(2,double.NaN,true));
        samples.Append(new(3,3,true));
        Check(samples.Sparkline() == "▁ █","Watchlist trend bridged a gap.");
        views.SetPreferences(true,true);
        views.Navigate("overview");
        Capture("dark");
        var many = Enumerable.Range(1,140).Select(i => heading with { Key=key with { Instance=i } });
        var watchedHeading = heading with { AgeMs=10 };
        Apply(data with { Measurements=[..many,watchedHeading] },5);
        Check(views.Sparkline(watchedHeading) != "—","Trace budget excluded a watched signal.");
        long jumped = -1;
        views.JumpToFinding += (_,id) => jumped = id;
        views.ShowFinding(8);
        Application.DoEvents();
        Get<Button>("goReplay").PerformClick();
        Check(jumped == 8,"Replay lost the exact finding in a same-time group.");
        form.Close();
    }
}
