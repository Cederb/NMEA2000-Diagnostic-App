using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class MarineCentreTests
{
    internal static void Run()
    {
        Replay();
        using var form=new MarineCentre(ViewStyle.For(false),"Workshop",()=>new(Guid.Empty,0,"nmea2000",
            DateTime.UnixEpoch,AnalysisSnapshot.Empty,"No input"))
            {ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(-27000,-27000)};
        Exception? error=null;
        form.Shown+=(_,_)=>form.BeginInvoke(new Action(()=>
        {
            try {Exercise(form);}
            catch(Exception e){error=e;}
            finally {form.Close();}
        }));
        Application.Run(form);
        if(error!=null)throw new Exception("Marine workspace failed",error);
    }

    static void Replay()
    {
        var tape=MarineExample.Create();
        Check(tape.Select(p=>p.Network).Distinct().Count()==6,"Example networks");
        var multi=Path.Combine(Runner.OutputDirectory,"simulation.marine");
        using(var writer=new MarineWriter(multi))
            foreach(var p in tape)writer.Append(p);
        tape=MarineTape.Merge([MarineTape.Read(multi,"File")],false);
        Check(tape.Length==3268 && tape.Select(p=>p.Network).Distinct().Count()==6,"Multi-input round trip");
        var run=new MarineRun();
        var cursor=new FleetReplay(tape);
        cursor.Advance(run,cursor.Start.AddSeconds(3));
        var rpm=run.Signals.Where(v=>v.Metric=="engine.rpm").ToArray();
        Check(rpm.Length==5,"Separate engine sources "+string.Join(",",rpm.Select(x=>x.Network)));
        var source=rpm.Single(v=>v.Network=="Engines"&&v.Address==0);
        var target=rpm.Single(v=>v.Network=="Bridge");
        var link=new GatewayPair(source.Id,target.Id,50,1.2);
        run.Diagnostics.Link(link);
        Comparison Diff()=>run.Diagnostics.Compare(link,run.Signals.ToDictionary(v=>v.Id));
        cursor.Advance(run,cursor.Start.AddSeconds(17));
        Check(Diff().State=="Disagreement" && Diff().Difference==-200 && Diff().Pairs>=8,"Gateway mismatch "+Diff());
        Check(run.Inputs.All(i=>i.Rejected==0) && run.Signals.Count(v=>v.Network=="Backbone"&&v.Alarm)==2,"Simulated alarms");
        Check(!run.Diagnostics.History.Any(f=>f.Check=="Update overdue" &&
            f.Evidence.Any(e=>e.Metric=="engine.previousFaults")),"Historical faults marked overdue");
        Check(run.Switches.Changes.Any(c=>c.After.Network=="Panel"),"Panel transitions");
        Check(run.Flows.Any(e=>e.Role=="battery" && e.OutWh>0 && e.InWh>0) &&
            run.Flows.Any(e=>e.Role=="solar" && e.Watts>200),"Electrical meters");
        Check(run.Signals.Any(v=>v.Network=="Panel" && v.Tentative),"Vendor indications missing");
        cursor.Advance(run,cursor.End);
        Check(Diff().State=="Matched" && run.Diagnostics.History.Any(i=>i.State=="Recovered"&&i.Check.Contains("Gateway")),
            "Gateway recovery missing");
        var job=new ServiceJob("<Hull>","Confidential operator","Job 130","A&B");
        Check(job.Summary.StartsWith("Pending"),"Auto-passed hardware");
        job.Checks[0]=new(job.Checks[0].Name,"Pass","",DateTime.UtcNow);
        try {job.Validate();throw new Exception("Accepted unverified check");}catch(InvalidDataException){}
        job.Checks[0]=job.Checks[0] with {Status="Fail",Evidence="<script>raw</script>"};
        string file=Path.Combine(Runner.OutputDirectory,"trial.service.json");
        job.Save(file);job=ServiceJob.Load(file);
        string safe=ServiceReport.Render(job,run,"Simulation");
        string full=ServiceReport.Render(job,run,"Simulation",true);
        Check(safe.Contains("Failed checks")&&!safe.Contains("Confidential")&&!safe.Contains("Hull")&&
            !safe.Contains("<td>Backbone</td>")&&!safe.Contains("Port engine")&&!safe.Contains("999123456")&&
            !full.Contains("<script>")&&full.Contains("&lt;Hull&gt;")&&full.Contains("A&amp;B"),"Service privacy");
        File.WriteAllText(Path.Combine(Runner.OutputDirectory,"marine-report.html"),safe);
        cursor.Advance(run,cursor.Start,true);
        Check(run.Diagnostics.History.All(i=>i.Started<=cursor.Start) && !run.Switches.Changes.Any() &&
            !run.Signals.Any(v=>v.Utc>cursor.Start),"Seek returned future evidence");
        var raw=new MarinePacket("YD","ydraw",1,cursor.Start,Encoding.ASCII.GetBytes("17:33:21.141 R 09F80115 A0 7D E6 18 C0 05 FB D5"));
        run.Clear();run.Accept(raw);run.Publish(raw.Utc);
        Check(run.Signals.Any(s=>s.Metric=="navigation.latitude"),"RAW gateway");
        run.Accept(raw with {Sequence=2,Data=Encoding.ASCII.GetBytes("17:33:21.141 T 09F80115 00 01")});
        run.Publish(raw.Utc);
        Check(run.Inputs.Single().Rejected==1,"Transmit echo");
        try { MarineTape.Merge([[raw],[raw]],false);throw new Exception("Duplicate source name"); }catch(InvalidDataException){}
        var late=raw with {Network="Other",Utc=raw.Utc.AddSeconds(20)};
        Check(MarineTape.Merge([[raw],[late]],true)[1].Utc==raw.Utc &&
            MarineTape.Merge([[raw],[late]],false)[1].Utc==late.Utc,"Optional alignment");
        Console.WriteLine($"Marine demo · {tape.Length} packets · 6 networks · 200 rpm discrepancy and recovery");
    }

    static void Exercise(MarineCentre form)
    {
        T Find<T>(string name) where T:Control=>(T)form.Controls.Find(name,true).Single();
        void Click(string name)=>Find<Button>(name).PerformClick();
        var table=Find<DataGridView>("fleetGrid");
        void Wait(Func<bool> done)
        {
            var timer=Stopwatch.StartNew();
            while(!done() && timer.Elapsed.TotalSeconds<15){Application.DoEvents();Thread.Sleep(10);}
            Check(done(),"Marine operation timed out · "+Find<Label>("fleetStatus").Text);
        }
        var query=Find<TextBox>("fleetSearch");
        Check(query.Visible && query.Parent!.ClientRectangle.Contains(query.Bounds),"Filter must be on screen");
        Check(Find<TableLayoutPanel>("fleetLanding").Visible && !table.Visible &&
            Find<Button>("fleetInspect").Visible,"Starter guidance");
        VesselWorkspaceTests.Render(form,"marine-welcome");
        form.StartExample(false);
        Wait(()=>Find<Button>("fleetOpen").Enabled);
        Click("fleetPage0");
        Check(table.RowCount==6,"Demo input list · "+Find<Label>("fleetStatus").Text);
        string[] names=["networks","signals","faults","gateways","energy","energy-history","switching","traffic","commission"];
        for(int i=0;i<names.Length;i++)
        {
            Click("fleetPage"+i);
            Check(table.RowCount>0,"No data on "+names[i]);
            VesselWorkspaceTests.Render(form,"marine-"+names[i]);
            if(i==0)
            {
                Click("fleetValues");
                Check(table.RowCount>0 && Enumerable.Range(0,table.RowCount)
                    .All(row=>table[0,row].Value?.ToString()=="Backbone"),"Exact network scope");
                Click("fleetBack"); Check(table.RowCount==6,"Back to networks");
            }
            if(i==1)
            {
                var filter=Find<TextBox>("fleetSearch");
                filter.Text="engine.rpm";
                Check(table.RowCount==5,"Filter signals");
                Check(Find<MarinePlot>("marinePlot").Visible,"Selected signal history");
                table.CurrentCell=table[0,2];
                Click("fleetFind");Check(table.ColumnCount==6 && table.Columns[3].HeaderText=="Kind","View packet");
                Click("fleetBack"); Check(table.RowCount==5 && query.Text=="engine.rpm" &&
                    table.CurrentCell?.RowIndex==2,"Back restores filter and selection");
                Click("fleetClearFilter");Check(query.TextLength==0 && table.RowCount>5,"Clear filter");
            }
            if(i==2)
            {
                query.Text="Gateway · Disagreement";
                Click("fleetInspectPair"); Check(table[2,0].Value?.ToString()=="Disagreement","Open fault pair");
                Click("fleetTranslated");Check(table[1,table.CurrentCell!.RowIndex].Value?.ToString()=="Bridge","Translated evidence");
                Click("fleetBack");Click("fleetBack");Check(query.Text.StartsWith("Gateway"),"Return to original finding");
            }
            if(i==3) Check(table[2,0].Value?.ToString()=="Disagreement","Gateway status");
            if(i is 3 or 4) Check(Find<MarinePlot>("marinePlot").Visible && table.Height>form.Font.Height*3,"Time series view");
            if(i==6){Click("fleetChanges");Check(table.RowCount>0,"Switch change view");}
            if(i==8) Check(table.RowCount==10 && table[1,0].Value?.ToString()=="Pending","Hardware state");
        }
        Exception? dialogError=null;
        form.BeginInvoke(new Action(()=>
        {
            var editor=Application.OpenForms.OfType<MarineEditor>().Single();
            try
            {
                var protocol=(ComboBox)editor.Controls.Find("Protocol",true).Single();
                Check(editor.Controls.Find("COM port or IP address",true).Single().Text=="","No preselected hardware");
                protocol.SelectedIndex=3;
                Check(editor.Controls.Find("Modbus unit",true).Single().Visible &&
                    !editor.Controls.Find("Serial baud",true).Single().Visible,"Modbus fields");
                Check(editor.Controls.Find("marineApply",true).Single().Text=="Start polling","Explicit polling action");
                VesselWorkspaceTests.Render(editor,"marine-input");
                protocol.SelectedIndex=4;
                Check(!editor.Controls.Find("Modbus unit",true).Single().Visible &&
                    editor.Controls.Find("Serial baud",true).Single().Visible,"CAN fields");
                var adapter=(ComboBox)editor.Controls.Find("Interface",true).Single();
                adapter.SelectedItem="UCAN";
                var endpoint=(ComboBox)editor.Controls.Find("COM port or IP address",true).Single();
                Check(adapter.Enabled && endpoint.DropDownStyle==ComboBoxStyle.DropDownList && endpoint.SelectedIndex==-1 &&
                    !editor.Controls.Find("Serial baud",true).Single().Visible &&
                    !editor.Controls.Find("TCP or UDP port",true).Single().Visible,"UCAN endpoint fields");
                VesselWorkspaceTests.Render(editor,"marine-ucan");
                protocol.SelectedIndex=5;
                Check(adapter.Text=="UCAN" && editor.Controls.Find("CAN kbit/s",true).Single().Visible,"CAN rate for UCAN");
                protocol.SelectedItem=CanProfiles.Raw.Name;
                adapter.SelectedItem="CANable";
                Check(editor.Controls.Find("CAN data rate",true).Single().Visible &&
                    editor.Controls.Find("Serial baud",true).Single().Text=="115200","Serial FD settings");
                VesselWorkspaceTests.Render(editor,"marine-canable");
                adapter.SelectedItem=WavePort.Fd;
                Check(endpoint.Items.Count==16 && endpoint.SelectedIndex==-1 &&
                    editor.Controls.Find("CAN data rate",true).Single().Visible,"FD-B channel selection");
                adapter.SelectedItem=WaveNetwork.FdDriver;
                var gateway=(ComboBox)editor.Controls.Find("Gateway connection",true).Single();
                Check(gateway.Visible && editor.Controls.Find("TCP or UDP port",true).Single().Text=="502" &&
                    editor.Controls.Find("CAN data rate",true).Single().Visible,"FD gateway");
                VesselWorkspaceTests.Render(editor,"marine-gateway");
                adapter.SelectedItem=WaveNetwork.Driver;
                Check(!editor.Controls.Find("CAN data rate",true).Single().Visible && gateway.Visible,"Classic gateway");
                adapter.SelectedItem="PCAN";
                Check(!editor.Controls.Find("CAN data rate",true).Single().Visible &&
                    !editor.Controls.Find("Serial baud",true).Single().Visible,"PCAN hid serial settings");
                protocol.SelectedIndex=0;
                Check(adapter.Text=="Serial" && endpoint.DropDownStyle==ComboBoxStyle.DropDown,"Serial interface restored");
                adapter.SelectedItem=InputOptions.SerialServers[0];
                Check(gateway.Visible && editor.Controls.Find("marineApply",true).Single().Text=="Receive serial data","Passive RS485");
                protocol.SelectedIndex=3;
                adapter.SelectedItem=InputOptions.SerialServers[2];
                var framing=(ComboBox)editor.Controls.Find("Modbus framing",true).Single();
                framing.SelectedIndex=1;
                Check(!gateway.Visible && framing.Visible && editor.Controls.Find("TCP or UDP port",true).Single().Text=="4196" &&
                    editor.Controls.Find("marineApply",true).Single().Text=="Start listening","RTU defaults to listen only");
                ((ComboBox)editor.Controls.Find("Modbus operation",true).Single()).SelectedIndex=1;
                Check(editor.Controls.Find("marineApply",true).Single().Text=="Start polling","RTU polling selection");
                VesselWorkspaceTests.Render(editor,"marine-rs485");
            }
            catch(Exception e){dialogError=e;}
            finally {editor.DialogResult=DialogResult.Cancel;}
        }));
        Click("fleetAdd");
        if(dialogError!=null)throw dialogError;
        form.BeginInvoke(new Action(()=>
        {
            var editor=Application.OpenForms.OfType<MarineEditor>().Single();
            try
            {
                var privacy=(ComboBox)editor.Controls.Find("Report contents",true).Single();
                Check(privacy.SelectedIndex==0,"Default redacted");
                VesselWorkspaceTests.Render(editor,"marine-report-review");
                privacy.SelectedIndex=1;
                Check(editor.Controls.Find("marineApply",true).Single().Text.Contains("private"),"Private copy warning");
            }
            catch(Exception e){dialogError=e;}
            finally {editor.DialogResult=DialogResult.Cancel;}
        }));
        Click("fleetExport");
        if(dialogError!=null)throw dialogError;
        form.MoveTo(1);Wait(()=>Find<Button>("fleetOpen").Enabled);
        Click("fleetPage3");Check(table[2,0].Value?.ToString()=="Matched","Replay at end");
        form.Size=form.MinimumSize;
        Click("fleetPage1");
        Check(Find<Button>("fleetChart").Visible,"Chart available at minimum size");
        form.BeginInvoke(new Action(()=>
        {
            var chart=Application.OpenForms.OfType<Form>().Single(f=>f.Name=="fleetChartWindow");
            try{VesselWorkspaceTests.Render(chart,"marine-chart");}
            catch(Exception e){dialogError=e;}
            finally{chart.Close();}
        }));
        Click("fleetChart");if(dialogError!=null)throw dialogError;
        Click("fleetPage8");VesselWorkspaceTests.Render(form,"marine-small");
        Check(table.Height>form.Font.Height*3,"Minimum-size view clipped");
        Click("fleetCurrent");Check(table.RowCount==1,"Current session");
    }
}
