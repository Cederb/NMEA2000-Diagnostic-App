using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class VesselDashboard
{
    // Standard buttons keep focus, tab order and keyboard activation while
    // drawing the same system mark and status in both the rail and overview.
    sealed class SectionButton : Button
    {
        readonly VesselDashboard host;
        readonly VesselSystem? system;
        readonly bool tile;
        MarineValue[] values=[];
        int alerts,stale;

        internal void UpdateStatus(int count,int delayed)
        {
            if(alerts==count && stale==delayed) return;
            alerts=count;
            stale=delayed;
            if(!tile)
                AccessibleName=$"{Text}. {CountText(alerts,"alert")}. {CountText(stale,"stale reading")}.";
            Invalidate();
        }

        internal void Feature(MarineValue[] readings)
        {
            if(!values.Select(v=>v.Source).SequenceEqual(readings.Select(v=>v.Source)))
                host.tips.SetToolTip(this,string.Join("\n",readings.Select(v=>v.Source).Distinct()));
            values=readings;
            var title=$"{Text}. {CountText(alerts,"alert")}. {CountText(stale,"stale reading")}. "+
                string.Join(". ",values.Select(v=>$"{v.Source} {v.Label} {Readout(v)}"));
            if(AccessibleName==title) return;
            AccessibleName=title;
            Invalidate();
        }

        internal SectionButton(VesselDashboard host,string id,string title,Action click,
            VesselSystem? system=null,bool tile=false)
        {
            this.host=host;
            this.system=system;
            this.tile=tile;
            Name=id;
            Text=AccessibleName=title;
            UseMnemonic=false;
            FlatStyle=FlatStyle.Flat;
            FlatAppearance.BorderSize=0;
            Cursor=Cursors.Hand;
            DoubleBuffered=ResizeRedraw=true;
            Click+=(_,_)=>click();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            int P(int n)=>this.Px(n);
            var style=host.style;
            bool warning=this==host.health;
            bool selected=!tile && (warning?host.viewingHealth:system==null?host.Home:host.current==system);
            bool hover=Focused || ClientRectangle.Contains(PointToClient(Cursor.Position));
            var bg=selected || hover ? style.Tint : style.Surface;
            var fg=alerts>0?style.Error:stale>0?style.Warn:style.Accent;
            var g=e.Graphics;
            g.Clear(bg);
            if(tile)
            {
                using var edge=new Pen(hover ? style.Accent:style.Line);
                g.DrawRectangle(edge,0,0,Width-1,Height-1);
                int x=P(14),w=Width-2*x;
                string status=alerts>0 ? CountText(alerts,"alert") :
                    stale>0 ? $"{stale} stale" : "→";
                int tag=TextRenderer.MeasureText(status,host.caption).Width+P(5);
                DrawIcon(g,system,false,x,P(12),P(21),fg);
                int labelWidth=w-P(28)-tag;
                LabelAt(g,Title(host.bold,labelWidth),host.bold,style.Ink,x+P(28),P(6),labelWidth,P(32));
                LabelAt(g,status,host.caption,fg,Width-x-tag,P(6),tag,P(32),true);
                if(values.Length>0)
                {
                    var v=values[0];
                    int rowHeight=Height>=P(210)?P(25):Height<P(145)?P(19):P(21);
                    int slots=2+Math.Clamp((Height-P(173))/P(26),0,6);
                    int y=Height-P(8)-slots*rowHeight;
                    int first=(y-P(11))/2;
                    LabelAt(g,Readout(v),host.heading,host.SignalColor(v),x,first,w,P(32));
                    LabelAt(g,$"{ShortLabel(v)}   ·   {ShortSource(v)}",host.small,style.Muted,x,first+P(31),w,P(21));
                    for(int i=1;i<values.Length && i<=slots;i++,y+=rowHeight)
                    {
                        var s=values[i];
                        string label=s.Metric==v.Metric && s.Label==v.Label && s.Source!=v.Source
                            ? ShortSource(s):s.EquipmentId==v.EquipmentId && s.Instance==v.Instance
                                ? ShortLabel(s):$"{ShortLabel(s)} · {ShortSource(s)}";
                        string reading=Readout(s);
                        int valueWidth=Math.Min(w*55/100,TextRenderer.MeasureText(reading,host.small).Width+P(7));
                        LabelAt(g,label,host.small,style.Muted,x,y,w-valueWidth,rowHeight);
                        LabelAt(g,reading,host.small,host.SignalColor(s),x+w-valueWidth,y,valueWidth,rowHeight,true);
                    }
                }
            }
            else
            {
                var ink=selected ? style.Accent:style.Ink;
                if(selected)
                {
                    using var line=new SolidBrush(ink);
                    g.FillRectangle(line,0,0,P(3),Height);
                }
                int icon=P(17);
                DrawIcon(g,system,warning,P(9),(Height-icon)/2,icon,alerts>0 || stale>0?fg:ink);
                int suffix=alerts>9?P(31):alerts>0 || stale>0?P(18):P(4);
                int labelWidth=Width-P(32)-suffix;
                LabelAt(g,Title(Font,labelWidth),Font,ink,P(32),0,labelWidth,Height);
                if(alerts>0 || stale>0)
                    LabelAt(g,alerts==0?"•":alerts>99?"99+":alerts.ToString(),host.caption,fg,
                        Width-suffix-P(3),0,suffix,Height,true);
            }
            if(Focused)
                ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-3,-3),style.Ink,bg);
        }

        string Title(Font font,int width)=>TextRenderer.MeasureText(Text,font).Width+this.Px(4)<=width ? Text : system switch
        {
            VesselSystem.Navigation=>"Navigation",VesselSystem.Batteries=>"Batteries",
            VesselSystem.Steering=>"Steering", _=>Text
        };

        static string ShortLabel(MarineValue v)=>v.Metric switch
        {
            "generator.voltage"=>"AC voltage","engine.load"=>"Load","engine.coolantTemp"=>"Coolant",
            "engine.oilPressure"=>"Oil pressure","engine.hours"=>"Engine hours",_=>v.Label
        };

        string ShortSource(MarineValue v)
        {
            // Omit an address only when the name identifies the reporter on
            // this card. Retain the full source in the tooltip and comparison.
            if(v.Address is not int address) return v.Source;
            string marker=$" · SA 0x{address:X2}";
            int pos=v.Source.IndexOf(marker,StringComparison.Ordinal);
            if(pos<1) return v.Source;
            string name=v.Source[..pos];
            if(values.Any(s=>s.EquipmentId!=v.EquipmentId &&
                s.Source.StartsWith(name+" · ",StringComparison.Ordinal)))
                return v.Source[(pos+3)..];
            string tail=v.System is VesselSystem.Propulsion or VesselSystem.Batteries or VesselSystem.Transmission
                ? (v.Instance is int n?$" · #{n}":"") : v.Source[(pos+marker.Length)..];
            return name+tail;
        }

        static void DrawIcon(Graphics g,VesselSystem? system,bool warning,int x,int y,int size,Color color)
        {
            var state=g.Save();
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.TranslateTransform(x,y);
            g.ScaleTransform(size/24f,size/24f);
            using var pen=new Pen(color,1.8f) { LineJoin=LineJoin.Round,StartCap=LineCap.Round,EndCap=LineCap.Round };
            void Path(params Point[] points)=>g.DrawLines(pen,points);
            void Ring(int left,int top,int d)=>g.DrawEllipse(pen,left,top,d,d);
            switch(system)
            {
                case VesselSystem.Propulsion:
                    g.DrawArc(pen,2,4,20,20,147,246);
                    Path(new(4,19),new(20,19)); Path(new(12,14),new(17,9)); Ring(10,12,4); break;
                case VesselSystem.Transmission:
                    Path(new(5,4),new(5,20)); Path(new(12,4),new(12,20));
                    Path(new(19,4),new(19,12),new(5,12)); break;
                case VesselSystem.Electrical:
                    Path(new(14,2),new(4,14),new(11,14),new(10,22),new(20,10),new(13,10),new(14,2)); break;
                case VesselSystem.Batteries:
                    g.DrawRectangle(pen,2,6,18,12); Path(new(22,10),new(22,14));
                    Path(new(5,12),new(9,12)); Path(new(13,12),new(17,12)); Path(new(15,10),new(15,14)); break;
                case VesselSystem.Tanks:
                    g.DrawRectangle(pen,4,5,16,16); Path(new(9,2),new(15,2));
                    Path(new(5,13),new(9,11),new(15,15),new(19,13)); break;
                case VesselSystem.Navigation:
                    Path(new(21,3),new(14,21),new(11,13),new(3,10),new(21,3)); break;
                case VesselSystem.Weather:
                    Path(new(3,8),new(12,8)); g.DrawArc(pen,9,2,6,6,180,270);
                    Path(new(2,12),new(19,12)); g.DrawArc(pen,16,6,6,6,180,270);
                    Path(new(5,16),new(14,16)); g.DrawArc(pen,11,16,6,6,270,270); break;
                case VesselSystem.DepthSpeed:
                    Path(new(12,3),new(12,15)); Path(new(7,10),new(12,15),new(17,10));
                    Path(new(2,20),new(7,18),new(12,20),new(17,18),new(22,20)); break;
                case VesselSystem.Steering:
                    Ring(4,4,16); Ring(10,10,4);
                    for(int i=0;i<8;i++)
                    {
                        double a=i*Math.PI/4;
                        g.DrawLine(pen,12+2*(float)Math.Cos(a),12+2*(float)Math.Sin(a),
                            12+10*(float)Math.Cos(a),12+10*(float)Math.Sin(a));
                    }
                    break;
                case VesselSystem.Ais:
                    Ring(10,8,4); Path(new(8,21),new(12,12),new(16,21));
                    foreach(int d in new[]{12,20})
                    {
                        g.DrawArc(pen,12-d/2,10-d/2,d,d,-40,80);
                        g.DrawArc(pen,12-d/2,10-d/2,d,d,140,80);
                    }
                    break;
                case VesselSystem.Switching:
                    Path(new(2,7),new(5,7)); Ring(5,4,6); Path(new(11,7),new(22,7));
                    Path(new(2,17),new(13,17)); Ring(13,14,6); Path(new(19,17),new(22,17)); break;
                case VesselSystem.Generators:
                    Ring(2,2,20); g.DrawBezier(pen,5,12,11,0,13,24,19,12); break;
                case null when warning:
                    Path(new(12,2),new(22,20),new(2,20),new(12,2));
                    Path(new(12,9),new(12,13)); Path(new(12,16),new(12,17)); break;
                default:
                    foreach(int i in new[]{3,14})
                        foreach(int j in new[]{3,14}) g.DrawRectangle(pen,i,j,7,7);
                    break;
            }
            g.Restore(state);
        }
    }
}
