using System;
using System.IO;
using System.Threading;

namespace Nmea.Diagnostics;

internal sealed partial class AgentSession
{
    // Bounded pull from the existing authorized ring/archive. No device controls,
    // alternate files, raw media in the result or image/speech interpretation.
    static MediaRead MediaEvent(MediaAccess access,MediaKind track,AgentCall call,DateTime cursor,CancellationToken cancel)
    {
        bool video=track==MediaKind.Video;
        string kind=call.Get("kind")!;
        int delay=access.Live?(video?access.VideoDelayMs:access.AudioDelayMs):0;
        var end=cursor.AddTicks(-Math.Min(cursor.Ticks,TimeSpan.TicksPerMillisecond*delay));
        var start=end.AddTicks(-Math.Min(end.Ticks,TimeSpan.TicksPerMillisecond*call.Int("windowMs")));
        bool clipped=start<access.Start;
        if(clipped)start=access.Start;
        double threshold=call.Number("threshold");
        double? frequency=call.Arguments.TryGetProperty("frequencyHz",out var f)?f.GetDouble():null;
        var source=access.Source;
        var lane=source.Track(track);
        if(lane==null||end<=start)return new(new{access.StreamId,kind,state="waiting",samples=0});
        var first=source.At(track,start);
        var sample=first==null?source.Next(track,0):first.Utc==start?first:source.Next(track,first.Sequence);
        double? baseline=null;
        MediaSample? previous=null;
        int n=0;
        bool interrupted=false;
        while(sample!=null&&sample.Utc<=end&&n<128)
        {
            cancel.ThrowIfCancellationRequested();
            if(!access.Valid()||sample.Kind!=track||sample.Utc<start||!MediaArchiveFormat.Valid(sample))
                throw new InvalidDataException("Unavailable evidence.");
            if(!video && end-sample.Utc<TimeSpan.FromMilliseconds(sample.DurationMs))break;
            if(sample.Discontinuity||previous!=null&&(sample.Sequence!=previous.Sequence+1||
                (sample.Utc-previous.Utc).TotalMilliseconds>(video?previous.DurationMs*2:101)))
            {
                interrupted=true;
                baseline=null;
            }
            n++;
            double? hz=null;
            double level;
            if(video)
            {
                double light=MediaCalibration.Brightness(sample);
                baseline??=light;
                level=Math.Abs(light-baseline.Value);
            }
            else
            {
                level=MediaAudio.Level(sample.Data).Peak;
                if(level>=threshold)hz=MediaHealth.Spectrum(sample.Data).Hz;
            }
            if(level>=threshold&&(!frequency.HasValue||hz.HasValue&&Math.Abs(hz.Value-frequency.Value)<=25))
                return new(new{access.StreamId,kind,state="detected",samples=n,fromUtc=start,throughUtc=end,
                    sampleUtc=sample.Utc,sample.Sequence,sample.DurationMs,level,dominantHz=hz,
                    gap=interrupted,clipped=clipped||lane.Start>start,
                    timing=video?"Brightness changed from this segment’s first frame. Inspect the image to identify the cause.":
                        "First matching 100 ms block. Verify the sound and its source before attributing an alarm."});
            previous=sample;
            sample=source.Next(track,sample.Sequence);
        }
        bool incomplete=clipped||interrupted||n>=128||n==0||lane.Start>start||previous==null||
            (end-previous.Utc).TotalMilliseconds>previous.DurationMs*2;
        return new(new{access.StreamId,kind,state=incomplete?"incomplete":"no_match",samples=n,fromUtc=start,throughUtc=end,
            gap=interrupted,clipped=clipped||lane.Start>start,
            note="No matching observation in the samples checked. This does not establish that the device failed."});
    }
}
