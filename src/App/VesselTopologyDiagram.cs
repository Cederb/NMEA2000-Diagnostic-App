using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using Node=Nmea.Diagnostics.VesselTopology.Device;
using Edge=Nmea.Diagnostics.VesselTopology.Link;

namespace Nmea.Diagnostics;

internal sealed class VesselDiagram : Control
{
    internal sealed record Neighbor(Node Peer,string Name,Edge Edge,bool Outgoing);
    readonly ViewStyle style;
    readonly Action<string> navigate;
    readonly List<(Rectangle Bounds,string Id)> targets=[];
    Node? focus;
    string title="";
    Neighbor[] linked=[];
    DateTime cursor;
    internal VesselDiagram(ViewStyle style,Action<string> navigate)
    {
        this.style=style;this.navigate=navigate;
        DoubleBuffered=true;ResizeRedraw=true;
        BackColor=style.Surface;ForeColor=style.Ink;
        AccessibleName="Selected source and relationships. Select a connection below and use Follow link to navigate.";
    }
    internal void Set(Node? selected,string label,Neighbor[] neighbors,DateTime utc)
    {
        focus=selected;title=label;linked=neighbors;cursor=utc;
        targets.Clear();Invalidate();
    }
    internal void UpdateCursor(DateTime utc)
    {
        if(utc==cursor)return;
        cursor=utc;Invalidate();
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Cursor=targets.Any(x=>x.Bounds.Contains(e.Location))?Cursors.Hand:Cursors.Default;
    }
    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if(e.Button==MouseButtons.Left&&targets.FirstOrDefault(x=>x.Bounds.Contains(e.Location)).Id is {} id)navigate(id);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        targets.Clear();
        var g=e.Graphics;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        int P(int n)=>Math.Max(1,n*DeviceDpi/96);
        int pad=P(13),line=Font.Height+P(4);
        using var bold=new Font(Font,FontStyle.Bold);
        void TextAt(string text,int x,int y,int width,Color color,bool strong=false)
        {
            TextRenderer.DrawText(g,text,strong?bold:Font,new Rectangle(x,y,Math.Max(width,1),line),color,
                TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding|TextFormatFlags.EndEllipsis|
                TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine);
        }
        if(focus==null){TextAt("Select a source to inspect its connections.",pad,pad,Width-pad*2,style.Muted);return;}
        int head=pad+line+P(5),height=Height-head-pad;
        TextAt($"Activity in prior 2 s   ·   {cursor:HH:mm:ss.fff} UTC",pad,pad,Width-pad*2,style.Muted);
        int left=(Width-2*pad)*37/100,right=(Width-2*pad)*38/100;
        int w=Width-2*pad-left-right;
        if(left<1||right<1||height<line*2)return;
        int cap=Math.Clamp(height/(2*line+P(17)),1,3);
        int shown=Math.Min(linked.Length,cap);
        int footer=linked.Length>shown?line:0;
        var sourceBox=new Rectangle(pad,head+(height-footer)/2-(line*3+pad)/2,left,line*3+pad);
        void Card(Rectangle rect,Node n,string label,bool selected)
        {
            bool active=n.ActiveAt(cursor);
            using var brush=new SolidBrush(selected?style.Tint:style.Background);
            using var outline=new Pen(active?style.Accent:style.Line,active?P(2):P(1));
            using var dot=new SolidBrush(active?style.Accent:style.Line);
            g.FillRectangle(brush,rect);g.DrawRectangle(outline,rect);
            int y=rect.Top+P(6),x=rect.Left+P(10);
            g.FillEllipse(dot,x,y+line/2-P(4),P(8),P(8));
            TextAt(label,x+P(14),y,rect.Width-P(32),style.Ink,true);
            TextAt(n.Network+" · "+n.Source,x,y+line,rect.Width-P(18),style.Muted);
            if(selected)TextAt($"{n.Count:N0} row{(n.Count==1?"":"s")} · {n.Signals.Length} field{(n.Signals.Length==1?"":"s")}",x,y+line*2,rect.Width-P(18),style.Muted);
        }
        Card(sourceBox,focus,title,true);
        if(shown==0)
        {
            int x=sourceBox.Right+pad,y=sourceBox.Top+line/2;
            TextAt("No matching links",x,y,Width-x-pad,style.Ink,true);
            TextAt("Edit equipment to add a power or signal link.",x,y+line,Width-x-pad,style.Muted);
            return;
        }
        for(int i=0;i<shown;i++)
        {
            var n=linked[i];
            int cy=head+(height-footer)*(2*i+1)/(2*shown);
            var box=new Rectangle(Width-pad-right,cy-line-P(6),right,2*line+P(12));
            int x=sourceBox.Right+P(5),end=box.Left-P(5);
            int y=sourceBox.Top+sourceBox.Height*(i+1)/(shown+1);
            bool active=n.Edge.Points.Any(p=>p.Utc<=cursor&&(cursor-p.Utc).TotalSeconds<=2);
            var color=n.Edge.Evidence=="Candidate"?style.Warn:style.Accent;
            using var pen=new Pen(color,active?P(3):P(2)){DashStyle=n.Edge.Evidence=="Candidate"?DashStyle.Dash:DashStyle.Solid};
            if(n.Outgoing)pen.EndCap=LineCap.ArrowAnchor;else pen.StartCap=LineCap.ArrowAnchor;
            g.DrawLines(pen,new Point[]{new(x,y),new(x+P(9),y),new(x+P(9),cy),new(end,cy)});
            TextAt(n.Edge.Evidence,x+P(15),cy-line-P(2),w-P(23),color,true);
            TextAt(n.Edge.Kind,x+P(15),cy+P(1),w-P(23),style.Muted);
            Card(box,n.Peer,n.Name,false);
            targets.Add((box,n.Peer.Id));
        }
        if(footer!=0)TextAt($"Showing {shown} of {linked.Length} links. Select Connections below to see all.",pad,Height-pad-line,Width-2*pad,style.Muted);
    }
}
