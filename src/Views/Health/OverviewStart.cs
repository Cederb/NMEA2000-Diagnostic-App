using System;
using System.Drawing;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class OverviewPage
{
    // Keep every route a native button so tab, Enter, Space and accessibility
    // activation all use the same event path as a pointer click.
    sealed class RouteButton : Button
    {
        readonly OverviewPage owner;
        readonly string command,hint;
        bool hover;

        internal RouteButton(OverviewPage page,string name,string command,string title,string hint)
        {
            owner=page;
            this.command=command;
            this.hint=hint;
            Name=name;
            Text=AccessibleName=title;
            AccessibleDescription=hint;
            FlatStyle=FlatStyle.Flat;
            UseMnemonic=false;
            Cursor=Cursors.Hand;
            AutoSize=false;
            DoubleBuffered=true;
            Click+=(_,_)=>owner.Host.RequestStart(command);
            MouseEnter+=(_,_)=>{hover=true;Invalidate();};
            MouseLeave+=(_,_)=>{hover=false;Invalidate();};
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var theme=owner.Style;
            bool feature=command=="connect",hot=hover||Focused;
            int P(int n)=>this.Px(n);
            int pad=P(13);
            bool details=Height>=P(58) && Width>=P(238);
            bool icon=Width>=P(237);
            int x=icon?P(53):pad;
            var g=e.Graphics;
            var back=feature?theme.Tint:hot?theme.Tint:theme.Surface;
            g.Clear(back);
            using var border=new Pen(hot || feature ? theme.Accent:theme.Line);
            g.DrawRectangle(border,0,0,Width-1,Height-1);
            if(icon)
            {
                var old=g.Save();
                g.TranslateTransform(pad,Height/2-P(12));
                float scale=DeviceDpi/96f;
                g.ScaleTransform(scale,scale);
                RouteIcon.Draw(g,theme.Accent,command);
                g.Restore(old);
            }
            const TextFormatFlags flags=TextFormatFlags.NoPadding|TextFormatFlags.VerticalCenter|
                TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix;
            int suffix=feature && Width>=P(478)?P(165):P(30);
            int w=Math.Max(0,Width-x-suffix-pad);
            var titleFont=feature?owner.featureTitle:owner.strong;
            int titleY=details?Height/2-titleFont.Height-P(1):0;
            TextRenderer.DrawText(g,Text,titleFont,new Rectangle(x,titleY,w,details?titleFont.Height:Height),
                feature?theme.Accent:theme.Ink,flags);
            if(details)
                TextRenderer.DrawText(g,ShortHint(w),Font,new Rectangle(x,Height/2+P(2),w,Font.Height+P(3)),theme.Muted,flags);
            if(suffix>P(30))
            {
                var box=new Rectangle(Width-suffix,Height/2-P(16),suffix-pad,P(32));
                using var brush=new SolidBrush(theme.Accent);
                g.FillRectangle(brush,box);
                TextRenderer.DrawText(g,"Connect  →",owner.strong,box,theme.Surface,flags|TextFormatFlags.HorizontalCenter);
            }
            else TextRenderer.DrawText(g,"→",owner.strong,new Rectangle(Width-P(34),0,P(33),Height),theme.Accent,flags|TextFormatFlags.HorizontalCenter);
            if(Focused)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-4,-4),theme.Ink,back);
        }

        string ShortHint(int width)
        {
            if(TextRenderer.MeasureText(hint,Font).Width<=width)return hint;
            return command switch
            {
                "adapter"=>"Choose USB or Ethernet",
                "settings"=>"Preferences and alerts",
                "open"=>"Replay a CAN log",
                "connect"=>"Use the selected adapter",
                "marine"=>"Inputs, power, reports",
                "vessel"=>"Equipment register",
                "recordings"=>".marine, 0183 or CSV",
                "engines"=>"Engine fault codes",
                "battery"=>"Cells and frame IDs",
                "catalog"=>"Vendors and fields",
                _=>hint
            };
        }


    }

    readonly Font featureTitle=new("Segoe UI",12,FontStyle.Bold);
    readonly ToolTip routeHelp=new();
    readonly Button sharing,bench;
    static readonly string[] groups=["NMEA 2000","Marine & vessel","Protocol tools"];

    Button[] StartButtons()
    {
        Button Route(string name,string command,string title,string hint)
        {
            var action=new RouteButton(this,name,command,title,hint);
            routeHelp.SetToolTip(action,hint);
            return action;
        }
        return [
            Route("connectAdapter","connect","Inspect live signals","Connect using the selected adapter and CAN mode."),
            Route("startAdapter","adapter","Choose adapter","Select a USB, serial or network interface"),
            Route("openCsv","open","Open CSV","Replay one CAN recording"),
            Route("startSettings","settings","Settings","Units, display and monitoring preferences"),
            Route("startMarine","marine","Marine diagnostics","Inputs, power, switching and reports"),
            Route("startVessel","vessel","Vessel systems","Dashboard and equipment register"),
            Route("startFiles","recordings","Open recordings",".marine, NMEA 0183 or multiple files"),
            Route("startEngines","engines","J1939 engines","Engine faults and controller reference"),
            Route("startBattery","battery","Battery / Raw CAN","Battery cells, BMS and frame IDs"),
            Route("startCatalog","catalog","PGN catalog","Search PGNs, vendors and fields")
        ];
    }

    void ArrangeStart()
    {
        foreach(var b in actions)b.Visible=idle;
        sharing.Visible=bench.Visible=idle;
        if(!idle)return;
        int P(int n)=>this.Px(n);
        int width=Width-2*Pad;
        int gap=Width>=P(900)?P(15):P(8);
        sharing.Location=new Point(Width-Pad-sharing.Width,P(6));
        bench.Location=new Point(sharing.Left-P(8)-bench.Width,P(6));
        int top=Math.Max(sharing.Bottom+P(6),P(43));
        int banner=Math.Clamp(Height/6,P(42),P(94));
        actions[0].SetBounds(Pad,top,Math.Max(width,1),banner);
        int start=actions[0].Bottom+(Height>=P(350)?P(49):P(33));
        int rowGap=Height>=P(370)?P(11):P(5);
        int row=Math.Clamp((Height-start-Pad-2*rowGap)/3,P(32),P(108));
        for(int i=1;i<actions.Length;i++)
        {
            int c=(i-1)/3,r=(i-1)%3;
            int x=Pad+c*(width+gap)/3;
            int next=Pad+(c+1)*(width+gap)/3;
            actions[i].SetBounds(x,start+r*(row+rowGap),Math.Max(1,next-x-gap),row);
        }
    }

    void PaintStart(Graphics g)
    {
        int P(int n)=>this.Px(n);
        const TextFormatFlags flags=TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(g,"NMEA 2000 analyzer",number,new Rectangle(Pad,0,Math.Max(0,bench.Left-Pad*2),actions[0].Top),
            Style.Ink,flags);
        for(int i=0;i<groups.Length;i++)
        {
            var first=actions[1+i*3];
            TextRenderer.DrawText(g,groups[i],strong,new Rectangle(first.Left,actions[0].Bottom+P(2),first.Width,
                first.Top-actions[0].Bottom-P(2)),Style.Muted,flags);
        }
    }
}
