using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal abstract class MediaOptionsForm:Form
{
    readonly TableLayoutPanel fields=new(){AutoSize=true,Dock=DockStyle.Top,ColumnCount=2,RowCount=0};
    readonly Panel scroll=new(){Dock=DockStyle.Fill,AutoScroll=true};
    protected readonly FlowLayoutPanel Actions=ViewUi.Tools("mediaOptionsActions");
    protected readonly ViewStyle Style;
    readonly List<Label> fullWidth=[];
    protected int P(int n)=>this.Px(n);
    protected MediaOptionsForm(Form parent,ViewStyle style,string title,int height)
    {
        Style=style;Text=title;Font=parent.Font;BackColor=style.Background;ForeColor=style.Ink;
        AutoScaleMode=AutoScaleMode.Dpi;StartPosition=FormStartPosition.CenterParent;ShowInTaskbar=false;
        var bounds=Screen.FromControl(parent).WorkingArea;
        ClientSize=new(Math.Min(P(600),bounds.Width-54),Math.Min(P(height),bounds.Height-94));
        MinimumSize=new(Math.Min(P(470),bounds.Width-40),Math.Min(P(340),bounds.Height-64));
        fields.ColumnStyles.Add(new(SizeType.AutoSize));
        fields.ColumnStyles.Add(new(SizeType.Percent,100));
        scroll.Padding=new(P(16),P(12),P(16),P(8));
        Actions.Padding=new(P(16),P(6),P(8),P(12));Actions.Dock=DockStyle.Bottom;
        scroll.Controls.Add(fields);Controls.Add(scroll);Controls.Add(Actions);
        scroll.SizeChanged+=(_,_)=>{foreach(var label in fullWidth)label.MaximumSize=new(AvailableWidth,0);};
    }
    int AvailableWidth=>Math.Max(P(240),scroll.ClientSize.Width-P(64));
    protected Label Note(string text,bool heading=false)
    {
        var label=new Label{AutoSize=true,UseMnemonic=false,MaximumSize=new(AvailableWidth,0),Text=text,
            Margin=new(0,P(5),0,P(6)),ForeColor=heading?Style.Accent:Style.Muted};
        if(heading)label.Font=new Font(Font.FontFamily,11,FontStyle.Bold);
        fullWidth.Add(label);
        fields.RowStyles.Add(new(SizeType.AutoSize));
        fields.Controls.Add(label,0,fields.RowCount++);fields.SetColumnSpan(label,2);
        return label;
    }
    protected void Field(string name,Control input)
    {
        var caption=new Label{AutoSize=true,Anchor=AnchorStyles.Left,UseMnemonic=false,Text=name,Margin=new(0,P(6),P(12),P(6))};
        input.AccessibleName=name;input.BackColor=Style.Surface;input.ForeColor=Style.Ink;
        if(input is ComboBox c){c.Dock=DockStyle.Fill;c.DropDownWidth=P(320);}
        else input.Width=P(152);
        fields.RowStyles.Add(new(SizeType.AutoSize));
        fields.Controls.Add(caption,0,fields.RowCount);fields.Controls.Add(input,1,fields.RowCount++);
    }
    protected void Finish(Button primary,params Button[] others)
    {
        var close=ViewUi.Button("mediaOptionsCancel","Cancel",()=>{DialogResult=DialogResult.Cancel;Close();});
        Actions.Controls.Add(primary);
        foreach(var b in others)Actions.Controls.Add(b);
        Actions.Controls.Add(close);CancelButton=close;
        ViewUi.StyleTools(Actions,Style);Style.StyleButton(primary,true);
    }
}

internal sealed class MediaSettingsDialog:MediaOptionsForm
{
    static readonly int[] widths=[320,640,960],caps=[8,10,20],quality=[9,5,3];
    readonly ComboBox input=ViewUi.Choice("mediaInputMode",200,"Driver default","640 × 480 at 30 fps","1280 × 720 at 30 fps","1920 × 1080 at 30 fps");
    readonly ComboBox size=ViewUi.Choice("mediaImageSize",200,"320 × 180","640 × 360","960 × 540");
    readonly ComboBox rate=ViewUi.Choice("mediaRate",200,"8 fps","10 fps","20 fps");
    readonly ComboBox jpeg=ViewUi.Choice("mediaQuality",200,"Compact","Balanced","High detail");
    readonly NumericUpDown gain=new(){Minimum=-12,Maximum=24,Increment=3,Name="mediaGain"};
    readonly NumericUpDown video=new(){Maximum=5000,Name="mediaProfileCameraDelay"};
    readonly NumericUpDown audio=new(){Maximum=5000,Name="mediaProfileMicDelay"};
    internal MediaProfile CameraProfile()=>new(widths[size.SelectedIndex],caps[rate.SelectedIndex],quality[jpeg.SelectedIndex],
        (CameraInput)input.SelectedIndex,DelayMs:(int)video.Value);
    internal MediaProfile MicrophoneProfile()=>new(GainDb:(int)gain.Value,DelayMs:(int)audio.Value);
    internal bool Remember {get;private set;}

    internal MediaSettingsDialog(Form parent,ViewStyle style,MediaDevice? camera,MediaDevice? mic,MediaProfile picture,
        MediaProfile sound,MediaDelays? measured):base(parent,style,"Capture settings",camera!=null&&mic!=null?532:430)
    {
        Name="mediaSettingsDialog";
        void Set(MediaProfile c,MediaProfile a)
        {
            input.SelectedIndex=(int)c.Input;size.SelectedIndex=Array.IndexOf(widths,c.Width);
            rate.SelectedIndex=Array.IndexOf(caps,c.Fps);jpeg.SelectedIndex=Array.IndexOf(quality,c.Quality);
            video.Value=c.DelayMs;audio.Value=a.DelayMs;gain.Value=a.GainDb;
        }
        Set(picture,sound);
        if(camera!=null)
        {
            Note(camera.Name,true);
            Field("Camera input",input);Field("Recorded size",size);
            Field("Frame rate limit",rate);Field("JPEG quality",jpeg);Field("Camera delay (ms)",video);
            Note("Use Driver default if a requested mode fails. Higher rates and detail increase storage and CPU use. Live MCP reads are limited to 12 per second.");
        }
        if(mic!=null)
        {
            Note(mic.Name,true);
            Field("Digital gain (dB)",gain);Field("Microphone delay (ms)",audio);
            Note("Gain changes the recorded and shared samples. Check Health & spectrum for clipping. Windows microphone levels stay unchanged.");
        }
        bool useVideo=camera!=null&&measured?.Camera!=null,useAudio=mic!=null&&measured?.Microphone!=null;
        if(useVideo||useAudio)
        {
            var values=string.Join(" · ",new[]{useVideo?$"camera {measured!.Camera} ms":null,
                useAudio?$"mic {measured!.Microphone} ms":null}.OfType<string>());
            Note("Measured in replay · "+values+". Use only with the same devices and capture modes.");
        }
        Note("Delay subtracts 0–5,000 ms from incoming timestamps. Measure a known flash or sound in paused replay. Save profiles to reuse settings on this PC after choosing each device.");
        void Apply(bool remember){Remember=remember;DialogResult=DialogResult.OK;Close();}
        var apply=ViewUi.Button("mediaUseSettings","Apply",()=>Apply(false));
        var save=ViewUi.Button("mediaSaveSettings","Save profiles",()=>Apply(true));
        var defaults=ViewUi.Button("mediaDefaultSettings","Defaults",()=>Set(new(),new()));
        var corrections=ViewUi.Button("mediaUseDelay","Use measured delays",()=>{
            if(useVideo)video.Value=measured!.Camera!.Value;
            if(useAudio)audio.Value=measured!.Microphone!.Value;
        });
        corrections.Visible=useVideo||useAudio;
        Finish(apply,save,corrections,defaults);
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing)
            foreach(Control item in new Control[]{input,size,rate,jpeg,gain,video,audio})
                if(item.Parent==null)item.Dispose();
        base.Dispose(disposing);
    }
}

// The operator marks a bus event in paused replay. Keep the result in this
// workspace only. A separate action assigns it to a selected device.
internal sealed class MediaCalibrationDialog:MediaOptionsForm
{
    readonly CancellationTokenSource stop=new();
    readonly Dictionary<DateTime,(int? Camera,int? Mic)> trials=[];
    internal MediaDelays? Measurement {get;private set;}
    internal MediaCalibrationDialog(Form parent,ViewStyle style,MediaArchive source,DateTime start,DateTime end,DateTime cursor)
        :base(parent,style,"Measure device delays",450)
    {
        Name="mediaCalibrationDialog";
        Note("1   Locate a synchronized reference",true);
        Note("Use a source that sends a bus message and triggers a bright flash in the center of the image or a distinct sound at the same instant. Leave half a second of dark, quiet baseline. Never calibrate from the response of the gauge or alarm you want to test.");
        var time=new NumericUpDown{Name="mediaReference",DecimalPlaces=3,Increment=.1m,
            Maximum=(end-start).Ticks/(decimal)TimeSpan.TicksPerSecond};
        time.Value=Math.Clamp((cursor-start).Ticks/(decimal)TimeSpan.TicksPerSecond,0,time.Maximum);
        Field("Bus event (seconds)",time);
        var utc=Note("");
        DateTime Event()=>start.AddTicks((long)(time.Value*TimeSpan.TicksPerSecond));
        void UpdateUtc()=>utc.Text=$"{Event():yyyy-MM-dd HH:mm:ss.fff} UTC · starts at the paused cursor";
        UpdateUtc();time.ValueChanged+=(_,_)=>UpdateUtc();
        Note("2   Measure one or more pulses",true);
        Note("Search up to 5 seconds after each bus event. Enter another event time to repeat. The median includes any correction already applied to the recording.");
        var result=Note("No pulse measured yet.");
        var summary=Note("");
        result.MinimumSize=summary.MinimumSize=new Size(0,2*TextRenderer.MeasureText("Hg",Font).Height);
        summary.Name="mediaDelaySummary";
        var use=ViewUi.Button("mediaKeepDelay","Keep for setup",()=>{DialogResult=DialogResult.OK;Close();});
        use.Enabled=false;
        var reset=ViewUi.Button("mediaClearTrials","Clear",()=>{
            trials.Clear();Measurement=null;use.Enabled=false;result.Text="No pulse measured yet.";summary.Text="";
        });
        Button measure=null!;
        measure=ViewUi.Button("mediaFindPulse","Measure",()=>_=Measure());
        async Task Measure()
        {
            var reference=Event();
            if(trials.Count>=12&&!trials.ContainsKey(reference)){result.Text="Clear the 12 trials to start again.";return;}
            var token=stop.Token;
            measure.Enabled=time.Enabled=reset.Enabled=use.Enabled=false;
            result.Text="Checking the video and audio near the reference…";
            try
            {
                var (camera,mic)=await Task.Run(()=>(
                    MediaCalibration.Measure(source,MediaKind.Video,reference,source.VideoDelayMs,token),
                    MediaCalibration.Measure(source,MediaKind.Audio,reference,source.AudioDelayMs,token)),token);
                if(token.IsCancellationRequested)return;
                result.Text=$"Camera · {camera.Display}\nMic · {mic.Display}";
                if(camera.Milliseconds!=null||mic.Milliseconds!=null)trials[reference]=(camera.Milliseconds,mic.Milliseconds);
                var v=MediaCalibration.Summary(trials.Values.Select(v=>v.Camera));
                var a=MediaCalibration.Summary(trials.Values.Select(v=>v.Mic));
                Measurement=v.Delay!=null||a.Delay!=null?new(v.Delay,a.Delay):null;
                summary.Text=$"Camera · {v.Text}\nMic · {a.Text}";
            }
            catch(Exception e){if(!token.IsCancellationRequested)result.Text="Measurement unavailable. "+e.GetBaseException().Message;}
            finally
            {
                if(!token.IsCancellationRequested){measure.Enabled=time.Enabled=reset.Enabled=true;use.Enabled=Measurement!=null;}
            }
        }
        Note("After keeping the result, return to Start and select the same devices. Choose Settings → Use measured delays. The original recording stays unchanged.");
        Finish(measure,use,reset);
        FormClosed+=(_,_)=>stop.Cancel();
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing&&!IsDisposed){stop.Cancel();stop.Dispose();}
        base.Dispose(disposing);
    }
}
