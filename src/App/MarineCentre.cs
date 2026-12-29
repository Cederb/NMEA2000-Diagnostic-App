using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed record CurrentInput(Guid Session,long Generation,string Profile,DateTime Utc,AnalysisSnapshot Data,string Mode);

internal sealed partial class MarineCentre : Form
{
    ViewStyle style;
    bool primary;
    internal static MarineCentre Desktop(bool loadSettings=true)
    {
        VesselProfile profile=new();
        EngineDatabase? database=null;
        List<string> errors=[];
        if(loadSettings)
        {
            try{CustomDatabase.LoadInstalled(CustomDatabase.DefaultPath);}
            catch(Exception e){errors.Add("Custom PGNs unavailable. "+e.Message);}
            try{database=EngineDatabase.Load(EngineDatabase.DefaultPath);}
            catch(Exception e){errors.Add("Engine definitions unavailable. "+e.Message);}
            try{if(File.Exists(VesselProfile.DefaultPath))profile=VesselProfile.Load(VesselProfile.DefaultPath);}
            catch(Exception e){errors.Add("Using default preferences. "+e.Message);}
        }
        var idle=new CurrentInput(Guid.Empty,0,"nmea2000",DateTime.UnixEpoch,AnalysisSnapshot.Empty,"Ready · no active inputs");
        var centre=new MarineCentre(ViewStyle.For(profile.Dark),profile.Name,()=>idle,database)
            {primary=true,StartPosition=FormStartPosition.CenterScreen,inspectionPreferencesEnabled=loadSettings};
        centre.EnableDesktopShell(loadSettings);
        if(loadSettings){centre.RestoreQuickConnection();centre.LoadInspectionPreferences();}
        centre.current.Text=centre.current.AccessibleName="Protocol tools ▾";
        centre.tips.SetToolTip(centre.current,"NMEA 2000, J1939, battery and raw CAN analyzers");
        if(errors.Count>0)centre.Message(string.Join("   ·   ",errors),true);
        return centre;
    }
    void SpecialistMenu()
    {
        var menu=new ContextMenuStrip();
        AddProtocolTools(menu);
        menu.Items.Add(new ToolStripSeparator());
        void Item(string text,Func<Form> make)
        {
            var standalone=menu.Items.Add("Separate session · "+text,null,(_,_)=>{
                if(busy||closing||receivers.Count!=0||bench.Running)return;
                playing=false;StopSharing();Buttons();
                try{using var form=make();form.ShowDialog(this);}
                catch(Exception e){Message(e.Message,true);}
            });
            standalone.Enabled=!busy&&receivers.Count==0&&!bench.Running;
        }
        Item("PGN catalog · fields and registers…",()=>MainForm.CreateCatalog(this,style,""));
        Item("NMEA 2000 · devices and PGNs…",()=>new MainForm());
        Item("J1939 · engines…",()=>new CanForm(dark:night,enginesOnly:true,vesselName:vesselName));
        Item("Battery and raw CAN…",()=>new CanForm(dark:night,vesselName:vesselName));
        menu.Closed+=(_,_)=>menu.Dispose();
        var anchor=current.Visible?current:toolsButton;
        menu.Show(anchor,0,anchor.Height);
    }
    readonly Func<CurrentInput> host;
    MarineRun run;
    readonly Button setupButton,haltButton,startSearch;
    bool night;
    readonly System.Windows.Forms.Timer timer=new() { Interval=250 };
    readonly CancellationTokenSource lifetime=new();
    readonly Stopwatch pace=new();
    readonly TrackBar seek=new(){Name="fleetSeek",AccessibleName="Position in recording",TickStyle=TickStyle.None,
        Maximum=10000,Minimum=0,AutoSize=false,Margin=Padding.Empty};
    readonly Label state=Line("fleetState"),summary=Line("fleetSummary"),heading=Line("fleetTitle"),
        status=Line("fleetStatus"),position=ViewUi.Caption("0 s");
    readonly Button restart,open,record,stop,connect,current,play,home,back,clearFilter,agent,stopSharing;
    readonly Label sharing=Line("fleetSharing");
    readonly Label blank=Line("fleetEmpty");
    readonly ToolTip tips=new() {AutoPopDelay=12000};
    readonly TableLayoutPanel body,landing;
    readonly Button expandChart;
    readonly Label[] groups=new Label[3];
    readonly FlowLayoutPanel rail,actions,transport;
    readonly MarinePlot plot;
    readonly TextBox search=ViewUi.Entry("fleetSearch","Filter this view",220);
    readonly TextBox detail=new(){Name="fleetEvidence",AccessibleName="Details and evidence",ReadOnly=true,
        Multiline=true,ScrollBars=ScrollBars.Vertical,BorderStyle=BorderStyle.None,Dock=DockStyle.Fill};
    readonly DataGridView table=new()
    {
        Name="fleetGrid",Dock=DockStyle.Fill,ReadOnly=true,VirtualMode=true,RowHeadersVisible=false,
        AllowUserToAddRows=false,AllowUserToDeleteRows=false,AllowUserToResizeRows=false,MultiSelect=false,
        BorderStyle=BorderStyle.None,CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal,
        SelectionMode=DataGridViewSelectionMode.FullRowSelect,EnableHeadersVisualStyles=false,
        ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
        AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,Margin=Padding.Empty,
        ClipboardCopyMode=DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText
    };
    static Label Line(string name)=>new(){Name=name,Dock=DockStyle.Fill,AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft,
        UseMnemonic=false,Margin=Padding.Empty};
    int P(int n)=>this.Px(n);
    FleetReplay? replay;
    MarineWriter? writer;
    CurrentInput? last;
    string mode="Current session";
    string startAt="";
    internal void StartAt(string destination)=>startAt=destination;
    bool following=true,playing,busy,closing,ready,rendering;
    DateTime anchor;
    string notice="";
    bool failure;
    ServiceJob job;
    readonly Button[] navigation=new Button[15];
    readonly string[] pages=["Networks","Signals","Fault history","Gateways","Energy flow","Energy history","Switching","Traffic","Commissioning","Connections","Topology","Dashboard","Equipment","Activity & AI","Search"];
    int page;
    readonly List<Item> rows=[];
    sealed record Item(string Id,string[] Cells,string Detail,object? Model=null,Severity Level=Severity.Info,GatewayPair? Link=null,DateTime? FirstUtc=null);
    Item? Selected=>table.CurrentCell?.RowIndex is int i && i>=0 && i<rows.Count?rows[i]:null;
    readonly Color navy=SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(16,43,64);
    readonly Color white=SystemInformation.HighContrast ? SystemColors.WindowText:Color.White;

    internal MarineCentre(ViewStyle colors,string vessel,Func<CurrentInput> currentInput,EngineDatabase? database=null)
    {
        style=colors;host=currentInput;job=new(vessel);run=new(database);vesselName=vessel;
        night=style.Surface.GetBrightness()<0.5;
        Name="marineCentre"; Text="Marine diagnostics   ·   "+vessel;
        Font=new Font("Segoe UI",9.5f);AutoScaleMode=AutoScaleMode.Dpi;BackColor=style.Background;ForeColor=style.Ink;
        StartPosition=FormStartPosition.CenterParent;
        var area=Screen.FromControl(this).WorkingArea;
        ClientSize=new(Math.Min(P(1220),area.Width-45),Math.Min(P(770),area.Height-90));
        MinimumSize=new(Math.Min(P(875),area.Width-30),Math.Min(P(560),area.Height-45));
        SuspendLayout();
        var root=shellRoot=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=2,RowCount=4};
        root.ColumnStyles.Add(new(SizeType.Absolute,P(185)));root.ColumnStyles.Add(new(SizeType.Percent,100));
        root.RowStyles.Add(new(SizeType.AutoSize));root.RowStyles.Add(new(SizeType.AutoSize));
        root.RowStyles.Add(new(SizeType.Percent,100));root.RowStyles.Add(new(SizeType.Absolute,P(31)));
        var top=header=ViewUi.Tools("fleetHeader");
        top.BackColor=navy;top.Padding=new(P(15),P(9),P(6),P(9));
        var title=brand=ViewUi.Caption("Marine diagnostics");
        ClientSizeChanged+=(_,_)=>{if(primary)UpdateShellLayout();else title.Visible=ClientSize.Width>P(1110);};
        title.Visible=ClientSize.Width>P(1110);
        title.Font=new Font(Font.FontFamily,14,FontStyle.Bold);title.ForeColor=white;title.Margin=new(0,0,P(19),0);
        modeBadge.Font=new Font(Font.FontFamily,8.5f,FontStyle.Bold);
        modeBadge.Padding=new(P(8),P(4),P(8),P(4));modeBadge.Margin=new(0,0,P(12),0);
        top.Controls.AddRange([title,modeBadge,
            current=ViewUi.Button("fleetCurrent","Current session",FollowHost),
            open=ViewUi.Button("fleetOpen","Open files…",OpenFiles),
            connect=ViewUi.Button("fleetAdd","Connect…",AddInput),
            setupButton=ViewUi.Button("fleetSetup","Vessel setup ▾",SetupMenu),
            restart=ViewUi.Button("fleetRestart","Restart input",()=>Restart(false)),
            record=ViewUi.Button("fleetRecord","Record…",Record),
            stop=ViewUi.Button("fleetStop","Stop all",()=>Execute(StopInputs)),
            haltButton=ViewUi.Button("fleetHalt","Stop polling",StopActive),
            benchButton=ViewUi.Button("fleetBench","Test bench…",OpenBench),
            agent=ViewUi.Button("fleetAgent","AI sharing…",AgentSettings)]);
        tips.SetToolTip(modeBadge,"Workspace mode. See the status bar for recording, polling and sharing details.");
        tips.SetToolTip(agent,"Review or share this workspace with a local MCP client.");
        tips.SetToolTip(current,"Follow the session in the main window. Leaves this recording or demo.");
        tips.SetToolTip(open,"Open one or more .marine, .csv or NMEA 0183 text files.");
        tips.SetToolTip(connect,"Start immediately after confirmation. Use Connections to save a stopped input first.");
        tips.SetToolTip(record,"Save live packets to a new .marine recording.");
        foreach(var b in top.Controls.OfType<Button>()){style.StyleButton(b);b.Padding=new(P(4),0,P(4),0);}
        ConfigureShell(top);
        StyleHeader();
        restart.Visible=haltButton.Visible=stop.Visible=record.Visible=false;
        root.Controls.Add(shellBar,0,0);root.SetColumnSpan(shellBar,2);
        transport=ViewUi.Tools("fleetTransport");transport.Padding=new(P(14),P(5),0,P(4));
        seek.Size=new(P(285),P(30));seek.MouseUp+=(_,_)=>Seek();seek.KeyUp+=(_,_)=>Seek();
        home=ViewUi.Button("fleetHome","Rewind",()=>MoveTo(0));
        play=ViewUi.Button("fleetPlay","Play",TogglePlayback);
        PlaybackControls();
        root.Controls.Add(transport,0,1);root.SetColumnSpan(transport,2);
        rail=new(){Name="fleetNavigation",Dock=DockStyle.Fill,Margin=Padding.Empty,BackColor=style.Surface,
            AutoScroll=true,FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new(P(9),P(14),0,0)};
        foreach(int i in new[]{0,9,10,12,11,1,2,3,4,5,6,7,8,13,14})
        {
            if(i is 0 or 11 or 7)
            {
                int group=i switch {0=>0,11=>1,_=>2};
                var label=groups[group]=Line("fleetGroup"+group);
                label.Dock=DockStyle.None;label.ForeColor=style.Muted;
                label.Size=new(P(166),P(30));label.Padding=new(P(9),0,0,0);
                label.Font=new Font(Font.FontFamily,8.5f,FontStyle.Bold);
                label.Text=i switch {0=>"VESSEL",11=>"INVESTIGATE",_=>"RECORDS"};
                rail.Controls.Add(label);
            }
            int number=i;
            var button=navigation[i]=new RouteTile(this,symbols[i],pages[i],"")
                {Name="fleetPage"+i,Text=pages[i],AccessibleName=pages[i],Cursor=Cursors.Hand,FlatStyle=FlatStyle.Flat};
            button.Click+=(_,_)=>{if(number==14)StartSearch();else Navigate(number);};
            button.UseMnemonic=false;button.AutoSize=false;button.Size=new(P(166),P(39));button.TextAlign=ContentAlignment.MiddleLeft;
            button.Padding=new(P(10),0,0,0);button.Margin=new(0,0,0,P(4));
            rail.Controls.Add(button);
        }
        root.Controls.Add(rail,0,2);
        body=new TableLayoutPanel {Dock=DockStyle.Fill,RowCount=6,ColumnCount=1,Padding=new(P(15),P(7),P(15),P(5)),Margin=Padding.Empty};
        body.ColumnStyles.Add(new(SizeType.Percent,100));
        foreach(int h in new[]{40,28,0,-1,26,114}) body.RowStyles.Add(h==0?new(SizeType.AutoSize):
            h<0?new(SizeType.Percent,100):new(SizeType.Absolute,P(h)));
        var bar=new TableLayoutPanel {Dock=DockStyle.Fill,Margin=Padding.Empty,ColumnCount=6,RowCount=1};
        bar.RowStyles.Add(new(SizeType.Percent,100));
        bar.ColumnStyles.Add(new(SizeType.AutoSize));
        bar.ColumnStyles.Add(new(SizeType.Percent,100));
        bar.ColumnStyles.Add(new(SizeType.AutoSize));
        bar.ColumnStyles.Add(new(SizeType.AutoSize));
        bar.ColumnStyles.Add(new(SizeType.Absolute,P(209)));
        bar.ColumnStyles.Add(new(SizeType.AutoSize));
        back=ViewUi.Button("fleetBack","‹ Back",GoBack);
        clearFilter=ViewUi.Button("fleetClearFilter","Clear",ClearFilter);
        foreach(var b in new[]{back,clearFilter}){style.StyleButton(b);b.Anchor=AnchorStyles.Left;}
        back.Margin=new(0,0,P(10),0);clearFilter.Margin=Padding.Empty;
        tips.SetToolTip(back,"Return to the previous selection and filters  ·  Alt+Left");
        tips.SetToolTip(clearFilter,"Clear the filter and show all rows  ·  Esc");
        tips.SetToolTip(search,"Filter this page  ·  Ctrl+F    /    Clear  ·  Esc");
        heading.Font=new Font(Font.FontFamily,15,FontStyle.Bold);
        search.Anchor=AnchorStyles.Left|AnchorStyles.Right; search.Margin=new(0,0,P(7),0);
        bar.Controls.Add(back,0,0);bar.Controls.Add(heading,1,0);bar.Controls.Add(viewMenu=ViewUi.Button("fleetView","Filter ▾",ViewMenu),2,0);
        style.StyleButton(viewMenu);viewMenu.Anchor=AnchorStyles.Left;
        startSearch=ViewUi.Button("fleetStartSearch","Find   Ctrl+K",()=>StartSearch(search.Text));
        style.StyleButton(startSearch,true);startSearch.Anchor=AnchorStyles.Left;
        bar.Controls.Add(startSearch,3,0);
        bar.Controls.Add(search,4,0);bar.Controls.Add(clearFilter,5,0);body.Controls.Add(bar,0,0);
        summary.ForeColor=style.Muted;BuildSummary();
        actions=ViewUi.Tools("fleetActions");actions.Padding=new(0,P(4),0,P(7));body.Controls.Add(actions,0,2);
        var data=new Panel {Name="marineContent",Dock=DockStyle.Fill,Margin=Padding.Empty};
        plot=new(style) {Name="marinePlot",Dock=DockStyle.Bottom,Visible=false};
        blank.BackColor=style.Surface;blank.ForeColor=style.Ink;
        blank.Font=new Font(Font.FontFamily,11);blank.Padding=new(P(24),P(14),P(24),P(14));
        blank.Visible=false;blank.TextAlign=ContentAlignment.MiddleLeft;
        landing=Landing();
        ConfigureMap(data);BuildSetupRoutes(data);
        tileBoard.Resize+=(_,_)=>SizeTiles();data.Controls.Add(tileBoard);
        data.Controls.Add(landing);data.Controls.Add(EmptyPanel());data.Controls.Add(table);data.Controls.Add(plot);
        data.Resize+=(_,_)=>SizePlot();
        body.Controls.Add(data,0,3);
        var caption=new Panel {Dock=DockStyle.Fill,Margin=Padding.Empty};
        expandChart=ViewUi.Button("fleetChart","Open chart…",OpenChart);
        style.StyleButton(expandChart);expandChart.Dock=DockStyle.Right;
        expandChart.MinimumSize=Size.Empty;expandChart.AutoSize=false;expandChart.Width=P(110);
        expandChart.Padding=Padding.Empty;expandChart.Visible=false;
        state.ForeColor=style.Accent;caption.Controls.Add(state);caption.Controls.Add(expandChart);
        ConfigureEvidence(caption);
        body.Controls.Add(caption,0,4);
        detail.BackColor=search.BackColor=style.Surface;detail.ForeColor=search.ForeColor=style.Ink;
        var pad=new Panel {Dock=DockStyle.Fill,Margin=Padding.Empty,Padding=new(P(10),P(7),P(8),P(6)),BackColor=style.Surface};
        pad.Controls.Add(detail);body.Controls.Add(pad,0,5);
        root.Controls.Add(body,1,2);
        var footer=new Panel {Dock=DockStyle.Fill,Margin=Padding.Empty,BackColor=style.Surface};
        status.Padding=new(P(14),0,P(6),0);
        stopSharing=ViewUi.Button("fleetRevoke","Stop sharing",()=>{StopSharing();Footer();});
        style.StyleButton(stopSharing);stopSharing.Dock=DockStyle.Right;
        sharing.Dock=DockStyle.Right;sharing.Padding=new(P(10),0,P(8),0);
        sharing.BackColor=style.Tint;sharing.ForeColor=style.Ink;
        sharing.Width=P(340);sharing.Visible=stopSharing.Visible=false;
        footer.Controls.Add(status);footer.Controls.Add(sharing);footer.Controls.Add(stopSharing);
        root.Controls.Add(footer,0,3);root.SetColumnSpan(footer,2);
        Controls.Add(root);
        table.BackgroundColor=style.Surface;table.GridColor=style.Line;
        table.DefaultCellStyle=new DataGridViewCellStyle {BackColor=style.Surface,ForeColor=style.Ink,SelectionBackColor=style.Tint,
            SelectionForeColor=style.Ink,Padding=new(P(6),0,P(3),0)};
        table.AlternatingRowsDefaultCellStyle.BackColor=style.Background;
        table.ColumnHeadersDefaultCellStyle=new DataGridViewCellStyle {Font=new Font(Font,FontStyle.Bold),
            ForeColor=style.Muted,BackColor=style.Surface,SelectionBackColor=style.Surface,SelectionForeColor=style.Muted,Padding=new(P(5),0,0,0)};
        table.ColumnHeadersHeight=P(37);table.RowTemplate.Height=P(33);
        table.CellValueNeeded+=(_,e)=>{if(e.RowIndex>=0 && e.RowIndex<rows.Count && e.ColumnIndex>=0 &&
            e.ColumnIndex<rows[e.RowIndex].Cells.Length) e.Value=rows[e.RowIndex].Cells[e.ColumnIndex];};
        table.CellFormatting+=(_,e)=>{
            if(e.CellStyle==null || e.RowIndex<0 || e.RowIndex>=rows.Count)return;
            var level=rows[e.RowIndex].Level;
            int cue=page switch {0=>5,1=>5,2=>3,3=>2,4=>2,6=>4,7=>3,8=>1,9=>3,11=>5,12=>4,13=>1,_=>0};
            if(level!=Severity.Info && e.ColumnIndex==cue)
                e.CellStyle.ForeColor=e.CellStyle.SelectionForeColor=style.Level(level);
        };
        table.CellToolTipTextNeeded+=(_,e)=>{if(e.RowIndex>=0&&e.RowIndex<rows.Count)e.ToolTipText=rows[e.RowIndex].Detail;};
        table.CurrentCellChanged+=(_,_)=>{if(!rendering) ShowDetail();};
        table.CellDoubleClick+=(_,e)=>{if(e.RowIndex<0)return;try{OpenSelected();}catch(Exception ex){Message(ex.Message,true);}};
        search.TextChanged+=(_,_)=>{
            if(busy||rendering)return;
            if(page==0 && IdleSession && search.TextLength>0){string term=search.Text;StartSearch(term);search.SelectionStart=term.Length;}
            else if(page==9 && connections.Count==0 && search.TextLength>0)
            {
                string term=search.Text;
                rendering=true;search.Clear();rendering=false;
                StartSearch(term,ResultGroup.Setup);search.SelectionStart=term.Length;
            }
            else Render();
        };
        ConfigureWorkspace();
        ConfigureInspection();
        body.Resize+=(_,_)=>LayoutCompact();
        shellRoot.Layout+=(_,_)=>{if(primary&&started&&!layingOut)UpdateShellLayout();};
        timer.Tick+=(_,_)=>Poll();
        FormClosing+=ClosingWindow;
        Shown+=(_,_)=>{
            Navigate(0);Poll();timer.Start();
            if(landing.Visible)singlePort.Focus();
            switch(startAt)
            {
                case "serial": Execute(LoadSerialWorkshop);break;
                case "finder": FindInput();break;
                case "connections": Navigate(9);break;
                case "dashboard": Navigate(11);break;
                case "topology": Navigate(10);break;
                case "demo": Execute(async()=>{await LoadExample();Navigate(3);});break;
                case "bench": OpenBench();break;
                case "agent": AgentSettings();break;
                case "open": OpenFiles();break;
                case "faults": Navigate(2);break;
                case "gateways": Navigate(3);break;
                case "energy": Navigate(4);break;
                case "switching": Navigate(6);break;
                case "commissioning": Navigate(8);break;
            }
        };
        ResumeLayout(true);
    }

    void Message(string text,bool error=false){notice=text;failure=error;Footer();}
    void Footer()
    {
        string access=AgentStatus();
        sharing.Visible=stopSharing.Visible=access.Length>0;
        sharing.Text=access;
        UpdateActivity();UpdateBadge();UpdateMedia();
        status.ForeColor=failure||recordingFault!=""?style.Error:style.Muted;
        UpdateSessionHealth();
        UpdateInspectionHealth();
        status.Text=WatchBanner+IncidentBanner+(notice==""?mode:notice);
        status.AccessibleName=status.Text;
        if(tips.GetToolTip(status)!=status.Text)tips.SetToolTip(status,status.Text);
        if(tips.GetToolTip(sharing)!=access)tips.SetToolTip(sharing,access);
    }
    void Buttons()
    {
        bool live=receivers.Count!=0;
        current.Visible=!live&&(!primary||!IdleSession);
        connect.Text=connect.AccessibleName=live?"Add input…":"Connect…";
        bool again=CanRestart;
        restart.Visible=again;restart.Enabled=again&&!busy&&!bench.Running;
        if(again)tips.SetToolTip(restart,"Resume "+connections[0].Options.Network+" · "+connections[0].Channel);
        stop.Visible=live;record.Visible=live||again;
        stop.UseMnemonic=false;
        stop.Text=stop.AccessibleName=live&&receivers.Count>1?
            (writer!=null?"Disconnect all & save":"Disconnect all"):(writer!=null?"Disconnect & save":"Disconnect");
        open.Enabled=current.Enabled=!busy && !live;
        agent.Enabled=!busy;
        benchButton.Enabled=!busy && !live;
        back.Enabled=!busy && history.Count!=0;
        back.Visible=history.Count!=0;
        stop.Enabled=live&&!busy;
        record.Enabled=(live||again)&&!busy&&!bench.Running;
        copyDetails.Enabled=foldDetails.Enabled=!busy;
        record.Enabled&=!finalizing;
        record.UseMnemonic=false;
        record.Text=record.AccessibleName=finalizing?"Finalizing…":writer!=null?"Stop recording":again?"Restart and record…":"Start recording…";
        tips.SetToolTip(record,writer!=null?"Stop recording all inputs. Monitoring continues.":"Record all live inputs, including inputs connected later. Filters do not change the file.");
        connect.Enabled=!busy && connections.Count<16 && !bench.Running;
        setupButton.Enabled=!busy;
        totals.Enabled=emptyPanel.Enabled=startSearch.Enabled=setupRoutes.Enabled=viewMenu.Enabled=actions.Enabled=tileBoard.Enabled=table.Enabled=rail.Enabled=search.Enabled=landing.Enabled=expandChart.Enabled=!busy;
        clearFilter.Enabled=!busy && Filtered;
        transport.Visible=replay!=null;
        transport.Enabled=!busy;
        home.Enabled=seek.Enabled=play.Enabled=!busy && replay!=null;
        play.Text=playing?"Pause":replay?.AtEnd==true?"Replay":"Play";
        Footer();
    }
    async void Execute(Func<Task> action)
    {
        if(busy||closing)return;
        busy=true;playing=false;Buttons();
        try {await action();}
        catch(OperationCanceledException){Message("Operation cancelled.");}
        catch(Exception ex){Message(ex.GetBaseException().Message,true);}
        finally {busy=false;if(!closing){Buttons();Render();}}
    }
    void Poll()
    {
        if(busy||closing){if(!closing)UpdatePollingGuard();return;}
        if(writer?.Progress.Fault!=null&&!finalizing){Execute(FinishFile);return;}
        try
        {
            if(following)
            {
                var s=host();
                if(last!=null && (s.Session!=last.Session || s.Generation!=last.Generation || s.Profile!=last.Profile || s.Utc<last.Utc))
                {
                    Reset();
                    following=true;
                }
                if(last!=null && ReferenceEquals(last.Data,s.Data) && s.Mode==last.Mode){Footer();return;}
                last=s;mode=s.Mode;if(!primary)run.Follow(s.Utc,s.Profile,s.Data);
            }
            else if(receivers.Count>0) Pump();
            else if(playing && replay!=null)
            {
                var elapsed=pace.Elapsed*playbackRates[playbackRate.SelectedIndex];
                replay.Advance(run,elapsed>=replay.End-anchor?replay.End:anchor+elapsed);
                if(replay.AtEnd) {playing=false;Buttons();}
            }
            else {Footer();return;}
            Render();
        }
        catch(Exception ex) {playing=false;Message(ex.GetBaseException().Message,true);}
    }
    void Pump(bool drain=false)
    {
        foreach(var r in receivers)
            r.Drain(p=>Deliver(r,p),drain?int.MaxValue:2048);
        PublishLive();
    }
    async Task FinishFile()
    {
        if(writer is not {} file||finalizing)return;
        finalizing=true;
        // SetRecorder serializes against the receiver's enqueue point, independent of display backlog.
        foreach(var input in receivers)input.SetRecorder(null);
        var mediaDone=mediaAttached?StopMediaAsync():mediaClosing;
        Buttons();
        string? error=null;
        try {await file.FinishAsync();}
        catch(Exception ex){error=ex.GetBaseException().Message;}
        await mediaDone;
        var p=file.Progress;
        writer=null;mediaAttached=false;finalizing=false;
        error??=p.Fault;
        recordingFault=error==null?"":"Recording incomplete · "+error;
        string outcome=error!=null?"Partial":p.Saved==0?"No packets captured":p.Gaps>0||p.Dropped>0?"Saved with gaps":"Saved";
        captureHealth=new(outcome,p.Saved,0,p.Gaps,p.Dropped,p.Bytes,p.Part,false);
        recordOutcome=$"{outcome} · {p.Saved:N0} packets · {p.Part:N0} part(s) · {Path.GetFileName(recordingPath)}";
        RecordFinished(recordingPath,outcome,p.Saved,p.Bytes,p.Gaps,p.Part,p.Elapsed);
        Activity("Recording",outcome,$"{p.Saved:N0} packets · {p.Gaps:N0} gaps");
        Message(recordOutcome+(receivers.Count>0?" · Monitoring continues":""),error!=null);
        Buttons();
    }
    internal void BeginRecording(string path,Func<string,MarineWriter>? create=null)
    {
        if(writer!=null||finalizing||receivers.Count==0)throw new InvalidOperationException("Start a live input first.");
        var file=create?.Invoke(path)??new MarineWriter(path);
        foreach(var input in receivers)input.SetRecorder(file);
        AttachRecording(file,path);
    }
    void AttachRecording(MarineWriter file,string path)
    {
        writer=file;recordingPath=path;recordingFault="";recordOutcome="";recordAlert="";
        AttachMedia(file,path);
        Message("Includes all current and future inputs · "+Path.GetFileName(path));
        Activity("Recording","Start","Live inputs");Buttons();
    }
    string? RecordingPath()
    {
        using var pick=new SaveFileDialog {Title="Choose a new recording file",Filter="Marine recording|*.marine",
            FileName=$"Marine-{DateTime.UtcNow:yyyyMMdd-HHmmss}.marine",DefaultExt="marine",OverwritePrompt=false};
        pick.FileOk+=(_,e)=>{
            if(!File.Exists(pick.FileName))return;
            e.Cancel=true;
            MessageBox.Show(this,"Choose a new file name. Existing recordings are never replaced.","Recording",MessageBoxButtons.OK,MessageBoxIcon.Information);
        };
        return pick.ShowDialog(this)==DialogResult.OK?pick.FileName:null;
    }
    void Record()
    {
        if(CanRestart){Restart(true);return;}
        if(writer!=null)
        {
            Execute(FinishFile);
            return;
        }
        try{if(RecordingPath() is {} path)BeginRecording(path);}
        catch(Exception ex){Message(ex.Message,true);}
    }
    async Task StopInputs()
    {
        StopSharing();
        Footer();
        try
        {
            await Task.WhenAll(receivers.Select(r=>r.Stop(p=>Deliver(r,p))));
            await StopIncidentMonitorAsync();
            PublishLive();
            Activity("All inputs","Stop","All receivers closed");
        }
        finally
        {
            await FinishFile();mode="Stopped · frozen";
        }
    }
    void Reset(bool keepMedia=false)
    {
        AllStopped();
        if(!keepMedia)_=StopMediaAsync();
        CloseTimeline();
        CloseStudy();CloseVesselTopology();
        CloseInstruments();
        CloseEquipmentTest();
        DisposeIncidentMonitor();
        serviceChecks.Clear();
        ClearRecordedMedia();
        ResetInspection();remembered.Clear();SaveReplayPosition();openedRecord=null;
        captureHealth=null;
        if(recordingFault=="")recordOutcome="";
        SaveLivePreferences();
        chartWindow?.Close();mapSignature=null;ForgetSnapshot();playbackRate.SelectedIndex=2;
        inLiveRun=false;
        foreach(var input in connections)input.ClearHistory();
        CloseBench();StopSharing();
        history.Clear();expandSources=false;scope=null;showChanges=false;started=false;
        run.Clear();last=null;replay=null;following=playing=false;
        notice="";failure=false;
        rendering=true;search.Clear();rendering=false;
    }
    void AddInput()
    {
        playing=false;Buttons();
        try
        {
            var input=MarineEditor.Input(this,style,connections.Count+1,check:
                o=>VesselSetup.ValidateSet(connections.Select(c=>c.Options).Append(o)));
            if(input==null)return;
            if(input.NeedsPolling && !MarineEditor.ConfirmPolling(this,style,input))return;
            if(connections.Count==0)StartSingle(input,allowPolling:input.NeedsPolling);
            else
            {
                var item=Stage(input);
                StartConnection(item,input.NeedsPolling);
                Navigate(9);FocusItem(input.Network);Poll();
            }
        }
        catch(Exception ex){Message(ex.Message,true);}
    }
    void FollowHost(){if(primary){SpecialistMenu();return;}Reset();following=true;Navigate(0);Poll();}
    internal Task LoadSerialWorkshop()
    {
        Reset();
        mode="Simulation · serial workshop";
        replay=new(SerialWorkshop.Create());
        SerialWorkshop.Open(run,replay,lifetime.Token);
        Message("Battery monitors differ by 3 percentage points. Press Play to see them agree after 10 s.");
        Navigate(3);
        return Task.CompletedTask;
    }
    async Task LoadExample()
    {
        Message("Opening six synchronized demo inputs…");
        var tape=await Task.Run(()=>MarineExample.Create(lifetime.Token));
        Reset();
        mode="Simulation · aligned starts";
        replay=new(tape);
        replay.Advance(run,replay.Start.AddSeconds(3));
        var a=run.Signals.First(v=>v.Network=="Engines" && v.Address==0 && v.Metric=="engine.rpm");
        var b=run.Signals.First(v=>v.Network=="Bridge" && v.Metric=="engine.rpm");
        run.Diagnostics.Link(new(a.Id,b.Id,50,1.2));
        await Task.Run(()=>replay.Advance(run,replay.Start.AddSeconds(17),token:lifetime.Token));
        Message("Compare RPM in Gateways. Play through 21 s to see the translation recover.");
        Navigate(0);
    }
    void OpenFiles()=>OpenFiles(false);
    void OpenFiles(bool benchAfter)
    {
        playing=false;Buttons();
        using var picker=new OpenFileDialog{Multiselect=true,
            Filter="Marine captures|*.marine;*.marine.index.json;*.csv;*.nmea;*.txt;*.log|All files|*.*"};
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        var paths=picker.FileNames;
        if(paths.Length>16){Message("Select up to 16 inputs.",true);return;}
        bool align=false;
        if(paths.Length>1)
        {
            var answer=MessageBox.Show(this,"Align the first packet of each file? Choose No to retain original UTC times. Aligned files cannot establish physical gateway delay.",
                "Recording clocks",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question);
            if(answer==DialogResult.Cancel)return;
            align=answer==DialogResult.Yes;
        }
        OpenRecordingPaths(paths,align,benchAfter);
    }
    void TogglePlayback()
    {
        if(replay==null)return;
        if(playing){playing=false;Buttons();return;}
        if(replay.AtEnd){ForgetSnapshot();replay.Advance(run,replay.Start,true);}
        anchor=run.Now;pace.Restart();playing=true;Buttons();Render();
    }
    void Seek()=>MoveTo(seek.Value/(double)seek.Maximum);
    internal void MoveTo(double fraction)
    {
        if(replay==null)return;
        SeekTo(replay.Start+TimeSpan.FromTicks((long)Math.Round((replay.End-replay.Start).Ticks*Math.Clamp(fraction,0,1))));
    }
    async void ClosingWindow(object? sender,FormClosingEventArgs e)
    {
        if(ready)return;
        e.Cancel=true;if(closing)return;
        if(e.CloseReason==CloseReason.UserClosing&&background is {Active:true} watch)
        {
            var answer=MessageBox.Show(this,"Keep monitoring in the system tray?\n\nYes keeps the application open. No stops the watch and exits.",
                "Background watch running",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question);
            if(answer==DialogResult.Cancel)return;
            if(answer==DialogResult.Yes){try{watch.HideToTray();}catch(Exception ex){Message(ex.Message,true);}return;}
        }
        if(!PreserveJob())return;
        foreach(var c in connections.Where(c=>c.Polling))c.RequestStop();
        SaveReplayPosition();closing=true;CloseTimeline();CloseStudy();CloseVesselTopology();CloseInstruments();CloseEquipmentTest();CloseBench();StopSharing();lifetime.Cancel();timer.Stop();Enabled=false;
        await Task.Yield();
        try
        {
            while(busy)await Task.Delay(20);
            if(background!=null)try{await background.StopWatchAsync();}catch(Exception ex){MessageBox.Show(this,ex.Message,"Stopping background watch");}
            bool recording=writer!=null;
            if(receivers.Count>0) await StopInputs();
            await StopIncidentMonitorAsync();
            await StopMediaAsync();
            if(recording && (failure || recordingFault!="")) MessageBox.Show(this,recordingFault!=""?recordingFault:notice,"Marine diagnostics",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
        catch(Exception ex){MessageBox.Show(this,ex.Message,"Stopping inputs");}
        ready=true;Close();
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing){background?.Dispose();historyWindow?.Dispose();}
        if(disposing){DisposeIncidentMonitor();_=StopMediaAsync();ClearRecordedMedia();mediaWindow?.Dispose();DisposePollingGuard();DisposeInspection();CloseLibrary();CloseBench();StopSharing();rowMenu.Dispose();timer.Dispose();lifetime.Dispose();tips.Dispose();writer?.Dispose();}
        base.Dispose(disposing);
    }
}
