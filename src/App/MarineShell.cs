using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    TableLayoutPanel shellRoot=null!;
    readonly Panel shellBar=new(){Dock=DockStyle.Fill,Margin=Padding.Empty,Name="fleetCommandArea"};
    readonly Label modeBadge=new(){Name="fleetMode",AutoSize=true,Anchor=AnchorStyles.Left,UseMnemonic=false};
    FlowLayoutPanel header=null!;
    Label brand=null!;
    Button toolsButton=null!,findButton=null!,analysisButton=null!,libraryButton=null!,railSwitch=null!;
    readonly Panel operationStrip=new(){Name="fleetOperation",Dock=DockStyle.Top,Margin=Padding.Empty,Visible=false};
    readonly Label operation=Line("fleetOperationText");
    readonly FlowLayoutPanel healthStrip=ViewUi.Tools("fleetHealth");
    readonly Panel alertStrip=new(){Name="fleetAlert",Dock=DockStyle.Top,Margin=Padding.Empty,Visible=false};
    readonly Label alert=Line("fleetAlertText");
    Button healthButton=null!,fileButton=null!,reviewButton=null!,dismissButton=null!;
    readonly HashSet<(LiveConnection,long)> remembered=[];
    string recordingPath="",recordOutcome="",recordAlert="";
    bool finalizing,layingOut;
    bool? railExpanded;
    readonly int[] everyday=[0,1,12,7,2,11,9];
    static readonly string[] originalPages=["Networks","Signals","Fault history","Gateways","Energy flow","Energy history","Switching","Traffic","Commissioning","Connections","Topology","Dashboard","Equipment","Activity & AI","Search"];

    void ConfigureShell(FlowLayoutPanel top)
    {
        shellRoot.RowStyles[0]=new(SizeType.Absolute,P(46));
        brand.Font=new Font(Font.FontFamily,12,FontStyle.Bold);
        top.Padding=new(P(12),P(6),0,P(6));
        top.Controls.Add(findButton=ViewUi.Button("fleetGlobalFind","Search  Ctrl+K",()=>StartSearch()));
        top.Controls.Add(toolsButton=ViewUi.Button("fleetTools","Tools ▾",ToolsMenu));
        top.Controls.SetChildIndex(findButton,2);
        operationStrip.Height=P(41);operationStrip.Padding=new(P(12),P(4),P(12),P(4));
        operationStrip.Controls.Add(operation);operationStrip.Controls.Add(haltButton);
        haltButton.Dock=DockStyle.Right;
        operation.Font=new Font(Font,FontStyle.Bold);

        healthStrip.Padding=new(P(9),P(2),P(5),P(2));healthStrip.Visible=false;
        healthStrip.Controls.Add(healthButton=ViewUi.Button("fleetReceiverHealth","",()=>Navigate(9)));
        healthStrip.Controls.Add(fileButton=ViewUi.Button("fleetFileHealth","",RecordingDetails));
        foreach(Button b in healthStrip.Controls){b.UseMnemonic=false;b.Margin=Padding.Empty;b.Padding=new(P(4),0,P(4),0);b.MinimumSize=new(0,P(26));}

        alertStrip.Height=P(41);alertStrip.Padding=operationStrip.Padding;
        alertStrip.Controls.Add(alert);
        alertStrip.Controls.Add(reviewButton=ViewUi.Button("fleetReviewFile","Review file…",RecordingDetails));
        alertStrip.Controls.Add(dismissButton=ViewUi.Button("fleetDismissFile","Dismiss",()=>{
            if(writer==null){recordOutcome=recordingFault="";Footer();}
        }));
        reviewButton.Dock=dismissButton.Dock=DockStyle.Right;
        // Use the rendered flow heights. Nested autosizing panels otherwise measure
        // their controls at minimum width and reserve several empty toolbar rows.
        ConfigureMedia();
        shellBar.Controls.AddRange([alertStrip,mediaStrip,healthStrip,operationStrip,top]);
        void Fit(object? sender,EventArgs args)
        {
            if(!IsHandleCreated||Disposing||IsDisposed)return;
            int height=top.Height+(mediaStrip.Visible?mediaStrip.Height:0)+(operationStrip.Visible?operationStrip.Height:0)+
                (healthStrip.Visible?healthStrip.Height:0)+(alertStrip.Visible?alertStrip.Height:0);
            if(shellRoot.RowStyles[0].Height!=height)shellRoot.RowStyles[0].Height=height;
        }
        foreach(Control row in shellBar.Controls){row.SizeChanged+=Fit;row.VisibleChanged+=Fit;}
        Shown+=Fit;
        tips.SetToolTip(healthButton,"Show per-input health, dropped packets, rates and timing");
        tips.SetToolTip(fileButton,"Show recording scope, disk space and confirmed writes");
    }
    void EnableDesktopShell(bool preferences)
    {
        library=RecordingLibrary.Create(preferences);
        shellRoot.ColumnStyles[0]=new(SizeType.Absolute,0);
        pages[0]="Overview";pages[2]="Faults";pages[11]="Charts";pages[12]="Devices";
        pages[13]="Activity & AI";
        setupButton.Text=setupButton.AccessibleName="Vessel ▾";
        Button RailButton(string name,string icon,string label,Action action)
        {
            var b=new RouteTile(this,icon,label,""){Name=name,Text=label,AccessibleName=label,UseMnemonic=false,
                Cursor=Cursors.Hand,FlatStyle=FlatStyle.Flat,AutoSize=false};
            b.Click+=(_,_)=>action();rail.Controls.Add(b);tips.SetToolTip(b,label);return b;
        }
        rail.SuspendLayout();
        railSwitch=RailButton("fleetRailToggle","switch","Navigation",()=>{
            railExpanded=rail.Width<P(100);UpdateShellLayout();
        });
        analysisButton=RailButton("fleetAnalysis","marine","Analysis ▾",AnalysisMenu);
        libraryButton=RailButton("fleetLibrary","history","Recordings",OpenLibrary);
        foreach(var b in navigation){b.Visible=false;tips.SetToolTip(b,pages[Array.IndexOf(navigation,b)]);}
        foreach(var g in groups)g.Visible=false;
        int n=0;
        rail.Controls.SetChildIndex(railSwitch,n++);
        foreach(var i in everyday)
        {
            var b=navigation[i];b.Visible=true;b.Text=b.AccessibleName=pages[i];rail.Controls.SetChildIndex(b,n++);
        }
        rail.Controls.SetChildIndex(analysisButton,n++);rail.Controls.SetChildIndex(libraryButton,n);
        rail.ResumeLayout();
    }
    void StyleHeader()
    {
        StyleMedia();
        header.BackColor=style.Surface;brand.ForeColor=style.Ink;
        foreach(Button b in header.Controls.OfType<Button>())
        {
            style.StyleButton(b);
            b.FlatAppearance.BorderSize=b==record||b==restart||b==stop?1:0;
            if((b==record||b==restart)&&!SystemInformation.HighContrast)
            {
                b.BackColor=style.Accent;b.ForeColor=night?style.Background:Color.White;
                b.FlatAppearance.MouseOverBackColor=b.FlatAppearance.MouseDownBackColor=style.Accent;
            }
        }
        foreach(var b in new[]{healthButton,fileButton,reviewButton,dismissButton,haltButton})style.StyleButton(b);
        healthButton.FlatAppearance.BorderSize=fileButton.FlatAppearance.BorderSize=0;
        healthButton.BackColor=fileButton.BackColor=healthStrip.BackColor=style.Tint;
        operationStrip.BackColor=SystemInformation.HighContrast?style.Surface:night?Color.FromArgb(73,51,13):Color.FromArgb(255,239,201);
        operation.ForeColor=style.Warn;haltButton.ForeColor=haltButton.FlatAppearance.BorderColor=style.Warn;
        modeBadge.ForeColor=style.Accent;modeBadge.BackColor=style.Tint;
    }
    void UpdateBadge()
    {
        string label=benchActive?(bench.Physical?"PHYSICAL":"VIRTUAL"):
            receivers.Count>0?(receivers.All(c=>c.Finished)?"OFFLINE":"LIVE"):
            mode.StartsWith("Simulation")||mode.Contains("Virtual bench")?"SIMULATION":
            replay!=null?"REPLAY":inLiveRun?"STOPPED":following&&!IdleSession&&last!=null?"SESSION":"READY";
        if(modeBadge.Text!=label)modeBadge.Text=modeBadge.AccessibleName=label;
        modeBadge.ForeColor=label is "OFFLINE" or "PHYSICAL"?style.Error:style.Accent;
        modeBadge.BackColor=label=="OFFLINE"?style.Surface:style.Tint;
    }
    void UpdateShellLayout()
    {
        if(layingOut||!started||IsDisposed)return;
        layingOut=true;
        try
        {
            var welcome=page==0&&IdleSession&&!Filtered;
            int width=ClientSize.Width;
            if(primary)
            {
                bool full=railExpanded??width>=P(1070);
                rail.Visible=!welcome;
                int w=welcome?0:P(full?176:54);
                if(shellRoot.ColumnStyles[0].Width!=w)
                    shellRoot.ColumnStyles[0]=new(SizeType.Absolute,w);
                if(body.Left!=w)shellRoot.PerformLayout();
                rail.Padding=new(P(6),P(7),0,0);
                int h=Math.Clamp((rail.ClientSize.Height-rail.Padding.Vertical)/10-P(2),P(28),P(39));
                foreach(var b in rail.Controls.OfType<Button>())
                {
                    b.Size=new(P(full?161:40),h);b.Margin=new(0,0,0,P(2));
                }

                railSwitch.Text=railSwitch.AccessibleName=full?"Collapse menu":"Expand menu";
                tips.SetToolTip(railSwitch,railSwitch.Text);
                brand.Text=string.IsNullOrWhiteSpace(vesselName)||welcome?"Marine diagnostics":
                    vesselName.Length>22?vesselName[..21]+"…":vesselName;
                brand.Visible=welcome||width>=P(1200)&&receivers.Count==0;
                current.Visible=!welcome&&width>=P(1190);
                connect.Visible=!welcome&&page==9&&width>=P(1080)&&receivers.Count==0;
                open.Visible=benchButton.Visible=agent.Visible=false;
                setupButton.Visible=welcome||width>=P(1080);
                modeBadge.Visible=!welcome;
                if(welcome)heading.Text="Connect a bus";
                if(page==9&&connections.Count==0)search.PlaceholderText="Search supported devices and protocols";
            }
            else
            {
                open.Visible=!welcome&&receivers.Count==0;
                connect.Visible=!welcome;
                agent.Visible=false;current.Visible=receivers.Count==0;
                setupButton.Visible=ClientSize.Width>=P(1000);benchButton.Visible=false;
            }
            startSearch.Visible=welcome;
            findButton.Visible=!welcome;
            toolsButton.Enabled=findButton.Enabled=!busy;
            fileButton.MaximumSize=healthButton.MaximumSize=new(Math.Max(P(140),width-P(30)),0);
        }
        finally{layingOut=false;}
    }
    void AnalysisMenu()
    {
        var menu=new ContextMenuStrip();
        foreach(var i in new[]{10,3,4,5,6})menu.Items.Add(pages[i],null,(_,_)=>Navigate(i));
        menu.Closed+=(_,_)=>menu.Dispose();menu.Show(analysisButton,analysisButton.Width,0);
    }
    void ToolsMenu()
    {
        var menu=new ContextMenuStrip();
        void Item(string text,Action callback,bool enabled=true)
        {
            var item=menu.Items.Add(text,null,(_,_)=>FollowStep(callback));item.Enabled=enabled;
        }
        bool idle=receivers.Count==0&&!bench.Running&&!finalizing;
        if(primary)Item("Protocol tools…",SpecialistMenu,!bench.Running);
        Item("Return to Start · clear current view",()=>{if(PreserveJob()){Reset();following=true;Navigate(0);Poll();}},idle&&primary&&!IdleSession);
        Item("Camera && microphone…",OpenMedia);
        Item("Inspect instrument panel…",OpenInstruments);
        Item("Diagnostic timeline…",OpenTimeline,replay!=null);
        Item("Vessel topology…",OpenVesselTopology,replay!=null||run.Traffic.Any());
        Item("Investigate faults…",OpenStudy,replay!=null||run.Traffic.Any());
        Item("Incident monitor…",OpenIncidentMonitor);
        if(primary)Item("Unattended monitoring…",OpenLongWatch);
        Item("Search recording history…",OpenHistory);
        Item("Review incidents…",()=>ReviewFlights(incident?.Folder));
        Item("Equipment tests…",OpenEquipmentTest);
        Item("Service report…",OpenWorkshopReport);
        menu.Items.Add(new ToolStripSeparator());
        Item("PGN catalog…",()=>BrowseCatalog(""));
        Item("Commissioning",()=>Navigate(8));
        Item("Test bench · simulation…",OpenBench,idle);
        Item("Active output…",()=>OpenOutput(),CanPrepareOutput);
        Item("Activity and permissions",()=>Navigate(13));
        Item("AI sharing…",AgentSettings);
        menu.Items.Add(new ToolStripSeparator());
        Item("Connections",()=>Navigate(9));
        Item("Add input…",AddInput,connections.Count<16&&!bench.Running);
        Item("Open recording…",OpenFiles,idle);
        Item("Recordings…",OpenLibrary);
        Item("Open vessel setup…",LoadSetup,idle);
        Item("Save vessel setup…",SaveSetup);
        Item(night?"Day theme":"Night theme",()=>{ApplyMarineStyle(!night);Render();});
        Item("FFmpeg license && source…",()=>FFmpegNotice.ShowFor(this,style));
        var examples=new ToolStripMenuItem("Examples"){Enabled=idle};
        examples.DropDownItems.Add("Gateway demo",null,(_,_)=>StartExample(false));
        examples.DropDownItems.Add("Serial workshop",null,(_,_)=>StartExample(true));
        menu.Items.Add(examples);
        menu.Closed+=(_,_)=>menu.Dispose();menu.Show(toolsButton,0,toolsButton.Height);
    }
    sealed record CaptureHealth(string Phase,long Saved,long Pending,long Gaps,long Dropped,long Bytes,int Part,bool Finalizing);
    CaptureHealth? captureHealth;
    void UpdateSessionHealth()
    {
        if(header.IsDisposed)return;
        var inputs=receivers;
        var now=DateTime.UtcNow;
        var polling=inputs.Where(x=>x.Polling).ToArray();
        haltButton.Visible=operationStrip.Visible=polling.Length>0||benchActive||stoppingRequests;
        haltButton.Enabled=!stoppingRequests;
        haltButton.Text=haltButton.AccessibleName=benchActive?"Stop bench":polling.Length>1?"Stop all polling":"Stop polling";
        operation.Text=stoppingRequests?"Stopping polling · waiting for requests to settle":
            benchActive?(bench.Physical?"Physical transmission":"Simulation · No hardware output"):
            polling.Length==1?$"↗  Polling · {polling[0].Options.Network} · Modbus reads · {polling[0].Options.Register?.ReadLabel}":
            $"↗  Polling · {polling.Length} Modbus inputs · "+string.Join(", ",polling.Select(x=>x.Options.Network));
        if(tips.GetToolTip(operation)!=operation.Text)tips.SetToolTip(operation,operation.Text);
        var states=inputs.Select(x=>x.Health(now,run.Diagnostics.Rules.StaleSeconds)).ToArray();
        int receiving=states.Count(s=>s is "Receiving" or "Polling" or "Invalid data");
        var missing=inputs.Where(i=>i.Finished).ToArray();
        string info="";
        if(inputs.Count==1)
        {
            var c=inputs[0];
            string kind=states[0] switch{
                "Waiting"=>"Connected · Waiting for incoming messages",
                "Receiving" or "Polling"=>c.Rate(now) is >0 and var rate?$"{rate:0.#} pkt/s":"Packets received",
                "Quiet"=>"No recent packets",
                "Invalid data"=>"Invalid data · "+c.Rejected+" rejected",
                _=>states[0]};
            var age=c.LastArrival==default?"":$" · last {Math.Max(0,(now-c.LastArrival).TotalSeconds):0.#} s";
            info=$"{c.Options.Network} · {kind}{age}";
            if(c.Options.IsAdapter&&!WaveNetwork.IsGateway(c.Options.Transport))
                info+=$" · {c.Options.Can?.Bus.Kbps??250} kbit/s · Listen-only requested · Unverified";
            else if(WaveNetwork.IsGateway(c.Options.Transport))info+=" · Gateway controls CAN";
            else if(c.Options.Protocol is "raw" or SerialProfiles.Raw)info+=" · Raw traffic";
        }
        else if(inputs.Count>1)
            info=$"{receiving} of {inputs.Count} receiving · {inputs.Sum(x=>x.Rate(now)):0.#} pkt/s"+
                (missing.Length==0?"":" · Offline · "+string.Join(", ",missing.Select(x=>x.Options.Network)));
        if(inputs.Count>0)
        {
            long loss=inputs.Sum(x=>x.Lost);
            if(loss>0)info+=$" · {loss:N0} display drops";
            if(run.Signals.Length>0)info+=run.Signals.Length==1?" · 1 signal":$" · {run.Signals.Length} signals";
        }
        healthStrip.Visible=inputs.Count>0||writer!=null;
        healthButton.Visible=inputs.Count>0;
        healthButton.Text=healthButton.AccessibleName=info;
        healthButton.ForeColor=missing.Length>0?style.Error:style.Ink;
        fileButton.Visible=writer!=null;
        recordAlert="";
        if(writer is {} file)
        {
            var p=file.Progress;
            string phase=finalizing?"Finalizing":p.Fault!=null?"Incomplete":missing.Length>0&&missing.Length==inputs.Count?"Input interrupted":
                p.Saved==0?(p.Pending>0?"Saving":"Ready · waiting for data"):receiving==0?"Waiting for data":"REC";
            captureHealth=new(phase,p.Saved,p.Pending,p.Gaps,p.Dropped,p.Bytes,p.Part,finalizing);
            var stamp=p.Elapsed.ToString(p.Elapsed.Days>0?@"d\.hh\:mm\:ss":@"hh\:mm\:ss");
            string size=p.Bytes<1024?$"{p.Bytes:N0} B":p.Bytes<1048576?$"{p.Bytes/1024d:0.#} KiB":$"{p.Bytes/1048576d:0.##} MiB";
            string progress=$"{(phase=="REC"?"● REC":phase)} · {p.Saved:N0} saved · {stamp} · {size}";
            if(p.Pending>0)progress+=$" · {p.Pending:N0} pending";
            if(p.Gaps>0)progress+=$" · {p.Gaps:N0} gaps";
            fileButton.Text=fileButton.AccessibleName=progress;
            fileButton.ForeColor=phase=="REC"&&!SystemInformation.HighContrast?(night?Color.FromArgb(255,172,174):Color.FromArgb(148,35,47)):style.Ink;
            if(p.Fault!=null)recordAlert="Recording incomplete · "+p.Fault;
            else if(p.Dropped>0)recordAlert=$"Writer backlog · {p.Dropped:N0} dropped. File has gaps.";
            else if(missing.Length>0)recordAlert=$"{missing[0].Options.Network} offline · File open · Last flush {p.LastFlushUtc?.ToLocalTime().ToString("T")??"pending"}";
            else if(p.Remaining is {} left && left.TotalMinutes<=15)
                recordAlert=$"Low disk space · about {left.TotalMinutes:0.#} min remaining"+(left.TotalMinutes<=5?" · Stop and choose another drive":"");
        }
        string warning=recordingFault!=""?recordingFault:recordAlert;
        alertStrip.Visible=warning!=""||recordOutcome!="";
        dismissButton.Visible=writer==null;
        alert.Text=alert.AccessibleName=warning==""?recordOutcome:warning+(recordOutcome==""?"":" · "+recordOutcome);
        alert.ForeColor=warning==""?style.Ink:style.Error;
        alertStrip.BackColor=warning==""?style.Tint:SystemInformation.HighContrast||night?style.Surface:Color.FromArgb(255,239,237);
        if(tips.GetToolTip(alert)!=alert.Text)tips.SetToolTip(alert,alert.Text);
        UpdatePollingGuard();
    }
    void RecordingDetails()
    {
        if(writer==null){OpenLibrary(recordingPath);return;}
        var p=writer.Progress;
        var free=p.FreeBytes is long bytes?$"{bytes/1073741824d:0.##} GiB free":"Free space unavailable";
        var eta=mediaWriter!=null?"Media shares this space. Remaining time varies.":p.Remaining is {} t?$"about {t.TotalHours:0.##} hours until full":"Estimating remaining time";
        string media=mediaWriter!=null?$"Private media · {recordingPath}.media\n":mediaAttached?"Media capture ended for this file.\n":"";
        MessageBox.Show(this,$"All live inputs, including later additions. Display filters do not affect recording.\n\n{recordingPath}\n{media}"+
            $"Part {p.Part} · {p.Saved:N0} saved · {p.Pending:N0} pending · {p.Bytes:N0} bytes\n"+
            $"{p.Gaps:N0} gaps · {p.Dropped:N0} dropped · Last flush {p.LastFlushUtc?.ToLocalTime().ToString("G")??"pending"}\n"+
            $"{free} · {eta}\nParts rotate automatically at 500,000 records or 255 MiB.\n\nStop recording keeps monitoring. Disconnect closes the input.",
            "Recording details",MessageBoxButtons.OK,MessageBoxIcon.Information);
    }
    bool stoppingRequests;
    async void StopGuardedPolling(MarineReceiver[] requested)
    {
        foreach(var worker in requested)worker.RequestStop();
        if(stoppingRequests||closing)return;
        stoppingRequests=true;
        try
        {
            Footer();
            while(busy&&!closing)await Task.Delay(20);
            if(closing)return;
            busy=true;
            try
            {
                Buttons();
                foreach(var c in connections.Where(c=>requested.Any(c.Owns)).ToArray())await StopConnection(c);
            }
            finally{busy=false;}
        }
        catch(Exception e){Message("Polling stop failed · "+e.Message,true);}
        finally
        {
            stoppingRequests=false;
            if(!closing&&!IsDisposed){Buttons();Render();}
        }
    }
}
