using System;
using System.Linq;
using System.Threading;

namespace Nmea.Diagnostics;

internal sealed partial class AgentSession
{
    internal static InstrumentRegion MeasureRegion(AgentCall call)
    {
        if(call.Get("preset") is string preset)
            return InstrumentRegion.Example.FirstOrDefault(x=>x.Kind==preset)??throw new ArgumentException("Unknown instrument preset.");
        double N(string name,double fallback)=>call.Arguments.TryGetProperty(name,out var v)?v.GetDouble():fallback;
        return new InstrumentRegion(call.Get("kind")!,call.Int("x"),call.Int("y"),call.Int("width"),call.Int("height"),
            N("minimum",0),N("maximum",100),N("angleFrom",-135),N("angleTo",135),
            call.Int("digits",3),call.Int("decimals",1),call.Flag("dark"),N("threshold",.4));
    }

    // Work on the already-authorized source. There is deliberately no device,
    // calibration-file or capture-path argument. ExecuteMediaAsync rechecks the
    // grant before returning even a derived measurement.
    static MediaRead ReadInstrument(MediaAccess access,MediaKind track,AgentCall call,DateTime cursor,CancellationToken cancel)
    {
        const int pageSize=16;
        cancel.ThrowIfCancellationRequested();
        if(!access.Valid())return new(Denied());
        if(access.Live&&call.Arguments.TryGetProperty("offset",out _))
            return new(AgentReply.Error("invalid_arguments","Use offsets only while reviewing recorded media."));
        bool video=track==MediaKind.Video;
        var source=access.Source;
        var lane=source.Track(track);
        int window=call.Int("windowMs"),offset=call.Int("offset");
        int delay=access.Live?(video?access.VideoDelayMs:access.AudioDelayMs):0;
        var end=cursor.AddTicks(-Math.Min(cursor.Ticks,TimeSpan.TicksPerMillisecond*delay));
        var from=end.AddTicks(-Math.Min(end.Ticks,TimeSpan.TicksPerMillisecond*window));
        MediaRead MissingObservation()=>new(new{access.StreamId,state=access.Live&&lane==null?"waiting":"incomplete",
            throughUtc=end,note="No usable sample at this time. Check authorized tracks, timing and retained coverage."});
        if(lane==null||end<access.Start||end<lane.Start)return MissingObservation();
        var start=new[]{from,access.Start,lane.Start}.Max();
        bool clipped=start>from;
        if(!video)
        {
            if((end-start).TotalMilliseconds<100)return MissingObservation();
            double threshold=call.Arguments.TryGetProperty("threshold",out var t)?t.GetDouble():.1;
            double? frequency=call.Arguments.TryGetProperty("frequencyHz",out var hz)?hz.GetDouble():null;
            var scan=InstrumentReader.Sound(source,start,end,threshold,frequency,cancel,access.Valid);
            if(!access.Valid())return new(Denied());
            bool incomplete=clipped||scan.Truncated||scan.Gaps>0||scan.Blocks==0||(end-lane.End).TotalMilliseconds>200;
            var items=scan.Pulses.Skip(offset).Take(pageSize).ToArray();
            int total=scan.Pulses.Length;
            bool hasMore=offset+items.Length<total;
            return new(new{access.StreamId,kind="audio",state=total>0?"detected":incomplete?"incomplete":"no_match",
                fromUtc=start,throughUtc=end,clipped,incomplete,trackIncomplete=lane.Incomplete,
                scan.Gaps,scan.Truncated,scan.Blocks,scan.Peak,scan.RepeatMs,items,total,returned=items.Length,hasMore,
                nextOffset=hasMore?offset+items.Length:(int?)null,
                note="Each pulse uses 100 ms microphone blocks. Check partial pulses and independently verify the sound source."});
        }
        var region=MeasureRegion(call);
        object? Compare(InstrumentReading? value,bool complete)
        {
            if(!call.Arguments.TryGetProperty("expected",out var expected))return null;
            double reference=expected.GetDouble(),tolerance=call.Number("tolerance");
            double? error=value is {Reliable:true,Value:double measured}&&double.IsFinite(measured)&&complete?measured-reference:null;
            return new{expected=reference,tolerance,error,
                outcome=error==null?"Inconclusive":Math.Abs(error.Value)<=tolerance?"Pass":"Fail",
                basis="Final reliable frame at the requested time against the supplied reference."};
        }
        try
        {
            if(window==0)
            {
                var sample=source.At(track,end);
                if(sample==null||sample.Kind!=track||sample.Utc<access.Start||sample.Utc>end||
                    (end-sample.Utc).TotalMilliseconds>=250||!MediaArchiveFormat.Valid(sample))return MissingObservation();
                if(!access.Valid())return new(Denied());
                var reading=InstrumentReader.Read(sample,region);
                return new(new{access.StreamId,kind=region.Kind,state=reading.Reliable?"measured":"uncertain",throughUtc=end,
                    reading,comparison=Compare(reading,true),sample.Discontinuity,trackIncomplete=lane.Incomplete,
                    note="Verify region, scale and image. Readings are calibrated estimates."});
            }
            if(start>=end)return MissingObservation();
            var scan=InstrumentReader.Scan(source,region,start,end,cancel,access.Valid);
            if(!access.Valid())return new(Denied());
            var items=scan.Readings.Skip(offset).Take(pageSize).ToArray();
            int total=scan.Readings.Length;
            var last=scan.Readings.LastOrDefault();
            bool hasMore=offset+items.Length<total;
            bool incomplete=clipped||scan.Truncated||scan.Gaps>0||last==null||last.Utc>end||
                (end-last.Utc).TotalMilliseconds>=250;
            return new(new{access.StreamId,kind=region.Kind,state=incomplete?"incomplete":last?.Reliable==true?"measured":"uncertain",
                fromUtc=start,throughUtc=end,clipped,incomplete,trackIncomplete=lane.Incomplete,
                scan.Gaps,scan.Truncated,scan.Minimum,scan.Maximum,scan.Reliable,scan.LongestStillMs,scan.BlankIntervals,scan.Restarts,
                reading=last,comparison=Compare(last,!incomplete),items,total,returned=items.Length,hasMore,
                nextOffset=hasMore?offset+items.Length:(int?)null,
                note="Check calibration and the sample images. A static image, dark interval or transition does not identify a device fault."});
        }
        catch(ArgumentException)
        {
            return new(AgentReply.Error("invalid_arguments","Verify the original frame size and region calibration."));
        }
    }
}
