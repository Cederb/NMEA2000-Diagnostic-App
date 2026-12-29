using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed class VesselDetail : Form
{
    readonly Label summary=Line("signalSummary"),source=Line("signalSource"),note=Line("signalNote");
    readonly ListBox samples=new() {Name="signalSamples",AccessibleName="History in UTC",Dock=DockStyle.Fill,
        IntegralHeight=false,BorderStyle=BorderStyle.None,HorizontalScrollbar=true};
    readonly TextBox evidence=new() {Name="signalEvidence",AccessibleName="Decoder and raw frames",
        Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,BorderStyle=BorderStyle.None};
    readonly TextBox low=ViewUi.Entry("signalLow","No minimum",108),high=ViewUi.Entry("signalHigh","No maximum",108);
    readonly CancellationTokenSource lifetime=new();
    readonly SignalPlot plot;
    readonly ViewStyle style;
    readonly MarineValue signal;
    readonly VesselLimits limits;
    VesselPoint[] points=[];
    internal MarineValue? RevealRequest;

    static Label Line(string name)=>new() {Name=name,AutoEllipsis=true,Dock=DockStyle.Fill,
        UseMnemonic=false,TextAlign=ContentAlignment.MiddleLeft,Margin=new(0)};
    internal VesselDetail(ViewStyle style,MarineValue signal,VesselPoint[] history,VesselLimits limits,
        Playback? playback,ReplayTimeline? timeline,bool allowReveal=false)
    {
        this.style=style;
        this.signal=signal;
        this.limits=limits;
        plot=new(style) {Name="signalPlot",Dock=DockStyle.Fill,AccessibleName="Sampled trend",Margin=new(0,8,0,8)};
        Name="vesselDetail";
        Text=signal.Label+"   ·   Signal inspection";
        AutoScaleMode=AutoScaleMode.Dpi;
        Font=new Font("Segoe UI",9.5f);
        StartPosition=FormStartPosition.CenterParent;
        BackColor=style.Background;
        ForeColor=style.Ink;
        var area=Screen.FromControl(this).WorkingArea;
        int P(int n)=>this.Px(n);
        ClientSize=new(Math.Min(P(925),area.Width-45),Math.Min(P(635),area.Height-90));
        MinimumSize=new(Math.Min(P(720),area.Width-30),Math.Min(P(510),area.Height-50));
        var root=new TableLayoutPanel {Dock=DockStyle.Fill,RowCount=8,ColumnCount=1,Padding=new(P(18),P(12),P(18),P(10))};
        root.ColumnStyles.Add(new(SizeType.Percent,100));
        foreach(int size in new[]{37,25,-48,27,-52,32,0,0})
            root.RowStyles.Add(size==0 ? new(SizeType.AutoSize) : size<0 ?
                new(SizeType.Percent,-size) : new(SizeType.Absolute,P(size)));
        summary.Font=new Font(Font.FontFamily,15,FontStyle.Bold);
        summary.ForeColor=signal.Stale?style.Warn:signal.Alarm?style.Error:style.Accent;
        summary.Text=signal.Label+"    ·    "+signal.Display;
        source.Text=signal.Source+"    ·    "+signal.Protocol+
            (signal.Pgn.HasValue?"    ·    PGN "+signal.Pgn:"")+(signal.Spn.HasValue?"    ·    SPN "+signal.Spn:"")+
            "    ·    "+(signal.Stale?"Stale":signal.LimitAlert?"Local limit":signal.Alarm?"Alert":signal.Validity.ToString())+
            "    ·    "+ViewUi.Age(signal.AgeSeconds*1000)+(signal.Tentative?"    ·    Unverified":"");
        root.Controls.Add(summary,0,0);
        root.Controls.Add(source,0,1);
        root.Controls.Add(plot,0,2);
        var label=Line("signalRange");
        label.Text="Sampled history   ·   UTC"+(signal.Minimum!=null && signal.Maximum!=null
            ? $"          Decoder range    {signal.Format(signal.Minimum)} – {signal.Format(signal.Maximum)} {signal.Unit}" : "");
        label.ForeColor=style.Muted;
        root.Controls.Add(label,0,3);
        var split=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=Padding.Empty};
        split.ColumnStyles.Add(new(SizeType.Percent,35));
        split.ColumnStyles.Add(new(SizeType.Percent,65));
        split.RowStyles.Add(new(SizeType.Percent,100));
        samples.BackColor=evidence.BackColor=style.Surface;
        samples.ForeColor=evidence.ForeColor=style.Ink;
        samples.Font=evidence.Font=new Font("Consolas",10);
        samples.Margin=new(0,0,P(9),0);
        evidence.Margin=Padding.Empty;
        samples.SelectedIndexChanged+=(_,_)=>SelectSample();
        split.Controls.Add(samples,0,0);
        split.Controls.Add(evidence,1,0);
        root.Controls.Add(split,0,4);
        note.ForeColor=style.Muted;
        root.Controls.Add(note,0,5);
        var tools=ViewUi.Tools("signalLimits");
        var save=ViewUi.Button("signalSave",limits.Persistent(signal)?"Save limits":"Apply limits",SetLimits);
        if(signal.LimitId!="")
        {
            var limit=limits.Find(signal);
            low.Text=limit?.Low?.ToString()??"";
            high.Text=limit?.High?.ToString()??"";
            low.Width=high.Width=P(115);
            tools.Controls.AddRange([ViewUi.Caption($"Minimum ({signal.Unit})"),low,
                ViewUi.Caption("Maximum"),high,save]);
        }
        if(allowReveal)
        {
            tools.Controls.Add(ViewUi.Button("signalRaw","Show frame",()=>
            {
                if(samples.SelectedIndex<0) return;
                RevealRequest=points[points.Length-1-samples.SelectedIndex].Signal;
                DialogResult=DialogResult.OK;
            }));
        }
        var close=ViewUi.Button("signalClose","Close",Close);
        tools.Controls.Add(close);
        CancelButton=close;
        ViewUi.StyleTools(tools,style);
        style.StyleButton(save,true);
        root.Controls.Add(tools,0,6);
        if(signal.LimitId!="")
        {
            var hint=ViewUi.Caption((limits.Persistent(signal)?"Saved for this vessel and instrument." :
                "Session only.")+"    Leave both blank to remove limits. Device alerts remain active.");
            hint.ForeColor=style.Muted;
            root.Controls.Add(hint,0,7);
        }
        Controls.Add(root);
        Populate(history,"Dashboard samples while the window was open");
        if(timeline!=null && playback!=null)
        {
            note.Text="Reading up to 60 seconds before the replay cursor…";
            Shown+=async(_,_)=>await LoadHistory(timeline,playback,history[^1]);
        }
    }

    async Task LoadHistory(ReplayTimeline timeline,Playback playback,VesselPoint latest)
    {
        var token=lifetime.Token;
        try
        {
            var result=await Task.Run(()=>VesselHistory.Sample(timeline,playback,latest,token),token);
            if(!token.IsCancellationRequested) Populate(result,"Replay sampled every 250 ms up to the selected frame");
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) { }
        catch(Exception ex)
        {
            if(!token.IsCancellationRequested) {note.ForeColor=style.Error;note.Text="History unavailable. "+ex.Message;}
        }
    }

    void Populate(VesselPoint[] data,string context)
    {
        points=data;
        samples.BeginUpdate();
        samples.Items.Clear();
        foreach(var point in data.Reverse())
        {
            var v=point.Signal;
            string time=v.Utc==default?"Time unknown":v.Utc.ToString("HH:mm:ss.fff");
            samples.Items.Add($" {time}   {v.Display}"+(v.Stale?"   Stale":""));
        }
        samples.SelectedIndex=0;
        samples.EndUpdate();
        note.Text=$"{context}    ·    {points.Length} distinct samples";
    }

    void SelectSample()
    {
        if(samples.SelectedIndex<0) return;
        int index=points.Length-1-samples.SelectedIndex;
        plot.Display(points,index);
        var point=points[index];
        var v=point.Signal;
        var text=new StringBuilder().AppendLine(v.Definition).AppendLine(v.EquipmentId)
            .AppendLine(v.Utc==default?"UTC unknown":v.Utc.ToString("yyyy-MM-dd HH:mm:ss.fff 'UTC'"))
            .AppendLine(v.Display+"  ·  "+v.Validity+(v.Stale?"  ·  Stale":"")+(v.Tentative?"  ·  Unverified":""));
        if(v.RawHex.Length!=0) text.AppendLine("Payload  "+v.RawHex);
        text.AppendLine();
        foreach(var id in v.Frames)
        {
            var f=point.Evidence.FirstOrDefault(x=>x.Sequence==id);
            if(f==null) text.AppendLine($"#{id}  Frame outside retained history");
            else text.AppendLine($"#{id}  {f.Utc:HH:mm:ss.fff}  0x{f.CanId.ToString(f.Extended?"X8":"X3")}  {Convert.ToHexString(f.Data.AsSpan())}");
        }
        if(v.Frames.Count==0) text.AppendLine("Frame details unavailable");
        evidence.Text=text.ToString();
    }

    void SetLimits()
    {
        static double? Number(TextBox field)
        {
            string s=field.Text.Trim();
            if(s.Length==0) return null;
            if((double.TryParse(s,NumberStyles.Float,CultureInfo.CurrentCulture,out var number) ||
                double.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out number)) && double.IsFinite(number)) return number;
            field.Focus();
            throw new ArgumentException("Enter a finite number or leave the limit blank.");
        }
        try
        {
            limits.Set(signal,new(Number(low),Number(high)));
            DialogResult=DialogResult.OK;
        }
        catch(Exception ex) {note.ForeColor=style.Error;note.Text=ex.Message;}
    }

    protected override void Dispose(bool disposing)
    {
        if(disposing && !lifetime.IsCancellationRequested) {lifetime.Cancel();lifetime.Dispose();}
        base.Dispose(disposing);
    }

    sealed class SignalPlot : Control
    {
        readonly ViewStyle style;
        VesselPoint[] points=[];
        int selected;
        internal SignalPlot(ViewStyle style)
        {
            this.style=style;
            BackColor=style.Surface;
            DoubleBuffered=ResizeRedraw=true;
        }

        internal void Display(VesselPoint[] values,int index)
        {
            points=values;
            selected=index;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;
            int P(int n)=>this.Px(n);
            void Label(string s,Rectangle rect,TextFormatFlags align=TextFormatFlags.Left)=>
                TextRenderer.DrawText(g,s,Font,rect,style.Muted,align|TextFormatFlags.VerticalCenter|
                    TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis);
            static bool Valid(MarineValue v)=>v.Validity==FieldValidity.Valid && !v.Stale &&
                v.Value is double n && double.IsFinite(n) && v.Utc!=default;
            var valid=points.Select(p=>p.Signal).Where(Valid).ToArray();
            if(valid.Length==0 || Height<P(70))
            {
                Label("No current numerical samples. Choose a row to inspect the recorded data.",ClientRectangle,TextFormatFlags.HorizontalCenter);
                return;
            }
            double min=valid.Min(v=>v.Value!.Value),max=valid.Max(v=>v.Value!.Value);
            long start=valid.Min(v=>v.Utc.Ticks),end=valid.Max(v=>v.Utc.Ticks);
            int left=P(118),right=Width-P(32),top=P(18),bottom=Height-P(36);
            if(right<=left) return;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using var grid=new Pen(style.Line);
            using var line=new Pen(style.Accent,P(2));
            using var dot=new SolidBrush(style.Accent);
            for(int i=0;i<3;i++)
            {
                int y=top+(bottom-top)*i/2;
                g.DrawLine(grid,left,y,right,y);
                if(min!=max || i==1) Label(valid[0].Format(max-(max-min)*i/2)+" "+valid[0].Unit,
                    new(P(3),y-P(12),left-P(14),P(24)),TextFormatFlags.Right);
            }
            Label(new DateTime(start).ToString("HH:mm:ss.fff"),new(left,bottom+P(5),P(125),P(25)));
            if(start!=end) Label(new DateTime(end).ToString("HH:mm:ss.fff")+" UTC",
                new(right-P(155),bottom+P(5),P(155),P(25)),TextFormatFlags.Right);
            PointF? previous=null;
            for(int i=0;i<points.Length;i++)
            {
                var v=points[i].Signal;
                if(!Valid(v)) {previous=null;continue;}
                float x=left+(right-left)*(start==end?0.5f:(float)((v.Utc.Ticks-start)/(double)(end-start)));
                float y=bottom-(bottom-top)*(min==max?0.5f:(float)((v.Value!.Value-min)/(max-min)));
                PointF p=new(x,y);
                if(previous.HasValue && x>=previous.Value.X && (v.Utc-points[i-1].Signal.Utc).TotalSeconds<=10)
                    g.DrawLine(line,previous.Value,p);
                int r=P(i==selected?5:2);
                g.FillEllipse(dot,x-r,y-r,2*r,2*r);
                if(i==selected) g.DrawEllipse(line,x-r-P(3),y-r-P(3),2*(r+P(3)),2*(r+P(3)));
                previous=p;
            }
        }
    }
}
