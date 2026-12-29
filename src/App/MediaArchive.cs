using System;
using System.IO;
using System.Threading;
using static Nmea.Diagnostics.MediaArchiveFormat;

namespace Nmea.Diagnostics;

// Keep one read-only handle for the entire grant/replay lifetime. A file
// replacement or a later recording can never change the source of a request.
internal sealed class MediaArchive : IMediaSource,IDisposable
{
    readonly object gate=new();
    readonly FileStream stream;
    readonly byte[] scratch=new byte[MaxVideo+RecordOverhead];
    readonly MediaIndex video=new(),audio=new();
    bool disposed;
    volatile bool incomplete;
    internal bool Incomplete=>incomplete;
    internal int VideoDelayMs {get;}
    internal int AudioDelayMs {get;}

    internal static MediaArchive? Open(string path,Guid runId,CancellationToken cancel=default)
    {
        cancel.ThrowIfCancellationRequested();
        string file=Companion(path,runId);
        FileStream input;
        try
        {
            if((File.GetAttributes(file)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
                throw new InvalidDataException("A media companion must be a regular file.");
            input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.RandomAccess);
        }
        catch(FileNotFoundException){return null;}
        try {return new MediaArchive(input,runId,cancel);}
        catch {input.Dispose();throw;}
    }

    MediaArchive(FileStream input,Guid runId,CancellationToken cancel)
    {
        stream=input;
        if(stream.Length is <HeaderSize or >MaxBytes)throw new InvalidDataException("Invalid media file size.");
        (VideoDelayMs,AudioDelayMs)=VerifyHeader(stream,runId);
        try {LoadIndex(stream,runId,video,audio,cancel);}
        catch(Exception ex) when(ex is InvalidDataException or EndOfStreamException)
        {
            incomplete=true;
            video.Clear();audio.Clear();
            stream.Position=HeaderSize;
            // A torn final record or index must never cause us to resynchronize
            // on an arbitrary byte pattern in the remaining private payload.
            while(stream.Position<stream.Length && video.Rows.Count+audio.Rows.Count<MaxSamples)
            {
                cancel.ThrowIfCancellationRequested();
                long offset=stream.Position;
                try
                {
                    var sample=ReadRecord(stream,scratch,false);
                    Index(sample.Kind).Add(new(sample,offset));
                }
                catch(Exception bad) when(bad is InvalidDataException or EndOfStreamException)
                {
                    if(offset==HeaderSize)throw new InvalidDataException("No valid media samples could be recovered.",bad);
                    break;
                }
            }
            video.Dropped=video.Missing;audio.Dropped=audio.Missing;
        }
    }

    MediaIndex Index(MediaKind kind)=>kind switch
    {
        MediaKind.Video=>video,MediaKind.Audio=>audio,_=>throw new ArgumentOutOfRangeException(nameof(kind))
    };

    public MediaTrack? Track(MediaKind kind)
    {
        lock(gate)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            var track=Index(kind);
            var rows=track.Rows;
            if(rows.Count==0)return null;
            return new(rows[0].Sequence,rows[^1].Sequence,new(rows[0].Ticks,DateTimeKind.Utc),
                new(rows[^1].Ticks,DateTimeKind.Utc),rows.Count,track.Dropped,incomplete,track.Gaps);
        }
    }

    public MediaSample? At(MediaKind kind,DateTime utc)=>Seek(kind,utc.Ticks,true);
    public MediaSample? Next(MediaKind kind,long afterSequence)=>Seek(kind,afterSequence,false);

    MediaSample? Seek(MediaKind kind,long target,bool time)
    {
        lock(gate)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            var rows=Index(kind).Rows;
            int low=0,high=rows.Count;
            while(low<high)
            {
                int mid=(low+high)/2;
                long key=time?rows[mid].Ticks:rows[mid].Sequence;
                if(key<=target)low=mid+1;else high=mid;
            }
            int found=time?low-1:low;
            if(found<0 || found>=rows.Count)return null;
            var entry=rows[found];
            try
            {
                stream.Position=entry.Offset;
                var sample=ReadRecord(stream,scratch,true);
                if(sample.Kind!=kind || sample.Sequence!=entry.Sequence || sample.Utc.Ticks!=entry.Ticks || sample.Discontinuity!=entry.Gap)
                    throw new InvalidDataException("Media sample does not match the index.");
                return sample;
            }
            catch(Exception ex) when(ex is InvalidDataException or EndOfStreamException)
            {
                incomplete=true;
                video.Truncate(entry.Offset);audio.Truncate(entry.Offset);
                throw new InvalidDataException("Damaged media sample. Only the earlier recording is available.",ex);
            }
        }
    }

    public void Dispose()
    {
        lock(gate)
        {
            if(disposed)return;
            disposed=true;
            stream.Dispose();
            video.Clear();audio.Clear();
            Array.Clear(scratch);
        }
    }
}
