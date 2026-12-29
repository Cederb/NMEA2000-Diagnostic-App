using System;
using System.Drawing;
using System.IO;

namespace Nmea.Diagnostics;

internal static class MediaReview
{
    internal static MediaSample? Current(IMediaSource source,MediaKind kind,DateTime target,bool live)
    {
        if(source.At(kind,target) is not {} sample)return null;
        int maximum=kind==MediaKind.Video?250:live?350:sample.DurationMs;
        return (target-sample.Utc).TotalMilliseconds<maximum?sample:null;
    }

    // Validate baseline JPEG dimensions before GDI+ decodes any payload, including live frames.
    internal static Bitmap Decode(MediaSample frame)
    {
        if(frame.Kind!=MediaKind.Video || !MediaArchiveFormat.Valid(frame))
            throw new InvalidDataException("Invalid or unrecognized camera frame.");
        using var buffer=new MemoryStream(frame.Data,false);
        using var image=Image.FromStream(buffer,false,true);
        if(!MediaArchiveFormat.FrameSize(image.Width,image.Height))throw new InvalidDataException("Unexpected camera frame dimensions.");
        return new Bitmap(image);
    }

    internal static byte[] Clip(IMediaSource source,DateTime target)
    {
        var block=Current(source,MediaKind.Audio,target,false);
        if(block==null)throw new InvalidDataException("No microphone sample at this time.");
        using var pcm=new MemoryStream();
        int skip=Math.Clamp((int)((target-block.Utc).TotalSeconds*16000)*2,0,3198);
        while(true)
        {
            pcm.Write(block.Data,skip,Math.Min(block.Data.Length-skip,64000-(int)pcm.Length));
            if(pcm.Length>=64000)break;
            skip=0;
            var next=source.Next(MediaKind.Audio,block.Sequence);
            if(next==null||next.Sequence!=block.Sequence+1||next.Discontinuity||
                Math.Abs((next.Utc-block.Utc).TotalMilliseconds-block.DurationMs)>2)break;
            block=next;
        }
        return MediaAudio.Wav(pcm.ToArray());
    }
}
