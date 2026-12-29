using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    readonly Button benchButton;
    BenchWorkspace bench=new();
    BenchForm? benchWindow;
    void CloseBench()
    {
        bench.Stop();
        benchWindow?.Close();
        benchWindow=null;bench=new();
    }
    void OpenBench()
    {
        if(busy||closing||receivers.Count!=0)return;
        if(benchWindow is {IsDisposed:false}){benchWindow.Activate();return;}
        playing=false;Buttons();
        try
        {
            benchWindow=new(style,bench,replay?.EngineTracks(),()=>OpenFiles(true),AgentSettings,InspectBench,()=>OpenOutput(true));
            benchWindow.FormClosed+=(_,_)=>{
                bench.Stop();
                if(!run.Inputs.Any(i=>i.Count>0))StopSharing();
                benchWindow=null;
            };
            if(!ShowInTaskbar)
            {
                benchWindow.ShowInTaskbar=false;
                benchWindow.StartPosition=FormStartPosition.Manual;
                benchWindow.Location=Location;
            }
            benchWindow.Show(this);
        }
        catch(Exception ex){Message(ex.Message,true);}
    }
    void InspectBench(MarinePacket[] trace)
    {
        if(busy||closing||receivers.Count!=0||trace.Length==0)return;
        bool hardware=bench.Physical;
        int limit=bench.Plan?.Spec.Tolerance??50;
        bench.Stop();
        Reset();mode=hardware?"Independent bench monitor":"Virtual bench · simulation";
        replay=new(trace);
        replay.Advance(run,replay.End);
        var source=run.Signals.FirstOrDefault(v=>v.Network==BenchTrace.Bus&&v.Metric=="engine.rpm");
        var target=run.Signals.FirstOrDefault(v=>v.Network==BenchTrace.Bridge&&v.Metric=="engine.rpm" &&
            v.Instance==source?.Instance+1);
        if(source!=null && target!=null)
        {
            foreach(var rpm in run.Signals.Where(v=>v.Network==BenchTrace.Bus&&v.Metric=="engine.rpm"))
            {
                var response=run.Signals.FirstOrDefault(v=>v.Network==BenchTrace.Bridge&&v.Metric=="engine.rpm" &&
                    v.Instance==rpm.Instance+1);
                if(response!=null)run.Diagnostics.Link(new(rpm.Id,response.Id,limit,0.6));
            }
            run.Diagnostics.Update(run.Now,run.Signals);
        }
        Buttons();Navigate(target!=null?3:run.Signals.Length>0?1:7);Render();
    }
}

internal sealed partial class BenchForm : Form
{
    readonly ViewStyle style;
    readonly BenchWorkspace workspace;
    readonly BenchRecording? recording;
    readonly ComboBox mode=ViewUi.Choice("Scenario",128,"Synthetic","Recorded","Hybrid","Discovery","Signals"),
        engine=ViewUi.Choice("Engine",125,"Port","Starboard","Both"),
        target=ViewUi.Choice("Target",162,"Simulated gateway","Panel check"),
        track=ViewUi.Choice("Track",304,"Open a recording first");
    readonly NumericUpDown start=Number("Start seconds",0,86400,0),offset=Number("Gateway error",-1000,1000,0),
        tolerance=Number("Tolerance",0,1000,50),settle=Number("Settling",0,5000,400),delay=Number("Bridge delay",0,500,60),
        observed=Number("Observed value",-1000000000,1000000000,0);
    readonly DataGridView steps=new(){Name="benchSteps"},results=new(){Name="benchChecks",ReadOnly=true};
    readonly TabControl tabs=new(){Name="benchTabs",Dock=DockStyle.Fill};
    readonly Label state=new(){Name="benchState",AutoSize=true},notice=new(){Name="benchNotice",Dock=DockStyle.Fill,
        AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft,UseMnemonic=false};
    readonly CheckBox paced=new(){Text="Real time",AutoSize=true,Anchor=AnchorStyles.Left};
    readonly CheckBox delegateRun=new(){Text="For agent",AutoSize=true,Anchor=AnchorStyles.Left,Visible=false};
    readonly Button preview,run,stop,save,inspect,recordValue,approve;
    readonly FlowLayoutPanel configuration,options,edit,panelTools;
    readonly Label editingHint=ViewUi.Caption(""),startLabel=ViewUi.Caption("Start (s)");
    readonly Panel graph=new(){Name="benchCurve",Dock=DockStyle.Fill,Margin=Padding.Empty};
    readonly Timer timer=new(){Interval=150};
    readonly ToolTip tips=new();
    int revision=-1,resultCount=-1;
    bool filling,dirty;
    BenchPlan? shown;
    int P(int n)=>this.Px(n);
    static NumericUpDown Number(string name,int min,int max,int value)=>new(){AccessibleName=name,
        Minimum=min,Maximum=max,Value=value,Width=75,Margin=new(0,4,10,2)};
    internal BenchForm(ViewStyle palette,BenchWorkspace session,BenchRecording? file,Action open,Action share,
        Action<MarinePacket[]> review,Action? activeOutput=null)
    {
        workspace=session;recording=file;style=palette;
        Name="bench";Text="Test bench   ·   Marine instruments and CAN";Font=new Font("Segoe UI",9.5f);
        AutoScaleMode=AutoScaleMode.Dpi;BackColor=style.Background;ForeColor=style.Ink;
        StartPosition=FormStartPosition.CenterParent;
        var area=Screen.FromControl(this).WorkingArea;
        ClientSize=new(Math.Min(P(1180),area.Width-45),Math.Min(P(760),area.Height-90));
        MinimumSize=new(Math.Min(P(860),area.Width-45),Math.Min(P(600),area.Height-50));
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=8,Padding=new(P(14)),Margin=Padding.Empty};
        root.ColumnStyles.Add(new(SizeType.Percent,100));
        for(int i=0;i<8;i++)root.RowStyles.Add(i switch {
            3=>new(SizeType.Absolute,P(124)),4=>new(SizeType.Percent,100),5=>new(SizeType.Absolute,P(44)),_=>new(SizeType.AutoSize)});
        Control Row(int i,Control control){root.Controls.Add(control,0,i);return control;}
        FlowLayoutPanel Line(int i,params Control[] controls)
        {
            var bar=ViewUi.Tools("benchRow"+i);
            bar.Controls.AddRange(controls);ViewUi.StyleTools(bar,style);Row(i,bar);return bar;
        }
        Button Button(string id,string text,Action action)=>ViewUi.Button("bench"+id,text,()=>Try(action));
        Label L(string text)=>ViewUi.Caption(text);
        var title=L("Test bench");title.Font=new Font(Font.FontFamily,13,FontStyle.Bold);
        title.Margin=new(0,0,P(16),0);
        state.Padding=new(P(9),P(6),P(9),P(6));state.Margin=new(0,0,P(16),0);
        var fileButton=Button("Open","Open recording…",()=>{if(!workspace.Running)open();});
        var agentButton=Button("Share","AI sharing…",share);
        Line(0,title,state,stop=Button("Stop","Stop simulation",workspace.Stop),
            Button("Nav","Navigation & wind",()=>LoadSignals(0)),
            Button("Custom","Edit signals…",()=>tabs.SelectedTab=instruments),fileButton,
            Button("Load","Load test…",LoadScenario));
        foreach(Button button in stop.Parent!.Controls.OfType<Button>())button.UseMnemonic=false;
        tips.SetToolTip(stop,"End the test immediately. Your scenario settings are kept.");
        if(file?.Tracks.Length>0){track.Items.Clear();track.Items.AddRange(file.Tracks);track.SelectedIndex=0;}
        mode.Width=P(120);engine.Width=P(110);target.Width=P(162);
        track.Width=P(258);track.DropDownWidth=P(485);
        foreach(var n in new[]{start,tolerance,offset,settle,delay,observed})n.Width=P(72);
        configuration=Line(1,L("Source"),mode,L("Engine"),engine,L("Check"),target,track,startLabel,start);
        options=Line(2,L("± rpm"),tolerance,L("Settle (ms)"),settle,L("Error (rpm)"),offset,
            L("Delay (ms)"),delay,Button("Sweep","RPM steps",()=>Fill(BenchSpec.Example())),
            Button("Gap","Ramp + gap",()=>Fill(new([new(5,800,2500),new(3,Gap:true),new(3,Unavailable:true),new(5,800)]))));
        Row(3,graph);graph.BackColor=style.Surface;graph.Paint+=Draw;
        graph.Resize+=(_,_)=>graph.Invalidate();
        Row(4,tabs);
        SetupGrid(steps);SetupGrid(results);
        var setup=new TabPage("Steps"){BackColor=style.Surface};
        var output=new TabPage("Results"){BackColor=style.Surface};tabs.TabPages.AddRange([setup,output]);
        edit=ViewUi.Tools("benchEdit");edit.Dock=DockStyle.Bottom;edit.Padding=new(P(5));
        edit.Controls.AddRange([Button("Add","+ Step",()=>{if(steps.RowCount<24)steps.Rows.Add("5");Changed();}),
            Button("Remove","Remove",()=>{if(steps.CurrentRow!=null && steps.RowCount>1)steps.Rows.Remove(steps.CurrentRow);Changed();}),
            editingHint]);
        ViewUi.StyleTools(edit,style);
        panelTools=ViewUi.Tools("benchVisual");panelTools.Dock=DockStyle.Bottom;panelTools.Padding=new(P(5));
        observed.DecimalPlaces=3;observed.Width=P(135);
        panelTools.Controls.AddRange([L("Observed value"),observed,recordValue=Button("Reading","Record reading",RecordReading),
            L("Select an unchecked panel row. Simulated tests are rehearsals.")]);
        ViewUi.StyleTools(panelTools,style);
        setup.Controls.Add(steps);setup.Controls.Add(edit);output.Controls.Add(results);output.Controls.Add(panelTools);
        BuildEditor();
        Row(5,notice);
        var launch=Button("ActiveOutput","Active output…",()=>{
            if(workspace.Running)throw new InvalidOperationException("Stop the simulation first.");
            if(dirty||workspace.Trace==null)Prepare();
            activeOutput?.Invoke();
        });
        launch.Visible=activeOutput!=null;
        Line(6,preview=Button("Preview","Preview",Prepare),run=Button("Run","Run simulation",Start),
            paced,inspect=Button("Inspect","Inspect in Marine",()=>review(workspace.Tape())),
            save=Button("Save","Save evidence…",Save),launch,agentButton,approve=Button("Physical","Physical output…",Physical),delegateRun);
        delegateRun.Visible=BenchStation.Qualified.Length==1;
        style.StyleButton(run,true);stop.ForeColor=style.Error;stop.FlatAppearance.BorderColor=style.Error;
        approve.Enabled=approve.Visible=BenchStation.Qualified.Length>0;
        var hold=L(approve.Enabled?"Physical output requires a separate local approval per run.":
            activeOutput==null?"Simulation only · No hardware output.":"Run simulation stays offline. Active output opens a separate target and message review.");
        hold.Name="benchScope";
        hold.ForeColor=style.Muted;Row(7,hold);
        Controls.Add(root);
        void FitWindow()
        {
            bool narrow=ClientSize.Width<P(950);
            title.Visible=ClientSize.Width>=P(1010);
            root.RowStyles[3].Height=ClientSize.Height<P(660)?P(70):P(115);
            foreach(var n in new[]{tolerance,offset,settle,delay})n.Width=P(narrow?62:72);
        }
        Resize+=(_,_)=>FitWindow();FitWindow();
        tips.SetToolTip(tolerance,"Allowed difference between the expected and measured engine speed in rpm.");
        tips.SetToolTip(offset,"Add this rpm error to the simulated gateway reading.");
        tips.SetToolTip(settle,"Wait this many milliseconds after a change before testing the response.");
        tips.SetToolTip(delay,"Delay the simulated gateway by this many milliseconds.");
        tips.SetToolTip(paced,"Run at real elapsed time. Clear to complete the simulation at full speed.");
        foreach(var c in new[]{mode,track,engine,target})c.SelectedIndexChanged+=(_,_)=>Changed();
        foreach(var n in new[]{start,tolerance,offset,settle,delay})n.ValueChanged+=(_,_)=>Changed();
        steps.CellValueChanged+=(_,_)=>Changed();
        steps.CellBeginEdit+=(_,_)=>Changed();
        steps.CurrentCellDirtyStateChanged+=(_,_)=>{if(steps.CurrentCell is DataGridViewComboBoxCell && steps.IsCurrentCellDirty)
            steps.CommitEdit(DataGridViewDataErrorContexts.Commit);};
        FormClosed+=(_,_)=>workspace.Stop();
        timer.Tick+=(_,_)=>RefreshBench();
        tips.SetToolTip(approve,BenchStation.Hold);
        if(session.Plan==null)
        {
            if(file?.Tracks.FirstOrDefault() is {} first)
            {
                int begin=first.Samples[0].Ms/1000;
                int seconds=Math.Clamp(first.Samples[^1].Ms/1000-begin+1,1,30);
                Fill(new([new(seconds)],"recorded",first.Instance==1?"starboard":"port",Start:Math.Min(86400,begin)));
                Try(Prepare);
            }
            else {Fill(BenchSpec.Example());Prepare();}
        }
        else Fill(session.Plan.Spec);
        RefreshBench();timer.Start();
        void Start()
        {
            steps.EndEdit();
            if(dirty||workspace.Execution!=null || workspace.Trace==null)Prepare();
            workspace.Start(workspace.Plan!.Id,Guid.NewGuid().ToString("N"),paced.Checked,false,false,default);
            tabs.SelectedIndex=1;RefreshBench();
        }
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing){timer.Dispose();tips.Dispose();}
        base.Dispose(disposing);
    }
    void SetupGrid(DataGridView grid)
    {
        grid.Dock=DockStyle.Fill;grid.AllowUserToAddRows=grid.AllowUserToDeleteRows=grid.RowHeadersVisible=false;
        grid.AllowUserToResizeRows=false;grid.BackgroundColor=style.Surface;grid.GridColor=style.Line;
        grid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;grid.BorderStyle=BorderStyle.None;
        grid.DefaultCellStyle=new(){BackColor=style.Surface,ForeColor=style.Ink,SelectionBackColor=style.Tint,SelectionForeColor=style.Ink};
        grid.AlternatingRowsDefaultCellStyle.BackColor=style.Background;grid.EnableHeadersVisualStyles=false;
        grid.ColumnHeadersDefaultCellStyle=new(){BackColor=style.Tint,ForeColor=style.Ink};
        grid.RowTemplate.Height=P(29);grid.ColumnHeadersHeight=P(31);grid.MultiSelect=false;
        grid.ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        if(grid==results)grid.SelectionMode=DataGridViewSelectionMode.FullRowSelect;
        string[] columns=grid==steps?["Time (s)","RPM","End rpm","2nd rpm","Oil kPa","Coolant °C","Volts","Low oil","Hot","Signal","Expect rpm"]:
            ["Step","Instance","Check","Expected","Observed","Max error","Samples","Evidence","Outcome"];
        foreach(string col in columns)
        {
            DataGridViewColumn field=col=="Signal"?new DataGridViewComboBoxColumn{DataSource=new[]{"Normal","Gap","N/A"}}:
                new DataGridViewTextBoxColumn();
            field.HeaderText=field.Name=col;field.SortMode=DataGridViewColumnSortMode.NotSortable;
            field.MinimumWidth=P(col switch{"Outcome" or "Evidence"=>150,"Check"=>110,"Signal" or "Coolant °C" or "Expect rpm"=>84,_=>60});
            field.FillWeight=field.MinimumWidth;
            grid.Columns.Add(field);
        }
    }
    void Try(Action action)
    {
        try{action();if(!IsDisposed)RefreshBench();}
        catch(Exception ex){Tell(ex.Message,true);}
    }
    void Tell(string text,bool error=false)
    {
        notice.Text=text;notice.ForeColor=error?style.Error:style.Muted;tips.SetToolTip(notice,text);
    }
    void Fill(BenchSpec spec)
    {
        filling=true;
        try
        {
            mode.SelectedIndex=Array.IndexOf(new[]{"synthetic","recorded","hybrid","discovery","signals"},spec.Mode);
            signals.Rows.Clear();
            if(spec.Channels!=null)foreach(var c in spec.Channels)AddField(c);
            engine.SelectedIndex=spec.Engine switch{"port"=>0,"starboard"=>1,_=>2};
            target.SelectedIndex=spec.Target=="panel"?1:0;track.SelectedIndex=Math.Min(spec.Track-1,track.Items.Count-1);
            start.Value=spec.Start;offset.Value=spec.GatewayOffset;tolerance.Value=spec.Tolerance;
            settle.Value=spec.SettleMs;delay.Value=spec.DelayMs;
            steps.Rows.Clear();
            static string Flag(bool? value)=>value==null?"":value.Value?"1":"0";
            foreach(var s in spec.Steps)steps.Rows.Add(s.Seconds,s.Rpm.ToString()!,s.EndRpm.ToString()!,s.SecondRpm.ToString()!,
                s.OilKpa.ToString()!,s.CoolantC.ToString()!,s.Volts.ToString()!,
                Flag(s.LowOil),Flag(s.Hot),s.Gap?"Gap":s.Unavailable?"N/A":"Normal",s.ExpectedRpm.ToString()!);
        }
        finally{filling=false;}
        Changed();tabs.SelectedIndex=0;
    }
    void Changed()
    {
        if(filling)return;
        if(workspace.Status().Approved)workspace.Revoke();
        if(tabs.SelectedIndex==1 && !workspace.Running)tabs.SelectedIndex=0;
        dirty=true;
        bool selected=mode.SelectedIndex is 1 or 2;
        bool discovery=mode.SelectedIndex==3,only=mode.SelectedIndex==4;
        track.Visible=selected;
        start.Visible=startLabel.Visible=selected||only;
        if(!Equals(target.Items[0],only?"Field checks":"Simulated gateway"))
        {
            filling=true;
            int check=target.SelectedIndex;
            target.Items[0]=only?"Field checks":"Simulated gateway";
            target.SelectedIndex=check;
            filling=false;
        }
        bool durations=mode.SelectedIndex==1 || discovery || only;
        instruments.Text="Signals  "+signals.RowCount;
        offset.Enabled=delay.Enabled=target.SelectedIndex==0&&!discovery&&!only;
        tolerance.Enabled=!discovery&&!only;
        if(selected && engine.SelectedIndex==2)engine.SelectedIndex=0;
        engine.Enabled=!discovery&&!only;target.Enabled=!discovery;
        edit.Visible=!discovery;
        editingHint.Text=only?"Set durations here. Choose Signals to configure instruments and waveforms.":
            mode.SelectedIndex==1?"Recorded mode preserves complete engine PGNs. Choose Hybrid to edit individual readings.":
            "Blanks keep recorded values or use defaults. Set flags to 1 or 0.";
        steps.Columns[3].Visible=!durations && engine.SelectedIndex==2;
        if(mode.SelectedIndex==3 && steps.RowCount>1)
        {filling=true;steps.Rows.Clear();steps.Rows.Add("5");filling=false;}
        for(int i=1;i<steps.ColumnCount;i++)
        {
            steps.Columns[i].ReadOnly=durations && !(only && i==9);
            if(i!=3)steps.Columns[i].Visible=!durations || only && i==9;
        }
        graph.Invalidate();
        save.Enabled=inspect.Enabled=approve.Enabled=recordValue.Enabled=false;
        Tell(selected && recording?.Tracks.Length is not >0?"Open a recording with NMEA 2000 engine data first.":
            mode.SelectedIndex==3?"Preview discovery to inspect address claims, identity, supported PGNs and heartbeat.":
            "Preview to apply changes and check traffic. Run starts a fresh virtual test.");
    }
    BenchStep Step(DataGridViewRow row)
    {
        string? Value(int i)=>row.Cells[i].Value?.ToString()?.Trim() is {Length:>0} s?s:null;
        int? Int(int i)=>Value(i) is string s?int.Parse(s):null;
        double? Real(int i)=>Value(i) is string s?double.Parse(s.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture):null;
        bool? Flag(int i)=>Value(i) switch{null=>null,"0"=>false,"1"=>true,_=>throw new ArgumentException("Enter 1, 0 or a blank flag.")};
        int seconds=Int(0)??throw new ArgumentException("Every row needs a duration.");
        if(mode.SelectedIndex is 1 or 3)return new(seconds);
        if(mode.SelectedIndex==4)return new(seconds,Gap:Value(9)=="Gap",Unavailable:Value(9)=="N/A");
        return new(seconds,Int(1),Int(2),Real(4),Real(5),Real(6),Flag(7),Flag(8),Value(9)=="Gap",Value(9)=="N/A",
            engine.SelectedIndex==2?Int(3):null,Int(10));
    }
    void Prepare()
    {
        steps.EndEdit();signals.EndEdit();
        var spec=new BenchSpec(steps.Rows.Cast<DataGridViewRow>().Select(Step).ToArray(),
            mode.Text.ToLowerInvariant(),engine.Text.ToLowerInvariant(),track.SelectedIndex+1,(int)start.Value,
            (int)tolerance.Value,(int)settle.Value,offset.Enabled?(int)offset.Value:0,
            target.SelectedIndex==1?"panel":"gateway",(int)delay.Value,
            signals.RowCount==0||mode.SelectedIndex==3?null:signals.Rows.Cast<DataGridViewRow>().Select(ReadField).ToArray());
        workspace.Prepare(spec,recording,default);
        shown=workspace.Plan;dirty=false;
        workspace.Preview(shown!.Id,default);RefreshBench();
    }
    void RecordReading()
    {
        if(results.CurrentRow?.Tag is BenchCheck row)workspace.Observe(row.Step,row.Instance,(double)observed.Value,row.Check);
    }
    void Physical()
    {
        if(dirty||shown==null || shown!=workspace.Plan || BenchStation.Qualified.Length!=1)
            throw new InvalidOperationException("Preview the exact scenario with a qualified fixture.");
        var fixture=BenchStation.Qualified.Single();
        string id=shown.Id;
        bool agent=delegateRun.Checked;
        string action=agent?"Authorize this plan for the current attached agent once within 30 seconds?":"Start physical output now?";
        var reply=MessageBox.Show(this,$"Confirm an isolated, terminated bench and independent emergency stop.\n{fixture.Id} · {shown.Spec.Mode} · {shown.DurationMs/1000}s · {shown.Messages.Length} reports\n\n{action}",
            "Physical transmission",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2);
        if(reply!=DialogResult.Yes)return;
        workspace.Approve(fixture,id,agent);
        if(!agent)workspace.Start(id,Guid.NewGuid().ToString("N"),true,true,false,default);
    }
    void LoadScenario()
    {
        if(workspace.Running)return;
        using var pick=new OpenFileDialog{Filter="Bench test report|*.json"};
        if(pick.ShowDialog(this)!=DialogResult.OK || workspace.Running)return;
        if(new FileInfo(pick.FileName).Length>1048576)throw new ArgumentException("Choose a test report up to 1 MiB.");
        using var doc=JsonDocument.Parse(File.ReadAllBytes(pick.FileName));
        if(doc.RootElement.GetProperty("version").GetInt32()!=1 ||
            doc.RootElement.GetProperty("plan").Deserialize<BenchSpec>(AgentReply.Json) is not {} spec)
            throw new ArgumentException("Unsupported bench test.");
        spec.Validate();
        if(spec.UsesRecording && recording==null)throw new ArgumentException("Open the original recording first.");
        if(spec.Mode is "recorded" or "hybrid" && spec.Track>recording!.Tracks.Length)
            throw new ArgumentException("Selected track unavailable.");
        Fill(spec);Prepare();
        if(spec.UsesRecording)Tell("Verify the selected recording and fields before running this test.");
    }
    void Save()
    {
        using var pick=new SaveFileDialog{Filter="Test report with measurements|*.json|Packet trace (private)|*.marine",
            FileName="Bench-"+DateTime.Now.ToString("yyyyMMdd-HHmmss"),AddExtension=true};
        var plan=workspace.Plan;
        if(pick.ShowDialog(this)!=DialogResult.OK || plan!=workspace.Plan)return;
        if(pick.FilterIndex==1)
        {
            var report=new{version=1,plan=plan?.Spec,status=workspace.Status(),results=workspace.Results(),
                estimatedPeakPercent=workspace.Trace?.PeakPercent};
            File.WriteAllText(pick.FileName,JsonSerializer.Serialize(report,new JsonSerializerOptions(AgentReply.Json){WriteIndented=true}));
        }
        else
        {
            using var log=new MarineWriter(pick.FileName);
            foreach(var p in workspace.Tape())log.Append(p);
        }
        Tell("Saved "+Path.GetFileName(pick.FileName));
    }
}
