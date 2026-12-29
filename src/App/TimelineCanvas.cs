using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed class TimelineCanvas : Control
{
    readonly ViewStyle style;
    internal DiagnosticTimeline? Data;
    internal TimelineTrack[] Tracks=[];
    internal TimelineEvent[] Markers=[];
    internal DateTime CursorTime;
    internal DateTime? A,B;
    internal IReadOnlyDictionary<string,string> Readings=new Dictionary<string,string>();
    internal event Action<DateTime>? Seek;
    internal event Action<DateTime,string>? Inspect;
    internal event Action<string>? Hover;
    int hover=-1;
    int P(int n)=>this.Px(n);
    int PlotLeft=>Math.Min(P(193),Math.Max(P(128),Width/3));
    int PlotWidth=>Math.Max(1,Width-PlotLeft-P(13));
    int Axis=>P(34);
    int Band=>Math.Max(P(22),Font.Height+P(6));
    int Lanes=>Tracks.Length+1+(Data?.Audio.Length>0?1:0);
    int Space=>Math.Max(1,Height-Axis-Band-P(7));
    int PacketHeight=>Tracks.Length==0?Space/Lanes:Math.Min(P(84),Space/Lanes);
    int AudioHeight=>Data?.Audio.Length>0?(Tracks.Length==0?Space-PacketHeight:Math.Min(P(135),Space/Lanes)):0;
    int SignalHeight=>Math.Max(1,(Space-PacketHeight-AudioHeight)/Math.Max(1,Tracks.Length));
    public TimelineCanvas(ViewStyle colors)
    {
        style=colors;Name="timelineChart";AccessibleName="Synchronized signal history. Left or right steps 100 milliseconds.";
        AccessibleRole=AccessibleRole.Chart;BackColor=style.Surface;DoubleBuffered=ResizeRedraw=true;
        Dock=DockStyle.Fill;Margin=Padding.Empty;TabStop=true;Cursor=Cursors.Cross;
    }
    int X(DateTime utc)=>PlotLeft+(int)Math.Round(Data!.Fraction(utc)*PlotWidth);
    DateTime Utc(int x)=>Data!.Time((x-PlotLeft)/(double)PlotWidth);
    int Row(int y)
    {
        int offset=y-Axis;
        if(offset<0)return -1;
        if(offset<SignalHeight*Tracks.Length)return offset/SignalHeight;
        offset-=SignalHeight*Tracks.Length;
        if(offset<PacketHeight)return Tracks.Length;
        return offset<PacketHeight+AudioHeight?Tracks.Length+1:Lanes;
    }
    protected override bool IsInputKey(Keys key)=>key is Keys.Left or Keys.Right or Keys.Home or Keys.End || base.IsInputKey(key);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if(Data==null)return;
        long step=(e.Shift?5000:100)*TimeSpan.TicksPerMillisecond;
        var target=e.KeyCode switch
        {
            Keys.Home=>Data.Start.Ticks,Keys.End=>Data.End.Ticks,
            Keys.Left=>CursorTime.Ticks-step,Keys.Right=>CursorTime.Ticks+step,_=>-1
        };
        if(target<0&&e.KeyCode!=Keys.Left)return;
        Seek?.Invoke(new DateTime(Math.Clamp(target,Data.Start.Ticks,Data.End.Ticks),DateTimeKind.Utc));
        e.Handled=true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if(Data==null)return;
        hover=e.X<PlotLeft || e.X>PlotLeft+PlotWidth?-1:e.X;
        if(hover<0){Hover?.Invoke("");Invalidate();return;}
        string text=$"{Utc(hover):HH:mm:ss.fff} UTC";
        int row=Row(e.Y);
        if(row>=0&&row<Tracks.Length)
        {
            var lane=Tracks[row];
            var p=Nearest(lane,hover);
            text+=p==null?"  ·  "+lane:$"  ·  {lane.Signal.Label}   {lane.Signal.Format(p.Value.Value)} {lane.Signal.Unit}  ·  {lane.Signal.Network} #{p.Value.Sequence}   ·   Right-click to inspect";
        }
        else if(row>=Lanes&&Markers.Length>0)
        {
            var closest=Markers.MinBy(v=>Math.Abs(X(v.Utc)-hover))!;
            if(Math.Abs(X(closest.Utc)-hover)<P(9))text=closest.ToString();
        }
        Hover?.Invoke(text);
        Invalidate();
    }
    TimelinePoint? Nearest(TimelineTrack track,int x)
    {
        if(track.Points.Count==0)return null;
        var point=track.Points.MinBy(p=>Math.Abs((p.Utc-Utc(x)).Ticks));
        return Math.Abs(X(point.Utc)-x)<=P(10)?point:null;
    }
    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);hover=-1;Hover?.Invoke("");Invalidate();
    }
    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);Focus();
        if(Data==null||e.X<PlotLeft||e.X>PlotLeft+PlotWidth)return;
        int row=Row(e.Y);
        if(e.Button==MouseButtons.Right&&row>=0&&row<Tracks.Length&&Nearest(Tracks[row],e.X) is {} p)
            Inspect?.Invoke(p.Utc,Tracks[row].Signal.Network+"#"+p.Sequence);
        if(e.Button!=MouseButtons.Left)return;
        if(row>=Lanes&&Markers.Length>0)
        {
            var hit=Markers.MinBy(v=>Math.Abs(X(v.Utc)-e.X))!;
            if(Math.Abs(X(hit.Utc)-e.X)<P(9)){Seek?.Invoke(hit.Utc);return;}
        }
        Seek?.Invoke(Utc(e.X));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g=e.Graphics;
        void Label(string text,Color color,int x,int y,int width,TextFormatFlags align=TextFormatFlags.Left)
        {
            if(width<=0)return;
            TextRenderer.DrawText(g,text,Font,new Rectangle(x,y,width,Font.Height+P(3)),color,
                TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|align);
        }
        if(Data==null||Height<2*Band||Width<P(210))return;
        int left=PlotLeft,right=left+PlotWidth,foot=Axis+SignalHeight*Tracks.Length+PacketHeight+AudioHeight;
        using var grid=new Pen(style.Line);
        using var ink=new Pen(style.Ink,P(2));
        using var fill=new SolidBrush(style.Tint);
        using var signed=new Pen(style.Accent,Math.Max(1,P(2)));
        using var thin=new Pen(style.Accent);
        using var alert=new Pen(style.Error,P(2));
        using var warn=new Pen(style.Warn,P(2));
        using var dot=new SolidBrush(style.Accent);
        using var scale=new Pen(style.Muted){DashStyle=DashStyle.Dot};
        if(A.HasValue&&B.HasValue)g.FillRectangle(fill,Math.Min(X(A.Value),X(B.Value)),Axis,Math.Abs(X(B.Value)-X(A.Value)),foot-Axis);
        Label("Elapsed time",style.Muted,P(12),P(8),left-P(16));
        int ticks=Math.Clamp(PlotWidth/P(96),2,8);
        for(int i=0;i<=ticks;i++)
        {
            double ratio=i/(double)ticks;
            int x=left+(int)Math.Round(PlotWidth*ratio);
            double seconds=Data.Duration*ratio;
            string stamp=Data.Duration>=120?TimeSpan.FromSeconds(seconds).ToString(Data.Duration>=86400?@"d\.hh\:mm\:ss":@"hh\:mm\:ss"):$"{seconds:0.##} s";
            int w=Math.Min(P(95),PlotWidth/ticks);
            Label(stamp,style.Muted,Math.Clamp(x-w/2,left,right-w),P(8),w,i==0?TextFormatFlags.Left:i==ticks?TextFormatFlags.Right:TextFormatFlags.HorizontalCenter);
            g.DrawLine(grid,x,Axis,x,Height-P(6));
            if(Data.Duration==0)break;
        }
        void RowLabel(int top,int height,string label,string value,string? source=null)
        {
            bool subtitle=source!=null&&height>=Font.Height*3+P(8);
            int half=(height-Font.Height*(subtitle?3:2))/2;
            int width=left-P(21)-(source!=null?P(53):0);
            g.DrawLine(grid,0,top,right,top);
            Label(label,style.Ink,P(12),top+Math.Max(1,half),width);
            if(subtitle)Label(source!,style.Muted,P(12),top+half+Font.Height,width);
            if(half>=0)Label(value,style.Accent,P(12),top+half+Font.Height*(subtitle?2:1),width);
        }
        int y=Axis;
        foreach(var lane in Tracks)
        {
            RowLabel(y,SignalHeight,lane.Signal.Label,Readings.TryGetValue(lane.Signal.Id,out string? v)?v:"—",lane.Signal.Network+" · "+lane.Signal.Source);
            if(lane.Points.Count>0)
            {
                double lo=lane.Points.Min(s=>s.Value),hi=lane.Points.Max(s=>s.Value);
                double span=hi-lo;
                int usable=Math.Max(1,SignalHeight-P(16));
                int Y(double val)=>y+P(8)+(span>0&&double.IsFinite(span)?(int)Math.Round((hi-val)/span*usable):usable/2);
                void ScaleValue(double n)=>Label(n.ToString("G5"),style.Muted,left-P(61),Y(n)-Font.Height/2,P(54),TextFormatFlags.Right);
                ScaleValue(hi);
                if(lo!=hi&&SignalHeight>=2*Font.Height)ScaleValue(lo);
                TimelinePoint? prior=null;
                g.SmoothingMode=SmoothingMode.AntiAlias;
                foreach(var item in lane.Points)
                {
                    int x=X(item.Utc),yp=Y(item.Value);
                    if(prior is {} before&&!item.Break)g.DrawLine(signed,X(before.Utc),Y(before.Value),x,yp);
                    if(item.Break||prior==null||lane.Points.Count<25)g.FillEllipse(dot,x-P(2),yp-P(2),P(4),P(4));
                    prior=item;
                }
                g.SmoothingMode=SmoothingMode.None;
            }
            y+=SignalHeight;
        }
        int bins=Data.Traffic.Length;
        RowLabel(y,PacketHeight,"Packets",$"{Data.Count:N0} received");
        long max=Math.Max(1,Data.Traffic.Max());
        for(int i=0;i<bins;i++)
        {
            if(Data.Traffic[i]==0)continue;
            int h=Math.Max(P(2),(int)((PacketHeight-P(10))*(Data.Traffic[i]/(double)max)));
            g.FillRectangle(dot,left+i*PlotWidth/bins,y+PacketHeight-h-P(4),Math.Max(1,PlotWidth/bins),h);
        }
        y+=PacketHeight;
        if(Data.Audio.Length>0)
        {
            double peak=Data.Audio.Where(double.IsFinite).DefaultIfEmpty().Max();
            RowLabel(y,AudioHeight,"Audio · auto scale",peak>0?$"{20*Math.Log10(peak):0.0} dBFS peak":"No detected peak");
            int mid=y+AudioHeight/2;
            for(int i=0;i<Data.Audio.Length;i++)
            {
                double sample=Data.Audio[i];
                if(!double.IsFinite(sample))continue;
                int h=Math.Max(1,(int)((AudioHeight/2-P(6))*sample/Math.Max(peak,.00001)));
                int x=left+i*PlotWidth/bins;
                g.DrawLine(sample>=1?alert:thin,x,mid-h,x,mid+h);
            }
        }
        g.DrawLine(grid,0,foot,right,foot);
        Label($"Markers  ·  {Markers.Length:N0}",style.Ink,P(12),foot+P(4),left-P(20));
        foreach(var m in Markers)
        {
            int x=X(m.Utc);
            g.DrawLine(m.Level==Severity.Error?alert:m.Level==Severity.Warning?warn:signed,x,foot+P(4),x,foot+Band);
        }
        if(hover>=left&&hover<=right)g.DrawLine(scale,hover,Axis,hover,foot);
        void Marker(DateTime? t,string text)
        {
            if(!t.HasValue)return;
            int x=X(t.Value);
            g.DrawLine(warn,x,Axis,x,foot);
            bool before=text=="A"&&x>left+P(18)||x>=right-P(18);
            Label(text,style.Warn,before?x-P(16):x+P(3),Axis+P(2),P(15));
        }
        Marker(A,"A");Marker(B,"B");
        int cursor=X(CursorTime);
        g.DrawLine(ink,cursor,Axis,cursor,foot+Band);
        using var marker=new SolidBrush(style.Ink);
        g.FillPolygon(marker,new Point[]{new(cursor-P(5),Axis-P(5)),new(cursor+P(5),Axis-P(5)),new(cursor,Axis+P(2))});
        if(Focused)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-1,-1),style.Ink,style.Surface);
    }
}
