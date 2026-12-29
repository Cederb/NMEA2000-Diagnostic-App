using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed class MarinePlot : Control
{
    internal readonly record struct Sample(DateTime Time,double Value,string? Packet=null,bool Wrapped=false);
    internal static bool Connects(Sample before,Sample after,double gap)=>
        (after.Time-before.Time).TotalSeconds<=gap&&(!after.Wrapped||Math.Abs(after.Value-before.Value)<=180);
    ViewStyle style;
    internal event Action<string>? SampleClicked;
    internal event Action<DateTime>? CursorMoved;
    DateTime? commonFirst,commonLast,cursorUtc;
    internal void Align(DateTime start,DateTime end,DateTime cursor)
    {
        commonFirst=start;commonLast=end;cursorUtc=cursor;Invalidate();
    }
    internal void Recolor(ViewStyle next){style=next;BackColor=style.Surface;Invalidate();}
    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        int left=this.Px(94),right=Width-this.Px(32);
        if(!HasData||e.Button!=MouseButtons.Left||e.X<left||e.X>right||right<=left)return;
        var points=original.Concat(translated);
        var first=commonFirst??points.Min(p=>p.Time);
        double span=Math.Max(.001,((commonLast??points.Max(p=>p.Time))-first).TotalSeconds);
        double seconds=span*(e.X-left)/(right-left);
        // A shared time stamp can represent different network packets. Resolve
        // ties by vertical distance instead of always choosing the first series.
        double lo=points.Min(p=>p.Value),hi=points.Max(p=>p.Value);
        int bottom=Height-Font.Height-this.Px(11),top=Font.Height+this.Px(17);
        var point=points.MinBy(p=>(Math.Abs((p.Time-first).TotalSeconds-seconds),
            hi==lo?0d:Math.Abs(bottom-(bottom-top)*(p.Value-lo)/(hi-lo)-e.Y)));
        if(point.Packet is string key&&Math.Abs((point.Time-first).TotalSeconds-seconds)<=gap)SampleClicked?.Invoke(key);
    }
    Sample[] original=[], translated=[];
    string unit="";
    double gap;
    bool power,paired;
    int hover=-1;
    internal bool HasData=>original.Length+translated.Length>1;
    internal MarinePlot(ViewStyle style)
    {
        this.style=style;
        DoubleBuffered=true;
        ResizeRedraw=true;
        BackColor=style.Surface;
        AccessibleRole=AccessibleRole.Chart;
    }
    internal void UpdatePlot(Sample[] first,Sample[] second,string units,double maxGap,bool watts,bool comparison=false)
    {
        original=first;translated=second;unit=units;gap=maxGap;power=watts;paired=comparison;
        AccessibleName=watts?"Power by UTC time in watts":paired?"Original and translated readings by UTC time in "+units:
            "Recent readings by UTC time in "+units;
        Invalidate();
    }
    internal MarinePlot Snapshot()
    {
        var next=new MarinePlot(style){Dock=DockStyle.Fill};
        next.UpdatePlot(original,translated,unit,gap,power,paired);
        return next;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if(commonFirst is {} first && commonLast is {} last && Width>this.Px(126))
        {
            double fraction=Math.Clamp((e.X-this.Px(94))/(double)(Width-this.Px(126)),0,1);
            CursorMoved?.Invoke(first.AddTicks((long)((last-first).Ticks*fraction)));
        }
        if(hover!=e.X){hover=e.X;Invalidate();}
    }
    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);hover=-1;Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        int P(int n)=>this.Px(n);
        int h=Font.Height, left=P(94),right=Width-P(32),top=h+P(17),bottom=Height-h-P(11);
        if(!HasData||right<=left||bottom<=top)return;
        var points=original.Concat(translated);
        var first=commonFirst??points.Min(p=>p.Time);
        var last=commonLast??points.Max(p=>p.Time);
        double lo=points.Min(p=>p.Value),hi=points.Max(p=>p.Value);
        if(power){lo=Math.Min(0,lo);hi=Math.Max(0,hi);}
        if(lo==hi){lo-=1;hi+=1;}
        if(!double.IsFinite(hi-lo)||hi<=lo)return;
        double span=Math.Max(0.001,(last-first).TotalSeconds);
        int X(DateTime utc)=>left+(int)Math.Round((right-left)*(utc-first).TotalSeconds/span);
        int Y(double value)=>bottom-(int)Math.Round((bottom-top)*((value-lo)/(hi-lo)));
        var g=e.Graphics;
        void Label(string text,Color color,int x,int y,int width,TextFormatFlags align=TextFormatFlags.Left)=>
            TextRenderer.DrawText(g,text,Font,new Rectangle(x,y,width,h+P(3)),color,
                TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|align);
        using var grid=new Pen(style.Line);
        using var primary=new Pen(style.Accent,P(2));
        using var secondary=new Pen(style.Warn,P(2)){DashStyle=DashStyle.Dash};
        g.DrawLine(grid,0,0,Width,0);
        g.DrawLine(primary,left,P(6)+h/2,left+P(29),P(6)+h/2);
        Label(power?"Power · W":(paired?"Original":"Recent readings")+(unit.Length==0?"":" · "+unit),
            style.Accent,left+P(37),P(5),P(145));
        if(paired)
        {
            g.DrawLine(secondary,left+P(182),P(6)+h/2,left+P(211),P(6)+h/2);
            Label("Translated · "+unit,style.Warn,left+P(218),P(5),P(164));
        }
        foreach(double y in lo<0 && hi>0 ? new[]{lo,0,hi}:new[]{lo,hi})
        {
            g.DrawLine(grid,left,Y(y),right,Y(y));
            if(y!=0 || y==lo || y==hi || Math.Min(bottom-Y(y),Y(y)-top)>h)
                Label(y.ToString("G5"),style.Muted,0,Y(y)-h/2,left-P(10),TextFormatFlags.Right);
        }
        string format=span<5?"HH:mm:ss.fff":span>86400?"MM-dd HH:mm":"HH:mm:ss";
        Label(first.ToString(format)+" UTC",style.Muted,left,bottom+P(4),P(165));
        Label(last.ToString(format)+" UTC",style.Muted,right-P(165),bottom+P(4),P(165),TextFormatFlags.Right);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        void Series(Sample[] values,Pen pen)
        {
            using var brush=new SolidBrush(pen.Color);
            Sample? previous=null;
            foreach(var value in values)
            {
                int x=X(value.Time),y=Y(value.Value);
                if(previous is Sample a && Connects(a,value,gap))
                    g.DrawLine(pen,X(a.Time),Y(a.Value),x,y);
                if(values.Length<65 || previous==null || !Connects(previous.Value,value,gap))
                    g.FillEllipse(brush,x-P(2),y-P(2),P(4),P(4));
                previous=value;
            }
        }
        Series(original,primary);Series(translated,secondary);
        if(cursorUtc is {} cursor)
        {
            using var mark=new Pen(style.Ink){DashStyle=DashStyle.Dot};
            int sx=X(cursor);
            g.DrawLine(mark,sx,top,sx,bottom);
            return;
        }
        if(hover>=left && hover<=right)
        {
            var sample=points.MinBy(p=>Math.Abs(X(p.Time)-hover));
            int x=X(sample.Time);
            g.DrawLine(grid,x,top,x,bottom);
            string Mark(Sample[] values,Pen pen,string prefix)
            {
                foreach(var value in values)
                {
                    if(value.Time!=sample.Time)continue;
                    g.DrawEllipse(pen,x-P(4),Y(value.Value)-P(4),P(8),P(8));
                    return $"   {prefix}{value.Value:G6} {unit}";
                }
                return "";
            }
            string text=sample.Time.ToString("HH:mm:ss.fff")+" UTC"+Mark(original,primary,paired?"Original ":"")+
                Mark(translated,secondary,"Translated ");
            int width=Math.Min(right-left,P(540)),sx=Math.Clamp(x-width/2,left,right-width);
            int sy=Y(sample.Value)<(top+bottom)/2?bottom-h-P(7):top+P(3);
            using var brush=new SolidBrush(style.Tint);
            g.FillRectangle(brush,sx,sy,width,h+P(5));
            Label(text,style.Ink,sx,sy,width,TextFormatFlags.HorizontalCenter);
        }
    }
}

internal sealed partial class MarineCentre
{
    void OpenChart()
    {
        if(busy || !plot.HasData)return;
        using var chart=new Form
        {
            Name="fleetChartWindow",Text="Sampled history · "+pages[page],Font=Font,BackColor=style.Background,
            ForeColor=style.Ink,StartPosition=FormStartPosition.CenterParent,AutoScaleMode=AutoScaleMode.Dpi,
            ClientSize=new(Math.Min(P(960),ClientSize.Width),Math.Min(P(515),ClientSize.Height)),
            MinimumSize=new(P(550),P(315)),Padding=new(P(12)),MinimizeBox=false
        };
        var legend=Line("fleetChartSource");legend.Dock=DockStyle.Top;legend.Height=P(40);
        legend.Text=(Selected?.Model switch
        {
            MarineValue v=>v.Network+" · "+v.Source+" · "+v.Label,
            GatewayPair=>Selected.Cells[0]+" → "+Selected.Cells[1],
            EnergyFlow flow=>flow.Source+" · "+flow.Role,
            _=>pages[page]
        })+"    ·    Snapshot at "+(page is 1 or 11?signalHold?.Time??run.Now:run.Now).ToString("u");
        var close=ViewUi.Button("fleetChartClose","Close",chart.Close);
        style.StyleButton(close,true);chart.CancelButton=close;
        var tools=ViewUi.Tools("fleetChartActions");
        tools.Dock=DockStyle.Bottom;tools.Padding=new(0,P(11),0,0);
        tools.Controls.AddRange([close,ViewUi.Caption("Point to a sample to read its time and value.")]);
        chart.Controls.Add(plot.Snapshot());chart.Controls.Add(legend);chart.Controls.Add(tools);
        chart.ShowDialog(this);
    }
    void SizePlot()
    {
        if(plot.Parent==null)return;
        int available=plot.Parent.ClientSize.Height;
        plot.Height=Math.Min(P(265),available*(page==3?62:42)/100);
        plot.Visible=!(tiles&&page==11) && plot.HasData && plot.Height>=P(110);
    }
    MarinePlot? floatingPlot;
    Form? chartWindow;
    string chartKey="";
    static bool AngularValue(MarineValue value)=>value.Unit=="°"&&value.Metric is
        "navigation.heading" or "navigation.magneticHeading" or "navigation.cog" or "navigation.longitude" or "wind.angle" or "ais.cog";
    MarinePlot.Sample[] Values(string key,bool sessionOnly=false)=>(sessionOnly?run.Diagnostics.Samples(key):TraceFor(key)).Where(v=>v.Value.HasValue)
        .Select(v=>new MarinePlot.Sample(v.Utc,v.Value!.Value,PacketId(v),AngularValue(v))).ToArray();
    void DetachChart()
    {
        if(Selected?.Model is not MarineValue v)return;
        chartWindow?.Close();
        var window=chartWindow=new Form{Name="fleetFloating",Font=Font,StartPosition=FormStartPosition.CenterParent,
            ClientSize=new(P(690),P(320)),MinimumSize=new(P(510),P(240)),ShowInTaskbar=ShowInTaskbar};
        chartKey=v.Id;
        floatingPlot=new(style){Dock=DockStyle.Fill};
        floatingPlot.SampleClicked+=key=>{if(!busy&&!closing){ViewEvidence(key);Activate();}};
        window.Controls.Add(floatingPlot);
        AttachInspectionHeader(window);
        window.FormClosed+=(_,_)=>{floatingPlot=null;chartWindow=null;};
        UpdateFloating();
        window.Show(this);
    }
    void UpdateFloating()
    {
        if(floatingPlot==null||chartWindow==null)return;
        var v=SignalRows.FirstOrDefault(v=>v.Id==chartKey);
        floatingPlot.UpdatePlot(Values(chartKey),[],v?.Unit??"",run.Diagnostics.Rules.StaleSeconds,false);
        chartWindow.Text=v==null?"Waiting for signal":FreezeCaption+v.Network+" · "+SourceName(v)+" · "+v.Label+" · "+v.Display+" · "+
            (v.Stale?"Stale":floatingPlot.HasData?"Click a sample for traffic":"Waiting for samples");
    }
    void ShowPlot()
    {
        UpdateFloating();
        if(page is 1 or 11 && Selected?.Model is MarineValue signal)
            plot.UpdatePlot(Values(signal.Id),[],signal.Unit,run.Diagnostics.Rules.StaleSeconds,false);
        else if(page==3 && Selected?.Model is GatewayPair pair)
        {
            string units=run.Signals.FirstOrDefault(v=>v.Id==pair.Original)?.Unit??"";
            plot.UpdatePlot(Values(pair.Original,true),Values(pair.Translated,true),units,run.Diagnostics.Rules.StaleSeconds,false,true);
        }
        else if(page is 4 or 5 && Selected?.Model is EnergyFlow item)
        {
            var power=run.Energy.History.Where(r=>r.Id==item.Id && r.Watts.HasValue && r.Utc<=item.Utc)
                .Take(240).Reverse().Select(r=>new MarinePlot.Sample(r.Utc,r.Watts!.Value)).ToArray();
            plot.UpdatePlot(power,[],"W",5,true);
        }
        else plot.UpdatePlot([],[],"",0,false);
        SizePlot();
    }
}
