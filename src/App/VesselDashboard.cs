using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

// The host owns the session. This window only consumes detached snapshots, so it
// can remain open during acquisition, a profile change or a seek.
internal sealed partial class VesselDashboard : Form
{
    internal event Action<MarineValue>? Inspect;
    internal event Action<long>? ShowFinding;
    internal event Action? EquipmentRequested, DemoRequested, DiagnosticsRequested;
    [System.ComponentModel.DefaultValue(true)]
    internal bool DemoEnabled { get=>demo.Enabled; set=>demo.Enabled=value; }

    readonly ViewStyle style;
    readonly Button inventory, demo, diagnostics, inspect, clearSearch;
    readonly TextBox search=ViewUi.Entry("vesselSearch","Signal, source or PGN",205);
    readonly Panel tiles=new() { Name="vesselTiles", AutoScroll=true, AccessibleName="Detected systems" };
    readonly SectionButton overview,health;
    readonly Dictionary<VesselSystem,SectionButton> navigation=[];
    readonly Dictionary<VesselSystem,SectionButton> cards=[];
    readonly Label empty=new() { Name="vesselEmpty", TextAlign=ContentAlignment.MiddleCenter, UseMnemonic=false };
    readonly Font heading=new("Segoe UI",15,FontStyle.Bold),bold=new("Segoe UI",10,FontStyle.Bold);
    readonly Font small=new("Segoe UI",9),caption=new("Segoe UI",8.5f,FontStyle.Bold);
    readonly ToolTip tips=new() { AutoPopDelay=16000 };
    readonly Color navy=SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(16,43,64);
    readonly Color light=SystemInformation.HighContrast ? SystemColors.WindowText : Color.White;
    string vessel="",status="",summary="",footer="";
    AnalysisSnapshot data=AnalysisSnapshot.Empty;
    Dictionary<VesselSystem,MarineValue[]> groups=[];
    VesselSystem? current;
    bool viewingHealth,arranging;
    bool OverviewPage=>!viewingHealth && current==null;
    bool GlobalSearch=>OverviewPage && !string.IsNullOrWhiteSpace(search.Text);
    bool Home=>OverviewPage && !GlobalSearch;
    int P(int n)=>this.Px(n);
    int Rail=>P(ClientSize.Width<P(960)?190:214);
    Control? sessionStrip;
    int StripHeight=>sessionStrip is {Visible:true}?sessionStrip.Height:0;
    int TopBar=>P(62)+StripHeight;
    internal void AttachSessionStrip(Control strip)
    {
        sessionStrip=strip;
        demo.Visible=false;
        strip.VisibleChanged+=(_,_)=>PerformLayout();
        strip.SizeChanged+=(_,_)=>PerformLayout();
    }
    int LeftEdge=>Rail+P(18);
    int ContentTop=>TopBar+P(76);
    int Foot=>P(Home?36:78);
    int SystemTop=>TopBar+P(118);

    internal VesselDashboard(ViewStyle style)
    {
        this.style=style;
        Text="Vessel systems";
        Name="vesselDashboard";
        AutoScaleMode=AutoScaleMode.Dpi;
        Font=new Font("Segoe UI",9.5f);
        BackColor=style.Background;
        ForeColor=style.Ink;
        StartPosition=FormStartPosition.CenterParent;
        DoubleBuffered=ResizeRedraw=true;
        var area=Screen.FromControl(this).WorkingArea;
        ClientSize=new(Math.Min(P(1200),area.Width-45),Math.Min(P(774),area.Height-90));
        MinimumSize=new(Math.Min(P(790),area.Width-32),Math.Min(P(515),area.Height-46));
        SuspendLayout();
        inventory=ViewUi.Button("vesselInventory","Equipment",()=>EquipmentRequested?.Invoke());
        demo=ViewUi.Button("vesselDemo","Vessel demo",()=>DemoRequested?.Invoke());
        diagnostics=ViewUi.Button("vesselDiagnostics","Back to diagnostics",()=>DiagnosticsRequested?.Invoke());
        clearSearch=ViewUi.Button("vesselClearFilter","Clear",search.Clear);
        clearSearch.AutoSize=false;clearSearch.MinimumSize=Size.Empty;clearSearch.Padding=Padding.Empty;
        clearSearch.Enabled=false;
        style.StyleButton(clearSearch);
        tips.SetToolTip(clearSearch,"Clear the filter  ·  Esc");
        tips.SetToolTip(search,"Search this page  ·  Ctrl+F    /    Clear  ·  Esc");
        inspect=ViewUi.Button("vesselInspect","Inspect signal",OpenSelection);
        foreach(var b in new[]{inventory,demo,diagnostics,inspect})
        {
            b.AutoSize=false;
            b.Padding=Padding.Empty;
            style.StyleButton(b,b==inspect);
        }
        demo.EnabledChanged+=(_,_)=>StyleAction(demo);
        inspect.EnabledChanged+=(_,_)=>StyleAction(inspect);
        tips.SetToolTip(inventory,"Open the vessel equipment register");
        tips.SetToolTip(diagnostics,"Return to the diagnostic workspace");
        tips.SetToolTip(demo,"Explore simulated marine equipment without an adapter");
        overview=new(this,"vesselOverview","Overview",ShowOverview);
        health=new(this,"vesselHealth","Health & faults",ShowHealth);
        Controls.AddRange([inventory,demo,diagnostics,overview,health]);
        foreach(var system in Enum.GetValues<VesselSystem>())
        {
            string label=SystemName(system);
            void Select()=>SelectSystem(system);
            var button=navigation[system]=new(this,"vessel"+system,label,Select,system);
            var tile=cards[system]=new(this,"tile"+system,label,Select,system,true);
            button.Visible=tile.Visible=false;
            Controls.Add(button);
            tiles.Controls.Add(tile);
        }
        ConfigureGrid();
        search.BackColor=empty.BackColor=style.Surface;
        search.ForeColor=style.Ink;
        empty.ForeColor=style.Muted;
        search.TextChanged+=(_,_)=>{
            clearSearch.Enabled=search.TextLength>0;
            if(arranging)return;
            if(OverviewPage)
            {
                if(Home)RenderOverview();
                else RenderGrid(reset:!matrix.Visible);
                PerformLayout();
                overview.Invalidate();Invalidate();
            }
            else RenderGrid();
        };
        Controls.AddRange([search,clearSearch,tiles,matrix,empty,inspect]);
        for(int i=0;i<Controls.Count;i++) Controls[i].TabIndex=i;
        Shown+=(_,_)=>{ PerformLayout(); ResizeColumns(); };
        DpiChanged+=(_,_)=>{ sizesChanged=true; PerformLayout(); };
        ResumeLayout(true);
        Present("","",AnalysisSnapshot.Empty,[]);
    }

    void StyleAction(Button button)
    {
        style.StyleButton(button,button.Enabled&&button==inspect);
        if(button.Enabled) return;
        button.BackColor=style.Line;
        button.ForeColor=style.Muted;
    }

    protected override void Dispose(bool disposing)
    {
        if(disposing)
        {
            tips.Dispose();
            heading.Dispose();
            bold.Dispose();
            small.Dispose();
            caption.Dispose();
        }
        base.Dispose(disposing);
    }

    internal static string SystemName(VesselSystem system)=>system switch
    {
        VesselSystem.Batteries=>"Batteries & charging",
        VesselSystem.Tanks=>"Fuel & tanks",
        VesselSystem.Navigation=>"Navigation & GNSS",
        VesselSystem.Weather=>"Wind & weather",
        VesselSystem.DepthSpeed=>"Depth & speed",
        VesselSystem.Steering=>"Steering & autopilot",
        VesselSystem.Ais=>"AIS",
        VesselSystem.Switching=>"Digital switching",
        VesselSystem.Other=>"Other signals",
        _=>system.ToString()
    };

    static readonly string[] leading=[
        "engine.rpm","engine.load","engine.coolantTemp","engine.oilPressure","engine.fuelRate","engine.hours","engine.faults",
        "transmission.gear","transmission.oilTemp","electrical.voltage","electrical.current","electrical.power",
        "battery.soc","battery.voltage","battery.current","battery.temperature","battery.soh","tank.level","tank.capacity",
        "navigation.heading","navigation.sog","navigation.cog","navigation.latitude","navigation.longitude",
        "wind.speed","wind.angle","weather.temperature","weather.pressure","depth.depth","speed.stw",
        "steering.rudder","steering.mode","ais.mmsi","ais.sog","ais.cog","switch.state","generator.power","generator.status",
        "generator.voltage","generator.frequency"];
    static readonly StringComparer natural=StringComparer.Create(CultureInfo.CurrentCulture,CompareOptions.NumericOrdering);
    static int Rank(MarineValue value)
    {
        int position=Array.IndexOf(leading,value.Metric);
        return position>=0?position:int.MaxValue;
    }

    static bool Alert(MarineValue v)=>!v.Stale && (v.Alarm || v.Validity==FieldValidity.Error);
    static bool Current(MarineValue v)=>!v.Stale && v.Validity==FieldValidity.Valid;
    static string Readout(MarineValue v)=>(v.Stale || v.Alarm?State(v)+" · ":"")+v.Display+(v.Tentative?" *":"");
    static string Age(MarineValue v)=>ViewUi.Age(v.AgeSeconds*1000);
    static string State(MarineValue v)=>v.Stale ? "Stale" : v.LimitAlert ? "Local limit" : v.Alarm ? "Alert" :
        v.Validity!=FieldValidity.Valid?v.Validity.ToString():v.Tentative?"Unverified":"Current";
    Color SignalColor(MarineValue v)=>Alert(v)?style.Error:v.Stale?style.Warn:Current(v)?style.Ink:style.Muted;
    static string CountText(int count,string noun)=>$"{count:N0} {noun}"+(count==1?"":"s");

    internal void Present(string vessel,string status,AnalysisSnapshot data,IReadOnlyList<MarineValue> values,string? sourceSummary=null)
    {
        if(IsDisposed || Disposing) return;
        this.data=data;
        this.vessel=vessel;
        this.status=status;
        var next=values.GroupBy(v=>v.System).ToDictionary(g=>g.Key,g=>g.ToArray());
        bool layout=groups.Count!=next.Count || groups.Keys.Any(k=>!next.ContainsKey(k));
        groups=next;
        int alerts=values.Count(Alert)+data.Findings.Count(f=>f.State==FindingState.Active);
        int stale=values.Count(v=>v.Stale);
        health.UpdateStatus(alerts,stale);
        foreach(var (system,nav) in navigation)
        {
            var tile=cards[system];
            bool show=groups.TryGetValue(system,out var signals);
            if(layout) nav.Visible=tile.Visible=show;
            if(signals==null) continue;
            int errors=signals.Count(Alert),delayed=signals.Count(v=>v.Stale);
            nav.UpdateStatus(errors,delayed);
            tile.UpdateStatus(errors,delayed);
            tile.Feature(signals.OrderByDescending(Current).ThenBy(Rank).ThenBy(v=>v.Label,natural)
                .ThenBy(v=>v.Source,natural).Take(9).ToArray());
        }
        overviewSummary=$"{CountText(groups.Count,"system")}    ·    {CountText(values.Count,"signal")}    ·    "+
            $"{CountText(alerts,"open issue")}    ·    {stale:N0} stale"+(values.Any(v=>v.Tentative)?"    ·    * Unverified":"");
        footer=$"{data.TotalFrames:N0} frames    ·    {data.CompletedMessages:N0} decoded";
        if(data.Can!=null) footer+=$"    ·    {data.Can.Rejected:N0} rejected    ·    {data.Can.Gaps:N0} gaps";
        else footer+=$"    ·    {data.ActiveSources:N0} active sources    ·    {data.BusLoadPercent:N1}% estimated load";
        if(sourceSummary!=null)footer=sourceSummary;
        if(current is VesselSystem selected && !groups.ContainsKey(selected)) ShowOverview();
        else
        {
            if(Home) RenderOverview();
            else RenderGrid();
            if(layout) { tiles.AutoScrollPosition=Point.Empty; PerformLayout(); }
        }
        Invalidate();
    }

    string overviewSummary="";
    internal void ShowOverview()=>Navigate(null,false);
    internal void ShowHealth()=>Navigate(null,true);
    internal void SelectSystem(VesselSystem system)=>Navigate(system,false);

    void Navigate(VesselSystem? system,bool faults)
    {
        current=system;
        viewingHealth=faults;
        arranging=true;
        search.Clear();
        arranging=false;
        if(Home) RenderOverview();
        else RenderGrid(reset:true);
        PerformLayout();
        foreach(var nav in navigation.Values) nav.Invalidate();
        overview.Invalidate();
        health.Invalidate();
        Invalidate();
    }

    void RenderOverview()
    {
        summary=overviewSummary;
        empty.Text=data.TotalFrames>0 ?
            "Waiting for decoded signals. Check the selected protocol in Diagnostics." :
            "Connect or open a recording in Diagnostics to see vessel measurements.";
        empty.Visible=groups.Count==0;
    }

    protected override bool ProcessCmdKey(ref System.Windows.Forms.Message msg,Keys keyData)
    {
        if(keyData==Keys.Escape && (!Home || search.TextLength>0))
        {
            if(search.TextLength>0) search.Clear();
            else ShowOverview();
            return true;
        }
        if(keyData==(Keys.Control|Keys.F)) { search.Focus(); search.SelectAll(); return true; }
        if(keyData==Keys.Enter && search.Focused && !Home && matrix.RowCount>0)
        { matrix.Focus();return true; }
        if(keyData==Keys.Enter && matrix.Focused) { OpenSelection(); return true; }
        return base.ProcessCmdKey(ref msg,keyData);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if(arranging || inspect==null || navigation.Count==0 || ClientSize.Width<1) return;
        arranging=true;
        try
        {
            int pad=P(16),right=ClientSize.Width-pad;
            foreach(var b in new[]{diagnostics,inventory,demo})
            {
                int width=TextRenderer.MeasureText(b.Text,b.Font).Width+P(28);
                right-=width;
                b.SetBounds(right,P(13)+StripHeight,width,P(36));
                right-=P(8);
            }
            int w=Rail-P(14),x=P(7);
            overview.SetBounds(x,TopBar+P(12),w,P(36));
            health.SetBounds(x,overview.Bottom+P(3),w,P(36));
            int pitch=Math.Min(P(42),(ClientSize.Height-SystemTop-P(6))/Math.Max(1,groups.Count));
            int y=SystemTop;
            foreach(var (system,nav) in navigation)
                if(groups.ContainsKey(system))
                {
                    nav.SetBounds(x,y,w,Math.Max(P(20),pitch-P(2)));
                    y+=pitch;
                }
            int widthMain=Math.Max(1,ClientSize.Width-LeftEdge-pad);
            int contentHeight=Math.Max(1,ClientSize.Height-ContentTop-Foot);
            inspect.Visible=!Home;
            matrix.Visible=!Home && rows.Count>0;
            search.PlaceholderText=OverviewPage?"System, signal, source or PGN":"Signal, source or PGN";
            tiles.Visible=Home && groups.Count>0;
            int searchWidth=Math.Min(P(250),widthMain/3);
            clearSearch.SetBounds(ClientSize.Width-pad-P(57),TopBar+P(15),P(57),search.PreferredHeight+P(6));
            search.SetBounds(clearSearch.Left-P(7)-searchWidth,TopBar+P(18),searchWidth,search.PreferredHeight);
            empty.SetBounds(LeftEdge,ContentTop,widthMain,contentHeight);
            matrix.SetBounds(LeftEdge,ContentTop,widthMain,contentHeight);
            inspect.SetBounds(ClientSize.Width-pad-P(142),matrix.Bottom+P(20),P(142),P(37));
            if(Home) ArrangeTiles(widthMain,contentHeight);
            else ResizeColumns();
        }
        finally { arranging=false; }
        Invalidate();
    }

    void ArrangeTiles(int width,int height)
    {
        tiles.SuspendLayout();
        try
        {
            tiles.SetBounds(LeftEdge,ContentTop,width,height);
            int count=groups.Count;
            int gap=P(count>9 ? 9:12);
            int columns=Math.Clamp((width+gap)/P(270),1,Math.Max(1,Math.Min(4,count)));
            int rows=Math.Max(1,(count+columns-1)/columns);
            int maxHeight=rows==1 ? P(346):rows==2 ? P(248):P(188);
            int cellHeight=Math.Clamp((height+gap)/rows-gap,P(140),maxHeight);
            int fullHeight=rows*(cellHeight+gap)-gap;
            tiles.AutoScrollMinSize=new Size(0,fullHeight);
            int available=width-(fullHeight>height?SystemInformation.VerticalScrollBarWidth:0);
            int cellWidth=(available+gap)/columns-gap;
            int i=0;
            foreach(var (system,tile) in cards)
                if(groups.ContainsKey(system))
                {
                    tile.SetBounds(i%columns*(cellWidth+gap),i/columns*(cellHeight+gap)+tiles.AutoScrollPosition.Y,
                        cellWidth,cellHeight);
                    i++;
                }
        }
        finally { tiles.ResumeLayout(true); }
    }

    static void LabelAt(Graphics g,string value,Font font,Color color,int x,int y,int width,int height,bool right=false)
    {
        if(width<=0 || height<=0) return;
        TextRenderer.DrawText(g,value,font,new Rectangle(x,y,width,height),color,
            TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter|
            TextFormatFlags.SingleLine|(right ? TextFormatFlags.Right:TextFormatFlags.Left));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g=e.Graphics;
        using var rail=new SolidBrush(style.Surface);
        using var band=new SolidBrush(navy);
        g.FillRectangle(band,0,0,Width,TopBar);
        g.FillRectangle(rail,0,TopBar,Rail,Height);
        int x=P(18),w=(sessionStrip==null?demo:inventory).Left-P(32);
        LabelAt(g,string.IsNullOrWhiteSpace(vessel) || vessel=="Default" ? "Vessel systems":vessel,
            heading,light,x,P(4)+StripHeight,w,P(29));
        LabelAt(g,status,small,light,x,P(32)+StripHeight,w,P(24));
        LabelAt(g,"DETECTED SYSTEMS",caption,style.Muted,x,SystemTop-P(30),Rail-x,P(28));
        if(groups.Count==0) LabelAt(g,"Awaiting data",Font,style.Muted,x,SystemTop,Rail-x,P(28));
        int width=ClientSize.Width-LeftEdge-P(16);
        string name=Home?"Vessel overview":GlobalSearch?"Search results":viewingHealth?"Health & faults":SystemName(current!.Value);
        LabelAt(g,name,heading,style.Ink,LeftEdge,TopBar+P(9),search.Left-LeftEdge-P(78),P(33));
        LabelAt(g,OverviewPage?"Search all":"Filter",small,style.Muted,search.Left-P(78),search.Top,P(70),search.Height,true);
        LabelAt(g,summary,Font,style.Muted,LeftEdge,TopBar+P(42),width,P(26));
        if(Home)
            LabelAt(g,footer,small,style.Muted,LeftEdge,tiles.Bottom,width,Foot);
        else
        {
            var (title,details)=SelectionInfo();
            width=inspect.Left-LeftEdge-P(10);
            LabelAt(g,title,bold,style.Ink,LeftEdge,matrix.Bottom+P(11),width,P(28));
            LabelAt(g,details,small,style.Muted,LeftEdge,matrix.Bottom+P(37),width,P(27));
        }
    }
}
