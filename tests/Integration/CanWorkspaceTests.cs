using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class CanWorkspaceTests
{
    // A non-battery, non-NMEA session exercising the transport boundary contract.
    sealed class PairAnalysis : IAnalysisSession
    {
        long frames,pairs,partials;
        bool pending;
        public void Accept(Frame frame)
        {
            frames++;
            if (pending) pairs++;
            pending=!pending;
        }
        public void EndOfInput()
        {
            if(pending) partials++;
            pending=false;
        }
        public void Reset(ResetReason reason) { frames=pairs=partials=0; pending=false; }
        public void Tick(long ticks) { }
        public void Observe(Observation observation) { }
        public AnalysisSnapshot Snapshot() => AnalysisSnapshot.Empty with
            { TotalFrames=frames,CompletedMessages=pairs,FailedTransfers=partials };
    }

    internal static void Run()
    {
        foreach (var (speed,code) in new[]{ (125,7),(250,5),(500,3),(1000,1) })
        {
            var config=WaveshareSource.Configuration(CanMode.Silent,new(speed,false));
            Check(config[3]==code && config[4]==1 && config[13]==1 &&
                config[19]==(byte)config.Skip(2).Take(17).Sum(b=>(int)b),"CAN configuration or checksum");
        }
        Check(WaveshareSource.Configuration(CanMode.Silent,new(250,true))
            .SequenceEqual(WaveshareSource.Configuration(CanMode.Silent)),"NMEA configuration changed");
        try { WaveshareSource.Configuration(CanMode.Normal,new(250,true)); throw new Exception("Allowed active mode"); }
        catch(InvalidOperationException) { }
        Task.Run(Record).WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        var sample=Path.Combine(Runner.OutputDirectory,"jk-v21.csv");
        CanDemo.Write(sample);
        var info=TrafficLog.Inspect(sample,strict:true);
        Check(info.RecordedCan?.Profile=="jk-v21" && info.Count==310,"Mixed format demo log");
        using var form=new CanForm(engineDatabasePath:Path.Combine(Runner.OutputDirectory,"ui-j1939.json"))
            { ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new(-27000,-27000) };
        Exception? failure=null;
        form.Shown+=(_,_)=>form.BeginInvoke(new Action(()=>
        {
            try { Exercise(form); }
            catch(Exception e) { failure=e; }
            finally { form.Close(); }
        }));
        Application.Run(form);
        if(failure!=null) throw new InvalidOperationException("CAN workspace failed",failure);
    }

    static async Task Record()
    {
        var source=new ScriptedSource();
        var can=new CanSettings(new(250,true),"jk-v21");
        var clock=SystemClock.Instance;
        await using var session=new CaptureSession(()=>source,clock,new CanAnalysis(clock,can));
        Check((await session.ConnectAsync(new AdapterContext("TEST") { Can=can })).Success,"CAN connect");
        string path=Path.Combine(Runner.OutputDirectory,"can-session.csv");
        Check((await session.StartRecordingAsync(path)).Success,"CAN start");
        source.Feed(Convert.FromHexString("AAC8F4021301D7113300640055AAE8F428E018AD0EAB0EA30EA60E55"));
        Until(()=>session.Latest.Sequence==2,"Mixed traffic capture");
        Check(session.Latest.Analysis.Can!.Readings.Count==7,"Mixed decoder");
        Check((await session.StopRecordingAsync()).Success,"CAN recording flush");
        Check((await session.DisconnectAsync()).Success,"CAN disconnect");
        var info=TrafficLog.Inspect(path,strict:true);
        Check(info.RecordedCan==can && info.Count==2,"Settings round trip");
        using var log=new ReplayTimeline(info,c=>new CanAnalysis(c,can));
        var last=log.Advance(info.Duration);
        Check(last.Analysis.Can!.Readings.Single(r=>r.Name=="Voltage").Value==27.5 &&
            last.Analysis.RawFrames.All(f=>f.Header==null) && last.Analysis.Pgns.Count==0,"CAN replay contaminated by NMEA");
        Check(log.Advance(0,seek:true,step:true).Analysis.Can!.Readings.Count==3,"CAN seek retained future data");
        string single=Path.Combine(Runner.OutputDirectory,"one-can-frame.csv");
        LogTools.ExportSelection(single,[last.Analysis.RawFrames[0]]);
        var one=TrafficLog.Inspect(single,strict:true);
        Check(one.RecordedCan==can && one.Count==1,"CAN selection metadata");
        using var incomplete=new ReplayTimeline(one,_=>new PairAnalysis());
        Check(incomplete.Advance(0).Analysis.FailedTransfers==1 &&
            incomplete.Advance(0).Analysis.FailedTransfers==1,"End of input for third-party transport");
        string range=Path.Combine(Runner.OutputDirectory,"can-range.csv");
        LogTools.ExportRange(range,info,0,info.Seconds,CancellationToken.None);
        var both=TrafficLog.Inspect(range,strict:true);
        Check(both.RecordedCan==can && both.Count==2,"CAN range metadata");
        using var assembled=new ReplayTimeline(both,_=>new PairAnalysis());
        Check(assembled.Advance(both.Duration).Analysis.CompletedMessages==1 &&
            assembled.Advance(0,seek:true,step:true).Analysis.CompletedMessages==0,"Transport seek");
    }

    static void Exercise(CanForm form)
    {
        T Find<T>(string name) where T:Control => (T)form.Controls.Find(name,true).Single();
        void Click(string name) => Find<Button>(name).PerformClick();
        var profiles=Find<ComboBox>("canProfile");
        var table=Find<DataGridView>("canData");
        void Wait(Func<bool> done,string reason)
        {
            var watch=Stopwatch.StartNew();
            while(!done() && watch.Elapsed.TotalSeconds<8) { Application.DoEvents(); Thread.Sleep(10); }
            Check(done(),reason);
            Application.DoEvents();
        }
        void Render(string name)
        {
            Application.DoEvents();
            using var image=new Bitmap(form.Width,form.Height);
            form.DrawToBitmap(image,new Rectangle(Point.Empty,form.Size));
            image.Save(Path.Combine(Runner.OutputDirectory,name+".png"),ImageFormat.Png);
        }
        Check(profiles.Items.Count==13 && ReferenceEquals(profiles.SelectedItem,CanProfiles.Raw),"Raw default");
        void CheckHeader()
        {
            foreach(string name in new[]{"canDemo","canOpen","canVessel","canLeave","canTitle","canState"})
            {
                var control=Find<Control>(name);
                Check(control.Visible && control.Width>30 && control.Parent!.ClientRectangle.Contains(control.Bounds) &&
                    form.ClientRectangle.Contains(form.RectangleToClient(control.RectangleToScreen(control.ClientRectangle))),
                    $"CAN header clipped {name} {control.Bounds}, parent {control.Parent?.ClientRectangle}");
            }
        }
        Render("can-start");
        CheckHeader();
        Check(Find<Panel>("canHome").Visible && !table.Visible &&
            !Find<Button>("canConnect").Enabled && !Find<ComboBox>("canPort").Text.StartsWith("COM"),"CAN auto-selected a port or hid the start panel");
        var adapters=Find<ComboBox>("canPort");
        adapters.Items.Add("UCAN A123BC");
        adapters.SelectedIndex=adapters.Items.Count-1;
        Check(Find<Button>("canConnect").Enabled,"UCAN not selectable in CAN workspace");
        var previousProfile=profiles.SelectedItem;
        profiles.SelectedItem=CanProfiles.Raw;
        Wait(()=>profiles.Enabled,"Switch to raw CAN");
        adapters.Items.Add("CANable COM7");
        adapters.SelectedIndex=adapters.Items.Count-1;
        Check(Find<ComboBox>("fdRate").Visible && Find<ComboBox>("fdRate").SelectedIndex==0,"Raw FD opt in");
        Find<ComboBox>("fdRate").SelectedIndex=1;
        Render("can-fd-input");
        foreach(string name in new[]{"FD-B 0:2","TCP-FD 192.168.0.7:502","TCP 192.168.0.7:20001","CAN-B 0:1"})
        {
            adapters.Items.Add(name);
            adapters.SelectedIndex=adapters.Items.Count-1;
            Check(Find<ComboBox>("fdRate").Visible==name.Contains("FD") && Find<ComboBox>("fdRate").SelectedIndex==0,"Gateway FD opt-in");
            if(name.StartsWith("TCP-FD"))Render("can-gateway-input");
        }
        profiles.SelectedItem=previousProfile;
        Wait(()=>profiles.Enabled,"Restore profile");
        adapters.SelectedIndex=0;
        profiles.SelectedItem=CanProfiles.All.First(p=>p.Key=="jk-v21");form.StartDemo();
        Wait(()=>profiles.Enabled && table.RowCount>0,"Synthetic mixed replay");
        Check(Find<Label>("canMetric2").Text=="76 %" && !Find<Button>("canConnect").Visible,"Demo status");
        Render("battery");
        Click("canVessel");
        var dashboard=form.OwnedForms.OfType<VesselDashboard>().Single();
        var battery=dashboard.Controls.Find("vesselBatteries",true).OfType<Button>().Single();
        Check(battery.Visible && !dashboard.DemoEnabled,"JK battery dashboard missing");
        battery.PerformClick();
        var matrix=(DataGridView)dashboard.Controls.Find("vesselMatrix",true).Single();
        Check(matrix.RowCount>=16,"Missing cell readings");
        Click("canTab1");
        Check(table.RowCount==16,"Cell view");
        Render("cells");
        table.CurrentCell=table[0,4];
        Click("canShowFrames");
        Check(table.RowCount==1 && Find<Button>("canReturn").Visible,"Cell evidence missing");
        Click("canReturn");
        Check(table.RowCount==16 && table.CurrentCell?.RowIndex==4,"Cell selection lost");
        var query=Find<TextBox>("canFilter");
        query.Text="does not exist";
        Check(table.RowCount==0 && Find<Label>("canNoResults").Visible,"Missing filter guidance");
        Render("can-no-results");
        Click("canClearFilter");
        Check(table.RowCount==16 && query.TextLength==0,"Clear filter failed");
        query.Text="Cell 1";
        Click("canTab3");
        Check(query.TextLength==0 && table.RowCount==310,"Cell query leaked into traffic");
        profiles.SelectedItem=CanProfiles.Find("orion-jr");
        Wait(()=>profiles.Enabled && table.RowCount==310,"Unset Orion ID leaked measurements");
        Find<TextBox>("canAddress").Text="312";
        Click("canApply");
        Wait(()=>profiles.Enabled && table.RowCount==0,"Applied Orion ID");
        profiles.SelectedItem=CanProfiles.Find("jk-v21");
        Wait(()=>profiles.Enabled && table.RowCount>0,"Return to JK");
        Click("canTab1");
        Click("canStart");
        Wait(()=>profiles.Enabled && table.RowCount==0,"Seek to first frame");
        profiles.SelectedItem=CanProfiles.Raw;
        Wait(()=>profiles.Enabled && table.RowCount==1,"Exact tied cursor was lost");
        Check(!battery.Visible && !matrix.Visible,"Raw reinterpretation retained battery signals");
        dashboard.Close();
        Click("canStep");
        Wait(()=>profiles.Enabled && table.RowCount==2,"Raw step");
        Click("canEnd");
        Wait(()=>profiles.Enabled && table.RowCount==310,"Raw end");
        Find<TextBox>("canFilter").Text="18E028F4";
        Check(table.RowCount==31,"Raw filtering");
        Render("can-raw");
        Find<TextBox>("canFilter").Clear();
        profiles.SelectedItem=CanProfiles.Find("jk-legacy");
        Wait(()=>profiles.Enabled && table.RowCount==4,"Legacy decoder reinterpretation");
        Click("canCloseLog");
        Check(Find<Button>("canConnect").Visible && table.RowCount==0,"Closed log retained state");
        Click("canGuide");
        Check(ReferenceEquals(profiles.SelectedItem,CanProfiles.Marine),"Reference shortcut");
        Click("canTab4");
        Check(table.RowCount==28,"Marine engine make guide");
        Render("engine-guide");
        var library=Find<ComboBox>("engineLibrary");
        library.SelectedIndex=1;
        Check(table.RowCount==1652,"J1939 NAME lookup");
        Find<TextBox>("canFilter").Text="Volvo Penta";
        Check(table.RowCount>0 && table.RowCount<5,"Manufacturer filter");
        library.SelectedIndex=2;
        Check(table.RowCount==283,"J1939 field guide");
        library.SelectedIndex=3;
        Check(table.RowCount==79,"OEM fault index");
        Find<TextBox>("canFilter").Text="NIRA 150";
        Check(table.RowCount==1 && table.Rows[0].Cells[1].Value?.ToString()=="100","Filtered OEM fault index");
        Click("canTab0");
        Check(Find<TextBox>("canFilter").Text=="","Reference search leaked to measurements");
        string path=Path.Combine(Runner.OutputDirectory,"j1939-engines.csv");
        EngineDemo.Write(path);
        var info=TrafficLog.Inspect(path,strict:true);
        Check(info.RecordedCan?.Profile=="j1939" && info.Count>490,"Engine recording");
        profiles.SelectedItem=CanProfiles.Marine;form.StartDemo();
        Wait(()=>profiles.Enabled && table.RowCount>0 && Find<Label>("canMetric0").Text=="1850 rpm","Twin engines");
        Render("engines");
        Click("canVessel");
        dashboard=form.OwnedForms.OfType<VesselDashboard>().Single();
        dashboard.SelectSystem(VesselSystem.Propulsion);
        matrix=(DataGridView)dashboard.Controls.Find("vesselMatrix",true).Single();
        Check(matrix.ColumnCount==3 && matrix.RowCount>=4,"J1939 engine comparison");
        VesselWorkspaceTests.Render(dashboard,"vessel-j1939");
        dashboard.Close();
        Click("canTab2");
        Check(table.RowCount==5 && table.Rows[1].Cells[1].Value?.ToString()=="110","Separate current and prior DTCs");
        Render("engine-faults");
        var ecu=Find<ComboBox>("canDevice");
        Check(ecu.Items.Count==2 && ecu.Text.Contains("Port") && ecu.Text.Contains("2 active"),"Name and faults on controller selector");
        query.Text="Engine";
        table.CurrentCell=table[0,1];
        Click("canShowFrames");
        Check(table.RowCount==3 && table[0,0].Value?.ToString()=="500" && table[0,2].Value?.ToString()=="502" &&
            Find<Button>("canReturn").Visible && !Find<Button>("canPlay").Enabled,"Transport frame evidence");
        Render("can-fault-evidence");
        Click("canReturn");
        Check(table.RowCount==2 && query.Text=="Engine" && table.CurrentCell?.RowIndex==1 &&
            table[1,1].Value?.ToString()=="100" && Find<Button>("canPlay").Enabled,"Fault selection or filter lost");
        Click("canClearFilter");
        table.CurrentCell=table[0,4];
        Click("canShowFrames");
        Check(table.RowCount==0 && Find<Label>("canNoResults").Text.Contains("500-frame"),"Evicted frame falsely matched");
        Click("canReturn");
        Check(table.RowCount==5 && table.CurrentCell?.RowIndex==4,"Evicted frame return failed");
        ecu.SelectedIndex=1;
        Check(Find<Label>("canMetric0").Text=="1810 rpm" && table.RowCount==3,"Second ECU status");
        Click("canTab1");
        Check(table.Rows[3].Cells[1].Value?.ToString()=="QSM11","Component ID evidence");
        Render("engine-source");
        Click("canTab3");
        Find<TextBox>("canFilter").Text="61444";
        Check(table.RowCount==60,"Filter raw by PGN");
        Find<TextBox>("canFilter").Clear();
        profiles.SelectedItem=CanProfiles.Raw;
        Wait(()=>profiles.Enabled && table.RowCount==500,"J1939 to raw replay");
        Check(Find<Label>("canMatches").Text.Contains("J1939"),"Engine profile hint");
        profiles.SelectedItem=CanProfiles.Marine;
        Wait(()=>profiles.Enabled && Find<Label>("canMetric0").Text=="1850 rpm","Return to J1939");
        Click("canCloseLog");
        void Complete(Task task)
        {
            Wait(()=>task.IsCompleted,"Database or replay operation timed out");
            task.GetAwaiter().GetResult();
        }
        var testLog=TrafficLog.Inspect(EngineDatabaseTests.Fixture("engine-import-test.csv"),strict:true);
        Complete(form.LoadLog(testLog));
        Check(Find<Label>("canMetric0").Text=="2000 rpm","Extension example");
        Click("canTab4");
        library.SelectedIndex=5;
        Check(table.RowCount==13 && table.Rows[0].Cells[3].Value?.ToString()=="2000 rpm","Volvo controller checklist");
        Render("engine-coverage");
        library.SelectedIndex=6;
        Check(table.RowCount==33,"Controller fault references");
        using(var db=new EngineDatabaseDialog(EngineDatabase.Default,[],0,ViewStyle.For(false))
            {ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new(-26000,-26000)})
        {
            db.Show(form);
            Application.DoEvents();
            var make=db.Controls.Find("importMake",true).OfType<ComboBox>().Single();
            make.Text="Volvo Penta";
            Complete(db.Stage(EngineDatabaseTests.Fixture("test-lab.dbc")));
            make.SelectedIndex=0;
            Complete(db.Stage(EngineDatabaseTests.Fixture("test-annex.csv")));
            Complete(db.Stage(EngineDatabaseTests.Fixture("test-lab.json")));
            Check(db.Candidate.LocalCount==9,"Import dialog preview");
            using var image=new Bitmap(db.Width,db.Height);
            db.DrawToBitmap(image,new Rectangle(Point.Empty,db.Size));
            image.Save(Path.Combine(Runner.OutputDirectory,"engine-import.png"),ImageFormat.Png);
            db.Hide();
            Complete(form.ApplyEngineDatabase(db.Candidate,db.Assignments));
        }
        Check(EngineDatabase.Load(Path.Combine(Runner.OutputDirectory,"ui-j1939.json")).LocalCount==9 &&
            library.SelectedIndex==4 && table.RowCount==EngineDatabase.Default.Definitions.Sum(d=>d.Signals.Length)+9+2,
            "Merged extension reference");
        Render("engine-extensions");
        Click("canTab0");
        var search=Find<TextBox>("canFilter");
        search.Text="LabTorque";
        Check(table.RowCount==1 && table.Rows[0].Cells[2].Value?.ToString()=="-4","Scoped DBC in replay");
        ecu.SelectedIndex=1;
        Check(table.RowCount==0,"Different engine matched scoped signal");
        ecu.SelectedIndex=0;
        search.Clear();
        Render("engine-local");
        Click("canStart");
        Wait(()=>profiles.Enabled && table.RowCount==0,"Imported values survived seek");
        Complete(form.ApplyEngineDatabase(EngineDatabase.Default,[]));
        Check(table.RowCount==0 && EngineDatabase.Load(Path.Combine(Runner.OutputDirectory,"ui-j1939.json")).LocalCount==0,
            "Database clear or position changed");
        Click("canEnd");
        Wait(()=>profiles.Enabled && Find<Label>("canMetric0").Text=="2000 rpm","Rebuild at saved position");
        search.Text="LabTorque";
        Check(table.RowCount==0,"Local signals survived reset");
        search.Clear();
        Click("canCloseLog");
        form.Size=form.MinimumSize;
        profiles.SelectedItem=CanProfiles.Find("orion-jr");
        Render("can-small");
        CheckHeader();
        Check(Find<Panel>("canHome").Height>form.Font.Height*3 && Find<TextBox>("canAddress").Visible,"Small form or ID control");

        using var launch=new CanForm(enginesOnly:true,dark:true,loadSettings:false,
            engineDatabasePath:Path.Combine(Runner.OutputDirectory,"ui-j1939.json"))
            {ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new(-27000,-27000)};
        launch.StartDemo();
        launch.Show(form);
        launch.Size=launch.MinimumSize;
        T Child<T>(string name) where T:Control=>(T)launch.Controls.Find(name,true).Single();
        Wait(()=>Child<ComboBox>("canProfile").Enabled && Child<Label>("canMetric0").Text=="1850 rpm","Direct engine demo");
        Child<Button>("canTab2").PerformClick();
        var compact=Child<DataGridView>("canData");
        Check(compact.RowCount==5 && compact.Height>launch.Font.Height*3,"Compact fault view");
        VesselWorkspaceTests.Render(launch,"can-dark-small");
        Child<Button>("canShowFrames").PerformClick();
        Check(compact.RowCount==3 && Child<Button>("canReturn").Visible,"Compact trace navigation");
        VesselWorkspaceTests.Render(launch,"can-dark-frames");
        launch.Close();
        Wait(()=>!launch.Visible,"Direct demo close");
    }
}
