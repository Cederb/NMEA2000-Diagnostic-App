using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

internal static class MediaCaptureTests
{
    static void Check(bool success,string message)
    {
        if(!success)throw new InvalidOperationException(message);
    }

    static void Expect<T>(Action action) where T:Exception
    {
        try { action(); }
        catch(T) { return; }
        throw new InvalidOperationException("Missing error "+typeof(T).Name);
    }

    sealed class Fragmented(byte[] data):MemoryStream(data)
    {
        public override int Read(Span<byte> buffer)=>base.Read(buffer[..Math.Min(3,buffer.Length)]);
    }

    static void Framing()
    {
        const string header="--ffmpeg\r\nContent-type: image/jpeg\r\nContent-length: ";
        static byte[] Frame(string length,params byte[] bytes)=>[..Encoding.ASCII.GetBytes(header+length+"\r\n\r\n"),..bytes];
        byte[] image=[255,216,1,2,255,217];
        using var pipe=new Fragmented([..Frame("6",image),13,10,..Frame("6",image)]);
        for(int i=0;i<2;i++)
            Check(MediaCapture.ReadBlock(pipe,MediaKind.Video).SequenceEqual(image),"Fragmented MJPEG frame.");
        void Read(byte[] data,MediaKind kind=MediaKind.Video)
        {
            using var invalid=new Fragmented(data);
            MediaCapture.ReadBlock(invalid,kind);
        }
        Expect<EndOfStreamException>(()=>Read(Frame("7",image)));
        Expect<InvalidDataException>(()=>Read(Frame("393217")));
        Expect<InvalidDataException>(()=>Read(Frame("-20")));
        Expect<InvalidDataException>(()=>Read(Frame("6",new byte[6])));
        Expect<InvalidDataException>(()=>Read(new byte[129]));
        Expect<EndOfStreamException>(()=>Read(new byte[3199],MediaKind.Audio));
        using var pcm=new Fragmented(new byte[6400]);
        Check(MediaCapture.ReadBlock(pcm,MediaKind.Audio).Length==3200 &&
            MediaCapture.ReadBlock(pcm,MediaKind.Audio).Length==3200,"Partial reads lost PCM.");
    }

    static void Selection()
    {
        const string inventory="""
            [dshow @ 00fe] "USB Gåuge" (video)
            [dshow @ 00fe]   Alternative name "@device_pnp_2"
            [dshow @ 00fe] "USB Gåuge" (video)
            [dshow @ 00fe]   Alternative name "@device_pnp_1"
            [dshow @ 00fe] "Missing ID" (video)
            [dshow @ 00fe] "Mic" (audio)
            [dshow @ 00fe]   Alternative name "@device_cm_3"
            [dshow @ 00fe] "Malformed" (video)
            [dshow @ 00fe]   Alternative name "@device_pnp_4:audio=another"
            [dshow @ 00fe] "Duplicated ID" (audio)
            [dshow @ 00fe]   Alternative name "@device_cm_5"
            [dshow @ 00fe] "Another ID" (audio)
            [dshow @ 00fe]   Alternative name "@device_cm_5"
            """;
        var choices=MediaCapture.ParseDevices(inventory);
        Check(choices.Length==3 && choices[0].Name=="USB Gåuge (1)" && choices[0].Id=="@device_pnp_1"
            && choices[1].Name=="USB Gåuge (2)" && choices[2].Kind==MediaKind.Audio,"Ambiguous or missing device choice.");
        var bundled=MediaCapture.ParseDevices("""
            [in#0 @ 000001e004e9c1c0] "Integrated Camera" (video)
            [in#0 @ 000001e004e9c1c0]   Alternative name "@device_pnp_cam"
            [in#0 @ 000001e004e9c1c0] "Microphone (Audio)" (audio)
            [in#0 @ 000001e004e9c1c0]   Alternative name "@device_cm_mic"
            [in#0 @ 000001e004e9c1c0] "Unavailable" (none)
            [in#0 @ 000001e004e9c1c0]   Alternative name "@device_pnp_off"
            [in#0 @ 000001e004e9c1c0] "Wrong context" (video)
            [in#0 @ 000001e004e9c1d0]   Alternative name "@device_pnp_other"
            Error opening input file dummy.
            """);
        Check(bundled is [{Kind:MediaKind.Video,Id:"@device_pnp_cam"},{Kind:MediaKind.Audio,Id:"@device_cm_mic"}],
            "Bundled FFmpeg DirectShow inventory");
        Check(MediaCapture.ParseDevices("[in#0 @ 0012] Could not enumerate video devices (or none found).").Length==0,
            "Empty DirectShow inventory");
        Expect<InvalidDataException>(()=>MediaCapture.ParseDevices("[in#0 @ 0012] Unknown input format dshow"));
        Expect<InvalidDataException>(()=>MediaCapture.ParseDevices("Unknown input format dshow"));
        Expect<ArgumentException>(()=>MediaCapture.RunAsync("missing",new(MediaKind.Audio,"","@device_cm_1:video=2"),new(),_=>{},default));
        Expect<FileNotFoundException>(()=>MediaCapture.SimulateAsync("ffmpeg.exe",MediaKind.Video,new(),_=>{},default));
    }

    sealed class FakeTime : TimeProvider
    {
        internal long Elapsed,Jump;
        public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>Elapsed;
        public override DateTimeOffset GetUtcNow()=>DateTimeOffset.UnixEpoch.AddMilliseconds(Elapsed+Jump);
    }

    static void Timing()
    {
        var time=new FakeTime();
        var clock=new MediaClock(time);
        var mic=new MediaTimeline(MediaKind.Audio);
        var cam=new MediaTimeline(MediaKind.Video);
        MediaSample? Tick(MediaTimeline track,long milliseconds)
        {
            time.Elapsed=milliseconds;
            var (utc,revision)=clock.Read();
            return track.Stamp(utc,revision,[]);
        }
        Check(Tick(mic,100) is {Sequence:1,Discontinuity:false} first && first.Utc==DateTime.UnixEpoch,"First PCM block anchor.");
        Check(Tick(cam,100)!.Utc==DateTime.UnixEpoch.AddMilliseconds(100),"Initial video anchor.");
        Check(Tick(mic,234)!.Utc==DateTime.UnixEpoch.AddMilliseconds(100),"PCM sample cadence.");
        Check(Tick(mic,251)!.Utc==DateTime.UnixEpoch.AddMilliseconds(200),"PCM jitter correction.");
        Check(Tick(mic,252)==null,"Queued PCM published with a future timestamp.");
        Check(Tick(mic,400) is {Sequence:4,Discontinuity:true},"Buffered PCM drop unmarked.");
        Check(Tick(mic,600) is {Discontinuity:true} lost && lost.Utc==DateTime.UnixEpoch.AddMilliseconds(500),"Missing PCM block unmarked.");
        Check(Tick(mic,900) is {Discontinuity:true} gap && gap.Utc==DateTime.UnixEpoch.AddMilliseconds(800),"Gap re-anchor.");
        Check(Tick(cam,900) is {Discontinuity:true},"Camera stall unmarked.");
        time.Jump=1200;
        Check(Tick(cam,1000) is {Discontinuity:true} jump && jump.Utc==DateTime.UnixEpoch.AddMilliseconds(2200)
            && Tick(mic,1000) is {Discontinuity:true},"UTC jump must affect both tracks.");
        time.Jump=0;
        Expect<InvalidDataException>(()=>Tick(cam,1100));
    }

    // Never call ListAsync or RunAsync with a real device in this suite.
    static async Task Signals(string path)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var clock=new MediaClock();
        var video=new List<MediaSample>();
        var audio=new List<MediaSample>();
        int ready=0;
        async Task Collect(MediaKind kind,List<MediaSample> samples)
        {
            try
            {
                await MediaCapture.SimulateAsync(path,kind,clock,s=>{
                    samples.Add(s);
                    if(samples.Count==16 && Interlocked.Increment(ref ready)==2)deadline.Cancel();
                },deadline.Token).ConfigureAwait(false);
                throw new InvalidDataException("A simulated stream ended unexpectedly.");
            }
            catch(OperationCanceledException) when(deadline.IsCancellationRequested) { }
            catch { deadline.Cancel(); throw; }
        }
        await Task.WhenAll(Collect(MediaKind.Video,video),Collect(MediaKind.Audio,audio)).ConfigureAwait(false);
        Check(ready==2,"FFmpeg streams did not both start.");
        foreach(var samples in new[]{video,audio})
        {
            for(int i=0;i<samples.Count;i++)
            {
                var s=samples[i];
                Check(s.Sequence==i+1 && s.Utc.Kind==DateTimeKind.Utc && s.DurationMs==100 &&
                    (i==0 || s.Utc>samples[i-1].Utc),"Invalid capture timestamps or ordering.");
            }
        }
        static Color Pixel(MediaSample sample)
        {
            using var stream=new MemoryStream(sample.Data);
            using var image=new Bitmap(stream);
            Check(image.Size==new Size(640,360),"Unexpected diagnostic frame size.");
            return image.GetPixel(300,160);
        }
        var colors=video.Select(Pixel).ToArray();
        Check(colors.Any(c=>c.R>220) && colors.Any(c=>c.B>220),"FFmpeg lost the red/blue transition.");
        Check(audio.All(s=>s.Data.Length==3200) && audio.Any(s=>s.Data.All(b=>b==0)) && audio.Any(s=>s.Data.Any(b=>b!=0)),
            "FFmpeg lost the gated tone.");
        Check(video.First().Utc<audio.Last().Utc && audio.First().Utc<video.Last().Utc,"Synthetic sessions failed to overlap.");
    }

    static async Task StopBlockedReader(string path)
    {
        // The null muxer produces no stdout. Cancellation must interrupt an
        // in-progress read even if a camera driver never returns another frame.
        var start=new ProcessStartInfo(path)
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
            Arguments="-nostdin -loglevel error -re -f lavfi -i anullsrc -t 10 -f null -"
        };
        using var stop=new CancellationTokenSource();
        Task<int> read=MediaCaptureProcess.Run(start,false,stop.Token,(pipe,_)=>{
            stop.CancelAfter(200);
            return pipe.ReadByte();
        });
        try { await read.WaitAsync(TimeSpan.FromSeconds(4)).ConfigureAwait(false); }
        catch(OperationCanceledException) when(stop.IsCancellationRequested) { return; }
        throw new InvalidOperationException("FFmpeg stopped without an explicit cancellation.");
    }

    internal static async Task Run()
    {
        Framing();
        Selection();
        Timing();
        string? original=Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH",Environment.SystemDirectory);
            var path=FFmpegBundle.Prepare(Runner.OutputDirectory);
            await Signals(path).ConfigureAwait(false);
            await StopBlockedReader(path).ConfigureAwait(false);
        }
        finally {Environment.SetEnvironmentVariable("PATH",original);}
    }
}
