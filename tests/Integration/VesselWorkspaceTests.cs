using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class VesselWorkspaceTests
{
    internal static void Run()
    {
        ReplayAndLimits();
        using var form=new MainForm(loadSettings:false) {
            ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(-27000,-27000)
        };
        Exception? error=null;
        form.Shown+=(_,_)=>form.BeginInvoke(new Action(()=>
        {
            try { Exercise(form); }
            catch(Exception e) { error=e; }
            finally { form.Close(); }
        }));
        Application.Run(form);
        if(error!=null) throw new InvalidOperationException("Vessel workspace",error);
    }

    static void ReplayAndLimits()
    {
        string path=Path.Combine(Runner.OutputDirectory,"vessel-engines.csv");
        EngineDemo.Write(path);
        var info=TrafficLog.Inspect(path);
        Check(info.ContainsDemo,"Reopened synthetic log lost demo status");
        using var timeline=new ReplayTimeline(info,c=>new J1939Analysis(c));
        var cursor=timeline.Advance(info.Duration);
        var rpm=MarineMeasurements.Project(cursor.Analysis,"j1939").Where(v=>v.Metric=="engine.rpm").ToArray();
        Check(rpm.Length==2,"Engine speed for both controllers");
        var history=new VesselHistory();
        var last=history.For(rpm[0],cursor.Analysis).Single();
        var series=VesselHistory.Sample(timeline,cursor,last,default);
        Check(series.Length>=25 && series[^1].Signal.Sequence==last.Signal.Sequence &&
            series.All(p=>p.Evidence.Count==1 && p.Signal.Sequence==p.Evidence.Single().Sequence),"Replay sample evidence");
        Check(timeline.Advance(info.Duration).ConsumedRows==cursor.ConsumedRows,"History moved cursor");
        var early=timeline.Advance(0,seek:true,step:true);
        Check(early.ConsumedRows==1,"Step across tied timestamps");
        var limits=VesselLimits.Load(path+".limits");
        var selected=rpm[0];
        Check(limits.Persistent(selected) && selected.LimitId!="","Identified ECU limits");
        limits.Set(selected,new(null,1500));
        limits=VesselLimits.Load(path+".limits");
        Check(limits.Apply(selected).Alarm && limits.Find(rpm[1])==null,"Limits crossed controllers");
        Check(!limits.Apply(selected with {Stale=true}).Alarm &&
            !limits.Apply(selected with {Validity=FieldValidity.Unavailable}).Alarm,"Stale data triggered an alarm");
        try { limits.Set(selected,new(12,10)); throw new Exception("Inverted limits accepted"); }
        catch(ArgumentException) { }
        limits.Set(selected,new(null,null));
        Check(limits.Find(selected)==null && limits.Apply(selected with {Alarm=true}).Alarm,"Removing a local limit masked ECU fault");
        var anonymous=selected with {EquipmentId="j1939:sa:12",LimitId="temp"};
        limits.Set(anonymous,new(null,1500));
        Check(limits.Apply(anonymous).Alarm,"Session limit missing");
        limits.ResetSession();
        Check(!limits.Apply(anonymous).Alarm,"Temporary limit escaped session");
        foreach(var point in series)
            history.Accept([point.Signal],cursor.Analysis);
        Check(history.For(selected,cursor.Analysis).Length==series.Length,"History duplicates");
        history.Clear();
        Check(history.For(selected,cursor.Analysis).Length==1,"Stale history");
    }

    internal static void Render(Form form,string name)
    {
        Application.DoEvents();
        using var image=new Bitmap(form.Width,form.Height);
        form.DrawToBitmap(image,new Rectangle(Point.Empty,form.Size));
        image.Save(Path.Combine(Runner.OutputDirectory,name+".png"),ImageFormat.Png);
    }

    static T Find<T>(Control form,string name) where T:Control=>(T)form.Controls.Find(name,true).Single();
    static void Wait(Func<bool> done,string reason)
    {
        var sw=Stopwatch.StartNew();
        while(!done() && sw.Elapsed.TotalSeconds<10) { Application.DoEvents(); Thread.Sleep(10); }
        Check(done(),reason);
    }

    static void Exercise(MainForm form)
    {
        var views=Find<DiagnosticViews>(form,"diagnosticViews");
        form.Size=new(1350,840);
        Find<Button>(form,"vessel").PerformClick();
        var dashboard=form.OwnedForms.OfType<VesselDashboard>().Single();
        void Click(string name)=>Find<Button>(dashboard,name).PerformClick();
        void Modal<T>(string action,Action<T> test) where T:Form
        {
            Exception? error=null;
            bool visited=false;
            dashboard.BeginInvoke(new Action(()=>
            {
                var dialog=Application.OpenForms.OfType<T>().SingleOrDefault();
                try
                {
                    if(dialog==null) throw new Exception("Missing "+typeof(T).Name);
                    visited=true;
                    test(dialog);
                }
                catch(Exception e) { error=e; }
                finally { if(dialog?.Visible==true) dialog.Close(); }
            }));
            Click(action);
            if(error!=null) throw error;
            Check(visited,"Dialog not shown");
        }
        Check(dashboard.DemoEnabled && Find<Label>(dashboard,"vesselEmpty").Visible,"Disconnected dashboard");
        Click("vesselDemo");
        Wait(()=>views.Data.Devices.Count==11 && views.Data.TotalFrames>440,"Vessel demo did not start");
        Render(dashboard,"vessel-overview");
        var signals=MarineMeasurements.Project(views.Data,"nmea2000");
        var groups=signals.Select(v=>v.System).Distinct().ToArray();
        Console.WriteLine($"Vessel demo · {groups.Length} systems · {signals.Count} signals · {string.Join(", ",groups)}");
        foreach(var group in Enum.GetValues<VesselSystem>().Except([VesselSystem.Other]))
            Check(groups.Contains(group),"Vessel demo missing "+group);
        Check(signals.Count(v=>v.Metric=="engine.rpm")==2 &&
            signals.Count(v=>v.Metric=="tank.level")==3,"Instance separation");
        Check(!dashboard.DemoEnabled,"Demo re-entry");
        Check(signals.Single(v=>v.Metric=="ais.mmsi").Display=="999123456","Synthetic AIS identity");
        var grid=Find<DataGridView>(dashboard,"vesselMatrix");
        var search=Find<TextBox>(dashboard,"vesselSearch");
        Check(search.Visible && Find<Button>(dashboard,"vesselDiagnostics").Text.StartsWith("Back"),"Overview search and return");
        search.Text="engine.rpm";
        Check(grid.Visible && grid.ColumnCount==4 && grid.RowCount==2 &&
            grid[0,0].Value?.ToString()=="Propulsion","Find both engines from overview");
        search.Text="PGN 127489";
        Check(grid.RowCount>2 && Find<Button>(dashboard,"vesselInspect").Enabled,"Search by PGN");
        search.Text="Navigation";
        Check(grid.RowCount>0 && grid[0,0].Value?.ToString()=="Navigation & GNSS","Search by system");
        search.Text="missing signal XYZ";
        Check(Find<Label>(dashboard,"vesselEmpty").Visible && !grid.Visible,"Blank search result");
        search.Text="voltage";
        var original=dashboard.Size;
        dashboard.Size=dashboard.MinimumSize;
        Render(dashboard,"vessel-search-small");
        Check(search.Visible && grid.Visible && grid.RowCount>=2 && grid[0,0].Value?.ToString()!=
            grid[0,grid.RowCount-1].Value?.ToString(),"Find voltage across systems");
        dashboard.Size=original;
        Render(dashboard,"vessel-search");
        var escape=System.Windows.Forms.Message.Create(dashboard.Handle,0x0100,(IntPtr)Keys.Escape,IntPtr.Zero);
        dashboard.PreProcessMessage(ref escape);
        Check(search.TextLength==0 && Find<Panel>(dashboard,"vesselTiles").Visible,"Escape restores overview");
        search.Text="rpm";
        Click("vesselClearFilter");
        Check(!grid.Visible && search.TextLength==0,"Clear overview filter");
        Click("vesselPropulsion");
        Check(grid.ColumnCount==3 && grid.Columns[1].HeaderText.Contains("Port engine") &&
            grid.Columns[2].HeaderText.Contains("Starboard engine"),"Port and starboard comparison");
        Render(dashboard,"vessel-propulsion");
        search.Text="engine.oilPressure";
        Check(grid.RowCount==1 && grid.ColumnCount==3,"Filter for one metric");
        grid.CurrentCell=grid[1,0];
        Modal<VesselDetail>("vesselInspect",dialog=>
        {
            var raw=Find<TextBox>(dialog,"signalEvidence");
            var list=Find<ListBox>(dialog,"signalSamples");
            Check(list.Items.Count>=2 && raw.Text.Contains("127489") && raw.Text.Split("0x").Length>=5,"Fast packet evidence");
            Render(dialog,"vessel-inspect");
            string previous=raw.Text;
            list.SelectedIndex=1;
            Check(raw.Text!=previous,"Sample selection did not change evidence");
            Find<TextBox>(dialog,"signalLow").Text="999";
            Find<Button>(dialog,"signalSave").PerformClick();
        });
        Check(grid[1,0].Value?.ToString()?.Contains("Local limit")==true &&
            grid[2,0].Value?.ToString()?.Contains("Local limit")==false,"Limit crossed engine sources");
        Click("vesselHealth");
        Check(grid.RowCount>=1,"Missing alert in Health");
        Render(dashboard,"vessel-health");
        Modal<EquipmentDialog>("vesselInventory",dialog=>
        {
            var tree=Find<TreeView>(dialog,"equipmentTree");
            Check(tree.Nodes[0].Nodes.Count==11 && !Find<Button>(dialog,"equipmentSave").Visible,"Synthetic equipment isolation");
            tree.SelectedNode=tree.Nodes[0].Nodes.Cast<TreeNode>().First(n=>n.Text.Contains("Port engine"));
            Render(dialog,"vessel-equipment");
            Find<Button>(dialog,"equipmentJournal").PerformClick();
            Find<TextBox>(dialog,"equipmentNickname").Text="Port diesel";
            Find<Button>(dialog,"equipmentApply").PerformClick();
        });
        Click("vesselPropulsion");
        Check(grid.Columns.Cast<DataGridViewColumn>().Any(c=>c.HeaderText.Contains("Port diesel")),"Equipment nickname");
        Modal<VesselDetail>("vesselInspect",dialog=>Find<Button>(dialog,"signalRaw").PerformClick());
        Check(views.ActiveView=="traffic" && dashboard.IsDisposed && views.Data.Devices.Count==11,
            "Frame navigation interrupted acquisition");
        Find<Button>(form,"vessel").PerformClick();
        dashboard=form.OwnedForms.OfType<VesselDashboard>().Single();
        Click("vesselDiagnostics");
        Check(dashboard.IsDisposed,"Return to diagnostics");
    }
}
