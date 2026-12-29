using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class OverviewPage : DiagnosticPage
{
    // Real buttons retain keyboard focus and invoke the same finding even if
    // a newer incident is inserted above them between key-down and key-up.
    private sealed class FindingLink(OverviewPage page) : Button
    {
        private string detail = "";
        private Severity severity;
        internal void Bind(Finding f)
        {
            string title = $"{f.Severity}  ·  {FindingPresentation.Title(page.Host,f)}";
            string next = FindingPresentation.Overview(page.Host,f);
            if (Text == title && detail == next && severity == f.Severity) return;
            severity = f.Severity;
            Text = title;
            detail = next;
            AccessibleName = $"{title}. {detail}. Open finding.";
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            int P(int n) => this.Px(n);
            var style = page.Style;
            var bounds = ClientRectangle;
            if (bounds.Width < P(60) || bounds.Height < 12) return;
            var g = e.Graphics;
            g.Clear(Focused || bounds.Contains(PointToClient(Cursor.Position)) ? style.Tint : style.Surface);
            using var stripe = new SolidBrush(style.Level(severity));
            g.FillRectangle(stripe,0,0,P(4),Height);
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            int x = P(14), w = Width-P(54), mid = Height/2;
            TextRenderer.DrawText(g,Text,page.strong,new Rectangle(x,P(3),w,mid-P(3)),style.Ink,flags);
            TextRenderer.DrawText(g,detail,Font,new Rectangle(x,mid,w,mid-P(3)),style.Muted,flags);
            TextRenderer.DrawText(g,"→",page.strong,new Rectangle(Width-P(35),0,P(32),Height),style.Accent,flags);
            if (Focused) ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(bounds,-2,-2),style.Ink,style.Tint);
        }
    }

    private readonly Button sources, health, graphs;
    private readonly Button[] actions,inspect;
    private readonly Font strong = new("Segoe UI",10f,FontStyle.Bold);
    private readonly Font number = new("Segoe UI",15f,FontStyle.Bold);
    private readonly Panel issues = new() { Name = "openIssues", AccessibleName = "Open findings", AutoScroll = true };
    private readonly Dictionary<long,FindingLink> links = [];
    private Finding[] active = [];
    private bool idle;
    private int Pad => this.Px(12);
    private bool Wide => Width >= this.Px(820);
    private bool Compact => Height < this.Px(260);
    private int RightWidth => Wide ? Math.Min(Width/3,this.Px(370)) : 0;
    private int CardsHeight => Height >= this.Px(330) ? this.Px(85) : this.Px(57);
    private int CardsTop => Height-Pad-CardsHeight;

    internal OverviewPage(DiagnosticViews host) : base(host,"overview")
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        AccessibleName = "Network overview";
        actions = StartButtons();
        bench = ViewUi.Button("startBench","Test bench…",()=>Host.RequestStart("bench"));
        routeHelp.SetToolTip(bench,"Build a virtual CAN network with engine, navigation, wind or custom signals.");
        sharing = ViewUi.Button("startAgent","AI sharing…",()=>Host.RequestStart("agent"));
        routeHelp.SetToolTip(sharing,"Choose what an AI assistant can see or change in Marine diagnostics.");
        sources = ViewUi.Button("openSources","Sources",() => host.Navigate("sources"));
        health = ViewUi.Button("openHealth","Health history",() => host.Navigate("health"));
        health.AccessibleName = "Health findings and session history";
        graphs = ViewUi.Button("openGraphs","Graphs",() => host.Navigate("plots"));
        inspect=[
            ViewUi.Button("summaryValues","Live data  →",()=>host.Navigate("values")),
            ViewUi.Button("summaryDevices","Devices  →",()=>host.Navigate("devices")),
            ViewUi.Button("summaryTraffic","Raw traffic  →",()=>host.Navigate("traffic"))
        ];
        Controls.AddRange([issues,health,sources,graphs,..actions,sharing,bench,..inspect]);
        foreach (Control child in Controls) child.TabIndex = Controls.GetChildIndex(child);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { strong.Dispose(); number.Dispose(); featureTitle.Dispose(); routeHelp.Dispose(); }
        base.Dispose(disposing);
    }

    internal override void NewSession()
    {
        foreach (var b in links.Values) b.Dispose();
        links.Clear();
        active = [];
    }

    internal override Action CaptureNavigationState()
    {
        int position = -issues.AutoScrollPosition.Y;
        var focused = links.Values.FirstOrDefault(b => b.Focused);
        return () =>
        {
            issues.AutoScrollPosition = new Point(0,position);
            if (focused is { CanFocus:true }) focused.Focus();
        };
    }

    internal override void Render()
    {
        var next = Data.Findings.Where(f => f.State == FindingState.Active)
            .OrderByDescending(f => f.Severity).ThenByDescending(f => f.Id).ToArray();
        bool layout = idle != Host.OverviewIdle || !active.Select(f => f.Id).SequenceEqual(next.Select(f => f.Id));
        idle = Host.OverviewIdle;
        active = next;
        issues.SuspendLayout();
        try
        {
            if (layout)
            {
                var ids = active.Select(f => f.Id).ToHashSet();
                foreach (long id in links.Keys.Where(id => !ids.Contains(id)).ToArray())
                {
                    links[id].Dispose();
                    links.Remove(id);
                }
            }
            for (int i = 0; i < active.Length; ++i)
            {
                Finding f = active[i];
                if (!links.TryGetValue(f.Id,out var b))
                {
                    long id = f.Id;
                    b = new FindingLink(this)
                    {
                        Name = $"openFinding{id}", TabStop = true, FlatStyle = FlatStyle.Flat,
                        UseMnemonic = false, Cursor = Cursors.Hand
                    };
                    b.Click += (_,_) => Host.ShowFinding(id);
                    links.Add(id,b);
                    issues.Controls.Add(b);
                }
                b.TabIndex = i;
                b.Bind(f);
            }
        }
        finally { issues.ResumeLayout(false); }
        if (layout) PerformLayout();
        AccessibleDescription = $"{active.Length} open findings. {FindingPresentation.Integrity(Data)} " +
            $"{Data.ActiveSources} active sources. {Data.TotalFrames} frames. {Data.FramesPerSecond:N1} frames per second. {Host.Status}";
        Invalidate();
    }

    internal override void Restyle()
    {
        base.Restyle();
        foreach (var b in Controls.OfType<Button>()) Style.StyleButton(b,b == actions[0]);
        issues.BackColor = Style.Background;
        foreach (var b in links.Values) b.Invalidate();
    }

    private bool arranging;
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (arranging || inspect == null) return;
        arranging = true;
        try
        {
            int P(int n) => this.Px(n);
            int pad = Pad, width = Math.Max(0,Width-pad*2);
            ArrangeStart();
            int right = Width-pad;
            foreach (var b in new[] { graphs,sources,health })
            {
                b.Visible = !idle;
                right -= b.Width;
                b.Location = new Point(right,P(4));
                right -= P(6);
            }
            int top = Math.Max(health.Bottom,P(33)) + P(Compact ? 5 : 32);
            issues.Visible = !idle && active.Length > 0;
            issues.SetBounds(pad,top,Math.Max(1,width-RightWidth),Math.Max(1,CardsTop-top-pad));
            int rowHeight=Math.Min(P(60),Math.Max(P(36),(issues.Height-P(88))/3));
            for(int i=0;i<inspect.Length;i++)
            {
                var b=inspect[i];
                b.AutoSize=false;
                int y=issues.Top+P(77)+i*rowHeight;
                b.SetBounds(issues.Left+pad,y,P(128),rowHeight-P(6));
                b.Visible=!idle && active.Length==0 && b.Bottom<=issues.Bottom-P(6);
            }
            int pitch = Math.Max(P(Compact ? 52 : 59),Font.Height*2+P(16));
            int listWidth = Math.Max(30,issues.Width-SystemInformation.VerticalScrollBarWidth);
            int scroll = Math.Max(0,Math.Min(-issues.AutoScrollPosition.Y,active.Length*pitch-issues.Height));
            issues.SuspendLayout();
            for (int i = 0; i < active.Length; ++i)
                if (links.TryGetValue(active[i].Id,out var row))
                    row.SetBounds(0,i*pitch-scroll,listWidth,pitch-P(6));
            issues.ResumeLayout(true);
        }
        finally { arranging = false; }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        int P(int n) => this.Px(n);
        int pad = Pad, width = Width-2*pad;
        if (width <= 0) return;
        var g = e.Graphics;
        using var surface = new SolidBrush(Style.Surface);
        using var accent = new SolidBrush(Style.Accent);
        using var tint = new SolidBrush(Style.Tint);
        void TextAt(string text,int x,int y,int w,int h,Color color,Font? font = null,bool right = false)
        {
            if (w <= 0 || h <= 0) return;
            TextRenderer.DrawText(g,text,font ?? Font,new Rectangle(x,y,w,h),color,
                TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                TextFormatFlags.NoPrefix | (right ? TextFormatFlags.Right : TextFormatFlags.Left));
        }

        if (idle)
        {
            PaintStart(g);
            return;
        }

        string? warning = FindingPresentation.Integrity(Data);
        TextAt($"Open issues  ·  {active.Length}",pad,health.Top,health.Left-pad*2,health.Height,
            active.Length > 0 ? Style.Warn : Style.Ink,strong);
        int resolved = Data.Findings.Count(f => f.State == FindingState.Resolved);
        int uncertain = Data.Findings.Count(f => f.State == FindingState.Indeterminate);
        string counts = $"{resolved} resolved   ·   {uncertain} indeterminate   ·   {Data.Events.Count} session event{(Data.Events.Count == 1 ? "" : "s")}";
        if (Compact)
            TextAt(warning ?? $"{resolved} resolved · {uncertain} uncertain",pad+P(135),health.Top,
                health.Left-pad-P(142),health.Height,warning == null ? Style.Muted : Style.Error);
        else TextAt(warning ?? counts,pad,issues.Top-P(30),width,P(24),warning == null ? Style.Muted : Style.Error);
        if (active.Length == 0)
        {
            g.FillRectangle(surface,issues.Bounds);
            int x = issues.Left+pad, w = issues.Width-2*pad;
            TextAt(Data.TotalFrames == 0 ? "Waiting for traffic" : "No open findings",x,issues.Top+pad,w,P(25),Style.Ink,strong);
            if (issues.Height >= P(74))
            {
                string guide=Host.Replay?"Use Play or Step to explore the recording. Health history lists incidents.":
                    Host.Status=="Demo · 30 s cycle"?"Watch source 15 pause at 14 s and return at 26 s. Select an alert to see its frames.":
                    "Open Health history to review incidents and session events.";
                TextAt(guide,x,issues.Top+P(40),w,P(24),Style.Muted);
            }
            string[] details=[
                $"{Data.Measurements.Count:N0} readings  ·  Pin signals and plot trends",
                $"{Data.Devices.Count:N0} devices  ·  Identity and address history",
                $"{Data.RawFrames.Count:N0} retained frames  ·  Filter by PGN and source"
            ];
            for(int i=0;i<inspect.Length;i++)
            {
                var b=inspect[i];
                if(b.Visible)TextAt(details[i],b.Right+pad,b.Top,w-b.Width-pad,b.Height,Style.Ink);
            }
        }

        if (Wide && issues.Height > P(35))
        {
            int left = issues.Right+pad, x = left+pad, w = RightWidth-3*pad;
            g.FillRectangle(surface,left,issues.Top,RightWidth-pad,issues.Height);
            TextAt("Busiest senders",x,issues.Top+P(4),w,P(29),Style.Ink,strong);
            int y = issues.Top+P(37);
            var senders = Data.Sources.OrderByDescending(s => s.Frames).Take(12).ToArray();
            foreach (var s in senders)
            {
                if (y+P(34) > issues.Bottom) break;
                string label = FindingPresentation.Sender(Host,s.Source,s.Epoch);
                TextAt(label,x,y,w-P(74),P(21),Style.Ink);
                TextAt(s.Frames.ToString("N0"),x+w-P(74),y,P(74),P(21),Style.Muted,null,true);
                g.FillRectangle(tint,x,y+P(25),w,P(3));
                g.FillRectangle(accent,x,y+P(25),Math.Max(1,(int)(s.Frames/(double)Math.Max(1,senders[0].Frames)*w)),P(3));
                y += P(40);
            }
        }

        int cell = (width-3*pad)/4;
        if (cell < P(40)) return;
        void Stat(int slot,string title,string value,string detail)
        {
            int x = pad+slot*(cell+pad), inner = cell-2*pad;
            g.FillRectangle(surface,x,CardsTop,cell,CardsHeight);
            TextAt(title,x+pad,CardsTop+P(3),inner,P(22),Style.Muted);
            TextAt(value,x+pad,CardsTop+P(24),inner,P(29),Style.Ink,number);
            if (CardsHeight >= P(80)) TextAt(detail,x+pad,CardsTop+P(54),inner,P(24),Style.Muted);
        }
        Stat(0,"Frame rate",$"{Data.FramesPerSecond:N1}/s",$"{Data.TotalFrames:N0} frames");
        Stat(1,"Estimated load",$"{Data.BusLoadPercent:N2}%",$"{Data.FailedTransfers:N0} failed transfers");
        Stat(2,"Active sources",$"{Data.ActiveSources:N0} / {Data.Sources.Count:N0}",$"{Data.Pgns.Count:N0} PGNs");
        Stat(3,"Last frame",ViewUi.Age(Data.LastFrameAgeMs),Host.Replay ? "CSV replay" : Host.Status);
    }
}
