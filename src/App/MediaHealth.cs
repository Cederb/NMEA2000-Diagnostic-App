using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;

namespace Nmea.Diagnostics;

internal sealed record MediaHealthSnapshot(DateTime CursorUtc,CameraHealth? Video,MicrophoneHealth? Audio,
    string Timing,string[] Warnings);

internal sealed record CameraHealth(string State,int Frames,DateTime? LatestUtc,double? AgeMs,
    int CorrectedDelayMs,double? MeanIntervalMs,double? LongestIntervalMs,double? Fps,int Gaps,bool Repeated);
internal sealed record MicrophoneHealth(string State,int Blocks,DateTime? LatestUtc,double? AgeMs,
    int CorrectedDelayMs,int Gaps,double? RmsDbfs,double? PeakDbfs,double? NoiseFloorDbfs,
    int ClippedSamples,bool Silent,bool Quiet,double? DominantHz,int BandWidthHz,int[] SpectrumDbfs);

// The window is causal, local to the grant and bounded even for damaged or unusually dense files.
// The latest completed audio block is used, including at a paused replay cursor.
internal static class MediaHealth
{
    const int WindowMs=1500,BlockMs=100,BandWidthHz=125;
    static double Round(double value)=>Math.Round(value,2);
    static double Db(double amplitude)=>Round(20*Math.Log10(Math.Max(1e-6,amplitude)));

    internal static MediaHealthSnapshot Analyze(MediaAccess access,DateTime cursorUtc,CancellationToken token=default)
    {
        void EnsureAccess()
        {
            token.ThrowIfCancellationRequested();
            if(!access.Valid())throw new UnauthorizedAccessException("Media access has ended.");
        }
        EnsureAccess();
        if(cursorUtc.Kind!=DateTimeKind.Utc)throw new ArgumentException("Expected a UTC cursor.");
        var warnings=new List<string>();
        CameraHealth? video=null;
        MicrophoneHealth? audio=null;
        DateTime Target(int delay)=>access.Live?cursorUtc.AddTicks(-Math.Min(cursorUtc.Ticks,delay*TimeSpan.TicksPerMillisecond)):cursorUtc;
        if(access.Video)
        {
            var target=Target(access.VideoDelayMs);
            var (frames,gaps)=Read(MediaKind.Video,target,32);
            double? age=frames.Count==0?null:Round((target-frames[0].Utc).TotalMilliseconds);
            bool late=age>=250;
            string state=age==null?"waiting":late?"stalled":"ready";
            double? mean=null,longest=null,fps=null;
            bool repeated=false;
            if(frames.Count>=2)
            {
                double span=(frames[0].Utc-frames[^1].Utc).TotalMilliseconds;
                mean=Round(span/(frames.Count-1));
                fps=Round((frames.Count-1)*1000/span);
                double max=0;
                for(int i=1;i<frames.Count;i++)
                    max=Math.Max(max,(frames[i-1].Utc-frames[i].Utc).TotalMilliseconds);
                longest=Round(max);
                // No image decoding here. Exact JPEG repeats can indicate a frozen camera,
                // or an instrument whose scene is perfectly still.
                repeated=!late&&gaps==0&&span>=1000&&frames.Skip(1).All(f=>f.Data.AsSpan().SequenceEqual(frames[0].Data));
            }
            if(late)warnings.Add(access.Live?"Camera stalled":"No current frame");
            else if(repeated)warnings.Add("Repeated frames · check camera");
            if(gaps>0)warnings.Add("Camera timing gaps");
            video=new(state,frames.Count,frames.FirstOrDefault()?.Utc,age,access.VideoDelayMs,mean,longest,fps,gaps,repeated);
        }
        if(access.Audio)
        {
            var target=Target(access.AudioDelayMs);
            var (blocks,gaps)=Read(MediaKind.Audio,target,16);
            double? age=blocks.Count==0?null:Round((target-blocks[0].Utc).TotalMilliseconds-BlockMs);
            bool late=age>=(access.Live?250:BlockMs);
            string state=age==null?"waiting":late?"stalled":"ready";
            double? rms=null,peak=null,noise=null,hz=null;
            int clipped=0;
            bool silence=false,quiet=false;
            int[] spectrum=[];
            if(blocks.Count!=0&&!late)
            {
                var levels=blocks.Select(b=>MediaAudio.Level(b.Data)).ToArray();
                var ordered=levels.Select(l=>l.Rms).Order().ToArray();
                rms=Db(levels[0].Rms);
                peak=Db(levels.Max(l=>l.Peak));
                if(levels.Length>=5)noise=Db(ordered[(levels.Length-1)/10]);
                clipped=levels.Sum(l=>l.Clipped);
                bool enough=blocks.Count>=10&&gaps==0;
                silence=enough&&levels.All(l=>l.Peak==0);
                quiet=enough&&!silence&&peak<-50;
                (hz,spectrum)=Spectrum(blocks[0].Data);
            }
            if(late)warnings.Add(access.Live?"Microphone stalled":"No current audio");
            if(clipped!=0)warnings.Add("Clipping · reduce microphone gain");
            if(silence)warnings.Add("Digital silence · check mute");
            if(quiet)warnings.Add("Very quiet · check microphone gain");
            if(gaps>0)warnings.Add("Audio timing gaps");
            audio=new(state,blocks.Count,blocks.FirstOrDefault()?.Utc,age,access.AudioDelayMs,gaps,rms,peak,noise,clipped,silence,quiet,hz,BandWidthHz,spectrum);
        }
        EnsureAccess();
        bool missing=video is {State:"waiting"}||audio is {State:"waiting"};
        bool interrupted=video is {State:"stalled"} or {Repeated:true} or {Gaps:>0}||audio is {State:"stalled"} or {Gaps:>0};
        string timing=missing||video==null&&audio==null?"unavailable":interrupted?"limited":
            video is {Frames:<5}||audio is {Blocks:<5}?"warming up":"steady";
        return new(cursorUtc,video,audio,timing,warnings.ToArray());

        (List<MediaSample> Samples,int Gaps) Read(MediaKind kind,DateTime target,int max)
        {
            var list=new List<MediaSample>(max);
            int gaps=0;
            long earliest=Math.Max(access.Start.Ticks,target.Ticks-WindowMs*TimeSpan.TicksPerMillisecond);
            long before=target.Ticks-(kind==MediaKind.Audio?BlockMs*TimeSpan.TicksPerMillisecond:0);
            while(before>=earliest&&list.Count<max)
            {
                EnsureAccess();
                var sample=access.Source.At(kind,new DateTime(before,DateTimeKind.Utc));
                if(sample==null||sample.Utc<access.Start)break;
                // Retain one old timestamp to flag a stalled source after a long pause.
                if(list.Count>0&&sample.Utc.Ticks<earliest)break;
                if(sample.Kind!=kind||sample.Utc.Ticks>before||sample.DurationMs<=0||
                   (kind==MediaKind.Audio?(sample.Data.Length!=3200||sample.DurationMs!=BlockMs):
                       sample.Data.Length is <1 or >384*1024))
                    throw new InvalidDataException("Invalid media health sample.");
                if(list.Count>0)
                {
                    var next=list[^1];
                    double delta=(next.Utc-sample.Utc).TotalMilliseconds;
                    if(next.Discontinuity||next.Sequence!=sample.Sequence+1||
                       (kind==MediaKind.Video?delta>2*sample.DurationMs:Math.Abs(delta-BlockMs)>1))gaps++;
                }
                list.Add(sample);
                before=sample.Utc.Ticks-1;
            }
            if(list.Count>0&&list[^1].Discontinuity)gaps++;
            return (list,gaps);
        }
    }

    // One 100 ms PCM block, DC removed, Hann window, zero padded to 2048 points.
    // The strongest bin in each 125 Hz band keeps narrow tones visible at small sizes.
    internal static (double? Hz,int[] Bands) Spectrum(byte[] pcm)
    {
        const int n=2048,sampleRate=16000,count=1600;
        var fft=new Complex[n];
        double mean=0,weight=0;
        for(int i=0;i<count;i++)mean+=BitConverter.ToInt16(pcm,i*2);
        mean/=count;
        for(int i=0;i<count;i++)
        {
            double w=.5-.5*Math.Cos(2*Math.PI*i/(count-1));
            fft[i]=(BitConverter.ToInt16(pcm,i*2)-mean)/32768d*w;
            weight+=w;
        }
        for(int i=1,j=0;i<n;i++)
        {
            int bit=n>>1;
            for(;(j&bit)!=0;bit>>=1)j^=bit;
            j^=bit;
            if(i<j)(fft[i],fft[j])=(fft[j],fft[i]);
        }
        for(int span=2;span<=n;span*=2)
        {
            Complex step=Complex.FromPolarCoordinates(1,-2*Math.PI/span);
            for(int start=0;start<n;start+=span)
            {
                Complex phase=Complex.One;
                for(int k=start;k<start+span/2;k++)
                {
                    Complex t=phase*fft[k+span/2];
                    fft[k+span/2]=fft[k]-t;
                    fft[k]+=t;
                    phase*=step;
                }
            }
        }
        int[] bands=Enumerable.Repeat(-120,sampleRate/2/BandWidthHz).ToArray();
        int best=0;
        double max=0;
        for(int i=1;i<n/2;i++)
        {
            double magnitude=2*fft[i].Magnitude/weight;
            int band=i*sampleRate/n/BandWidthHz;
            bands[band]=Math.Max(bands[band],Math.Min(0,(int)Math.Round(Db(magnitude))));
            if(magnitude>max){best=i;max=magnitude;}
        }
        double? hz=max>=.0001?Math.Round(best*(double)sampleRate/n,1):null;
        return (hz,bands);
    }
}
