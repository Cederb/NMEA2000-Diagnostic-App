using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

public sealed class ReplayBar : UserControl
{
    private readonly Label name, clock, findings;
    private readonly Button play, step, close, previous, next, gaps;
    private readonly Panel marks = new() { Name="incidentMarkers", AccessibleName="Finding and gap markers" };
    private (double Ratio,bool Gap)[] markers=[];
    private ViewStyle palette=ViewStyle.For(false);
    private readonly TrackBar scrubber;
    private readonly ComboBox speedBox;
    private readonly ToolTip hint = new();
    private readonly double[] rates = [0.25, 0.5, 1, 2, 4, 8, 16];
    private bool playing, dragging, updating;
    private double duration;
    public event Action<string>? Command;
    public event Action<double>? Seek;
    public event Action<double>? Speed;

    public ReplayBar()
    {
        Name = "replayBar";
        Margin = Padding.Empty;
        Height = this.Px(35);
        Dock = DockStyle.Top;
        AutoScaleMode = AutoScaleMode.Inherit;
        Button Tool(string id,string text,string label,Action action)
        {
            var button=ViewUi.Button(id,text,action);
            button.AutoSize=false;
            button.MinimumSize=Size.Empty;
            button.Padding=button.Margin=Padding.Empty;
            button.AccessibleName=label;
            hint.SetToolTip(button,label);
            return button;
        }
        name = new Label { Name="replayName", TextAlign=ContentAlignment.MiddleLeft, AutoEllipsis=true, UseMnemonic=false };
        clock = new Label { Name="replayTime", TextAlign=ContentAlignment.MiddleCenter };
        findings = new Label { Name="findingCount",Text="Findings",TextAlign=ContentAlignment.MiddleCenter };
        play = Tool("playPause","Play","Play or pause",() => Command?.Invoke(playing ? "pause" : "play"));
        step = Tool("stepRecord","Step","Next frame",() => Command?.Invoke("step"));
        previous = Tool("previousFinding","‹","Previous finding",()=>Command?.Invoke("previous"));
        next = Tool("nextFinding","›","Next finding",()=>Command?.Invoke("next"));
        gaps = Tool("nextGap","Gaps","Next capture gap",()=>Command?.Invoke("gap"));
        close = Tool("closeReplay","Close","Close replay",() => Command?.Invoke("close"));
        scrubber = new TrackBar
        {
            Name="seekTime", AccessibleName="Seek recording", Minimum=0, Maximum=100000,
            SmallChange=100, LargeChange=1000, TickStyle=TickStyle.None,
            AutoSize=false, Margin = new Padding(4,4,4,0)
        };
        speedBox = ViewUi.Choice("Playback speed",75,rates.Select(x => x+"×").ToArray());
        speedBox.SelectedIndex = 2;
        speedBox.SelectedIndexChanged += (_,_) =>
        {
            if (!updating && speedBox.SelectedIndex >= 0) Speed?.Invoke(rates[speedBox.SelectedIndex]);
        };
        scrubber.MouseDown += (_,_) => dragging = true;
        scrubber.MouseUp += (_,_) =>
        {
            if (dragging) { dragging=false; Seek?.Invoke(Target()); }
        };
        scrubber.Scroll += (_,_) =>
        {
            if (updating) return;
            if (dragging || Control.MouseButtons == MouseButtons.Left) { dragging=true; SetClock(Target()); }
            else Seek?.Invoke(Target());
        };
        marks.Paint += (_,e)=>
        {
            using var findingPen=new Pen(palette.Accent,this.Px(1));
            using var gapPen=new Pen(palette.Error,this.Px(3));
            foreach(var m in markers)
            {
                int x=(int)(m.Ratio*Math.Max(0,marks.Width-1));
                e.Graphics.DrawLine(m.Gap?gapPen:findingPen,x,m.Gap?0:marks.Height/3,x,marks.Height);
            }
        };
        marks.Resize+=(_,_)=>marks.Invalidate();
        Controls.AddRange([name,play,step,previous,findings,next,gaps,scrubber,marks,clock,speedBox,close]);
        SetMarkers([],0,0);
        SetTheme(false);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (speedBox==null) return;
        int P(int n)=>this.Px(n);
        int x=P(4), gap=P(2), h=Math.Max(1,Height-P(5)), y=(Height-h)/2;
        void Place(Control control,int w)
        {
            control.SetBounds(x,y,P(w),h);
            x+=P(w)+gap;
        }
        bool tight=Width<P(580);
        name.Visible=Width>P(795);
        if (name.Visible) Place(name,135);
        Place(play,tight?50:56);
        Place(step,tight?44:49);
        Place(previous,tight?23:29);
        Place(findings,tight?55:82);
        Place(next,tight?23:29);
        Place(gaps,tight?44:62);
        int labelWidth=tight?65:duration>=3600 && Width>P(665)?145:duration<60?113:99;
        int closeWidth=tight?28:51;
        close.Text=tight?"×":"Close";
        int track=Math.Max(1,Width-x-P(labelWidth)-P(62)-P(closeWidth)-gap*4-P(2));
        scrubber.SetBounds(x,0,track,Math.Max(1,Height-P(8)));
        marks.SetBounds(x+P(12),Height-P(8),Math.Max(1,track-P(24)),P(7));
        x+=track+gap;
        Place(clock,labelWidth);
        Place(speedBox,62);
        speedBox.Top=Math.Max(0,(Height-speedBox.Height)/2);
        Place(close,closeWidth);
    }

    public void SetMarkers((double Ratio,bool Gap)[] points,long count,long gapCount,bool indexing=false)
    {
        markers=points.OrderBy(p=>p.Gap).ToArray();
        marks.Invalidate();
        previous.Enabled=next.Enabled=markers.Length>0;
        gaps.Enabled=markers.Any(m=>m.Gap);
        findings.Text=indexing?"Indexing…":count==0?"Findings":count>99?"Issues 99+":$"Findings {count}";
        gaps.Text=gapCount>99?"Gaps 99+":gapCount>0?$"Gaps {gapCount}":"Gaps";
        var summary=indexing?"Locating findings…":$"{count:N0} findings including {gapCount:N0} capture gaps"+
            (markers.Length<count?$". Showing the first {markers.Length:N0}.":"");
        hint.SetToolTip(findings,summary);
        hint.SetToolTip(marks,summary);
        findings.AccessibleName=summary;
        gaps.AccessibleName=$"Next capture gap ({gapCount:N0} total)";
        gaps.ForeColor=gaps.Enabled?palette.Error:palette.Ink;
    }

    private double Target() => scrubber.Value/(double)scrubber.Maximum*duration;
    private void SetClock(double seconds)
    {
        string Stamp(double value)
        {
            if (duration<60) return duration<10?$"{value:0.000}":$"{value:0.00}";
            var time = TimeSpan.FromSeconds(Math.Max(0,value));
            return (duration>=3600?$"{(int)time.TotalHours:00}:":"")+$"{time.Minutes:00}:{time.Seconds:00}";
        }
        string suffix=duration<60?" s":"";
        var both=$"{Stamp(seconds)} / {Stamp(duration)}"+suffix;
        if (hint.GetToolTip(clock)!=both) hint.SetToolTip(clock,both);
        clock.Text = clock.Width<this.Px(duration>=3600?135:92)?Stamp(seconds)+suffix:both;
    }

    public void Apply(double position, double duration, bool playing, double speed, string fileName,bool seeking=false)
    {
        this.playing = playing;
        if (this.duration!=duration)
        {
            this.duration = duration;
            PerformLayout();
        }
        updating = true;
        try
        {
            if (hint.GetToolTip(name) != fileName)
            {
                name.Text = Path.GetFileName(fileName);
                hint.SetToolTip(name,fileName);
            }
            int rate = Array.IndexOf(rates,speed);
            if (rate >= 0) speedBox.SelectedIndex = rate;
            play.Text = playing ? "Pause" : "Play";
            play.AccessibleName = playing ? "Pause playback" : "Play recording";
            step.Enabled = !playing && !seeking;
            play.Enabled = !seeking;
            scrubber.Enabled = duration > 0;
            if (!dragging)
            {
                scrubber.Value = duration > 0 ? (int)(Math.Clamp(position/duration,0,1)*scrubber.Maximum) : 0;
                if (seeking) clock.Text="Seeking…";
                else SetClock(position);
            }
        }
        finally { updating = false; }
    }

    public void SetTheme(bool dark)
    {
        var p = palette=ViewStyle.For(dark);
        BackColor = p.Background;
        ForeColor = p.Ink;
        ViewUi.StyleTools(this,p);
        p.StyleButton(play,true);
        if (gaps.Enabled) gaps.ForeColor=p.Error;
        marks.Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) hint.Dispose();
        base.Dispose(disposing);
    }
}
