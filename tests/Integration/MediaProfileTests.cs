using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal static class MediaProfileTests
{
    static readonly MediaDevice camera=new(MediaKind.Video,"Test camera","@device_pnp_demo");
    static readonly MediaDevice microphone=new(MediaKind.Audio,"Test microphone","@device_pnp_demo");
    static readonly DateTime start=new(2026,1,1,0,0,0,DateTimeKind.Utc);
    static void Check(bool value,string issue)
    {
        if(!value)throw new InvalidOperationException(issue);
    }

    static void Profiles(string ffmpeg)
    {
        var store=new MediaProfiles(Path.Combine(Runner.OutputDirectory,"device-prefs"));
        var photo=new MediaProfile(960,20,3,CameraInput.Hd30,DelayMs:113);
        var audio=new MediaProfile(GainDb:6,DelayMs:84);
        store.Save(camera,photo);
        Check(store.Load(microphone)==null,"Camera and microphone settings collided");
        store.Save(microphone,audio);
        Check(store.Load(camera)==photo&&store.Load(microphone)==audio,"Device preferences round trip");
        string file=store.FileFor(camera);
        string text=File.ReadAllText(file);
        Check(!text.Contains(camera.Id)&&!text.Contains(camera.Name)&&!file.Contains(camera.Id),"Stored device identity");
        Check(store.Load(camera with {Id="@device_pnp_demo2"})==null,"Stale device profile selected");
        File.WriteAllText(file,"{\"Width\":4096}");
        try {store.Load(camera);throw new Exception("Unbounded video size");}catch(InvalidDataException){}
        Check(!new MediaProfile(Width:1920).Valid&&!new MediaProfile(Fps:50).Valid&&!new MediaProfile(Quality:1).Valid&&
            !new MediaProfile(Input:(CameraInput)42).Valid&&!new MediaProfile(GainDb:30).Valid&&
            !new MediaProfile(DelayMs:5001).Valid,"Invalid capture settings");
        var pcm=new byte[]{0,0,255,127,0,128,100,0};
        var untouched=pcm.ToArray();
        new MediaProfile().AdjustPcm(pcm);
        Check(untouched.SequenceEqual(pcm),"Default gain changed PCM");
        audio.AdjustPcm(pcm);
        Check(pcm.AsSpan(0,6).SequenceEqual(untouched.AsSpan(0,6))&&pcm[6]==200&&pcm[7]==0,"Gain must saturate without wrapping");
        // Construct launch arguments only. Never enumerate or open real devices.
        var cmd=MediaCapture.PrepareDevice(ffmpeg,camera,photo).ArgumentList;
        Check(cmd.IndexOf("-video_size")>0&&cmd.IndexOf("1280x720")<cmd.IndexOf("-i")&&
            cmd.Contains("-framerate")&&cmd.Contains("30")&&cmd[^1]=="video="+camera.Id,"Camera mode ordering");
        Check(!MediaCapture.PrepareDevice(ffmpeg,microphone,audio).ArgumentList.Contains("-video_size"),"Camera mode on microphone");
        Check(!MediaCapture.PrepareDevice(ffmpeg,camera,new()).ArgumentList.Contains("-framerate"),"Driver default overridden");
    }

    static async Task Capture(string ffmpeg,MediaProfile profile)
    {
        using var cancel=new CancellationTokenSource(9000);
        var samples=new List<MediaSample>();
        try
        {
            await MediaCapture.SimulateAsync(ffmpeg,MediaKind.Video,new(),s=>{
                samples.Add(s);if(samples.Count==5)cancel.Cancel();
            },cancel.Token,profile).ConfigureAwait(false);
        }
        catch(OperationCanceledException) when(cancel.IsCancellationRequested){}
        Check(samples.Count==5,"Synthetic format stalled");
        Check(samples.All(s=>s.DurationMs==1000/profile.Fps&&MediaArchiveFormat.Valid(s)),"Video cadence or frame format");
        using var bitmap=MediaReview.Decode(samples[0]);
        Check(bitmap.Size==new Size(profile.Width,profile.Height),"Selected image size");
        Check(!MediaArchiveFormat.Valid(samples[0] with {DurationMs=61}),"Unexpected frame duration");
        var path=Path.Combine(Runner.OutputDirectory,"capture55-"+profile.Width+".marine");
        var id=Guid.NewGuid();
        using var writer=new MediaWriter(path,id);
        foreach(var s in samples)writer.Offer(s);
        await writer.FinishAsync().ConfigureAwait(false);
        using var replay=MediaArchive.Open(path,id)!;
        var last=replay.At(MediaKind.Video,samples[^1].Utc);
        Check(last!=null&&last.DurationMs==samples[^1].DurationMs&&last.Data.SequenceEqual(samples[^1].Data),
            "Archive lost custom duration or image");
    }
    static byte[] Frame(Color color)
    {
        using var picture=new Bitmap(320,180);
        using(var g=Graphics.FromImage(picture))g.Clear(color);
        using var buffer=new MemoryStream();
        picture.Save(buffer,ImageFormat.Jpeg);
        return buffer.ToArray();
    }
    static void Calibration()
    {
        string path=Path.Combine(Runner.OutputDirectory,"flash.marine");
        Guid id=Guid.NewGuid();
        using var writer=new MediaWriter(path,id,30,40);
        var black=Frame(Color.Black);
        var white=Frame(Color.White);
        for(int i=0;i<24;i++)
        {
            writer.Offer(new(MediaKind.Video,i+1,start.AddMilliseconds(i*100-30),100,i==12?white:black));
            var block=new byte[3200];
            if(i==11)for(int j=1921;j<2240;j+=2)block[j]=42;
            writer.Offer(new(MediaKind.Audio,i+1,start.AddMilliseconds(i*100-40),100,block));
        }
        writer.FinishAsync().GetAwaiter().GetResult();
        using var replay=MediaArchive.Open(path,id)!;
        var trigger=start.AddSeconds(1);
        Check(MediaCalibration.Measure(replay,MediaKind.Video,trigger,30).Milliseconds==200&&
            MediaCalibration.Measure(replay,MediaKind.Audio,trigger,40).Milliseconds==160,"Prior corrections or pulse onset");
        Check(MediaCalibration.Measure(replay,MediaKind.Video,start,30).Milliseconds==null&&
            MediaCalibration.Measure(replay,MediaKind.Audio,start.AddSeconds(2),40).Milliseconds==null,"Invented reference");
        var ring=new MediaRing();
        for(int i=0;i<16;i++)
            ring.Push(new(MediaKind.Video,i+1,start.AddMilliseconds(i*100),100,i==13?white:black,i==11));
        Check(MediaCalibration.Measure(ring,MediaKind.Video,trigger,0).Milliseconds==null,"Calibration crossed a gap");
        Check(MediaCalibration.Summary([100,null,200,101]).Delay==101&&MediaCalibration.Summary([null]).Delay==null,
            "Reference median");
        using var parent=new Form{Font=new Font("Segoe UI",9.5f)};
        static T Find<T>(Control c,string name) where T:Control=>(T)c.Controls.Find(name,true).Single();
        void Show(Form dialog)
        {
            dialog.ShowInTaskbar=false;dialog.StartPosition=FormStartPosition.Manual;
            dialog.Location=new(-26000,-26000);dialog.Show();Application.DoEvents();
        }
        using(var dialog=new MediaCalibrationDialog(parent,ViewStyle.For(false),replay,start,start.AddSeconds(2),trigger))
        {
            Show(dialog);
            Find<Button>(dialog,"mediaFindPulse").PerformClick();
            var timer=Stopwatch.StartNew();
            while(!Find<Button>(dialog,"mediaKeepDelay").Enabled&&timer.ElapsedMilliseconds<4000)
            {Application.DoEvents();Thread.Sleep(10);}
            Check(dialog.Measurement==new MediaDelays(200,160),"Reference dialog");
            var summary=Find<Label>(dialog,"mediaDelaySummary");
            Check(summary.Text.Contains("200 ms")&&summary.Text.Contains("160 ms")&&summary.Height>0,"Hidden calibration summary");
            Check(summary.Parent!.Controls.Cast<Control>().All(c=>c.Bottom<=summary.Parent.ClientSize.Height),"Clipped calibration rows");
            dialog.Refresh();
            VesselWorkspaceTests.Render(dialog,"capture55-calibration");
            dialog.Close();
        }
        using(var dialog=new MediaSettingsDialog(parent,ViewStyle.For(false),camera,microphone,new(),new(),new(200,160)))
        {
            Show(dialog);
            Check(dialog.CameraProfile()==new MediaProfile()&&dialog.MicrophoneProfile()==new MediaProfile(),"Automatic delay assignment");
            Find<Button>(dialog,"mediaUseDelay").PerformClick();
            Check(dialog.CameraProfile().DelayMs==200&&dialog.MicrophoneProfile().DelayMs==160,"Apply measured delays");
            VesselWorkspaceTests.Render(dialog,"capture55-settings");
            Find<Button>(dialog,"mediaDefaultSettings").PerformClick();
            Check(dialog.CameraProfile()==new MediaProfile()&&dialog.MicrophoneProfile()==new MediaProfile(),"Reset settings");
            dialog.Close();
        }
    }

    internal static void Run()
    {
        string ffmpeg=FFmpegBundle.Prepare(Runner.OutputDirectory);
        Profiles(ffmpeg);
        Capture(ffmpeg,new(320,8,9)).GetAwaiter().GetResult();
        Capture(ffmpeg,new(960,20,3)).GetAwaiter().GetResult();
        Calibration();
    }
}
