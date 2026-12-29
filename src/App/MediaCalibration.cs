using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Nmea.Diagnostics;

internal sealed record MeasuredDelay(int? Milliseconds,string Note)
{
    internal string Display=>Milliseconds is {} n?$"{n} ms · {Note}":Note;
}
internal sealed record MediaDelays(int? Camera,int? Microphone);

// Use an independently timed, isolated reference in a recording, never a
// device under test. Restore any prior correction before comparing clocks.
internal static class MediaCalibration
{
    internal static double Brightness(MediaSample sample)
    {
        using var image=MediaReview.Decode(sample);
        // Average a grid across the middle half, avoiding letterbox bars.
        double luminance=0;
        for(int y=1;y<=8;y++)
        for(int x=1;x<=12;x++)
        {
            var color=image.GetPixel(image.Width/4+image.Width*x/26,image.Height/4+image.Height*y/18);
            luminance+=(0.2126*color.R+0.7152*color.G+0.0722*color.B)/255;
        }
        return luminance/96;
    }

    internal static MeasuredDelay Measure(IMediaSource source,MediaKind kind,DateTime referenceUtc,int correctionMs,
        CancellationToken cancel=default)
    {
        if(referenceUtc.Kind!=DateTimeKind.Utc||correctionMs is <0 or >5000)
            throw new ArgumentOutOfRangeException(nameof(referenceUtc));
        if(source.Track(kind)==null)return new(null,"No track");
        bool video=kind==MediaKind.Video;
        var origin=referenceUtc.AddMilliseconds(-correctionMs);
        var baseline=origin.AddMilliseconds(-500);
        MediaSample? sample=source.At(kind,baseline);
        if(sample==null)return new(null,"Need 0.5 s of baseline before the pulse");
        double highest=0;
        int n=0;
        for(int i=0;i<148 && sample!=null;i++)
        {
            cancel.ThrowIfCancellationRequested();
            double elapsed=(sample.Utc-origin).TotalMilliseconds;
            if(elapsed>5000)break;
            if(video)
            {
                double luminance=Brightness(sample);
                if(elapsed<0){highest=Math.Max(highest,luminance);n++;}
                else if(n>=3&&luminance>=highest+0.18)
                    return new((int)Math.Round(elapsed),$"First bright frame · nominal {sample.DurationMs} ms interval");
            }
            else
            {
                // Check 10 ms RMS windows. Skip the window crossing the marker
                // for baseline estimation. It may already include the pulse.
                for(int offset=0;offset<100;offset+=10)
                {
                    double time=elapsed+offset;
                    if(time>5000)break;
                    double level=MediaAudio.Level(sample.Data.AsSpan(offset*32,320).ToArray()).Rms;
                    if(time<=-10){highest=Math.Max(highest,level);n++;}
                    else if(n>=30 && level>=Math.Max(0.01,highest*4))
                        return new((int)Math.Round(Math.Max(0,time)),"First strong sound · 10 ms window");
                }
            }
            var next=source.Next(kind,sample.Sequence);
            if(next!=null&&(next.Discontinuity||next.Sequence!=sample.Sequence+1||
                (next.Utc-sample.Utc).TotalMilliseconds>(video?2*sample.DurationMs:101)))
                return new(null,"Gap before a reliable pulse");
            sample=next;
        }
        return new(null,video?"No clear flash in the available 5 s window":"No clear sound in the available 5 s window");
    }

    internal static (int? Delay,string Text) Summary(IEnumerable<int?> values)
    {
        var sorted=values.OfType<int>().Order().ToArray();
        if(sorted.Length==0)return (null,"No measurement");
        int median=(sorted[(sorted.Length-1)/2]+sorted[sorted.Length/2]+1)/2;
        return (median,sorted.Length==1?$"{median} ms · one trial":
            $"{median} ms median · {sorted.Length} trials · range {sorted[0]}–{sorted[^1]} ms");
    }
}
