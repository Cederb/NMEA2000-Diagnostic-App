using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class MediaHealthTests
{
    static readonly DateTime Epoch=DateTime.UnixEpoch;
    static byte[] Tone(double amplitude,int hz=1000)
    {
        byte[] pcm=new byte[3200];
        for(int i=0;i<1600;i++)
            BitConverter.TryWriteBytes(pcm.AsSpan(i*2),(short)(amplitude*32767*Math.Sin(hz*2*Math.PI*i/16000)));
        return pcm;
    }
    static void Run()
    {
        var ring=new MediaRing();
        var grant=new MediaAccess("test",ring,true,Epoch,true,true,null,()=>true);
        var time=Epoch.AddMilliseconds(1500);
        Check(MediaHealth.Analyze(grant,time).Timing=="unavailable","Empty media");
        for(int i=0;i<=30;i++)ring.Push(new(MediaKind.Video,i+1,Epoch.AddMilliseconds(i*50),50,[(byte)i]));
        for(int i=0;i<15;i++)ring.Push(new(MediaKind.Audio,i+1,Epoch.AddMilliseconds(i*100),100,Tone(.25)));
        var ok=MediaHealth.Analyze(grant,time);
        Check(ok.Timing=="steady"&&ok.Warnings.Length==0&&ok.Video is {Fps:20,MeanIntervalMs:50,LongestIntervalMs:50,AgeMs:0},"Steady 20 fps");
        Check(ok.Audio is {DominantHz:1000,PeakDbfs: >-12.1 and <-12,RmsDbfs: >-15.1 and <-15,NoiseFloorDbfs: >-15.1 and <-15,
            ClippedSamples:0,SpectrumDbfs.Length:64}&&ok.Audio.SpectrumDbfs[8]==-12,"FFT, calibrated dBFS and floor");
        Check(JsonSerializer.Serialize(ok).Length<1800,"Bounded snapshot");
        var corrected=MediaHealth.Analyze(grant with {VideoDelayMs=600,AudioDelayMs=600},time.AddMilliseconds(600));
        Check(corrected.Video?.AgeMs==0&&corrected.Audio?.AgeMs==0,"Live correction subtracted once");
        var replay=MediaHealth.Analyze(grant with {Live=false,VideoDelayMs=600,AudioDelayMs=600},time);
        Check(replay.Video?.AgeMs==0&&replay.Audio?.AgeMs==0,"Replay must not reapply corrections");
        var stale=MediaHealth.Analyze(grant,time.AddSeconds(5));
        Check(stale.Timing=="limited"&&stale.Video?.State=="stalled"&&stale.Audio is {State:"stalled",RmsDbfs:null,SpectrumDbfs.Length:0},
            "Stalled sources reused old media");
        var clip=Tone(0);clip[1]=128;
        ring.Push(new(MediaKind.Audio,16,time,100,clip));
        var cursor=MediaHealth.Analyze(grant with {Live=false,Video=false,Start=time.AddMilliseconds(-200)},time.AddMilliseconds(50));
        Check(cursor.Video==null&&cursor.Audio is {Blocks:2,ClippedSamples:0},"Pre-grant or future sample leaked");
        Check(MediaHealth.Analyze(grant with {Video=false},time.AddMilliseconds(100)).Audio?.ClippedSamples==1,"Missed clipped sample");
        var noAudio=MediaHealth.Analyze(grant with {Audio=false},time.AddMilliseconds(100));
        Check(noAudio.Audio==null&&noAudio.Warnings.Length==0,"Withheld audio warning leaked");
        int checks=0;
        bool revoked=false;
        try{MediaHealth.Analyze(grant with {Valid=()=>++checks<3},time);}
        catch(UnauthorizedAccessException){revoked=true;}
        Check(revoked,"Grant lost mid-window");
        bool cancelled=false;
        try{MediaHealth.Analyze(grant,time,new CancellationToken(true));}
        catch(OperationCanceledException){cancelled=true;}
        Check(cancelled,"Cancellation");
        var silent=new MediaRing();
        for(int i=0;i<15;i++)
        {
            silent.Push(new(MediaKind.Audio,i+1,Epoch.AddMilliseconds(100*i),100,new byte[3200]));
            silent.Push(new(MediaKind.Video,i+1,Epoch.AddMilliseconds(100*i),100,[0xFF,0xD8,0xFF,0xD9]));
        }
        var frozen=MediaHealth.Analyze(grant with {Source=silent},time);
        Check(frozen.Video?.Repeated==true&&frozen.Timing=="limited"&&frozen.Audio is {Silent:true,Quiet:false,DominantHz:null},"Silence and exact frame repeats");
        var quiet=new MediaRing();
        for(int i=0;i<12;i++)
            quiet.Push(new(MediaKind.Audio,i+1,Epoch.AddMilliseconds(100*i),100,Tone(.0005,440)));
        var low=MediaHealth.Analyze(grant with {Source=quiet,Video=false},Epoch.AddMilliseconds(1200));
        Check(low.Audio is {Quiet:true,Silent:false,DominantHz: >435 and <445},"Quiet microphone and non-bin frequency");
        quiet.Push(new(MediaKind.Video,1,Epoch,125,[1]));
        quiet.Push(new(MediaKind.Video,2,Epoch.AddMilliseconds(310),125,[2]));
        Check(MediaHealth.Analyze(grant with {Source=quiet,Audio=false},Epoch.AddMilliseconds(315)).Video?.Gaps==1,
            "Interval gap must respect requested frame rate");
        Window(Archive());
    }

    static string Archive()
    {
        string file=Path.Combine(Runner.OutputDirectory,"health55.marine");
        using var bus=new MarineWriter(file);
        bus.ExpectMedia(2);
        using var media=new MediaWriter(file,bus.RunId,0,85);
        for(int i=0;i<30;i++)
        {
            var utc=MediaGaugeExample.Start.AddMilliseconds(i*100);
            bus.Append(new MarinePacket("Test compass","nmea2000",i+1,utc,[(byte)i,0,10,255,127,255,127,252]){CanId=0x09F11228});
            media.Offer(new(MediaKind.Audio,i+1,utc,100,Tone(i<15?0:.25,500)));
        }
        media.FinishAsync().GetAwaiter().GetResult();
        bus.FinishAsync().GetAwaiter().GetResult();
        using var read=MediaArchive.Open(file,bus.RunId)!;
        var access=new MediaAccess("replay",read,false,MediaGaugeExample.Start,false,true,null,()=>true,0,read.AudioDelayMs);
        var start=MediaGaugeExample.Start.AddMilliseconds(1500);
        Check(MediaHealth.Analyze(access,start).Audio is {Silent:true,CorrectedDelayMs:85},"Future alarm leakage");
        Check(MediaHealth.Analyze(access,start.AddMilliseconds(100)).Audio?.DominantHz==500,"Alarm timing");
        return file;
    }

    static void Window(string file)
    {
        using var form=MarineCentre.Desktop(false);
        form.ShowInTaskbar=false;form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-27000,-27000);
        Exception? error=null;
        form.Shown+=(_,_)=>form.BeginInvoke(new Action(async()=>{
            try
            {
                async Task Until(Func<bool> done)
                {
                    var watch=Stopwatch.StartNew();
                    while(!done()&&watch.Elapsed.TotalSeconds<8)await Task.Delay(35);
                    Check(done(),"Media health UI did not update");
                }
                // Synthetic data only. No FFmpeg process or physical device.
                form.StartMedia([new(MediaKind.Audio,"Tone","synthetic"),new(MediaKind.Video,"Frames","synthetic")],
                    false,0,0,async(device,clock,emit,ct)=>{
                        var when=clock.UtcNow.AddMilliseconds(-1500);
                        for(int i=0;;i++)
                        {
                            ct.ThrowIfCancellationRequested();
                            emit(new(device.Kind,i+1,when.AddMilliseconds(100.0*i),100,
                                device.Kind==MediaKind.Audio?Tone(i%7==0?.04:.25):[(byte)i]));
                            if(i>=14)await Task.Delay(100,ct);
                        }
                    });
                form.OpenMediaHealth();
                var view=form.OwnedForms.Single(f=>f.Name=="mediaHealthWindow");
                view.Location=new(-26000,-26000);
                form.OpenMediaHealth();
                Check(form.OwnedForms.Count(f=>f.Name=="mediaHealthWindow")==1,"Duplicate media health window");
                await Until(()=>view.Controls.Find("mediaHealthMic",true).Single().Text.Contains("Hz")&&
                    view.Controls.Find("mediaHealthCamera",true).Single().Text.Contains("fps"));
                Check(view.Controls.Find("mediaHealthCamera",true).Single().Text.Contains("fps"),"No video timing summary");
                VesselWorkspaceTests.Render(view,"preview55-health");
                await form.StopMediaAsync();
                await Until(()=>view.IsDisposed);
                form.OpenRecordingPaths([file],cursor:MediaGaugeExample.Start.AddSeconds(2));
                await Until(()=>form.MediaSource is MediaArchive);
                form.OpenMediaHealth();
                var playback=form.OwnedForms.Single(f=>f.Name=="mediaHealthWindow");
                playback.Location=new(-26000,-26000);
                await Until(()=>playback.Controls.Find("mediaHealthMic",true).Single().Text.Contains("500 Hz"));
                Check(playback.Controls.Find("mediaHealthCamera",true).Single().Text=="Camera off","Recorded track scope");
                form.MoveTo(.4);
                await Until(()=>playback.Controls.Find("mediaHealthWarnings",true).Single().Text.Contains("Digital silence"));
                playback.Close();
            }
            catch(Exception e){error=e;}
            finally {await form.StopMediaAsync();form.Close();}
        }));
        Application.Run(form);
        if(error!=null)throw new Exception("Media health checks",error);
    }
}
