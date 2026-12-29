using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Media;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    TimelineWindow? timeline;
    void CloseTimeline()
    {
        timeline?.Close();timeline=null;
    }
    internal void OpenTimeline()
    {
        if(busy||closing)return;
        if(replay==null){Message("Open a recording to use the diagnostic timeline.");return;}
        if(timeline==null||timeline.IsDisposed)
        {
            timeline=new(this,replay);
            AttachInspectionHeader(timeline);
            timeline.Show(this);
        }
        else
        {
            timeline.Show();timeline.WindowState=FormWindowState.Normal;timeline.Activate();
        }
    }

    internal sealed class TimelineWindow : Form
    {
        readonly MarineCentre owner;
        readonly ViewStyle style;
        readonly FleetReplay source;
        readonly CancellationTokenSource life;
        readonly System.Windows.Forms.Timer tick=new(){Interval=85};
        readonly TimelineCanvas graph;
        readonly Label stamp=Line("timelineTime"),readout=Line("timelineHover"),delta=Line("timelineDifference");
        readonly Label caption=Line("timelineFrameStamp"),details=Line("timelineSummary");
        readonly ListBox events=new(){Name="timelineEvents",Dock=DockStyle.Fill,IntegralHeight=false,
            AccessibleName="Events and bookmarks. Double-click or press Enter to seek.",HorizontalScrollbar=true,BorderStyle=BorderStyle.None,Margin=Padding.Empty};
        readonly ComboBox rate=ViewUi.Choice("timelineSpeed",72,"0.25×","0.5×","1×","2×","5×");
        readonly PictureBox image=new(){Name="timelineFrame",Dock=DockStyle.Fill,Margin=Padding.Empty,
            AccessibleName="Camera at replay cursor",SizeMode=PictureBoxSizeMode.Zoom};
        readonly Button toggle,select,bookmark,listen,earlier,later,clear,inspect;
        readonly FlowLayoutPanel commands,tools;
        readonly ToolTip tip=new();
        DateTime current,painted;
        bool reading,loadingSound;
        string overview="";
        SoundPlayer? speaker;
        MemoryStream? sound;
        RecordingEntry? Entry=>owner.library.Entries.FirstOrDefault(e=>e.Key==owner.openedRecord);
        bool Ready=>!IsDisposed&&!owner.busy&&!owner.closing&&owner.replay!=null;
        int P(int n)=>this.Px(n);
        internal TimelineWindow(MarineCentre owner,FleetReplay source)
        {
            this.owner=owner;this.source=source;
            life=CancellationTokenSource.CreateLinkedTokenSource(owner.lifetime.Token);
            style=owner.style;
            Name="diagnosticTimeline";Text="Diagnostic timeline   ·   "+(Entry?.Title??owner.mode);
            Font=owner.Font;AutoScaleMode=AutoScaleMode.Dpi;BackColor=style.Background;ForeColor=style.Ink;
            StartPosition=FormStartPosition.CenterParent;
            var bounds=Screen.FromControl(owner).WorkingArea;
            ClientSize=new(Math.Min(P(1180),bounds.Width-48),Math.Min(P(705),bounds.Height-92));
            MinimumSize=new(Math.Min(P(850),bounds.Width-34),Math.Min(P(540),bounds.Height-60));
            var body=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new(P(12)),ColumnCount=2,RowCount=5};
            body.ColumnStyles.Add(new(SizeType.Percent,69));body.ColumnStyles.Add(new(SizeType.Percent,31));
            body.RowStyles.Add(new(SizeType.AutoSize));body.RowStyles.Add(new(SizeType.AutoSize));
            body.RowStyles.Add(new(SizeType.Percent,100));body.RowStyles.Add(new(SizeType.Absolute,P(28)));body.RowStyles.Add(new(SizeType.Absolute,P(25)));
            void Across(Control control,int y){body.Controls.Add(control,0,y);body.SetColumnSpan(control,2);}
            Button Action(string name,string label,Action click,string hint)
            {
                var b=ViewUi.Button("timeline"+name,label,()=>{if(Ready)click();});
                tip.SetToolTip(b,hint);style.StyleButton(b);return b;
            }
            commands=ViewUi.Tools("timelineCommands");
            toggle=Action("Play","Play",()=>{Mute();owner.TogglePlayback();Reflect();},"Play or pause the main recording");
            style.StyleButton(toggle,true);
            rate.Width=P(83);rate.SelectedIndex=owner.playbackRate.SelectedIndex;rate.AccessibleName="Playback speed";
            rate.SelectedIndexChanged+=(_,_)=>{if(Ready)owner.playbackRate.SelectedIndex=rate.SelectedIndex;};
            rate.ForeColor=style.Ink;rate.BackColor=style.Surface;
            stamp.AutoSize=true;stamp.Anchor=AnchorStyles.Left;stamp.Dock=DockStyle.None;stamp.ForeColor=style.Accent;
            commands.Controls.AddRange([toggle,
                Action("Back","−100 ms",()=>Step(-100),"Step back and pause"),
                Action("Forward","+100 ms",()=>Step(100),"Step forward and pause"),
                rate,stamp]);
            Across(commands,0);
            tools=ViewUi.Tools("timelineTools");
            select=Action("Signals","Signals…",Choose,"Plot up to four readings from this recording");
            inspect=Action("Inspect","Inspect packet",()=>Packet(owner.run.Now,null),"Select the most recent packet at or before this cursor in Traffic");
            bookmark=Action("Bookmark","Bookmark…",Note,"Save a local note for a single recording");
            clear=Action("Clear","Clear",()=>{graph!.A=graph.B=null;Difference();},"Clear A and B measurement cursors");
            delta.AutoSize=true;delta.Anchor=AnchorStyles.Left;delta.Dock=DockStyle.None;delta.ForeColor=style.Accent;
            graph=new(style){Enabled=false};
            tools.Controls.AddRange([select,inspect,bookmark,
                Action("A","Set A",()=>{graph.A=owner.run.Now;Difference();},"Mark the reference time"),
                Action("B","Set B",()=>{graph.B=owner.run.Now;Difference();},"Mark the response time"),clear,delta]);
            Across(tools,1);
            graph.Seek+=time=>{if(Ready)owner.SeekTo(time);};
            graph.Inspect+=Packet;
            graph.Hover+=s=>readout.Text=s==""?overview:s;
            body.Controls.Add(graph,0,2);
            var side=new TableLayoutPanel{Dock=DockStyle.Fill,Margin=new(P(10),0,0,0),ColumnCount=1,RowCount=5};
            side.ColumnStyles.Add(new(SizeType.Percent,100));
            bool camera=(owner.playbackMask&1)!=0,audio=(owner.playbackMask&2)!=0;
            side.RowStyles.Add(new(SizeType.Percent,camera?55:0));
            side.RowStyles.Add(new(SizeType.Absolute,camera?P(28):0));
            side.RowStyles.Add(new(SizeType.AutoSize));
            side.RowStyles.Add(new(SizeType.Absolute,P(28)));
            side.RowStyles.Add(new(SizeType.Percent,camera?45:100));
            image.BackColor=Color.FromArgb(16,35,49);
            image.Visible=caption.Visible=camera;
            caption.ForeColor=style.Muted;
            side.Controls.Add(image,0,0);side.Controls.Add(caption,0,1);
            var listeners=ViewUi.Tools("timelineEventsActions");
            listen=Action("Listen","Listen 2 s",()=>_=Listen(),"Play up to two seconds of recorded audio from the paused cursor");
            listen.Visible=audio;
            earlier=Action("Previous","Previous",()=>Jump(-1),"Jump to the previous event or bookmark");
            later=Action("Next","Next",()=>Jump(1),"Jump to the next event or bookmark");
            listeners.Controls.AddRange([earlier,later,listen]);
            side.Controls.Add(listeners,0,2);
            var title=Line("timelineIndex");title.Text="Events · Double-click to seek";
            side.Controls.Add(title,0,3);
            events.BackColor=style.Surface;events.ForeColor=style.Ink;
            events.DoubleClick+=(_,_)=>Jump(0);
            events.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Enter){Jump(0);e.SuppressKeyPress=true;}};
            side.Controls.Add(events,0,4);body.Controls.Add(side,1,2);
            readout.Text="Preparing signal history…";
            details.ForeColor=style.Muted;
            details.Text="Click to seek. Right-click a signal sample to inspect its packet. Select the chart and use ← or → for 100 ms steps.";
            Across(readout,3);Across(details,4);
            Controls.Add(body);
            select.Enabled=clear.Enabled=earlier.Enabled=later.Enabled=listen.Enabled=false;
            tick.Tick+=(_,_)=>Reflect();
            Shown+=(_,_)=>{Reflect();tick.Start();_=IndexAsync(owner.run.ForReplay(),owner.recordingMedia,life.Token);};
            VisibleChanged+=(_,_)=>{if(!Visible)Mute();};
        }

        async Task IndexAsync(MarineRun scan,IMediaSource? media,CancellationToken cancel)
        {
            try
            {
                var data=await Task.Run(()=>DiagnosticTimeline.Read(source.Fork(),scan,media,cancel),cancel);
                if(cancel.IsCancellationRequested||IsDisposed)return;
                graph.Data=data;
                var focused=owner.busy?null:(owner.Selected?.Model as MarineValue)?.Id;
                graph.Tracks=data.Tracks.Values.Where(v=>v.Points.Count>0)
                    .OrderByDescending(t=>t.Signal.Id==focused)
                    .ThenByDescending(t=>t.Points.Count>1&&t.Points.Any(p=>p.Value!=t.Points[0].Value))
                    .ThenByDescending(t=>t.Points.Count).Take(3).ToArray();
                string unit=source.Count>DiagnosticTimeline.MaxSamples?"sampled overview":"overview";
                string signals=data.Tracks.Count==1?"1 numeric signal":$"{data.Tracks.Count:N0} numeric signals";
                overview=$"{source.Start:yyyy-MM-dd}   ·   {source.Count:N0} rows   ·   {signals}   ·   {unit}"+
                    (data.Limited?"   ·   Signal or event limit reached":"")+
                    (owner.playbackMask==0?"   ·   No synchronized media":"");
                readout.Text=overview;
                if(data.AudioError!=null){details.Text=data.AudioError;details.ForeColor=style.Error;}
                RefreshEvents();
                current=default;
                Reflect();
            }
            catch(Exception e)
            {
                if(cancel.IsCancellationRequested||IsDisposed)return;
                readout.ForeColor=style.Error;readout.Text="Cannot build timeline · "+e.GetBaseException().Message;
            }
        }

        void RefreshEvents()
        {
            if(graph.Data==null)return;
            var notes=Entry?.Notes??[];
            graph.Markers=graph.Data.Events.Concat(notes.Select(n=>new TimelineEvent(n.Utc,"Bookmark · "+n.Text)))
                .OrderBy(e=>e.Utc).ToArray();
            events.BeginUpdate();
            events.Items.Clear();
            if(graph.Markers.Length==0)
                events.Items.Add(Entry==null?"No events in this overview.":"No events yet. Add a bookmark to flag a time.");
            else events.Items.AddRange(graph.Markers);
            events.EndUpdate();
            events.Enabled=graph.Markers.Length!=0;
            graph.Invalidate();
        }

        void Choose()
        {
            if(graph.Data==null)return;
            if(owner.playing)owner.TogglePlayback();
            var options=graph.Data.Tracks.Values.Where(x=>x.Points.Count!=0).OrderBy(x=>x.Signal.Label).ThenBy(x=>x.Signal.Network).ToArray();
            using var editor=new MarineEditor(style,"Timeline signals","Select up to four signals. Each plot has its own vertical scale. Times always share the bus cursor.","Show signals");
            string[] names=["Off",..options.Select(x=>x.ToString())];
            var choices=Enumerable.Range(0,4).Select(i=>editor.Choose($"Plot {i+1}",names,Array.IndexOf(options,graph.Tracks.ElementAtOrDefault(i))+1)).ToArray();
            TimelineTrack[] chosen=[];
            if(!editor.Edit(this,()=>{
                chosen=choices.Where(c=>c.SelectedIndex>0).Select(c=>options[c.SelectedIndex-1]).ToArray();
                if(chosen.Length==0)throw new ArgumentException("Choose at least one signal.");
                if(chosen.Distinct().Count()!=chosen.Length)throw new ArgumentException("Choose each signal once.");
            }))return;
            graph.Tracks=chosen;current=default;Reflect();
        }

        void Step(int ms)
        {
            var ticks=Math.Clamp(owner.run.Now.Ticks+ms*TimeSpan.TicksPerMillisecond,source.Start.Ticks,source.End.Ticks);
            owner.SeekTo(new(ticks,DateTimeKind.Utc));
        }

        void Jump(int direction)
        {
            if(!Ready)return;
            var now=owner.run.Now;
            var mark=direction switch
            {
                <0=>graph.Markers.LastOrDefault(x=>x.Utc<now),
                >0=>graph.Markers.FirstOrDefault(x=>x.Utc>now),
                _=>events.SelectedItem as TimelineEvent
            };
            if(mark==null)return;
            events.SelectedItem=mark;
            owner.SeekTo(mark.Utc);
        }

        void Difference()
        {
            double Seconds(DateTime t)=>(t-source.Start).TotalSeconds;
            string label=graph.A is {} a?$"A {Seconds(a):0.000} s":"";
            if(graph.B is {} b)label+=$"   B {Seconds(b):0.000} s";
            if(graph.A is {} start&&graph.B is {} end)label+=$"   Δ {(end-start).TotalMilliseconds:+0.##;-0.##;0} ms";
            delta.Text=label.Trim();
            clear.Enabled=graph.A!=null||graph.B!=null;graph.Invalidate();
        }

        void Packet(DateTime time,string? id)
        {
            if(!Ready)return;
            if(owner.playing)owner.TogglePlayback();
            void ShowTraffic()
            {
                if(IsDisposed||owner.closing)return;
                string? key=id;
                if(key==null&&owner.run.Traffic.FirstOrDefault() is {} w)key=w.Packet.Network+"#"+w.Packet.Sequence;
                owner.Navigate(7);
                if(key==null||!owner.FocusItem(key))owner.Message("Packet unavailable in the retained traffic window.",true);
                Hide();owner.Activate();
            }
            if(time==owner.run.Now)ShowTraffic();else owner.SeekTo(time,ShowTraffic);
        }

        void Note()
        {
            if(Entry is not {} entry)return;
            if(owner.playing)owner.TogglePlayback();
            var utc=owner.run.Now;
            using var editor=new MarineEditor(style,"Bookmark this time",$"{utc:yyyy-MM-dd HH:mm:ss.fff} UTC · Saved in local recording history.","Add bookmark");
            var text=editor.Line("Note");text.MaxLength=512;
            if(!editor.Edit(this,()=>{
                if(string.IsNullOrWhiteSpace(text.Text))throw new ArgumentException("Enter a note.");
                owner.library.Update(entry.Key,note:new(utc,text.Text.Trim()));
            }))return;
            RefreshEvents();
            if(owner.browser is {IsDisposed:false})owner.browser.Reload(entry.Key);
            if(owner.library.Error is {} error){details.Text=error;details.ForeColor=style.Error;}
        }

        void Reflect()
        {
            if(IsDisposed||!Visible)return;
            commands.Enabled=tools.Enabled=graph.Enabled=Ready;
            if(!Ready){Mute();return;}
            var time=owner.run.Now;
            if(owner.playing||time!=current)Mute();
            var data=graph.Data;
            select.Enabled=data?.Tracks.Values.Any(t=>t.Points.Count>0)==true;
            bookmark.Enabled=Entry!=null&&data!=null;
            inspect.Enabled=owner.run.Traffic.Any();
            earlier.Enabled=graph.Markers.Length!=0&&graph.Markers[0].Utc<time;
            later.Enabled=graph.Markers.Length!=0&&graph.Markers[^1].Utc>time;
            toggle.Text=toggle.AccessibleName=owner.playing?"Pause":owner.replay!.AtEnd?"Replay":"Play";
            if(rate.SelectedIndex!=owner.playbackRate.SelectedIndex)rate.SelectedIndex=owner.playbackRate.SelectedIndex;
            listen.Enabled=!owner.playing&&!loadingSound&&owner.recordingMedia!=null;
            if(time!=current)
            {
                current=time;graph.CursorTime=time;
                stamp.Text=$"{time:HH:mm:ss.fff} UTC    ·    {(time-source.Start).TotalSeconds:0.000} / {(source.End-source.Start).TotalSeconds:0.###} s";
                var values=graph.Tracks.Select(t=>t.Signal.Id).ToHashSet();
                graph.Readings=owner.run.Signals.Where(v=>values.Contains(v.Id)).GroupBy(v=>v.Id).ToDictionary(g=>g.Key,g=>{
                    var v=g.Last();
                    return v.Stale?"Stale":v.Tentative?"Unverified":v.Validity!=FieldValidity.Valid?"Unavailable":v.Display;
                });
                graph.Invalidate();
            }
            if(!reading&&time!=painted&&image.Visible&&owner.recordingMedia is {} media)_=Frame(media,time);
        }

        async Task Frame(IMediaSource media,DateTime target)
        {
            reading=true;
            Bitmap? bitmap=null;
            try
            {
                var sample=await Task.Run(()=>{
                    var frame=MediaReview.Current(media,MediaKind.Video,target,false);
                    if(frame!=null)bitmap=MediaReview.Decode(frame);
                    return frame;
                });
                if(!Ready||target!=owner.run.Now||media!=owner.recordingMedia)return;
                var previous=image.Image;image.Image=bitmap;bitmap=null;previous?.Dispose();
                caption.Text=sample==null?"No camera frame at this time":
                    $"Camera   ·   {(sample.Utc-target).TotalMilliseconds:+0;-0;0} ms"+(sample.Discontinuity?"   ·   Gap before frame":"");
                painted=target;
            }
            catch(Exception)
            {
                if(!IsDisposed){image.Image?.Dispose();image.Image=null;caption.Text="Camera frame unavailable";painted=target;}
            }
            finally{bitmap?.Dispose();reading=false;}
        }

        async Task Listen()
        {
            if(owner.playing||loadingSound||owner.recordingMedia is not {} media)return;
            var target=owner.run.Now;
            loadingSound=true;Mute();
            try
            {
                var clip=await Task.Run(()=>MediaReview.Clip(media,target));
                if(!Ready||owner.playing||owner.run.Now!=target||media!=owner.recordingMedia)return;
                sound=new MemoryStream(clip,false);speaker=new SoundPlayer(sound);speaker.Play();
            }
            catch(Exception e)
            {
                if(!IsDisposed){details.Text="Cannot play clip · "+e.GetBaseException().Message;details.ForeColor=style.Error;}
            }
            finally{loadingSound=false;}
        }
        void Mute()
        {
            if(speaker==null)return;
            speaker.Stop();speaker.Dispose();speaker=null;sound?.Dispose();sound=null;
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing&&!IsDisposed)
            {
                tick.Dispose();life.Cancel();life.Dispose();Mute();tip.Dispose();
                image.Image?.Dispose();image.Image=null;
            }
            base.Dispose(disposing);
        }
    }
}
