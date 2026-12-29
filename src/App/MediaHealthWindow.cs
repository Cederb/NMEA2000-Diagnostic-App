using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    MediaHealthWindow? healthWindow;
    internal void OpenMediaHealth()
    {
        if(closing||MediaSource is not {} source)return;
        if(healthWindow==null||healthWindow.IsDisposed||healthWindow.Source!=source)
        {
            healthWindow?.Close();
            healthWindow=new(this,source);
            healthWindow.Show(this);
        }
        else
        {
            healthWindow.WindowState=FormWindowState.Normal;
            healthWindow.Activate();
        }
    }

    sealed class MediaHealthWindow : Form
    {
        readonly MarineCentre owner;
        readonly ViewStyle palette;
        readonly System.Windows.Forms.Timer tick=new(){Interval=300};
        readonly CancellationTokenSource life=new();
        readonly Label heading,camera,microphone,alerts,stamp;
        readonly Bands bars;
        readonly Font bold;
        readonly TableLayoutPanel body;
        bool reading;
        DateTime previous;
        int P(int n)=>this.Px(n);
        internal IMediaSource Source {get;}

        internal MediaHealthWindow(MarineCentre owner,IMediaSource source)
        {
            this.owner=owner;Source=source;palette=owner.style;
            Name="mediaHealthWindow";Text="Media health and spectrum";
            StartPosition=FormStartPosition.CenterParent;AutoScaleMode=AutoScaleMode.Dpi;
            Font=owner.Font;bold=new Font(Font.FontFamily,11,FontStyle.Bold);
            BackColor=palette.Background;ForeColor=palette.Ink;
            var bounds=Screen.FromControl(owner).WorkingArea;
            bool hasAudio=(owner.MediaMask&2)!=0;
            ClientSize=new(Math.Min(P(650),bounds.Width-56),Math.Min(P(hasAudio?568:360),bounds.Height-94));
            MinimumSize=new(Math.Min(P(490),bounds.Width-40),Math.Min(P(hasAudio?450:310),bounds.Height-62));
            body=new TableLayoutPanel
            {
                Dock=DockStyle.Fill,Padding=new Padding(P(16),P(12),P(16),P(12)),
                ColumnCount=1,RowCount=10,AutoScroll=true
            };
            body.ColumnStyles.Add(new(SizeType.Percent,100));
            for(int i=0;i<10;i++)body.RowStyles.Add(i==7?new(SizeType.Percent,100):new(SizeType.AutoSize));
            Label Add(int row,string name,string text,bool title=false)
            {
                var line=new Label{Name=name,Text=text,UseMnemonic=false,AutoSize=true,
                    Margin=new Padding(0,title&&row>0?P(10):P(2),0,P(3)),
                    Anchor=AnchorStyles.Left,Font=title?bold:Font,ForeColor=title?palette.Accent:palette.Ink};
                body.Controls.Add(line,0,row);
                return line;
            }
            heading=Add(0,"mediaHealthTiming","Checking timing…",true);
            stamp=Add(1,"mediaHealthTime","");stamp.ForeColor=palette.Muted;
            alerts=Add(2,"mediaHealthWarnings","");alerts.ForeColor=palette.Warn;
            Add(3,"mediaCameraTitle","Camera",true);
            camera=Add(4,"mediaHealthCamera","Checking frames…");
            Add(5,"mediaAudioTitle","Microphone",true);
            microphone=Add(6,"mediaHealthMic","Checking audio…");
            bars=new Bands(palette){Name="mediaSpectrum",Dock=DockStyle.Fill,MinimumSize=new(0,P(136)),
                Margin=new Padding(0,P(7),0,P(7))};
            body.Controls.Add(bars,0,7);
            var legend=Add(8,"mediaHealthLegend",(hasAudio?"Levels use dBFS. The spectrum shows the last complete 100 ms. ":"")+
                "Timing describes host sample spacing. Device latency requires a reference test.");
            legend.ForeColor=palette.Muted;
            var done=ViewUi.Button("mediaHealthDone","Close",Close);
            done.Anchor=AnchorStyles.Right;done.Margin=new Padding(0,P(5),0,0);
            palette.StyleButton(done);body.Controls.Add(done,0,9);CancelButton=done;
            body.SizeChanged+=(_,_)=>{
                int width=Math.Max(P(240),body.Width-body.Padding.Horizontal-SystemInformation.VerticalScrollBarWidth);
                foreach(var line in body.Controls.OfType<Label>())line.MaximumSize=new(width,0);
            };
            Controls.Add(body);
            tick.Tick+=(_,_)=>RefreshReadings();
            Shown+=(_,_)=>{tick.Start();RefreshReadings();};
            FormClosed+=(_,_)=>{if(owner.healthWindow==this)owner.healthWindow=null;};
        }

        DateTime CursorUtc()
        {
            if(owner.feed!=null)return DateTime.UtcNow;
            if(!owner.playing||owner.replay==null)return owner.run.Now;
            var elapsed=owner.pace.Elapsed*playbackRates[owner.playbackRate.SelectedIndex];
            return elapsed>=owner.replay.End-owner.anchor?owner.replay.End:owner.anchor+elapsed;
        }

        async void RefreshReadings()
        {
            if(IsDisposed||Disposing)return;
            if(owner.closing||owner.MediaSource!=Source){Close();return;}
            if(reading||owner.busy)return;
            var time=CursorUtc();
            if(time==previous)return;
            bool live=owner.feed!=null;
            int mask=owner.MediaMask;
            var token=life.Token;
            var access=new MediaAccess("",Source,live,DateTime.MinValue,(mask&1)!=0,(mask&2)!=0,null,
                ()=>!token.IsCancellationRequested,owner.feed?.VideoDelayMs??owner.recordingMedia?.VideoDelayMs??0,
                owner.feed?.AudioDelayMs??owner.recordingMedia?.AudioDelayMs??0);
            reading=true;
            try
            {
                var data=await Task.Run(()=>MediaHealth.Analyze(access,time,token),token);
                if(token.IsCancellationRequested||owner.MediaSource!=Source||owner.closing||owner.busy)return;
                previous=time;
                var recording=owner.mediaWriter?.Progress;
                string state=live?(recording!=null?"Recording":"Live"):"Replay";
                string warning=recording?.Fault!=null?"Media write failed":
                    recording is {Dropped:>0} or {Gaps:>0}?$"Recording · {recording.Dropped} dropped · {recording.Gaps} gaps":
                    owner.feed?.Error.Length>0?"Device stopped":owner.recordingMedia?.Incomplete==true?"Incomplete recording":"";
                Render(data,state,warning);
            }
            catch(Exception)
            {
                if(token.IsCancellationRequested||owner.MediaSource!=Source)return;
                heading.Text="Health unavailable";
                alerts.Text="Unable to inspect this media. Check the recording and device status.";
                stamp.Text=camera.Text=microphone.Text="";
                bars.ShowValues(null);
            }
            finally{reading=false;}
        }

        void Render(MediaHealthSnapshot snapshot,string state,string warning)
        {
            static string Ms(double? x)=>x==null?"—":$"{x:0.#} ms";
            static string Db(double? x)=>x==null?"—":x<=-120?"≤−120":$"{x:0.#}";
            body.SuspendLayout();
            heading.Text=$"{state}   ·   Timing {snapshot.Timing}";
            heading.ForeColor=snapshot.Timing=="steady"?palette.Accent:palette.Warn;
            stamp.Text=$"{snapshot.CursorUtc:yyyy-MM-dd HH:mm:ss.fff} UTC    ·    Last 1.5 s    ·    Host time";
            alerts.Text=string.Join("    /    ",snapshot.Warnings.Prepend(warning).Where(s=>s.Length>0));
            alerts.Visible=alerts.Text.Length!=0;
            camera.Text=snapshot.Video switch
            {
                null=>"Camera off",
                {State:"waiting"}=>"Waiting for frames",
                {State:"stalled"} v=>$"Last frame {Ms(v.AgeMs)} ago",
                var v=>$"{(v.Fps==null?"Measuring":$"{v.Fps:0.#} fps")}   ·   Mean {Ms(v.MeanIntervalMs)}   ·   Longest {Ms(v.LongestIntervalMs)}   ·   {v.Gaps} gaps\n"+
                    $"Frame age {Ms(v.AgeMs)}   ·   Delay correction {v.CorrectedDelayMs} ms"
            };
            microphone.Text=snapshot.Audio switch
            {
                null=>"Microphone off",
                {State:"waiting"}=>"Waiting for a complete audio block",
                {State:"stalled"} a=>$"Last audio ended {Ms(a.AgeMs)} ago",
                var a=>$"RMS {Db(a.RmsDbfs)}   ·   Peak {Db(a.PeakDbfs)}   ·   Estimated floor {Db(a.NoiseFloorDbfs)} dBFS\n"+
                    $"{(a.DominantHz==null?"No clear peak":$"Peak {a.DominantHz:N0} Hz")}   ·   {a.ClippedSamples:N0} clipped samples   ·   {a.Gaps} gaps   ·   {a.CorrectedDelayMs} ms correction"
            };
            bars.Visible=snapshot.Audio!=null;
            bars.ShowValues(snapshot.Audio);
            body.ResumeLayout();
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing&&!IsDisposed){tick.Dispose();life.Cancel();life.Dispose();bold.Dispose();}
            base.Dispose(disposing);
        }

        sealed class Bands : Control
        {
            readonly ViewStyle palette;
            int[] values=[];
            public Bands(ViewStyle style)
            {
                palette=style;DoubleBuffered=true;ResizeRedraw=true;
                BackColor=style.Surface;ForeColor=style.Ink;
                AccessibleName="Microphone frequency spectrum from zero to eight kilohertz";
            }
            internal void ShowValues(MicrophoneHealth? sample)
            {
                values=sample?.SpectrumDbfs??[];
                AccessibleDescription=sample?.DominantHz is {} hz?$"Strongest frequency {hz:N0} Hz":"No clear peak";
                Invalidate();
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                int pad=this.Px(7),height=Font.Height;
                int left=TextRenderer.MeasureText("−96",Font).Width+pad,right=ClientSize.Width-3*pad;
                int top=pad+height/2,bottom=ClientSize.Height-height-2*pad;
                if(right<=left||bottom<=top)return;
                var g=e.Graphics;
                using var guide=new Pen(palette.Line);
                using var fill=new SolidBrush(palette.Accent);
                int Y(int db)=>top+Math.Clamp(-db,0,96)*(bottom-top)/96;
                void TextAt(int x,int y,string text)
                {
                    var w=TextRenderer.MeasureText(text,Font).Width;
                    TextRenderer.DrawText(g,text,Font,new Point(x-w/2,y-height/2),palette.Muted);
                }
                for(int db=0;db>=-96;db-=24)
                {
                    int y=Y(db);g.DrawLine(guide,left,y,right,y);
                    TextAt(left/2,y,db.ToString());
                }
                for(int khz=0;khz<=8;khz+=2)
                {
                    int x=left+(right-left)*khz/8;
                    TextAt(x,bottom+height/2+pad,khz==8?"8 kHz":khz.ToString());
                }
                if(values.Length==0){TextAt((left+right)/2,(top+bottom)/2,"No current audio");return;}
                for(int i=0;i<values.Length;i++)
                {
                    int x=left+(right-left)*i/values.Length;
                    int width=left+(right-left)*(i+1)/values.Length-x-1;
                    int y=Y(values[i]);
                    if(y<bottom)g.FillRectangle(fill,x,y,Math.Max(width,1),bottom-y);
                }
            }
        }
    }
}
