using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MainForm : Form
{
    readonly bool smoke,loadVessel;
    readonly VesselWorkspace vessel=new();
    readonly Button vesselButton,serviceButton,findTask;
    readonly DiagnosticViews views = new();
    readonly ReplayBar replay = new() { Dock=DockStyle.Fill, Visible=false };
    readonly ComboBox port=ViewUi.Choice("Port",90,"Choose…"), baud=ViewUi.Choice("Baud",100,"2000000","1228800","115200","38400","19200","9600"),
        mode=ViewUi.Choice("Mode",108,"Silent","Normal · ACK");
    readonly Label state = new() { AutoSize=true,Text="Disconnected",ForeColor=Color.White,TextAlign=ContentAlignment.MiddleRight,Margin=new Padding(8,7,12,0) };
    readonly Label footer = new() { Name="Status",Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,Padding=new Padding(16,0,6,0),AutoEllipsis=true };
    readonly Label counters = new() { Dock=DockStyle.Right,Width=395,TextAlign=ContentAlignment.MiddleRight,Padding=new Padding(0,0,15,0),AutoEllipsis=true };
    readonly FlowLayoutPanel tools=ViewUi.Tools("toolbar");
    readonly ToolStripMenuItem demo=new("NMEA 2000 demo");
    readonly Button connect,refresh,open,record,clear,more,settings,report,canWorkspace;
    readonly ToolStripMenuItem canItem=new("Battery / Raw CAN…"), enginesItem=new("J1939 engines…");
    readonly Button engines;
    readonly System.Windows.Forms.Timer timer=new() { Interval=150 };
    readonly ToolTip tips=new() { AutoPopDelay=18000 };
    readonly ContextMenuStrip menu=new();
    readonly TableLayoutPanel root = new() { Dock=DockStyle.Fill,ColumnCount=1,RowCount=5 };
    readonly ToolStripMenuItem autoReconnect=new("Reconnect verified serial adapter in Silent mode") { CheckOnClick=true };
    readonly ToolStripMenuItem strictImport=new("Reject CSV files with warnings") { CheckOnClick=true };
    readonly ToolStripMenuItem refreshItem=new("Refresh adapters"), clearItem=new("Clear capture"), reportItem=new("Report…"), settingsItem=new("Settings…");
    readonly ToolStripMenuItem archiveItem=new("Start archive…"), trigger=new("Mark an incident"), range=new("Export time range…"),
        compare=new("Compare with another CSV…"), cancel=new("Cancel operation");
    CaptureSession? capture;
    EventArchive? archive,lastArchive;
    Guid archiveSession;
    readonly ArchiveSubscription archiveEvents=new();
    readonly CancellationTokenSource lifetime=new();
    bool demoInput, vesselDemo, updating, busy, closing, readyToClose;
    VesselProfile profile = new();
    VesselProfile? sessionProfile;
    ViewStyle style=ViewStyle.For(false);
    string note="Select an adapter to connect  ·  Ctrl+K finds tasks.";
    bool error;
    DateTime started;
    internal bool SmokePassed { get; private set; }

    readonly string? databasePath;

    internal MainForm(bool smoke=false,bool loadSettings=true,string? customDatabasePath=null)
    {
        this.smoke=smoke;
        loadVessel=loadSettings && !smoke;
        databasePath=customDatabasePath ?? (loadSettings && !smoke ? CustomDatabase.DefaultPath : null);
        if (databasePath!=null)
        {
            try { CustomDatabase.LoadInstalled(databasePath); }
            catch(Exception e) { note="Custom PGNs unavailable. "+e.Message; error=true; }
        }
        if (loadSettings && !smoke && File.Exists(VesselProfile.DefaultPath))
        {
            try { profile=VesselProfile.Load(VesselProfile.DefaultPath); }
            catch(Exception e) { note="Using defaults. "+e.Message; error=true; }
        }
        Text="NMEA 2000 Diagnostics  ·  C# preview";
        AutoScaleMode=AutoScaleMode.Dpi;
        Font=new Font("Segoe UI",9.5f);
        ClientSize=new Size(1320,819);
        MinimumSize=new Size(950,640);
        StartPosition=FormStartPosition.CenterScreen;
        if (smoke) { Opacity=0; ShowInTaskbar=false; }
        SuspendLayout();
        root.ColumnStyles.Add(new(SizeType.Percent,100));
        root.RowStyles.Add(new(SizeType.Absolute,this.Px(50)));
        root.RowStyles.Add(new(SizeType.Absolute,this.Px(34)));
        root.RowStyles.Add(new(SizeType.Absolute,0));
        root.RowStyles.Add(new(SizeType.Percent,100));
        root.RowStyles.Add(new(SizeType.Absolute,35));
        root.Controls.Add(HeaderPanel(),0,0);
        tools.Padding=Padding.Empty;
        tools.WrapContents=false;
        tools.Dock=DockStyle.None;
        tools.AutoSize=false;
        adapter.Padding=new Padding(14,4,0,2);
        adapter.Dock=DockStyle.Fill;
        adapter.WrapContents=false;
        port.DropDown+=(_,_)=>{ if(!IsOpen)RefreshPorts(); };
        if (profile.LastPort.Length!=0) { port.Items.Add(CanAdapters.Label("Waveshare",profile.LastPort)); port.SelectedIndex=1; }
        port.AccessibleName="CAN adapter";
        port.SelectedIndexChanged+=(_,_)=>{
            string key=CanAdapters.Driver(port.Text);
            bool usb=key!="" && !CanAdapters.Serial(key);
            if(key!="" && key!="Waveshare")autoReconnect.Checked=false;
            if(!IsOpen)mode.SelectedIndex=0;
            baud.Visible=baud.Enabled=!usb;
            if(IsHandleCreated)AdjustChrome();
            baudHint.Text=WaveNetwork.IsGateway(key)?"Gateway controls CAN · 250 kbit/s expected":usb?CanAdapters.Features(key).Interface+" · 250 kbit/s":"Serial baud";
            if(key is "SLCAN" or "CANable")baud.SelectedItem="115200";
            if(key is "Seeed" or "Waveshare")baud.SelectedItem="2000000";
            if(key!="")
            {
                tips.SetToolTip(port,CanAdapters.Hint(key));
                Message(CanAdapters.Hint(key));
            }
        };
        mode.SelectedIndexChanged+=(_,_)=>{
            if (!updating && capture?.Latest.State==CaptureState.Connected)
                Run(async()=>ShowResult(await capture.SetModeAsync(mode.SelectedIndex==1 ? CanMode.Normal : CanMode.Silent)));
        };
        refresh=ViewUi.Button("refreshPorts","Adapters…",ManageAdapters);
        connect=ViewUi.Button("connect","Connect",()=>Run(()=>IsOpen?Disconnect():Start(false)),105);
        demo.Click+=(_,_)=>Run(()=>Start(true));
        open=ViewUi.Button("openLog","Open CSV",()=>Run(OpenRecording),94);
        record=ViewUi.Button("record","Record…",()=>Run(ToggleRecording),95);
        clear=ViewUi.Button("clear","Clear",()=>Run(async()=> {
            if(capture!=null) ShowResult(await capture.ClearAsync());
            else views.Apply(AnalysisSnapshot.Empty,Guid.Empty,0,DateTime.UtcNow);
        }));
        more=ViewUi.Button("tools","Tools  ▾",ShowTools);
        report=ViewUi.Button("report","Report…",SaveReport);
        settings=ViewUi.Button("settings","Settings",EditSettings);
        vesselButton=ViewUi.Button("vessel","Vessel",ShowVessel);
        tips.SetToolTip(vesselButton,"View marine systems, equipment and signal history");
        serviceButton=ViewUi.Button("marineService","Marine",()=>OpenMarine());
        tips.SetToolTip(serviceButton,"Marine diagnostics, multiple networks and commissioning");
        findTask=ViewUi.Button("findTask","Find  Ctrl+K",ShowFinder);
        tips.SetToolTip(findTask,"Search workspaces, diagnostic tools and PGNs (Ctrl+K)");
        tools.Controls.AddRange([findTask,serviceButton,vesselButton,connect,record,open,clear,report,settings,more]);
        canWorkspace=ViewUi.Button("canWorkspace","Battery / Raw CAN…",()=>OpenCan());
        canWorkspace.MinimumSize=new Size(0,26);
        canWorkspace.Margin=new Padding(8,1,0,0);
        engines=ViewUi.Button("engines","J1939 engines…",()=>OpenCan(enginesOnly:true));
        engines.MinimumSize=canWorkspace.MinimumSize;
        engines.Margin=canWorkspace.Margin;
        adapter.Controls.AddRange([portHint,port,refresh,baudHint,baud,modeHint,mode,canWorkspace,engines]);
        root.Controls.Add(adapter,0,1);
        root.Controls.Add(replay,0,2);
        root.Controls.Add(views,0,3);
        var bottom=new Panel { Dock=DockStyle.Fill,Margin=Padding.Empty };
        bottom.Controls.Add(footer);
        bottom.Controls.Add(counters);
        root.Controls.Add(bottom,0,4);
        Controls.Add(root);
        menu.Items.AddRange(new ToolStripItem[]{
            new ToolStripMenuItem("Find a task…",null,(_,_)=>ShowFinder()){ShortcutKeyDisplayString="Ctrl+K"},
            new ToolStripSeparator(),
            new ToolStripMenuItem("Marine diagnostics…",null,(_,_)=>OpenMarine()),
            new ToolStripMenuItem("Test bench…",null,(_,_)=>OpenMarine("bench")),
            new ToolStripMenuItem("Vessel systems…",null,(_,_)=>ShowVessel()),
            canItem,enginesItem,new ToolStripMenuItem("AI sharing…",null,(_,_)=>OpenMarine("agent")),
            new ToolStripSeparator(),catalog,coverage,settingsItem,reportItem,
            new ToolStripSeparator(),refreshItem,clearItem,autoReconnect,archiveItem,trigger,
            new ToolStripSeparator(),strictImport,compare,range,cancel,new ToolStripSeparator(),demo
        });
        enginesItem.Click+=(_,_)=>OpenCan(enginesOnly:true);
        canItem.Click+=(_,_)=>OpenCan();
        refreshItem.Click+=(_,_)=>RefreshPorts();
        clearItem.Click+=(_,_)=>Run(async()=> { if(capture!=null) ShowResult(await capture.ClearAsync()); });
        reportItem.Click+=(_,_)=>SaveReport();
        settingsItem.Click+=(_,_)=>EditSettings();
        foreach (var b in tools.Controls.OfType<Button>()) { b.AutoSize=true; b.AutoSizeMode=AutoSizeMode.GrowAndShrink; }
        ClientSizeChanged+=(_,_)=>AdjustChrome();
        DpiChanged+=(_,_)=>AdjustChrome();
        autoReconnect.CheckedChanged+=(_,_)=>{ if(capture!=null && !demoInput) capture.AutoReconnect=autoReconnect.Checked; };
        archiveItem.Click+=(_,_)=>Run(ToggleArchive);
        trigger.Click+=(_,_)=> { archiveEvents.Mark(); Message("Incident marked in archive."); };
        compare.Click+=(_,_)=>Run(Compare);
        range.Click+=(_,_)=>Run(ExportRange);
        cancel.Click+=(_,_)=>CancelOperation();
        tips.SetToolTip(port,CanAdapters.Help);
        tips.SetToolTip(refresh,CanAdapters.Help);
        tips.SetToolTip(baud,"Serial rate to adapter. NMEA 2000 uses 250 kbit/s.");
        tips.SetToolTip(canWorkspace,"Open CAN diagnostics with the selected adapter. A gateway controls its own CAN mode.");
        tips.SetToolTip(mode,"Silent requests listening only. Normal may acknowledge CAN frames and signal errors. Neither sends application PGNs. Mode unverified.");
        tips.SetToolTip(clear,"Reset live counters and history. An active recording continues.");
        demo.ToolTipText="Simulated heading sensor fault. No port opens.";
        tips.SetToolTip(report,"Save a printable offline HTML report. Identifiers are omitted by default.");
        // Initialize the embedded catalog before a capture worker can receive its first burst.
        catalog.ToolTipText=$"Browse {Canboat.PgnCount} PGNs from {PgnCatalog.Version}";
        views.PgnName=PgnCatalog.Name;
        views.ExportFrames=frames=>Run(()=>ExportVisible(frames));
        views.StartRequested+=command=>{
            if(busy || timeline!=null || IsOpen) return;
            switch(command)
            {
                case "adapter": ManageAdapters();break;
                case "settings": EditSettings();break;
                case "open": open.PerformClick();break;
                case "connect":
                    Run(async()=>{
                        await Start(false);
                        if(capture?.Latest.State==CaptureState.Connected)views.Navigate("values");
                    });
                    break;
                case "engines": OpenCan(enginesOnly:true);break;
                case "battery": OpenCan();break;
                case "catalog": catalog.PerformClick();break;
                case "marine": OpenMarine();break;
                case "recordings": OpenMarine("open");break;
                case "agent": OpenMarine("agent");break;
                case "bench": OpenMarine("bench");break;
                case "vessel": ShowVessel();break;
            }
        };
        views.IntervalRequested+=signal=>Run(()=>InspectSamples(signal));
        views.FrameRequested+=sequence=>Run(()=>FindRecordedFrame(sequence));
        catalog.Click+=(_,_)=>{ using var dialog=CatalogDialog(); dialog.ShowDialog(this); };
        coverage.Click+=(_,_)=>ShowCoverage();
        InitReplay();
        ApplyTheme();
        UpdateUi();
        ResumeLayout(true);
        AdjustChrome();
        timer.Tick+=(_,_)=>UpdateUi();
        Shown+=(_,_)=> {
            AdjustChrome();
            started=DateTime.UtcNow;
            timer.Start();
            if(smoke) Run(()=>Start(true));
        };
        FormClosing+=ClosingForm;
        KeyPreview=true;
        KeyDown+=(_,e)=>{ if(e.KeyCode==Keys.Escape) CancelOperation(); };
    }

    protected override bool ProcessCmdKey(ref System.Windows.Forms.Message msg,Keys keyData)
    {
        if(keyData==(Keys.Control|Keys.K)){ShowFinder();return true;}
        return views.TryNavigate(keyData) || base.ProcessCmdKey(ref msg,keyData);
    }

    readonly Color navy=SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(16,43,64);
    readonly Panel header=new() { Name="sessionHeader",Dock=DockStyle.Fill,Margin=Padding.Empty };
    readonly FlowLayoutPanel adapter=ViewUi.Tools("adapterSetup");
    readonly Label portHint=SetupLabel("Adapter"),baudHint=SetupLabel("Serial baud"),modeHint=SetupLabel("Mode");
    static Label SetupLabel(string title)=>new(){Text=title,AutoSize=true,Margin=new Padding(0,6,7,0)};
    readonly ToolStripMenuItem catalog=new("PGN catalog…");
    readonly ToolStripMenuItem coverage=new("Decoder coverage…");
    string? archiveFailure;
    (bool Offline,bool Live,bool Demo,bool Saving,int Width,int Dpi)? lastChrome;
    int titleWidth;

    private void AdjustChrome()
    {
        if (IsDisposed || root.RowStyles.Count<5 || ClientSize.Width<1) return;
        bool offline=timeline!=null, live=IsOpen || IsRecording, setup=!offline && !live;
        int width=ClientSize.Width;
        lastChrome=(offline,live,demoInput,IsRecording,width,DeviceDpi);
        root.SuspendLayout();
        header.SuspendLayout();
        tools.SuspendLayout();
        adapter.SuspendLayout();
        try
        {
            root.RowStyles[0].Height=this.Px(42);
            root.RowStyles[1].Height=setup?this.Px(38):0;
            root.RowStyles[2].Height=offline?this.Px(35):0;
            root.RowStyles[4].Height=this.Px(23);
            counters.Width=Math.Min(width/2,this.Px(328));
            adapter.Visible=setup;
            engines.Visible=width>=this.Px(1040);
            canWorkspace.Visible=width>=this.Px(895);
            baudHint.Visible=width>=this.Px(665);
            bool gateway=CanAdapters.Mode(port.Text)==CanMode.Gateway;
            modeHint.Visible=!gateway && width>=this.Px(665);
            port.Width=this.Px(gateway?225:148);
            port.DropDownWidth=this.Px(245);
            baud.Width=this.Px(94);
            mode.Width=this.Px(112);
            // While connected the physical mode selector stays beside Disconnect.
            var parent=setup?adapter:tools;
            if (mode.Parent!=parent)
            {
                parent.Controls.Add(mode);
                parent.Controls.SetChildIndex(mode,setup ? 6 : 0);
            }
            mode.Visible=!gateway && (setup || live && !demoInput);
            mode.Margin=new Padding(0,4,8,2);
            foreach(var b in tools.Controls.OfType<Button>())
            {
                b.MinimumSize=new Size(0,this.Px(25));
                b.Padding=new Padding(this.Px(6),1,this.Px(6),1);
                b.Margin=new Padding(0,0,this.Px(5),0);
            }
            connect.Visible=!offline;
            record.Visible=live;
            open.Visible=!live;
            clear.Visible=live && width>=this.Px(940);
            settings.Visible=width>=this.Px(live?1040:880);
            report.Visible=offline || width>=this.Px(live?890:850);
            // Do not rely on fixed button widths. Scale the label before losing a command.
            int Required() => tools.GetPreferredSize(new Size(0,0)).Width;
            findTask.Text=width>=this.Px(750)?"Find  Ctrl+K":"Find";
            int reserve=this.Px(live?305:246);
            vesselButton.Visible=true;
            serviceButton.Visible=true;
            foreach(var optional in new[]{settings,report,clear,vesselButton,serviceButton})
                if(Required()+reserve>width) optional.Visible=false;
            int w=Required();
            tools.SetBounds(width-w-this.Px(4),0,w,Math.Max(1,tools.GetPreferredSize(Size.Empty).Height));
            tools.Top=Math.Max(0,((int)root.RowStyles[0].Height-tools.Height)/2);
            int room=tools.Left;
            titleWidth = room>=this.Px(live ? 550 : 395) ? this.Px(235)
                : room>=this.Px(live ? 425 : 260) ? this.Px(145) : this.Px(44);
            state.SetBounds(titleWidth,0,Math.Max(0,room-titleWidth),(int)root.RowStyles[0].Height);
            header.Invalidate();
        }
        finally
        {
            adapter.ResumeLayout(true);
            tools.ResumeLayout(true);
            header.ResumeLayout(true);
            root.ResumeLayout(true);
        }
    }

    Panel HeaderPanel()
    {
        header.BackColor=navy;
        header.AccessibleName="Session and recording status";
        state.Name="sessionState";
        state.AutoSize=false;
        state.AutoEllipsis=true;
        state.TextAlign=ContentAlignment.MiddleLeft;
        state.UseMnemonic=false;
        header.Controls.AddRange([state,tools]);
        header.Paint+=(_,e)=>
        {
            var g=e.Graphics;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            int P(int n)=>this.Px(n);
            using var pen=new Pen(SystemInformation.HighContrast?SystemColors.HotTrack:Color.FromArgb(86,222,205),P(2));
            g.DrawEllipse(pen,P(11),P(9),P(24),P(24));
            using var brush=new SolidBrush(pen.Color);
            g.FillPolygon(brush,new Point[]{new(P(29),P(13)),new(P(25),P(23)),new(P(17),P(29)),new(P(21),P(19))});
            using var title=new Font("Segoe UI",11.4f,FontStyle.Bold);
            if(titleWidth>P(44))
                TextRenderer.DrawText(g,titleWidth>P(150)?"NMEA 2000 Diagnostics":"NMEA 2000",title,
                    new Rectangle(P(42),0,titleWidth-P(44),header.Height),
                    SystemInformation.HighContrast?SystemColors.WindowText:Color.White,
                    TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis);
        };
        return header;
    }

    bool IsOpen => capture?.Latest.State is CaptureState.Connected or CaptureState.Reconnecting or CaptureState.Connecting;
    bool IsRecording => capture?.Latest.Recording.State is RecordingState.Recording or RecordingState.Stopping;
    AnalysisSnapshot Snapshot => playback?.Analysis ?? capture?.Latest.Analysis ?? AnalysisSnapshot.Empty;

    void ApplyTheme()
    {
        style=ViewStyle.For(profile.Dark);
        views.SetTimeBasis(profile.UseUtc);
        views.Watchlist.Clear();
        views.Watchlist.UnionWith(profile.Watchlist);
        views.SetPreferences(profile.Dark,profile.Nautical,profile.Aliases);
        views.RestoreColumnWidths(profile.ColumnWidths);
        views.RestoreColumnVisibility(profile.ColumnVisibility);
        replay.SetTheme(profile.Dark);
        ViewUi.StyleTools(tools,style);
        ViewUi.StyleTools(adapter,style);
        adapter.BackColor=portHint.BackColor=baudHint.BackColor=modeHint.BackColor=style.Surface;
        tools.BackColor=navy;
        footer.UseMnemonic=counters.UseMnemonic=false;
        foreach(var b in tools.Controls.OfType<Button>())
        {
            if (SystemInformation.HighContrast) continue;
            b.BackColor=Color.FromArgb(29,60,82);
            b.ForeColor=Color.White;
            b.FlatAppearance.BorderColor=Color.FromArgb(63,94,115);
            b.FlatAppearance.MouseOverBackColor=Color.FromArgb(42,82,102);
            b.FlatAppearance.MouseDownBackColor=Color.FromArgb(21,46,68);
        }
        BackColor=style.Background;
        counters.BackColor=footer.BackColor=style.Surface;
        counters.ForeColor=style.Muted;
        if(SystemInformation.HighContrast) return;
        style.StyleButton(findTask,true);
        connect.BackColor=Color.FromArgb(8,117,123); connect.ForeColor=Color.White;
        connect.FlatAppearance.MouseOverBackColor=Color.FromArgb(7,94,99);
        connect.FlatAppearance.MouseDownBackColor=Color.FromArgb(6,72,81);
    }

    void OpenMarine(string? destination=null)
    {
        if(closing)return;
        vessel.Close();
        CurrentInput GetCurrent()
        {
            var live=capture?.Latest;
            return new(playback?.SessionId??live?.SessionId??Guid.Empty,playback?.Generation??live?.Generation??0,
                "nmea2000",playback?.Utc??live?.Utc??DateTime.UtcNow,playback?.Analysis??live?.Analysis??AnalysisSnapshot.Empty,
                timeline!=null?"Current NMEA replay":demoInput?"Current NMEA demo":IsOpen?"Current NMEA input":"Current · disconnected");
        }
        using var centre=new MarineCentre(style,(sessionProfile??profile).Name,GetCurrent);
        if(destination!=null)centre.StartAt(destination);
        centre.ShowDialog(this);
    }

    void ShowVessel()
    {
        vessel.Open(this,style,loadVessel,()=>Run(()=>Start(true,true)),()=>playing=false,UpdateUi,views);
    }

    void OpenCan(LogInfo? info=null,bool enginesOnly=false,bool startDemo=false)
    {
        if (IsOpen || IsRecording || timeline!=null || closing) return;
        vessel.Close();
        using var form=new CanForm(port.Text,int.Parse(baud.Text),profile.Dark,info,enginesOnly,
            vesselName:profile.Name,loadSettings:loadVessel);
        if(startDemo)form.StartDemo();
        form.ShowDialog(this);
    }

    void ShowTools()
    {
        enginesItem.Enabled=canItem.Enabled=canWorkspace.Enabled;
        coverage.Enabled=Snapshot.Pgns.Count!=0;
        refreshItem.Visible=!refresh.Visible && timeline==null && !IsOpen;
        refreshItem.Enabled=refresh.Enabled;
        clearItem.Visible=!clear.Visible && timeline==null;
        clearItem.Enabled=clear.Enabled;
        settingsItem.Visible=!settings.Visible;
        reportItem.Visible=!report.Visible;
        archiveItem.Text=archive==null?"Start archive…":"Stop archive";
        archiveItem.Enabled=!busy && (archive!=null || IsOpen);
        trigger.Enabled=archive!=null;
        autoReconnect.Enabled=!demoInput && timeline==null && CanAdapters.Driver(port.Text)=="Waveshare";
        compare.Enabled=range.Enabled=!busy && timeline!=null;
        cancel.Enabled=busy || advancing;
        menu.Show(more,new Point(0,more.Height));
    }

    VesselProfile CurrentProfile() => profile with
    {
        LastPort=CanAdapters.Driver(port.Text)=="Waveshare"?CanAdapters.Endpoint(port.Text):"",
        ColumnWidths=views.ColumnWidths(), ColumnVisibility=views.ColumnVisibility(),
        Watchlist=views.Watchlist.Order(StringComparer.Ordinal).ToArray()
    };

    void EditSettings()
    {
        using var settingsDialog=new ProfileDialog(CurrentProfile(),Snapshot);
        if (settingsDialog.ShowDialog(this)!=DialogResult.OK) return;
        vessel.Close();
        profile=settingsDialog.Result;
        if (profile.LastPort.Length!=0 && !IsOpen)
        {
            string saved=CanAdapters.Label("Waveshare",profile.LastPort);
            if (!port.Items.Contains(saved)) port.Items.Add(saved);
            port.SelectedItem=saved;
        }
        ApplyTheme();
        Message("Profile applied. Capture settings take effect next session.");
    }

    void ManageAdapters()
    {
        if(IsOpen || busy || timeline!=null)return;
        using var picker=new AdapterManager(style,port.Text,int.Parse(baud.Text));
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        RefreshPorts();
        if(CanAdapters.Manual(CanAdapters.Driver(picker.Selection)) && !port.Items.Contains(picker.Selection))port.Items.Add(picker.Selection);
        if(!port.Items.Contains(picker.Selection)){Message("Adapter unavailable. Refresh and retry.",true);return;}
        port.SelectedItem=picker.Selection;
        baud.SelectedItem=picker.SerialRate.ToString();
        mode.SelectedIndex=0;
        Message(CanAdapters.Hint(CanAdapters.Driver(port.Text)));
    }

    void RefreshPorts()
    {
        try
        {
            string previous=port.Text,serialRate=baud.Text;
            if(CanAdapters.Available(previous) && port.DroppedDown && port.Items.Count>2)return;
            var options=CanAdapters.Scan(out string status,selected:previous);
            port.Items.Clear();
            port.Items.Add("Choose…");
            port.Items.AddRange(options);
            port.SelectedIndex=Array.IndexOf(options,previous)+1;
            if(port.Text==previous)baud.SelectedItem=serialRate;
            Message(status);
        }
        catch(Exception ex) { Message(ex.Message,true); }
    }

    async void Run(Func<Task> command)
    {
        if (busy || closing) return;
        busy=true;
        try { await command(); }
        catch(OperationCanceledException) { Message("Operation cancelled."); }
        catch(Exception e) { Message(e.GetBaseException().Message,true); }
        finally { busy=false; if (!closing) UpdateUi(); }
    }

    void Message(string text,bool failure=false)
    {
        error=failure;
        note=text;
        if (smoke && failure) { Trace.WriteLine(text); }
    }
    void ShowResult(CommandResult result) => Message(result.Message,!result.Success);

    async Task Start(bool synthetic,bool fullVessel=false)
    {
        if (timeline!=null) return;
        if (!synthetic && !CanAdapters.Available(port.Text))
        {
            RefreshPorts();
            port.Focus();
            if(port.Items.Count>1){port.DroppedDown=true;Message("Choose the correct adapter and firmware, then press Connect.");}
            else Message("Choose Adapters… for manual USB and Ethernet connections.");
            return;
        }
        if (capture!=null) { await StopArchive(); await capture.DisposeAsync(); }
        lastArchive=null;
        archiveFailure=null;
        demoInput=synthetic;
        vesselDemo=synthetic && fullVessel;
        var options=profile.Options();
        if (synthetic && profile.Deadlines.Count==0)
            options=options with { MissingAfterMs=new Dictionary<int,int>{{127250,500}} };
        sessionProfile=profile;
        var clock=SystemClock.Instance;
        var analysis=new NetworkAnalysis(clock,options);
        analysis.FindingOpened+=archiveEvents.FindingOpened;
        string adapterName=port.Text;
        capture=new CaptureSession(()=>synthetic ? new DemoSource(fullVessel) : CanAdapters.Create(adapterName),clock,analysis,PgnCatalog.Name)
        { AutoReconnect=!synthetic && CanAdapters.Driver(adapterName)=="Waveshare" && autoReconnect.Checked };
        capture.FrameObserved+=archiveEvents.Observe;
        capture.Incident+=archiveEvents.Incident;
        var context = new AdapterContext(synthetic?"DEMO":CanAdapters.ContextName(adapterName),synthetic?2000000:CanAdapters.Baud(adapterName,int.Parse(baud.Text)),
            synthetic?CanMode.Silent:CanAdapters.Mode(adapterName)==CanMode.Gateway?CanMode.Gateway:mode.SelectedIndex==1?CanMode.Normal:CanMode.Silent);
        var result=await capture.ConnectAsync(context);
        if(synthetic && result.Success) Message(fullVessel?"Vessel demo · Inspect simulated equipment in Vessel systems.":"Demo · Source 15 pauses at 14 s and returns at 26 s.");
        else ShowResult(result);
    }

    async Task Disconnect()
    {
        if (capture==null) return;
        ShowResult(await capture.DisconnectAsync());
        await StopArchive();
        updating=true;
        mode.SelectedIndex=0;
        updating=false;
    }

    async Task ToggleRecording()
    {
        if (capture==null) return;
        if (IsRecording)
        {
            var result=await capture.StopRecordingAsync();
            if(result.Success) Message(result.Message+"  "+capture.Latest.Recording.Path);
            else ShowResult(result);
            return;
        }
        using var save=new SaveFileDialog { Filter="Traffic log|*.csv",DefaultExt="csv",OverwritePrompt=false,
            FileName=$"NMEA2000-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}Z.csv" };
        if (save.ShowDialog(this)==DialogResult.OK)
        {
            string path=save.FileName;
            ProtectBaseline(path);
            await Work("Opening recording",async token=>
            {
                bool exists=await Task.Run(()=>File.Exists(path)).WaitAsync(token);
                if (exists && MessageBox.Show(this,$"Replace the existing file?\r\n{path}","Recording destination",
                    MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)
                { Message("Recording cancelled."); return; }
                ShowResult(await capture.StartRecordingAsync(path,exists,token));
            });
        }
    }

    async Task ToggleArchive()
    {
        if (archive!=null) { await StopArchive(); return; }
        if (capture?.Latest.State!=CaptureState.Connected) return;
        if (profile.PreEventSeconds==0 && profile.SegmentMinutes==0)
        { Message("Set a fault window or rotation interval in Settings → Archive first.",true); return; }
        using var folder=new FolderBrowserDialog { Description="Choose the parent folder for a new archive" };
        if(folder.ShowDialog(this)!=DialogResult.OK || capture.Latest.State!=CaptureState.Connected) return;
        archiveSession=capture.Latest.SessionId;
        string parent=folder.SelectedPath;
        var settings=profile;
        var sessionId=archiveSession;
        var create=Task.Run(()=>new EventArchive(parent,SystemClock.Instance,settings,sessionId:sessionId));
        EventArchive candidate;
        try { candidate=await create.WaitAsync(lifetime.Token); }
        catch (OperationCanceledException)
        {
            _=CloseUnusedArchive(create);
            throw;
        }
        if (capture.Latest is not {State:CaptureState.Connected} current || current.SessionId!=sessionId)
        {
            _=CloseUnusedArchive(create);
            Message("Capture changed while preparing the archive. Start it again in the new session.",true);
            return;
        }
        archiveFailure=null;
        archive=lastArchive=candidate;
        archiveEvents.Start(archive,archiveSession);
        Message("Archive started in "+archive.DirectoryPath);
    }

    static async Task CloseUnusedArchive(Task<EventArchive> create)
    {
        try
        {
            var unused=await create.ConfigureAwait(false);
            await unused.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex) { Trace.WriteLine(ex.Message); }
    }

    async Task StopArchive()
    {
        if (archive is not {} a) return;
        archive=null;
        archiveEvents.Stop(closing?"Application closing":"Archive stopped");
        var drain=a.DisposeAsync().AsTask();
        if (await Task.WhenAny(drain,Task.Delay(5000))!=drain)
        {
            string warning="Storage has not finished writing. Treat the archive as partial. "+a.DirectoryPath;
            archiveFailure=warning;
            Message(warning,true);
            if (closing && !smoke) MessageBox.Show(this,warning,"Partial archive",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            return;
        }
        await drain;
        if(closing && !smoke && a.Error is {} problem)
            MessageBox.Show(this,problem+"  "+a.DirectoryPath,"Partial archive",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        archiveFailure=a.Error;
        Message(a.Error??$"Archive saved · {a.Saved:N0} rows · {a.DirectoryPath}",a.Error!=null);
    }

    void UpdateUi()
    {
        if (closing) return;
        var live=capture?.Latest;
        bool playingLog=timeline!=null;
        bool connected=live?.State==CaptureState.Connected;
        bool available=!busy && !IsOpen && !playingLog && !IsRecording;
        port.Enabled=refresh.Enabled=demo.Enabled=available;
        baud.Enabled=available && (CanAdapters.Serial(CanAdapters.Driver(port.Text)) || !CanAdapters.Available(port.Text));
        engines.Enabled=canWorkspace.Enabled=available;
        settings.Enabled=findTask.Enabled=!busy;
        connect.Enabled=!busy && !playingLog && (available || IsOpen);
        connect.Text=IsOpen?(demoInput?"Stop demo":"Disconnect"):"Connect";
        open.Enabled=available || (playingLog && !busy);
        connect.BackColor=SystemInformation.HighContrast?SystemColors.Window:connect.Enabled?Color.FromArgb(8,117,123):style.Line;
        record.Enabled=connected && !busy && live?.Recording.State!=RecordingState.Stopping;
        record.Text=IsRecording?"Stop recording":"Record…";
        record.AccessibleName=record.Text;
        connect.AccessibleName=connect.Text;
        record.ForeColor=SystemInformation.HighContrast ? SystemColors.WindowText :
            IsRecording ? Color.FromArgb(255,190,154) : Color.White;
        if(lastChrome!=(playingLog,IsOpen || IsRecording,demoInput,IsRecording,ClientSize.Width,DeviceDpi)) AdjustChrome();
        clear.Enabled=!playingLog && !busy && capture!=null;
        mode.Enabled=CanAdapters.Mode(port.Text)!=CanMode.Gateway && !busy && !playingLog && (!IsOpen || connected && !demoInput);
        if (connected && !busy && live!=null)
        {
            updating=true; mode.SelectedIndex=live.Context.Mode==CanMode.Normal?1:0; updating=false;
        }
        if (playingLog) PlayTick();
        else if(live!=null)
        {
            var status=live.LastFault ?? (connected ?
                (demoInput?(vesselDemo?"Vessel demo":"Demo · 30 s cycle"):
                 live.Context.Mode==CanMode.Gateway?$"{live.Context.Port} · gateway controls CAN":
                 $"{live.Context.Port} · {live.Context.Mode} requested · adapter mode unverified") :
                 "Capture retained · disconnected");
            views.Apply(live.Analysis,live.SessionId,live.Generation,live.Utc,false,status,live.Ticks/(double)SystemClock.Instance.Frequency);
            if(archive!=null && (!connected || archiveSession!=live.SessionId || archive.Finished)) Run(StopArchive);
        }
        else views.Apply(AnalysisSnapshot.Empty,Guid.Empty,0,DateTime.UtcNow,false,"No input · Silent by default");
        string input=playingLog ? playing?"Replay · playing":"Replay · paused"
            : connected && demoInput ? "Demo" : connected && live!.Context.Mode==CanMode.Gateway ? $"{live.Context.Port} · gateway controls CAN"
            : connected ? $"{live!.Context.Port} · {live.Context.Mode} requested · unverified"
            : live?.State==CaptureState.Reconnecting?"Reconnecting":"Disconnected";
        if(vessel.IsOpen)
            vessel.Present((sessionProfile??profile).Name,"nmea2000",input,available,demoInput,
                playback?.Analysis??live?.Analysis??AnalysisSnapshot.Empty,playback?.SessionId??live?.SessionId??Guid.Empty,
                playback?.Generation??live?.Generation??0,timeline,playback,profile.Aliases);
        var rec=live?.Recording;
        var activeGap=views.Data.Findings.FirstOrDefault(x=>x.Code=="CaptureGap" && x.State==FindingState.Active);
        string writer=IsRecording && rec!=null?$"REC {rec.Written:N0} · {TimeSpan.FromSeconds(rec.ElapsedSeconds):hh\\:mm\\:ss}":"";
        var armed=archive!=null?$"Archive {archive.Saved:N0}":"";
        var frozen=views.Frozen?"Traffic frozen":"";
        string primary=string.Join("    ·    ",new[]{input,writer,armed,frozen}.Where(x=>x.Length!=0));
        string detail=string.Join("    ·    ",primary,views.TimeLabel,"250 kbit/s");
        bool fits=TextRenderer.MeasureText(detail,state.Font).Width < state.Width;
        if(!fits && (writer.Length+armed.Length>0 || views.Frozen))
        {
            string compact=connected && !demoInput?$"{live!.Context.Port} · mode unverified":input;
            string activity=string.Join(" · ",new[]{IsRecording?"REC":"",archive!=null?"Archive":"",frozen}.Where(x=>x.Length!=0));
            primary=compact+" · "+activity;
            if(TextRenderer.MeasureText(primary,state.Font).Width>=state.Width)
                primary=compact+Environment.NewLine+activity;
        }
        state.Text=fits?detail:primary;
        if(connected && live?.AdapterDetails is {} description)detail+=Environment.NewLine+description;
        if(tips.GetToolTip(state)!=detail) tips.SetToolTip(state,detail);
        Text=$"NMEA 2000 Diagnostics  ·  C# preview  ·  {(sessionProfile??profile).Name}";
        state.ForeColor=SystemInformation.HighContrast ? SystemColors.WindowText : IsRecording?Color.FromArgb(255,172,140)
            :playingLog||connected?Color.FromArgb(104,229,210):Color.FromArgb(200,218,230);
        string? failure=rec?.Error ?? archive?.Error ?? archiveFailure ?? live?.LastFault;
        string? alert=activeGap!=null ? "Capture gap · "+activeGap.Reason :
            playingLog && replayArchive is { Blocked:true } blocked ? blocked.Note : null;
        string text=failure ?? alert ?? (error || busy ? note : IsRecording && rec!=null
            ? $"{rec.State} · {rec.Written:N0} written · {rec.Pending:N0} pending · {rec.Path}" : note);
        if (footer.Text!=text) { footer.Text=text; tips.SetToolTip(footer,text); }
        footer.ForeColor=failure!=null||error ? style.Error : alert!=null ? style.Warn : style.Muted;
        counters.Text=playingLog? $"{views.TimeLabel}  ·  {timeline!.Info.Count:N0} rows  ·  {timeline.Info.WarningCount:N0} warnings"
            : $"{views.TimeLabel}  ·  Driver {live?.DriverErrors??0:N0}  ·  Decode {live?.DecodeErrors??0:N0}  ·  Noise {live?.NoiseBytes??0:N0} B";
        string tip=playingLog ? timeline!.Info.Path : $"{live?.BufferedBytes??0:N0} bytes buffered · {live?.QueuedBytes??0:N0} queued";
        if(tips.GetToolTip(counters)!=tip) tips.SetToolTip(counters,tip);
        if(smoke && !busy && started!=default)
        {
            if (Snapshot.Devices.Count>=4 && Snapshot.Measurements.Count>0 && Snapshot.TotalFrames>80) { SmokePassed=true; Close(); }
            else if ((DateTime.UtcNow-started).TotalSeconds>10) Close();
        }
    }

    async void ClosingForm(object? sender,FormClosingEventArgs e)
    {
        if(readyToClose) return;
        e.Cancel=true;
        if(closing) return;
        closing=true;
        vessel.Close();
        lifetime.Cancel();
        timer.Stop();
        Enabled=false;
        CancelOperation();
        footer.Text="Finishing pending operations…";
        try
        {
            while(busy || advancing) await Task.Delay(25);
            timeline?.Dispose();
            if (capture!=null)
            {
                Task stop = Disconnect();
                if (await Task.WhenAny(stop,Task.Delay(5000))!=stop)
                    footer.Text="Waiting for storage. Recording is incomplete until the final flush.";
                await stop;
                await capture.DisposeAsync();
                if (!smoke && capture.Latest.Recording.Error is {} problem)
                    MessageBox.Show(this,problem,"Partial recording",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            }
        }
        catch(Exception ex) { if(!smoke) MessageBox.Show(this,ex.Message,"Closing"); }
        finally
        {
            readyToClose=true;
            BeginInvoke(new Action(Close));
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { timer.Dispose(); tips.Dispose(); menu.Dispose(); lifetime.Dispose(); }
        base.Dispose(disposing);
    }
}
