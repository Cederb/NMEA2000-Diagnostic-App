using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class CanForm : Form
{
    readonly ViewStyle style;
    readonly VesselWorkspace vessel=new();
    readonly string vesselName;
    readonly bool shared;
    readonly ComboBox profiles = new() { Name="canProfile",AccessibleName="Protocol profile",
        DropDownStyle=ComboBoxStyle.DropDownList,Width=202,Margin=new(0,4,10,4) };
    readonly ComboBox port = ViewUi.Choice("canPort",94,"No port");
    readonly ComboBox rate = ViewUi.Choice("canRate",115,CanBus.Rates.ToArray().Select(x=>$"{x} kbit/s").ToArray());
    readonly ComboBox fdRate=ViewUi.Choice("fdRate",118,"Classic CAN","FD 2 Mbit/s","FD 5 Mbit/s");
    readonly ComboBox width = ViewUi.Choice("canWidth",80,"11-bit","29-bit");
    readonly TextBox address = ViewUi.Entry("canAddress","Hex ID",74);
    readonly ComboBox device = ViewUi.Choice("canDevice",220,"All frames");
    readonly TextBox filter = ViewUi.Entry("canFilter","Filter by ID, signal or data",180);
    readonly Label state = Line("canState"),hint = Line("canHint"),footer=Line("canStatus"),matches=Line("canMatches");
    readonly Label position = ViewUi.Caption("0.0 s");
    readonly TrackBar seek = new() { Name="canSeek",AccessibleName="Position in recording",Maximum=1000,
        AutoSize=false,Height=29,Width=178,TickStyle=TickStyle.None,Margin=new(0,1,6,0) };
    readonly Button connect,refresh,record,open,demo,leave,play,step,start,end,closeLog,apply;
    readonly FlowLayoutPanel transport=ViewUi.Tools("canTransport");
    readonly TableLayoutPanel cards=new() { Dock=DockStyle.Fill,RowCount=1,ColumnCount=5,AutoSize=true,Margin=Padding.Empty };
    readonly Label[] metrics=new Label[5];
    readonly Button[] sections=new Button[5];
    readonly Label[] captions=new Label[5];
    readonly ComboBox library=ViewUi.Choice("engineLibrary",173,"Engine makes","All NAME codes","PGNs and SPNs","OEM fault index","Extension fields","ECU coverage","Controller faults");
    readonly Button engineFiles;
    bool Marine=>Profile==CanProfiles.Marine;
    readonly DataGridView table=new()
    {
        Name="canData",Dock=DockStyle.Fill,ReadOnly=true,VirtualMode=true,RowHeadersVisible=false,
        AllowUserToAddRows=false,AllowUserToDeleteRows=false,AllowUserToResizeRows=false,MultiSelect=false,
        BorderStyle=BorderStyle.None,CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal,
        SelectionMode=DataGridViewSelectionMode.FullRowSelect,EnableHeadersVisualStyles=false,
        ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
        AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,Margin=new(12,0,12,4),
        ClipboardCopyMode=DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText
    };
    CanProfile Profile => (CanProfile)profiles.SelectedItem!;
    int section = -1;
    readonly List<(string[] Cells,Color Color,double Fraction,string References)> rows=new();
    static Label Line(string name) => new() { Name=name, Dock=DockStyle.Fill,AutoEllipsis=true,
        UseMnemonic=false, TextAlign=ContentAlignment.MiddleLeft,Margin=new(14,0,10,0) };
    static FlowLayoutPanel Bar(string name) => new()
    {
        Name=name,Dock=DockStyle.Fill,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,
        Margin=Padding.Empty,Padding=new(12,5,0,4)
    };

    internal CanForm(string previousPort="",int serialRate=2000000,bool dark=false,LogInfo? file=null,bool enginesOnly=false,
        string? engineDatabasePath=null,string vesselName="Default",bool loadSettings=true,string? sharedProfile=null)
    {
        shared=sharedProfile!=null;
        this.vesselName=vesselName;
        baud=serialRate;
        enginePathJson=engineDatabasePath??EngineDatabase.DefaultPath;
        try { engineDb=EngineDatabase.Load(enginePathJson); }
        catch(Exception ex) { engineWarning="Local database ignored · "+ex.Message; }
        style=ViewStyle.For(dark);
        Text="CAN diagnostics   ·   Marine engines, batteries and raw traffic";
        StartPosition=FormStartPosition.CenterParent;
        AutoScaleMode=AutoScaleMode.Dpi;
        Font=new Font("Segoe UI",9.5f);
        BackColor=style.Background;
        ForeColor=style.Ink;
        var area=Screen.FromControl(this).WorkingArea;
        ClientSize=new(Math.Min(this.Px(1130),area.Width-45),Math.Min(this.Px(708),area.Height-90));
        MinimumSize=new(Math.Min(this.Px(865),Math.Max(865,area.Width-35)),Math.Min(this.Px(535),Math.Max(535,area.Height-60)));
        var root=new TableLayoutPanel { Dock=DockStyle.Fill,ColumnCount=1,RowCount=9 };
        root.ColumnStyles.Add(new(SizeType.Percent,100));
        foreach (var size in new[]{46,0,30,0,0,0,0,-1,30})
            root.RowStyles.Add(size==0 ? new(SizeType.AutoSize) :
                size<0 ? new(SizeType.Percent,100) : new(SizeType.Absolute,size));
        var heading=new Panel { Name="canHeading",Dock=DockStyle.Fill,
            BackColor=SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(16,43,64),Margin=Padding.Empty };
        var title=Line("canTitle");
        title.Dock=DockStyle.Left;
        title.Width=this.Px(177);
        title.Padding=new(14,0,0,0);
        title.Text="CAN diagnostics";
        title.Font=new Font(Font.FontFamily,13,FontStyle.Bold);
        title.ForeColor=state.ForeColor=SystemInformation.HighContrast ? SystemColors.WindowText : Color.White;
        var files=Bar("canFiles");
        files.Dock=DockStyle.Right;
        files.WrapContents=false;
        files.Padding=new(4,5,5,0);
        root.RowStyles[0].Height=Math.Max(46,Font.Height+32);
        profiles.Width=this.Px(189);
        rate.Width=this.Px(95);
        width.Width=this.Px(73);
        port.Width=this.Px(148);
        fdRate.Width=this.Px(114);
        fdRate.AccessibleName="CAN FD data rate";
        address.Width=this.Px(60);
        device.Width=this.Px(200);
        void FitSearch()=>filter.Width=this.Px(ClientSize.Width<this.Px(966)?108:164);
        Resize+=(_,_)=>FitSearch();
        FitSearch();
        library.Width=this.Px(172);
        files.Controls.AddRange([
            open=ViewUi.Button("canOpen","Open CSV",OpenFile),
            demo=ViewUi.Button("canDemo","Examples ▾",ShowExamples),
            ViewUi.Button("canMarineService","Marine",OpenMarine),
            ViewUi.Button("canVessel","Vessel",()=>vessel.Open(this,style,loadSettings,
                ()=>Run(Demo),()=>playing=false,UpdateControls)),
            leave=ViewUi.Button("canLeave","Back to NMEA",Close)
        ]);
        foreach (Button button in files.Controls) style.StyleButton(button);
        heading.Controls.AddRange([state,title,files]);
        root.Controls.Add(heading,0,0);
        profiles.Items.AddRange(CanProfiles.All.Cast<object>().ToArray());
        var setup=Bar("canSetup");
        addressField.Controls.AddRange([ViewUi.Caption("Hex ID"),address]);
        sourceField.Controls.AddRange([sourceLabel,device]);
        ViewUi.StyleTools(addressField,style);
        ViewUi.StyleTools(sourceField,style);
        setup.Controls.AddRange([ViewUi.Caption("Profile"),profiles,addressField,
            apply=ViewUi.Button("canApply","Apply ID",()=>Run(ApplyProfile)),
            rate,width,fdRate,port,refresh=ViewUi.Button("canRefresh","Adapters…",ManageAdapters),
            connect=ViewUi.Button("canConnect","Connect",()=>Run(ToggleLive)),
            record=ViewUi.Button("canRecord","Record…",ToggleRecord),
            engineFiles=ViewUi.Button("engineDatabase","Database…",OpenEngineDatabase),sourceField]);
        ViewUi.StyleTools(setup,style);
        style.StyleButton(connect,true);
        root.Controls.Add(setup,0,1);
        hint.ForeColor=style.Muted;
        root.Controls.Add(hint,0,2);
        transport.Padding=new(12,3,0,6);
        transport.Controls.AddRange([
            start=ViewUi.Button("canStart","Start",()=>Run(()=>AdvanceReplay(0,true,true))),
            play=ViewUi.Button("canPlay","Play",TogglePlay),
            step=ViewUi.Button("canStep","Step",()=>Run(()=>AdvanceReplay(0,false,true))),
            end=ViewUi.Button("canEnd","End",()=>Run(()=>AdvanceReplay(timeline!.Info.Duration))),
            closeLog=ViewUi.Button("canCloseLog","Close CSV",CloseLog),seek,position]);
        seek.MouseUp+=(_,_)=>SeekPosition();
        seek.KeyUp+=(_,_)=>SeekPosition();
        ViewUi.StyleTools(transport,style);
        root.Controls.Add(transport,0,3);
        string[] labels = BatteryLabels;
        cards.Padding=new(9,4,9,6);
        for(int i=0;i<5;i++)
        {
            cards.ColumnStyles.Add(new(SizeType.Percent,20));
            var card=new TableLayoutPanel { Dock=DockStyle.Fill,AutoSize=true,ColumnCount=1,RowCount=2,
                BackColor=style.Surface,Padding=new(10,6,6,7),Margin=new(3,0,3,0) };
            var caption=captions[i]=ViewUi.Caption(labels[i]);
            caption.ForeColor=style.Muted;
            var value=metrics[i]=ViewUi.Caption("—");
            value.Name="canMetric"+i;
            value.Font=new Font(Font.FontFamily,15,FontStyle.Bold);
            value.ForeColor=style.Accent;
            card.Controls.Add(caption,0,0);
            card.Controls.Add(value,0,1);
            cards.Controls.Add(card,i,0);
        }
        root.Controls.Add(cards,0,4);
        string[] names = ["Measurements","Cells","Alarms","Raw frames","Reference"];
        for(int i=0;i<names.Length;i++)
        {
            int index=i;
            sections[i]=ViewUi.Button("canTab"+i,names[i],()=>{SetSection(index);UpdateControls();});
            tabs.Controls.Add(sections[i]);
        }
        tabs.Controls.AddRange([library,ViewUi.Caption("Filter"),filter,
            clearFilter=ViewUi.Button("canClearFilter","Clear",()=>filter.Clear()),
            showFrames=ViewUi.Button("canShowFrames","Show frames",OpenFrames),
            returnToSource=ViewUi.Button("canReturn","Back to source",BackToSource)]);
        library.SelectedIndexChanged+=(_,_)=>{ if (Marine && section==4) SetSection(4); };
        ViewUi.StyleTools(tabs,style);
        root.Controls.Add(tabs,0,5);
        matches.ForeColor=style.Muted;
        matches.MinimumSize=new(0,this.Px(29));
        root.Controls.Add(matches,0,6);
        table.BackgroundColor=style.Surface;
        table.GridColor=style.Line;
        table.DefaultCellStyle=new DataGridViewCellStyle { BackColor=style.Surface,ForeColor=style.Ink,
            SelectionBackColor=style.Tint,SelectionForeColor=style.Ink,Padding=new Padding(5,0,3,0) };
        table.AlternatingRowsDefaultCellStyle.BackColor=style.Background;
        table.ColumnHeadersDefaultCellStyle=new DataGridViewCellStyle { BackColor=style.Surface,ForeColor=style.Muted,
            Font=new Font(Font,FontStyle.Bold),SelectionBackColor=style.Surface,SelectionForeColor=style.Ink,
            Padding=new Padding(5,0,3,0) };
        table.CellValueNeeded+=(_,e)=>{
            if (e.RowIndex>=0 && e.RowIndex<rows.Count && e.ColumnIndex>=0 && e.ColumnIndex<rows[e.RowIndex].Cells.Length)
                e.Value=rows[e.RowIndex].Cells[e.ColumnIndex];
        };
        table.CellFormatting+=(_,e)=>{
            if (e.RowIndex>=0 && e.RowIndex<rows.Count && e.CellStyle!=null)
                e.CellStyle.ForeColor=rows[e.RowIndex].Color;
        };
        table.CellPainting+=PaintBar;
        var body=new Panel {Dock=DockStyle.Fill,Margin=new(12,0,12,4)};
        body.Controls.AddRange([home,emptyResults,table]);
        root.Controls.Add(body,0,7);
        root.Controls.Add(footer,0,8);
        Controls.Add(root);
        ConfigureHome();
        ConfigureEvidence();
        address.MaxLength=5;
        profiles.SelectedIndexChanged+=(_,_)=> { if (!setting) Run(ApplyProfile); };
        filter.TextChanged+=(_,_)=>RenderRows();
        DpiChanged+=(_,_)=> {
            title.Width=this.Px(177);
            root.RowStyles[0].Height=Math.Max(46,Font.Height+32);
            table.ColumnHeadersHeight=this.Px(31);
            table.RowTemplate.Height=this.Px(28);
            SetSection(section,trace!=null);
        };
        port.SelectedIndexChanged+=(_,_)=>{
            string driver=CanAdapters.Driver(port.Text);
            port.Width=this.Px(WaveNetwork.IsGateway(driver)?224:148);
            port.DropDownWidth=this.Px(245);
            if(driver is "CANable" or "SLCAN")baud=115200;
            if(driver is "Waveshare" or "Seeed")baud=2000000;
            if(!setting && timeline==null)fdRate.SelectedIndex=0;
            UpdateControls();
        };
        device.SelectedIndexChanged+=(_,_)=> { if (!setting) Present(); };
        timer.Tick+=(_,_)=>Poll();
        FormClosing+=OnClosing;
        Shown+=(_,_)=>{
            if(Owner is MarineCentre)leave.Text=leave.AccessibleName="Back to Marine";
            table.RowTemplate.Height=this.Px(28);
            table.ColumnHeadersHeight=this.Px(31);
            if(shared)return;
            RefreshPorts(previousPort);
            baud=serialRate;
            timer.Start();
            if(file!=null) Run(()=>LoadLog(file));
        };
        if(shared)
        {
            // This mode consumes the host's immutable snapshots only. No timer, port
            // discovery, adapter selection, local replay, recorder or profile edits.
            foreach(Control c in setup.Controls)
                if(c!=sourceField){c.Visible=false;c.Enabled=false;}
            foreach(Control c in files.Controls)
                if(c!=leave){c.Visible=false;c.Enabled=false;}
            transport.Visible=home.Visible=false;
            setup.Controls.Add(ViewUi.Caption("Shared session · Read only"));
        }
        var initial=sharedProfile!=null?CanProfiles.Find(sharedProfile):enginesOnly?CanProfiles.Marine:CanProfiles.Raw;
        SelectProfile(new(initial.Defaults,initial.Key));
        if (enginesOnly && file==null) SetSection(4);
        Present();
        UpdateControls();
    }

    internal void PresentSession(AnalysisSnapshot snapshot,string summary,bool reset)
    {
        if(!shared||closing||IsDisposed)return;
        if(reset&&trace!=null)SetSection(trace.Section);
        state.Text=summary;
        data=snapshot;Present();
        footer.Text=$"{snapshot.TotalFrames:N0} frames · {snapshot.CompletedMessages:N0} decoded · {snapshot.Can?.Rejected??0:N0} rejected · {snapshot.Can?.Gaps??0:N0} gaps"+
            (snapshot.Can?.LastIssue is {Length:>0} issue?" · "+issue:"");
    }

    void ShowExamples()
    {
        if(busy||live!=null)return;
        var examples=new ContextMenuStrip();
        examples.Items.Add("Battery demo",null,(_,_)=>Run(()=>DemoFor(false)));
        examples.Items.Add("Engine demo",null,(_,_)=>Run(()=>DemoFor(true)));
        examples.Closed+=(_,_)=>examples.Dispose();
        examples.Show(demo,0,demo.Height);
    }
    internal void StartDemo()
    {
        if(Visible) Run(Demo);
        else Shown+=(_,_)=>Run(Demo);
    }

    void OpenMarine()
    {
        vessel.Close();
        CurrentInput GetCurrent()
        {
            var snapshot=live?.Latest;
            return new(cursor?.SessionId??snapshot?.SessionId??Guid.Empty,cursor?.Generation??snapshot?.Generation??0,
                (replayProfile??Profile).Key,cursor?.Utc??snapshot?.Utc??DateTime.UtcNow,data,
                timeline==null?live==null?"Current CAN · offline":"Current CAN input":timeline.Info.ContainsDemo?"CAN demo":"Current CAN replay");
        }
        using var centre=new MarineCentre(style,vesselName,GetCurrent,engineDb);
        centre.ShowDialog(this);
    }

    void PaintBar(object? sender,DataGridViewCellPaintingEventArgs e)
    {
        if(Marine || section!=1 || e.ColumnIndex!=2 || e.RowIndex<0 || e.RowIndex>=rows.Count ||
            rows[e.RowIndex].Fraction<0 || e.Graphics==null) return;
        e.PaintBackground(e.CellBounds,true);
        var area=Rectangle.Inflate(e.CellBounds,-this.Px(6),-this.Px(8));
        using var rail=new SolidBrush(style.Line);
        using var fill=new SolidBrush(style.Accent);
        e.Graphics.FillRectangle(rail,area);
        area.Width=Math.Max(2,(int)(area.Width*rows[e.RowIndex].Fraction));
        e.Graphics.FillRectangle(fill,area);
        e.Handled=true;
    }

    void SetSection(int index,bool tracing=false)
    {
        if(!tracing)trace=null;
        if (index<0 || index==4 && !Marine) index=0;
        bool resetFilter=section!=index || index==4;
        section=index;
        for(int i=0;i<sections.Length;i++) style.StyleButton(sections[i],i==index);
        if(sections[2].Text.Contains('('))sections[2].ForeColor=style.Error;
        rows.Clear();
        table.RowCount=0;
        table.Columns.Clear();
        (string Name,int Weight)[] columns=Marine ? EngineColumns(index) : index switch
        {
            3 => [("Frame",8),("Time · UTC",16),("CAN ID",14),("Format",11),("DLC",7),("Data · hex",30),("Type",10)],
            1 => [("Cell",8),("mV",10),("Relative voltage",23),("Above min",13),("Age",12),("Frame / ID",15),("Data · hex",25)],
            _ => [("Signal",24),("Value",14),("Unit",7),("Min",9),("Max",9),("Age",10),("Frame / ID",16),("Data · hex",24)]
        };
        foreach(var c in columns) table.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText=c.Name,SortMode=DataGridViewColumnSortMode.NotSortable,FillWeight=c.Weight,
            DefaultCellStyle=new DataGridViewCellStyle
            {
                Alignment=c.Name is "Value" or "Min" or "Max" or "Count" or "Age" or "mV" or "Above min"?
                    DataGridViewContentAlignment.MiddleRight:DataGridViewContentAlignment.MiddleLeft
            },
            MinimumWidth=Math.Max(TextRenderer.MeasureText(c.Name,table.ColumnHeadersDefaultCellStyle.Font).Width+this.Px(12),
                this.Px(c.Name switch
                {
                    "Report"=>102,"Parameter"=>165,"Condition"=>172,"DTC hex"=>84,"Frames"=>135,"Frame / ID"=>132,
                    _=>c.Weight>=23 ? 165 : c.Weight>=14 ? 99 : 58
                }))
        });
        if(resetFilter && filter.TextLength>0) filter.Clear();
        else RenderRows();
    }

    void Present()
    {
        var signals=data.Can?.Readings ?? [];
        DeviceChoice[] names=Marine ? (data.Can?.Engines ?? []).Select(DeviceChoice.For).ToArray()
            : signals.Select(r=>r.Device).Distinct().Order().Select(id=>new DeviceChoice(id,id)).ToArray();
        if (names.Length==0) names=[new("","No device")];
        if(!device.Items.Cast<object>().SequenceEqual(names))
        {
            setting=true;
            string previous=DeviceKey;
            device.Items.Clear();
            device.Items.AddRange(names);
            device.SelectedIndex=Math.Max(0,Array.FindIndex(names,item=>item.Key==previous));
            setting=false;
        }
        var pack=signals.Where(r=>r.Device==DeviceKey && !r.Stale).ToArray();
        double? Value(string name)=>pack.FirstOrDefault(r=>r.Name==name)?.Value;
        if(Marine)
        {
            PresentEngine(pack);
            if(section!=4 || library.SelectedIndex==5) RenderRows();
            return;
        }
        var cells=pack.Where(r=>r.Cell!=null).Select(r=>r.Value).ToArray();
        double? delta=cells.Length>=2 ? cells.Max()-cells.Min() : Value("Highest cell")-Value("Lowest cell");
        static string Format(double? v,string unit)=>v==null?"—":$"{v:0.##} {unit}";
        metrics[0].Text=Format(Value("Voltage"),"V");
        metrics[1].Text=Format(Value("Current"),"A");
        metrics[2].Text=Format(Value("High-resolution SOC")??Value("SOC"),"%");
        metrics[3].Text=Format(Value("SOH"),"%");
        metrics[4].Text=Format(delta>=0?delta:null,"mV");
        int count=pack.Count(r=>r.Alarm==true);
        sections[2].Text=count>0?$"Alarms ({count})":"Alarms";
        sections[2].ForeColor=count>0 ? style.Error : section==2 ? style.Accent : style.Ink;
        RenderRows();
    }

    void RenderRows()
    {
        if (section<0) return;
        ShowWorkspace();
        rows.Clear();
        string search=filter.Text.Trim();
        void Add(string[] cells,Color color,double fraction=-1,string references="")
        {
            if (search.Length==0 || cells.Any(v=>v.Contains(search,StringComparison.OrdinalIgnoreCase)))
                rows.Add((cells,color,fraction,references));
        }
        if(!Marine)
        {
            var evidence=data.Can?.Matches ?? [];
            matches.Text=evidence.Count==0 ? "Matching profiles will appear here as frames arrive." :
                "Matching IDs only   ·   "+string.Join("    /    ",evidence.Select(m=>$"{m.Name} ({m.Identifiers})"));
        }
        if (Marine) RenderEngine((items,color)=>Add(items,color,references:section is >=0 and <3 ? items[^1] : ""));
        else if (section==3)
        {
            foreach(var frame in VisibleFrames)
                Add([frame.Sequence.ToString(),frame.Utc.ToString("HH:mm:ss.fff"),$"0x{frame.CanId:X}",
                    frame.Extended ? "29-bit" : "11-bit",frame.Dlc.ToString(),Convert.ToHexString(frame.Data.AsSpan()),
                    frame.IsFd ? "FD"+(frame.Flags.HasFlag(CanFrameFlags.BitRateSwitch)?" BRS":"")+
                        (frame.Flags.HasFlag(CanFrameFlags.ErrorStateIndicator)?" ESI":"") : frame.Remote ? "Remote" : "Data"],style.Ink);
        }
        else
        {
            var signals=(data.Can?.Readings ?? []).Where(r=>r.Device==DeviceKey && (section switch
            {
                1 => r.Cell!=null,2=>r.Alarm!=null,_=>r.Alarm==null && r.Cell==null
            })).ToArray();
            var fresh=signals.Where(r=>!r.Stale).Select(r=>r.Value).ToArray();
            double? min=fresh.Min(),span=fresh.Max()-min;
            foreach(var r in signals.OrderByDescending(r=>r.Alarm==true).ThenBy(r=>r.Cell))
            {
                var f=r.Evidence;
                string age=r.Stale?"Stale":$"{r.AgeSeconds:0.0} s";
                string source=$"#{f.Sequence} / {f.CanId:X}",hex=Convert.ToHexString(f.Data.AsSpan());
                var color=r.Stale ? style.Muted : r.Alarm==true ? style.Error : style.Ink;
                if (section==1)
                {
                    double? diff=r.Stale?null:r.Value-min;
                    Add([r.Name,r.Display,"",diff==null?"—":$"+{diff:0.#} mV",age,source,hex],color,
                        diff==null ? -1 : span>0 ? diff.Value/span.Value : 0,"#"+f.Sequence);
                }
                else Add([r.Name,r.Display,r.Unit,r.Minimum?.ToString("0.###")??"",r.Maximum?.ToString("0.###")??"",
                    age,source,hex],color,references:"#"+f.Sequence);
            }
        }
        if(table.RowCount!=rows.Count) table.RowCount=rows.Count;
        PresentResults(search);
        table.Invalidate();
    }
}
