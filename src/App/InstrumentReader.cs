using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Nmea.Diagnostics;

internal sealed record InstrumentRegion(string Kind,int X,int Y,int Width,int Height,double Minimum=0,double Maximum=100,
    double AngleFrom=-135,double AngleTo=135,int Digits=3,int Decimals=1,bool Dark=false,double Threshold=.4)
{
    internal static InstrumentRegion[] Example=>[
        new("dial",54,60,240,240,8,16),new("digits",366,95,222,104),new("lamp",385,245,24,24),
        new("brightness",355,82,250,130),new("display",355,82,250,130)];
    internal void Validate()
    {
        if(Kind is not ("dial" or "digits" or "ocr" or "lamp" or "brightness" or "display")||
           X<0||Y<0||Width is <8 or >960||Height is <8 or >540||X>960-Width||Y>540-Height)
            throw new ArgumentException("Choose a supported measurement and a rectangle of at least 8 × 8 pixels inside the image.");
        if(!double.IsFinite(Threshold)||Threshold is <.01 or >1||Digits is <1 or >8||Decimals<0||Decimals>Digits)
            throw new ArgumentException("Check threshold, digit count and decimal places.");
        if(!double.IsFinite(Minimum)||!double.IsFinite(Maximum)||Minimum< -1e9||Maximum>1e9||Maximum<=Minimum||
            !double.IsFinite(AngleFrom)||!double.IsFinite(AngleTo)||Math.Abs(AngleFrom)>360||Math.Abs(AngleTo)>360||
            Math.Abs(AngleFrom-AngleTo) is <1 or >360)
            throw new ArgumentException("Choose an increasing value range and a sweep of 1–360 degrees.");
    }
}

internal sealed record InstrumentReading(double? Value,string? Text,double Confidence,bool Reliable,string Note,DateTime Utc,long Sequence);
internal sealed record InstrumentScan(InstrumentReading[] Readings,int Gaps,bool Truncated,double? Minimum,double? Maximum,
    int Reliable,int LongestStillMs,int BlankIntervals,int Restarts);
internal sealed record AlarmPulse(DateTime Utc,int DurationMs,double? FrequencyHz,double Peak,long Sequence,bool Partial);
internal sealed record AlarmScan(AlarmPulse[] Pulses,int Blocks,int Gaps,bool Truncated,double Peak,double? RepeatMs);

internal static partial class InstrumentReader
{
    // Do not retain images, recognized text or device information between requests.
    sealed class Pixels
    {
        internal readonly int W,H;
        internal readonly byte[] Light;
        internal readonly double R,G,B,Mean,Low,High;
        internal Pixels(Bitmap bitmap,InstrumentRegion region)
        {
            W=region.Width;H=region.Height;
            if(region.X>bitmap.Width-W||region.Y>bitmap.Height-H)
                throw new ArgumentException("The selected area is outside this camera frame. Check image size and calibration.");
            Light=new byte[W*H];
            var rect=new Rectangle(region.X,region.Y,W,H);
            var view=bitmap.LockBits(rect,ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
            var row=new byte[W*3];
            int r=0,g=0,b=0,sum=0;
            var hist=new int[256];
            try
            {
                for(int y=0;y<H;y++)
                {
                    Marshal.Copy(view.Scan0+y*view.Stride,row,0,row.Length);
                    for(int x=0;x<W;x++)
                    {
                        int k=x*3;
                        b+=row[k];g+=row[k+1];r+=row[k+2];
                        int l=(row[k]*19+row[k+1]*183+row[k+2]*54)>>8;
                        if(region.Dark)l=255-l;
                        Light[y*W+x]=(byte)l;
                        sum+=l;hist[l]++;
                    }
                }
            }
            finally{bitmap.UnlockBits(view);}
            double count=Light.Length;
            R=r/count;G=g/count;B=b/count;Mean=sum/count;
            int Percentile(int direction)
            {
                int i=direction==1?0:255,n=(int)(.005*count);
                while(n>=hist[i]){n-=hist[i];i+=direction;}
                return i;
            }
            Low=Percentile(1);High=Percentile(-1);
        }
        internal byte[] Signature()
        {
            int w=Math.Min(W,16),h=Math.Min(H,12);
            var result=new byte[w*h];
            for(int y=0;y<h;y++)
            for(int x=0;x<w;x++)
            {
                int sum=0,count=0;
                for(int v=y*H/h;v<(y+1)*H/h;v++)
                for(int u=x*W/w;u<(x+1)*W/w;u++){sum+=Light[v*W+u];count++;}
                result[y*w+x]=(byte)(sum/count);
            }
            return result;
        }
    }

    readonly record struct Estimate(double? Value,string? Text,double Confidence,string Note);
    static Estimate Unclear(string note)=>new(null,null,0,note);
    static double Unit(double n)=>Math.Clamp(n,0,1);
    static Estimate Measure(Pixels p,InstrumentRegion r)
    {
        var result=Unclear("Incomplete calibration. Verify the selected area.");
        switch(r.Kind)
        {
            case "dial":Dial(p,r,ref result);break;
            case "digits":Digits(p,r,ref result);break;
            case "ocr":Print(p,r,ref result);break;
            case "lamp":
                double peak=Math.Max(p.R,Math.Max(p.G,p.B));
                double level=r.Dark?1-peak/255:peak/255;
                string color=peak-Math.Min(p.R,Math.Min(p.G,p.B))<35?"white":
                    p.R>=peak?p.G>p.R*.44?"amber":"red":p.G>=peak?"green":"blue";
                string text=level<r.Threshold?"off":r.Dark?"on":color;
                if(Math.Abs(level-r.Threshold)<.05)return Unclear("Lamp level is too close to the threshold.");
                return new(level>=r.Threshold?1:0,text,Unit(.6+Math.Abs(level-r.Threshold)),"Color and state depend on ambient light.");
            case "brightness":return new(p.Mean/255,null,1,"Normalized mean luminance.");
            case "display":
                bool blank=p.Mean<r.Threshold*255&&p.High-p.Low<32;
                return new(p.Mean/255,blank?"blank":"visible",1,"A static image alone cannot confirm a frozen display.");
        }
        return result;
    }

    internal static InstrumentReading Read(MediaSample sample,InstrumentRegion region)=>ReadOne(sample,region,false,out _);
    static InstrumentReading ReadOne(MediaSample sample,InstrumentRegion region,bool compare,out byte[]? signature)
    {
        region.Validate();
        using var bitmap=MediaReview.Decode(sample);
        var p=new Pixels(bitmap,region);
        signature=compare?p.Signature():null;
        var result=Measure(p,region);
        return new(result.Value,result.Text,Math.Round(result.Confidence,3),result.Value.HasValue,result.Note,sample.Utc,sample.Sequence);
    }

    // Work only within an explicitly authorized ring or archive. Check revocation
    // around every sample read, including the final result and early empty return.
    static (int Gaps,bool Truncated) Window(IMediaSource source,MediaKind track,DateTime from,DateTime through,
        CancellationToken cancel,Func<bool>? allowed,Action<MediaSample,bool> consume)
    {
        bool sound=track==MediaKind.Audio;
        if(from.Kind!=DateTimeKind.Utc||through.Kind!=DateTimeKind.Utc||through<from||(through-from).TotalSeconds>(sound?60:30))
            throw new ArgumentException("Choose an ordered UTC interval within the measurement limit.");
        void Check()
        {
            cancel.ThrowIfCancellationRequested();
            if(allowed?.Invoke()==false)throw new InvalidDataException("Media access ended.");
        }
        Check();
        var sample=source.At(track,from);
        Check();
        if(sample==null||sample.Utc<from)sample=source.Next(track,sample?.Sequence??0);
        MediaSample? previous=null;
        int n=0,gaps=0;
        bool partial=false;
        while(sample!=null&&sample.Utc<=through)
        {
            Check();
            if(sound&&(through-sample.Utc).TotalMilliseconds<sample.DurationMs)break;
            if(n>=600){partial=true;break;}
            if(sample.Kind!=track||sample.Utc<from||!MediaArchiveFormat.Valid(sample)||
                previous!=null&&(sample.Utc<previous.Utc||sample.Sequence<=previous.Sequence))
                throw new InvalidDataException("Invalid media sequence.");
            bool gap=sample.Discontinuity||previous!=null&&(sample.Sequence!=previous.Sequence+1||
                (sample.Utc-previous.Utc).TotalMilliseconds>(sound?102:previous.DurationMs*1.6));
            if(gap)gaps++;
            if(n==0&&(sample.Utc-from).TotalMilliseconds>sample.DurationMs)partial=true;
            consume(sample,gap);
            Check();
            n++;
            previous=sample;
            if(sample.Utc==through||sound&&(through-sample.Utc).TotalMilliseconds==sample.DurationMs)break;
            sample=source.Next(track,sample.Sequence);
        }
        Check();
        if(previous==null||(through-previous.Utc).TotalMilliseconds>previous.DurationMs*(sound?2:1.6))partial=true;
        return(gaps,partial);
    }

    internal static InstrumentScan Scan(IMediaSource source,InstrumentRegion region,DateTime from,DateTime through,
        CancellationToken cancel,Func<bool>? allowed=null)
    {
        region.Validate();
        List<InstrumentReading> values=[];
        byte[]? anchor=null;
        DateTime anchorUtc=default;
        bool visible=false,blank=false;
        int still=0,blanks=0,restarts=0;
        var state=Window(source,MediaKind.Video,from,through,cancel,allowed,(sample,gap)=>{
            var reading=ReadOne(sample,region,region.Kind=="display",out var signature);
            values.Add(reading);
            if(signature==null)return;
            if(gap){anchor=null;visible=blank=false;}
            int delta=0;
            if(anchor!=null)for(int i=0;i<signature.Length;i++)delta+=Math.Abs(signature[i]-anchor[i]);
            if(anchor==null||delta>signature.Length*2){anchor=signature;anchorUtc=sample.Utc;}
            else still=Math.Max(still,(int)(sample.Utc-anchorUtc).TotalMilliseconds);
            if(reading.Text=="blank")
            {
                if(!blank)blanks++;
                blank=true;
            }
            else
            {
                if(blank&&visible)restarts++;
                visible=true;blank=false;
            }
        });
        var numbers=values.Where(x=>x.Reliable).Select(x=>x.Value).ToArray();
        return new(values.ToArray(),state.Gaps,state.Truncated,numbers.Min(),numbers.Max(),numbers.Length,still,blanks,restarts);
    }

    internal static AlarmScan Sound(IMediaSource source,DateTime from,DateTime through,double threshold,double? frequencyHz,
        CancellationToken cancel,Func<bool>? allowed=null)
    {
        if(!double.IsFinite(threshold)||threshold is <.001 or >1||
            frequencyHz is {} f&&(!double.IsFinite(f)||f is <30 or >7900))
            throw new ArgumentException("Set a normalized peak of 0.001–1 and a frequency of 30–7900 Hz.");
        List<AlarmPulse> pulses=[];
        MediaSample? first=null;
        int blocks=0,count=0,tones=0;
        double peak=0,loudest=0,sum=0;
        bool edge=false;
        void End(bool partial)
        {
            if(first==null)return;
            pulses.Add(new(first.Utc,100*count,tones>0?Math.Round(sum/tones,1):null,loudest,first.Sequence,partial||edge));
            first=null;count=tones=0;loudest=sum=0;
        }
        var state=Window(source,MediaKind.Audio,from,through,cancel,allowed,(sample,gap)=>{
            if(gap)End(true);
            var volume=MediaAudio.Level(sample.Data);
            peak=Math.Max(peak,volume.Peak);
            double? hz=volume.Peak>=threshold?MediaHealth.Spectrum(sample.Data).Hz:null;
            if(volume.Peak>=threshold&&(!frequencyHz.HasValue||hz.HasValue&&Math.Abs(hz.Value-frequencyHz.Value)<=25))
            {
                if(first==null){first=sample;edge=gap||blocks==0;}
                if(volume.Clipped>0)edge=true;
                loudest=Math.Max(loudest,volume.Peak);
                count++;
                if(hz.HasValue){sum+=hz.Value;tones++;}
            }
            else End(false);
            blocks++;
        });
        End(true);
        var times=pulses.Where(p=>!p.Partial).Select(p=>p.Utc).ToArray();
        double? repeat=times.Length>=2&&state.Gaps==0&&!state.Truncated?
            (times[^1]-times[0]).TotalMilliseconds/(times.Length-1):null;
        return new(pulses.ToArray(),blocks,state.Gaps,state.Truncated,peak,repeat);
    }
}
