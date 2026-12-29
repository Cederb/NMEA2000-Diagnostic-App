using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    readonly FlowLayoutPanel tileBoard=new(){Name="fleetTiles",Dock=DockStyle.Fill,AutoScroll=true,Visible=false};
    bool tiles=true;
    void SizeTiles()
    {
        int width=tileBoard.ClientSize.Width-P(4)-SystemInformation.VerticalScrollBarWidth;
        int columns=Math.Clamp(width/P(265),1,4);
        foreach(Control tile in tileBoard.Controls)
            tile.Size=new(Math.Max(P(180),width/columns-P(8)),P(126));
    }
    void ShowTiles()
    {
        tileBoard.Visible=tiles&&page==11&&rows.Count>0;
        if(!tileBoard.Visible)return;
        if(tileBoard.Controls.Count!=rows.Count)
        {
            tileBoard.SuspendLayout();
            while(tileBoard.Controls.Count>0)tileBoard.Controls[0].Dispose();
            for(int i=0;i<rows.Count;i++)
            {
                int row=i;
                var tile=new ReadingTile {Name="fleetTile"+i,Margin=new(0,0,P(8),P(8)),ContextMenuStrip=rowMenu};
                void SelectRow()
                {
                    if(!busy && page==11 && row<rows.Count)table.CurrentCell=table[FirstColumn(),row];
                }
                tile.Click+=(_,_)=>SelectRow();
                tile.GotFocus+=(_,_)=>SelectRow();
                tile.MouseDown+=(_,e)=>{if(e.Button==MouseButtons.Right)SelectRow();};
                tileBoard.Controls.Add(tile);
            }
            SizeTiles();
            tileBoard.ResumeLayout(true);
        }
        foreach(ReadingTile tile in tileBoard.Controls)
        {
            int i=tileBoard.Controls.IndexOf(tile);
            var entry=rows[i];
            var v=entry.Model as MarineValue;
            string source=v==null?entry.Id:v.Network+" · "+SourceName(v);
            string label=v?.Label??"Missing signal";
            tile.UpdateReading(style,entry==Selected,entry.Level,label,source,entry.Cells[4],entry.Cells[5],
                v?.Value==null?[]:Values(entry.Id).TakeLast(90).ToArray(),run.Diagnostics.Rules.StaleSeconds);
            tips.SetToolTip(tile,entry.Detail);
        }
    }

    sealed class ReadingTile : Button
    {
        ViewStyle palette=ViewStyle.For(false);
        string label="",source="",reading="",condition="";
        bool selected;
        Severity level;
        MarinePlot.Sample[] series=[];
        double gap;
        public ReadingTile()
        {
            DoubleBuffered=true;Cursor=Cursors.Hand;FlatStyle=FlatStyle.Flat;UseMnemonic=false;
            AccessibleRole=AccessibleRole.PushButton;
        }
        internal void UpdateReading(ViewStyle colors,bool current,Severity severity,string name,string from,string value,
            string state,MarinePlot.Sample[] samples,double maxGap)
        {
            palette=colors;selected=current;level=severity;
            label=name;source=from;reading=value;condition=state;series=samples;gap=maxGap;
            AccessibleName=$"{name} · {value} · {state} · {from}";
            Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            int P(int n)=>this.Px(n);
            var g=e.Graphics;
            var p=palette;
            var cue=level==Severity.Info?p.Accent:p.Level(level);
            g.Clear(selected?p.Tint:p.Surface);
            using var border=new Pen(selected?p.Accent:p.Line,selected?P(2):1);
            g.DrawRectangle(border,1,1,Width-3,Height-3);
            using var heading=new Font(Font,FontStyle.Bold);
            using var number=new Font(Font.FontFamily,18,FontStyle.Bold);
            void Draw(string value,Font font,Color color,int x,int y,int width,TextFormatFlags alignment=TextFormatFlags.Left)=>
                TextRenderer.DrawText(g,value,font,new Rectangle(x,y,width,font.Height+P(3)),color,alignment|
                    TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis);
            int pad=P(13),w=Width-pad*2;
            Draw(label,heading,p.Ink,pad,P(9),w-P(80));
            Draw(condition,Font,cue,Width-pad-P(82),P(9),P(82),TextFormatFlags.Right);
            Draw(reading,number,p.Ink,pad,P(32),w);
            Draw(source,Font,p.Muted,pad,Height-P(29),w);
            if(series.Length>1)
            {
                double lo=series.Min(x=>x.Value),hi=series.Max(x=>x.Value);
                double seconds=(series[^1].Time-series[0].Time).TotalSeconds;
                if(seconds>0 && double.IsFinite(hi-lo))
                {
                    PointF Point(MarinePlot.Sample s)=>new(pad+(float)((s.Time-series[0].Time).TotalSeconds/seconds)*w,
                        P(80)-(hi==lo?0:(float)((s.Value-lo)/(hi-lo)-.5)*P(18)));
                    using var stroke=new Pen(cue,P(2));
                    g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    for(int i=1;i<series.Length;i++)
                        if(MarinePlot.Connects(series[i-1],series[i],gap))
                            g.DrawLine(stroke,Point(series[i-1]),Point(series[i]));
                }
            }
            if(Focused && ShowFocusCues)ControlPaint.DrawFocusRectangle(g,new Rectangle(4,4,Width-8,Height-8),p.Ink,p.Surface);
        }
    }
}
