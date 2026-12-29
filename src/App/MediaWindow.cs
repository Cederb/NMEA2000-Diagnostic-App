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
    internal sealed class MediaWindow : Form
    {
        readonly MarineCentre owner;
        readonly ViewStyle style;
        readonly CancellationTokenSource life=new();
        readonly System.Windows.Forms.Timer tick=new(){Interval=40};
        readonly ToolTip tips=new();
        readonly ComboBox video=ViewUi.Choice("mediaCamera",150,"Off"),audio=ViewUi.Choice("mediaMic",150,"Off");
        readonly NumericUpDown videoDelay=new(){Maximum=5000,Name="mediaCameraDelay",AccessibleName="Camera delay in milliseconds"};
        readonly NumericUpDown audioDelay=new(){Maximum=5000,Name="mediaMicDelay",AccessibleName="Microphone delay in milliseconds"};
        readonly PictureBox image=new(){Name="mediaFrame",Dock=DockStyle.Fill,SizeMode=PictureBoxSizeMode.Zoom,Margin=Padding.Empty};
        readonly Label empty=Line("mediaPlaceholder"),clock=Line("mediaClock"),level=Line("mediaLevel"),stamp=Line("mediaTime");
        readonly Panel wave=new(){Name="mediaWave",Dock=DockStyle.Fill,Margin=Padding.Empty,AccessibleName="Microphone waveform"};
        readonly CheckBox include=new(){Name="mediaInclude",AutoSize=true};
        readonly Label note=new(){Name="mediaHint",AutoSize=true,UseMnemonic=false};
        readonly FlowLayoutPanel setup=ViewUi.Tools("mediaSetup"),actions=ViewUi.Tools("mediaActions"),review=ViewUi.Tools("mediaReview");
        readonly TableLayoutPanel devices=new(){AutoSize=true,Dock=DockStyle.Top,Margin=Padding.Empty,ColumnCount=4,RowCount=2};
        readonly Button browse,list,start,stop,attach,play,listen,settings,health,reviewHealth,calibrate;
        readonly MediaProfiles profiles;
        MediaProfile picture=new(),soundSettings=new();
        string? helper,custom;
        string hint="";
        bool loading,reading;
        byte[]? waveform;
        long lastFrame=-1;
        DateTime previous;
        IMediaSource? current;
        SoundPlayer? speaker;
        MemoryStream? sound;
        int P(int n)=>this.Px(n);

        internal MediaWindow(MarineCentre owner,MediaProfiles? deviceProfiles=null)
        {
            this.owner=owner;style=owner.style;
            profiles=deviceProfiles??MediaProfiles.Local();
            Name="mediaWindow";Text="Camera & microphone  ·  Marine diagnostics";
            StartPosition=FormStartPosition.CenterParent;AutoScaleMode=AutoScaleMode.Dpi;
            Font=new Font("Segoe UI",9.5f);BackColor=style.Background;ForeColor=style.Ink;
            var bounds=Screen.FromControl(owner).WorkingArea;
            ClientSize=new(Math.Min(P(708),bounds.Width-60),Math.Min(P(692),bounds.Height-88));
            MinimumSize=new(Math.Min(P(570),bounds.Width-38),Math.Min(P(500),bounds.Height-48));
            int pad=P(16);
            var layout=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new(pad,P(10),pad,P(10)),ColumnCount=1,RowCount=10};
            layout.ColumnStyles.Add(new(SizeType.Percent,100));
            foreach(var size in new[]{34,0,0,0,-1,25,48,25,0,0})
                layout.RowStyles.Add(size==0?new(SizeType.AutoSize):size<0?new(SizeType.Percent,100):new(SizeType.Absolute,P(size)));
            clock.Font=new Font(Font.FontFamily,11,FontStyle.Bold);
            clock.ForeColor=style.Accent;
            list=ViewUi.Button("mediaList","Find devices",()=>_=ListDevices());
            settings=ViewUi.Button("mediaSettings","Settings…",Settings);
            browse=ViewUi.Button("mediaBrowse","Change FFmpeg…",Browse);
            var license=ViewUi.Button("mediaLicense","FFmpeg "+FFmpegBundle.Version+" · License && source…",()=>FFmpegNotice.ShowFor(this,style));
            setup.Controls.AddRange([list,settings,browse,license]);
            tips.SetToolTip(settings,"Choose a device to edit picture size, frame rate, quality, microphone gain and saved delays.");
            tips.SetToolTip(browse,"Optionally select a replacement ffmpeg.exe with DirectShow support.");
            devices.ColumnStyles.Add(new(SizeType.AutoSize));
            devices.ColumnStyles.Add(new(SizeType.Percent,100));
            devices.ColumnStyles.Add(new(SizeType.AutoSize));
            devices.ColumnStyles.Add(new(SizeType.AutoSize));
            void Device(string label,int row,ComboBox combo,NumericUpDown delay)
            {
                Label Caption(string text)=>new(){Text=text,AutoSize=true,Anchor=AnchorStyles.Left,Margin=new(0,0,P(8),0)};
                combo.SelectedIndex=0;combo.AccessibleName=label;combo.Dock=DockStyle.Fill;
                combo.BackColor=style.Surface;combo.ForeColor=style.Ink;combo.DropDownWidth=P(400);
                delay.Width=P(70);delay.BackColor=style.Surface;delay.ForeColor=style.Ink;
                delay.Increment=10;delay.Anchor=AnchorStyles.Right;
                tips.SetToolTip(delay,"Subtract a measured device delay from each timestamp. Leave at zero if unknown.");
                devices.Controls.Add(Caption(label),0,row);
                devices.Controls.Add(combo,1,row);devices.Controls.Add(Caption("Delay (ms)"),2,row);
                devices.Controls.Add(delay,3,row);
            }
            Device("Camera",0,video,videoDelay);Device("Microphone",1,audio,audioDelay);
            video.SelectedIndexChanged+=(_,_)=>LoadProfile(video);
            audio.SelectedIndexChanged+=(_,_)=>LoadProfile(audio);
            start=ViewUi.Button("mediaStart","Start preview",Start);
            stop=ViewUi.Button("mediaStop","Stop media",()=>_=owner.StopMediaAsync());
            attach=ViewUi.Button("mediaAttach","",IncludeMedia);
            include.Margin=new(P(5),P(6),0,0);
            health=ViewUi.Button("mediaHealthLive","Health && spectrum…",owner.OpenMediaHealth);
            actions.Controls.AddRange([start,include,stop,attach,health]);
            var before=ViewUi.Button("mediaBefore","−100 ms",()=>Step(-100));
            var after=ViewUi.Button("mediaAfter","+100 ms",()=>Step(100));
            play=ViewUi.Button("mediaPlay","Play",()=>{if(!owner.busy)owner.TogglePlayback();});
            listen=ViewUi.Button("mediaListen","Listen 2 s",()=>_=Listen());
            reviewHealth=ViewUi.Button("mediaHealthReplay","Health && spectrum…",owner.OpenMediaHealth);
            calibrate=ViewUi.Button("mediaCalibrate","Measure delays…",Calibrate);
            tips.SetToolTip(calibrate,"Pause on a known reference packet to measure camera and microphone delays.");
            review.Controls.AddRange([before,play,after,listen,reviewHealth,calibrate]);
            tips.SetToolTip(listen,"Play up to two seconds from the paused cursor, stopping at any gap.");
            foreach(var bar in new[]{setup,actions,review})ViewUi.StyleTools(bar,style);
            style.StyleButton(list,true);style.StyleButton(start,true);style.StyleButton(play,true);
            stop.ForeColor=stop.FlatAppearance.BorderColor=style.Error;
            image.BackColor=Color.FromArgb(21,38,51);
            empty.TextAlign=ContentAlignment.MiddleCenter;empty.BackColor=image.BackColor;empty.ForeColor=Color.White;
            image.Controls.Add(empty);
            wave.BackColor=style.Surface;wave.Paint+=Wave;
            stamp.ForeColor=note.ForeColor=style.Muted;
            layout.Controls.Add(clock,0,0);layout.Controls.Add(setup,0,1);layout.Controls.Add(devices,0,2);
            layout.Controls.Add(actions,0,3);layout.Controls.Add(image,0,4);layout.Controls.Add(stamp,0,5);
            layout.Controls.Add(wave,0,6);layout.Controls.Add(level,0,7);layout.Controls.Add(review,0,8);
            layout.Controls.Add(note,0,9);
            layout.SizeChanged+=(_,_)=>note.MaximumSize=new(Math.Max(P(240),layout.Width-pad*2-P(12)),P(60));
            Controls.Add(layout);
            tick.Tick+=(_,_)=>RefreshPreview();
            Shown+=(_,_)=>{RefreshPreview();tick.Start();};
            FormClosed+=(_,_)=>{tick.Stop();life.Cancel();ClearPreview();};
        }

        void Browse()
        {
            if(custom!=null)
            {
                custom=helper=null;ResetDevices();hint="Bundled FFmpeg restored. Choose Find devices.";
                browse.Text=browse.AccessibleName="Change FFmpeg…";
                return;
            }
            using var select=new OpenFileDialog{Title="Choose a trusted local ffmpeg.exe for this window",Filter="FFmpeg|ffmpeg.exe"};
            if(select.ShowDialog(this)!=DialogResult.OK)return;
            custom=select.FileName;helper=null;ResetDevices();
            browse.Text=browse.AccessibleName="Use bundled FFmpeg";
            hint="Choose Find devices to use the selected FFmpeg.";
        }
        void ResetDevices()
        {
            foreach(var c in new[]{video,audio}){c.Items.Clear();c.Items.Add("Off");c.SelectedIndex=0;}
        }
        void SetProfile(ComboBox selector,MediaProfile profile)
        {
            if(selector==video){picture=profile;videoDelay.Value=profile.DelayMs;}
            else {soundSettings=profile;audioDelay.Value=profile.DelayMs;}
        }
        void LoadProfile(ComboBox selector)
        {
            SetProfile(selector,new());
            hint="";
            if(selector.SelectedItem is not MediaDevice device)return;
            try
            {
                if(profiles.Load(device) is {} profile)
                {
                    SetProfile(selector,profile);
                    hint="Saved settings loaded for "+device.Name+". Review them under Settings.";
                }
            }
            catch(Exception){hint="Could not read the saved profile. Defaults restored for "+device.Name+".";}
        }
        void Settings()
        {
            var camera=video.SelectedItem as MediaDevice;
            var microphone=audio.SelectedItem as MediaDevice;
            if(camera==null&&microphone==null)return;
            using var dialog=new MediaSettingsDialog(this,style,camera,microphone,
                picture with {DelayMs=(int)videoDelay.Value},soundSettings with {DelayMs=(int)audioDelay.Value},owner.measuredMediaDelay);
            if(dialog.ShowDialog(this)!=DialogResult.OK||IsDisposed)return;
            SetProfile(video,dialog.CameraProfile());SetProfile(audio,dialog.MicrophoneProfile());
            hint="Settings applied for this selection.";
            if(!dialog.Remember)return;
            try
            {
                if(camera!=null)profiles.Save(camera,picture);
                if(microphone!=null)profiles.Save(microphone,soundSettings);
                hint="Settings saved on this computer for the selected devices.";
            }
            catch(Exception){hint="Settings applied, but some profiles could not be saved.";}
        }
        void Calibrate()
        {
            if(owner.busy||owner.playing||owner.recordingMedia is not {} archive||owner.replay is not {} replay)return;
            Mute();
            using var dialog=new MediaCalibrationDialog(this,style,archive,replay.Start,replay.End,owner.run.Now);
            if(dialog.ShowDialog(this)!=DialogResult.OK||owner.recordingMedia!=archive||IsDisposed)return;
            owner.measuredMediaDelay=dialog.Measurement;
            hint="Delays ready. Return to Start, select the same devices and choose Settings → Use measured delays.";
        }
        async Task ListDevices()
        {
            if(loading)return;
            ResetDevices();loading=true;hint="Looking for Windows capture devices…";
            try
            {
                var token=life.Token;
                helper=custom??await Task.Run(()=>FFmpegBundle.Prepare(),token);
                token.ThrowIfCancellationRequested();
                var found=await MediaCapture.ListAsync(helper,token);
                if(IsDisposed)return;
                foreach(var d in found)(d.Kind==MediaKind.Video?video:audio).Items.Add(d);
                hint=found.Length==0?"No compatible devices found. Check the connection and Windows privacy settings.":
                    "Select a device for either or both tracks. Preview stays local unless you enable AI sharing.";
            }
            catch(Exception e){hint="Cannot list devices. "+e.GetBaseException().Message;}
            finally{loading=false;}
        }
        void Start()
        {
            if(helper is not {} path)return;
            try
            {
                var selected=new[]{video.SelectedItem,audio.SelectedItem}.OfType<MediaDevice>().ToArray();
                var camera=picture;var microphone=soundSettings;
                owner.StartMedia(selected,include.Checked,video.SelectedItem is MediaDevice?(int)videoDelay.Value:0,
                    audio.SelectedItem is MediaDevice?(int)audioDelay.Value:0,
                    (device,clock,emit,token)=>MediaCapture.RunAsync(path,device,clock,emit,token,
                        device.Kind==MediaKind.Video?camera:microphone));
                hint="";include.Checked=false;
            }
            catch(Exception e){hint=e.GetBaseException().Message;}
        }
        void IncludeMedia()
        {
            if(owner.busy||owner.finalizing||owner.feed==null||owner.mediaAttached)return;
            owner.includeMedia=!owner.includeMedia;
            if(owner.writer!=null&&owner.includeMedia)owner.AttachMedia(owner.writer,owner.recordingPath);
            owner.UpdateMedia();
        }
        void Step(int ms)
        {
            if(owner.busy||owner.replay is not {} r)return;
            long time=Math.Clamp(owner.run.Now.Ticks+ms*TimeSpan.TicksPerMillisecond,r.Start.Ticks,r.End.Ticks);
            owner.SeekTo(new DateTime(time,DateTimeKind.Utc));
        }
        void State(bool replay,bool live)
        {
            bool idle=!owner.busy&&!owner.finalizing&&!owner.closing&&owner.mediaClosing.IsCompleted;
            devices.Visible=setup.Visible=!replay&&!live;
            devices.Enabled=!loading;
            actions.Visible=!replay;
            browse.Enabled=!loading;list.Enabled=!loading;
            start.Visible=!live;
            start.Enabled=idle&&!loading&&helper!=null&&(video.SelectedItem is MediaDevice||audio.SelectedItem is MediaDevice);
            settings.Enabled=idle&&!loading&&(video.SelectedItem is MediaDevice||audio.SelectedItem is MediaDevice);
            health.Visible=live;health.Enabled=idle&&owner.MediaMask!=0;
            start.Text=include.Checked&&owner.writer!=null?"Start recording":"Start preview";
            include.Visible=!live&&!owner.mediaAttached;
            include.Text=owner.writer==null?"Include in next bus recording":"Include in current bus recording";
            stop.Visible=live;
            attach.Visible=live&&!owner.mediaAttached&&owner.MediaMask!=0;
            attach.Enabled=idle;
            attach.Text=owner.includeMedia?"Exclude from next recording":owner.writer!=null?"Add to current recording":"Include in next recording";
            review.Visible=replay;
            review.Enabled=idle;
            reviewHealth.Enabled=owner.recordingMedia!=null;
            calibrate.Enabled=owner.recordingMedia!=null&&!owner.playing;
            play.Text=owner.playing?"Pause":owner.replay?.AtEnd==true?"Replay":"Play";
            listen.Visible=(owner.playbackMask&2)!=0;
            listen.Enabled=!owner.playing&&waveform!=null;
            string description=replay?
                owner.recordingMedia==null?"Media review requires one original bus recording with its companion file.":
                "Follows the bus cursor in UTC. Pause to hear a clip. The camera offset is relative to the cursor.":
                live?"Host timestamps are estimates. Closing this window leaves preview active. Stop media ends both feeds.":
                "FFmpeg is included. Choose Find devices, select a camera or microphone, then start preview.";
            if(replay&&owner.recordingMedia is {} media&&(media.VideoDelayMs|media.AudioDelayMs)!=0)
                description+=$" Delay correction · camera {media.VideoDelayMs} ms, microphone {media.AudioDelayMs} ms.";
            string problem=owner.mediaWriter?.Progress.Fault??owner.feed?.Error??"";
            if(problem==""&&owner.feed is {} active)problem=active.HealthWarning;
            if(problem==""&&owner.mediaWarning)problem=owner.mediaNote;
            if(problem==""&&owner.recordingMedia?.Incomplete==true)problem="Incomplete recording. Only verified media can be reviewed.";
            if(live&&owner.feed?.Error.Length>0&&picture.Input!=CameraInput.Driver)
                problem+=" Try Driver default in Settings.";
            if(!live&&!replay&&!loading&&(video.SelectedItem is MediaDevice||audio.SelectedItem is MediaDevice))
            {
                var camera=video.SelectedItem is MediaDevice?$"{picture.Width} × {picture.Height} · up to {picture.Fps} fps":"";
                var mic=audio.SelectedItem is MediaDevice?$"Mic gain {soundSettings.GainDb:+0;-0;0} dB":"";
                string details=string.Join("   ·   ",new[]{camera,mic}.Where(x=>x!=""));
                description=hint==""?details:hint+"  "+details;
            }
            else if(hint!="")description=hint;
            note.Text=problem!=""?problem:description;
            note.ForeColor=problem!=""?style.Error:style.Muted;
            string path=custom??"Bundled FFmpeg "+FFmpegBundle.Version+" · works offline";
            if(tips.GetToolTip(list)!=path)tips.SetToolTip(list,path);
        }

        DateTime DisplayTime()
        {
            if(owner.replay==null)return DateTime.UtcNow;
            if(!owner.playing)return owner.run.Now;
            var elapsed=owner.pace.Elapsed*playbackRates[owner.playbackRate.SelectedIndex];
            return elapsed>=owner.replay.End-owner.anchor?owner.replay.End:owner.anchor+elapsed;
        }
        async void RefreshPreview()
        {
            if(reading||owner.closing||IsDisposed)return;
            bool replay=owner.replay!=null,live=owner.feed!=null;
            State(replay,live);
            var source=owner.MediaSource;
            if(current!=source){ClearPreview();current=source;hint="";}
            if(owner.busy){Mute();return;}
            if(source==null)
            {
                clock.Text=replay?"Recording · no media":"Camera & microphone";
                empty.Visible=true;
                empty.Text=replay?"No synchronized media available":"Preview is off";
                stamp.Text="Camera off";level.Text="Microphone off";
                return;
            }
            DateTime target=DisplayTime();
            if(previous==target)return;
            Mute();
            int mask=owner.MediaMask;
            string state=replay?"Replay":owner.mediaWriter?.Progress is {Fault:null}?"Recording":owner.includeMedia?"Live · ready to record":"Live preview";
            string displayTime=$"{state}    {target:yyyy-MM-dd HH:mm:ss.fff} UTC";
            var vtime=target.AddMilliseconds(-(owner.feed?.VideoDelayMs??0));
            var atime=target.AddMilliseconds(-(owner.feed?.AudioDelayMs??0));
            reading=true;
            Bitmap? next=null;
            try
            {
                var old=lastFrame;
                var (frame,block)=await Task.Run(()=>{
                    var v=(mask&1)==0?null:MediaReview.Current(source,MediaKind.Video,vtime,live);
                    var a=(mask&2)==0?null:MediaReview.Current(source,MediaKind.Audio,atime,live);
                    if(v!=null&&v.Sequence!=old)next=MediaReview.Decode(v);
                    return (v,a);
                });
                if(IsDisposed||owner.closing||current!=source||source!=owner.MediaSource||owner.busy)return;
                previous=target;clock.Text=displayTime;
                if(frame==null||next!=null)
                {
                    var prior=image.Image;image.Image=next;next=null;prior?.Dispose();
                    lastFrame=frame?.Sequence??-1;
                }
                empty.Visible=frame==null;
                empty.Text=(mask&1)==0?"Camera off":live?"Waiting for camera…":"No frame at this time";
                stamp.Text=frame==null?empty.Text:$"Frame {frame.Sequence:N0}   ·   {frame.Utc:HH:mm:ss.fff} UTC   ·   {(frame.Utc-target).TotalMilliseconds:+0;-0;0} ms"+(frame.Discontinuity?"   ·   Gap before frame":"");
                waveform=block?.Data;
                wave.Invalidate();
                if(block==null)level.Text=(mask&2)==0?"Microphone off":live?"Waiting for microphone…":"No audio at this time";
                else
                {
                    var (rms,peak,clipped)=MediaAudio.Level(block.Data);
                    static string Db(double x)=>x==0?"silent":$"{20*Math.Log10(x):0.0} dBFS";
                    level.ForeColor=clipped>0?style.Error:style.Ink;
                    level.Text=$"Mic   ·   {block.Utc:HH:mm:ss.fff} UTC   ·   RMS {Db(rms)}   ·   Peak {Db(peak)}"+
                        (clipped>0?"   ·   Clipping":"")+(block.Discontinuity?"   ·   Gap":"");
                }
            }
            catch(Exception e)
            {
                if(!IsDisposed&&source==owner.MediaSource)
                {
                    ClearPreview();hint="Media read stopped · "+e.GetBaseException().Message;
                    current=source;previous=target;empty.Text="Media unavailable";
                }
            }
            finally{next?.Dispose();reading=false;}
        }
        void Wave(object? sender,PaintEventArgs e)
        {
            int w=wave.ClientSize.Width,h=wave.ClientSize.Height/2;
            if(h==0||w==0)return;
            using var line=new Pen(style.Line);
            e.Graphics.DrawLine(line,0,h,w,h);
            if(waveform==null)return;
            using var pen=new Pen(style.Accent);
            int n=waveform.Length/2;
            for(int x=0;x<w;x++)
            {
                int lo=h*2,hi=0;
                for(int j=x*n/w;j<Math.Max(x*n/w+1,(x+1)*n/w);j++)
                {
                    int y=h-(short)(waveform[2*j]|waveform[2*j+1]<<8)*h/32768;
                    lo=Math.Min(lo,y);hi=Math.Max(hi,y);
                }
                e.Graphics.DrawLine(pen,x,lo,x,Math.Max(lo+1,hi));
            }
        }
        async Task Listen()
        {
            if(owner.recordingMedia is not {} archive||owner.playing||owner.busy)return;
            var time=owner.run.Now;
            try
            {
                Mute();
                var clip=await Task.Run(()=>MediaReview.Clip(archive,time));
                if(IsDisposed||owner.closing||owner.recordingMedia!=archive||owner.playing||owner.busy||owner.run.Now!=time)return;
                sound=new MemoryStream(clip,false);speaker=new SoundPlayer(sound);
                speaker.Play();
            }
            catch(Exception e){hint="Cannot play clip · "+e.GetBaseException().Message;}
        }
        void Mute()
        {
            if(speaker==null)return;
            speaker.Stop();speaker.Dispose();speaker=null;sound?.Dispose();sound=null;
        }
        internal void ClearPreview()
        {
            if(IsDisposed)return;
            Mute();previous=default;current=null;lastFrame=-1;waveform=null;
            var bitmap=image.Image;image.Image=null;bitmap?.Dispose();empty.Visible=true;level.ForeColor=style.Ink;wave.Invalidate();
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing&&!IsDisposed){tick.Dispose();life.Cancel();life.Dispose();tips.Dispose();ClearPreview();}
            base.Dispose(disposing);
        }
    }
}
