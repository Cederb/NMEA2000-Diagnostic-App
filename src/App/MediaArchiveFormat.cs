using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using static System.Buffers.Binary.BinaryPrimitives;

namespace Nmea.Diagnostics;

// One sorted list per source. Capture callbacks from different devices can
// arrive in either order. The physical positions are in callback order.
// The 64 GiB bound leaves the top bit free for the discontinuity flag.
internal readonly record struct MediaEntry(long Sequence,long Ticks,long Position)
{
    internal MediaEntry(MediaSample sample,long offset):this(sample.Sequence,sample.Utc.Ticks,
        sample.Discontinuity?offset|long.MinValue:offset) { }
    internal long Offset=>Position&long.MaxValue;
    internal bool Gap=>Position<0;
}
internal sealed class MediaIndex
{
    internal readonly List<MediaEntry> Rows=[];
    internal long Dropped,Gaps;
    internal long Missing=>Rows.Count==0?0:Rows[^1].Sequence-Rows[0].Sequence+1-Rows.Count;
    internal void Add(MediaEntry row)
    {
        if(row.Sequence<=0 || row.Ticks<=0 || row.Ticks>DateTime.MaxValue.Ticks-TimeSpan.TicksPerSecond ||
            (Rows.Count!=0 && (Rows[^1].Sequence>=row.Sequence || Rows[^1].Ticks>row.Ticks || Rows[^1].Offset>=row.Offset)))
            throw new InvalidDataException("Invalid media sequence, time or position.");
        Rows.Add(row);
        if(row.Gap)Gaps++;
    }
    internal void Clear()
    {
        Rows.Clear();Rows.TrimExcess();
        Dropped=Gaps=0;
    }
    internal void Truncate(long offset)
    {
        int n=Rows.FindIndex(r=>r.Offset>=offset);
        if(n<0)return;
        for(int i=n;i<Rows.Count;i++)if(Rows[i].Gap)Gaps--;
        Rows.RemoveRange(n,Rows.Count-n);
        Dropped=Missing;
    }
}

// v1 layout, little endian. Independent checksums allow prefix recovery without
// the seek table. The table and completion marker share their own checksum.
internal static class MediaArchiveFormat
{
    internal const int MaxSamples=2_097_152,MaxVideo=384*1024,AudioBytes=3200,DurationMs=100;
    internal const long MaxBytes=64L*1024*1024*1024;
    const int Digest=32,RecordHeader=32;
    internal const int HeaderSize=32+Digest,RecordOverhead=RecordHeader+Digest,RowSize=24,FooterSize=48+Digest;

    internal static string Companion(string path,Guid runId)
    {
        string file=MarineManifest.Base(path);
        if(runId==Guid.Empty || !file.EndsWith(".marine",StringComparison.OrdinalIgnoreCase) ||
            file.StartsWith(@"\\",StringComparison.Ordinal) || (OperatingSystem.IsWindows() && file.AsSpan(2).Contains(':')) ||
            new DriveInfo(Path.GetPathRoot(file)!).DriveType==DriveType.Network)
            throw new InvalidDataException("Media requires an original local recording.");
        for(var dir=Directory.GetParent(file);dir!=null;dir=dir.Parent)
            if((dir.Attributes&FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException("Media does not follow directory links.");
        return file+".media";
    }

    internal static void WriteHeader(Stream stream,Guid runId,int videoDelayMs,int audioDelayMs)
    {
        Span<byte> header=stackalloc byte[HeaderSize];
        "MARAV001"u8.CopyTo(header);
        runId.TryWriteBytes(header[8..]);
        WriteInt32LittleEndian(header[24..],videoDelayMs);
        WriteInt32LittleEndian(header[28..],audioDelayMs);
        SHA256.HashData(header[..32],header[32..]);
        stream.Write(header);
    }

    internal static (int Video,int Audio) VerifyHeader(Stream stream,Guid runId)
    {
        Span<byte> header=stackalloc byte[HeaderSize];
        stream.ReadExactly(header);
        int video=ReadInt32LittleEndian(header[24..]),audio=ReadInt32LittleEndian(header[28..]);
        if(!header[..8].SequenceEqual("MARAV001"u8) || new Guid(header[8..24])!=runId ||
            video is <0 or >5000 || audio is <0 or >5000 ||
            !SHA256.HashData(header[..32]).AsSpan().SequenceEqual(header[32..]))
            throw new InvalidDataException("Unsupported, damaged or mismatched media companion.");
        return (video,audio);
    }

    internal static bool FrameSize(int width,int height)=>(width,height) is (320,180) or (640,360) or (960,540);
    static bool ValidDuration(bool video,int ms)=>video?ms is 50 or 100 or 125:ms==DurationMs;

    // Restrict untrusted playback to the baseline JPEG profile emitted by the
    // camera pipeline. Check encoded dimensions before handing data to GDI+.
    static bool Video(ReadOnlySpan<byte> bytes)
    {
        if(bytes.Length is <4 or >MaxVideo || ReadUInt16BigEndian(bytes)!=0xffd8 || ReadUInt16BigEndian(bytes[^2..])!=0xffd9)return false;
        bytes=bytes[2..^2];
        bool frame=false;
        while(bytes.Length>=4 && bytes[0]==0xff)
        {
            byte marker=bytes[1];
            int n=ReadUInt16BigEndian(bytes[2..]);
            bytes=bytes[2..];
            if(n<2 || n>bytes.Length)return false;
            if(marker==0xc0)
            {
                if(frame || n!=17 || bytes[2]!=8 || bytes[7]!=3 ||
                    !FrameSize(ReadUInt16BigEndian(bytes[5..]),ReadUInt16BigEndian(bytes[3..])))return false;
                frame=true;
            }
            else if(marker==0xda)
            {
                if(!frame || n!=12 || bytes[2]!=3 || bytes.Length<=n)return false;
                // A single interleaved scan can contain stuffed bytes and
                // restart markers, never a second frame or a new height.
                var scan=bytes[n..];
                int next;
                while((next=scan.IndexOf((byte)0xff))>=0)
                {
                    if(next+1>=scan.Length || scan[next+1] is not (0 or >=0xd0 and <=0xd7))return false;
                    scan=scan[(next+2)..];
                }
                return true;
            }
            else if(marker is not (0xc4 or 0xdb or 0xdd or >=0xe0 and <=0xef or 0xfe))return false;
            bytes=bytes[n..];
        }
        return false;
    }

    internal static bool Valid(MediaSample s)=>s.Sequence>0 && s.Utc.Kind==DateTimeKind.Utc &&
        s.Utc.Ticks>0 && s.Utc.Ticks<=DateTime.MaxValue.Ticks-TimeSpan.TicksPerSecond && ValidDuration(s.Kind==MediaKind.Video,s.DurationMs) &&
        (s.Kind==MediaKind.Video?Video(s.Data):s.Kind==MediaKind.Audio && s.Data.Length==AudioBytes);

    internal static void WriteRecord(Stream stream,MediaSample sample,Span<byte> scratch)
    {
        var body=scratch[..(RecordHeader+sample.Data.Length)];
        (sample.Kind==MediaKind.Video?"VJPG"u8:"APCM"u8).CopyTo(body);
        WriteInt64LittleEndian(body[4..],sample.Sequence);
        WriteInt64LittleEndian(body[12..],sample.Utc.Ticks);
        WriteInt32LittleEndian(body[20..],sample.DurationMs);
        WriteInt32LittleEndian(body[24..],sample.Data.Length);
        WriteInt32LittleEndian(body[28..],sample.Discontinuity?1:0);
        sample.Data.CopyTo(body[RecordHeader..]);
        SHA256.HashData(body,scratch[body.Length..]);
        stream.Write(scratch[..(body.Length+Digest)]);
    }

    internal static MediaSample ReadRecord(Stream stream,Span<byte> scratch,bool includeData)
    {
        var header=scratch[..RecordHeader];
        stream.ReadExactly(header);
        bool video=header[..4].SequenceEqual("VJPG"u8);
        int length=ReadInt32LittleEndian(header[24..]),flags=ReadInt32LittleEndian(header[28..]);
        long ticks=ReadInt64LittleEndian(header[12..]),seq=ReadInt64LittleEndian(header[4..]);
        int duration=ReadInt32LittleEndian(header[20..]);
        if((!video && !header[..4].SequenceEqual("APCM"u8)) || !ValidDuration(video,duration) ||
            (video?length is <4 or >MaxVideo:length!=AudioBytes) || flags is <0 or >1 ||
            ticks<=0 || ticks>DateTime.MaxValue.Ticks-TimeSpan.TicksPerSecond || seq<=0)
            throw new InvalidDataException("Invalid media sample header.");
        stream.ReadExactly(scratch.Slice(RecordHeader,length+Digest));
        var data=scratch.Slice(RecordHeader,length);
        Span<byte> hash=stackalloc byte[Digest];
        SHA256.HashData(scratch[..(RecordHeader+length)],hash);
        if(!hash.SequenceEqual(scratch.Slice(RecordHeader+length,Digest)) || (video && !Video(data)))
            throw new InvalidDataException("Damaged media sample.");
        return new(video?MediaKind.Video:MediaKind.Audio,seq,new DateTime(ticks,DateTimeKind.Utc),duration,
            includeData?data.ToArray():[],flags!=0);
    }

    internal static void Seal(Stream stream,Guid id,MediaIndex video,MediaIndex audio)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> buffer=stackalloc byte[RowSize*128];
        foreach(var track in new[]{video,audio})
        {
            int written=0;
            foreach(var row in track.Rows)
            {
                WriteInt64LittleEndian(buffer[written..],row.Sequence);
                WriteInt64LittleEndian(buffer[(written+8)..],row.Ticks);
                WriteInt64LittleEndian(buffer[(written+16)..],row.Position);
                written+=RowSize;
                if(written==buffer.Length){stream.Write(buffer);hash.AppendData(buffer);written=0;}
            }
            stream.Write(buffer[..written]);
            hash.AppendData(buffer[..written]);
        }
        Span<byte> footer=stackalloc byte[FooterSize];
        "MAVEND01"u8.CopyTo(footer);
        id.TryWriteBytes(footer[8..]);
        WriteInt32LittleEndian(footer[24..],video.Rows.Count);
        WriteInt32LittleEndian(footer[28..],audio.Rows.Count);
        WriteInt64LittleEndian(footer[32..],video.Dropped);
        WriteInt64LittleEndian(footer[40..],audio.Dropped);
        hash.AppendData(footer[..48]);
        hash.GetHashAndReset(footer[48..]);
        stream.Write(footer);
    }

    internal static void LoadIndex(Stream stream,Guid id,MediaIndex video,MediaIndex audio,CancellationToken cancel)
    {
        if(stream.Length<FooterSize+HeaderSize)throw new InvalidDataException("Missing media index.");
        stream.Position=stream.Length-FooterSize;
        Span<byte> footer=stackalloc byte[FooterSize];
        stream.ReadExactly(footer);
        int nv=ReadInt32LittleEndian(footer[24..]),na=ReadInt32LittleEndian(footer[28..]);
        long total=(long)nv+na;
        long end=stream.Length-FooterSize-total*RowSize;
        if(!footer[..8].SequenceEqual("MAVEND01"u8) || new Guid(footer[8..24])!=id ||
            nv<0 || na<0 || total>MaxSamples || end<HeaderSize+total*RecordOverhead+(long)na*AudioBytes+4L*nv)
            throw new InvalidDataException("Invalid media index bounds.");
        stream.Position=end;
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> buffer=stackalloc byte[RowSize*128];
        foreach(var track in new[]{video,audio})
        {
            int count=track==video?nv:na;
            track.Rows.EnsureCapacity(count);
            while(count>0)
            {
                cancel.ThrowIfCancellationRequested();
                var block=buffer[..Math.Min(count*RowSize,buffer.Length)];
                stream.ReadExactly(block);
                hash.AppendData(block);
                while(!block.IsEmpty)
                {
                    track.Add(new(ReadInt64LittleEndian(block),ReadInt64LittleEndian(block[8..]),ReadInt64LittleEndian(block[16..])));
                    count--;block=block[RowSize..];
                }
            }
            track.Dropped=ReadInt64LittleEndian(footer[(track==video?32:40)..]);
            if(track.Dropped<track.Missing)throw new InvalidDataException("Invalid media loss count.");
        }
        hash.AppendData(footer[..48]);
        if(!hash.GetHashAndReset().AsSpan().SequenceEqual(footer[48..]))throw new InvalidDataException("Damaged media index.");
        // Check the two tracks together so no entries can overlap or point
        // outside the record area, without reading gigabytes of JPEG payloads.
        int v=0,a=0;
        long NextOffset()=>Math.Min(v<nv?video.Rows[v].Offset:end,a<na?audio.Rows[a].Offset:end);
        if(NextOffset()!=HeaderSize)throw new InvalidDataException("Invalid media start.");
        while(v<nv || a<na)
        {
            cancel.ThrowIfCancellationRequested();
            bool camera=a==na || (v<nv && video.Rows[v].Offset<audio.Rows[a].Offset);
            long current=camera?video.Rows[v++].Offset:audio.Rows[a++].Offset;
            long size=NextOffset()-current-RecordOverhead;
            if(current<HeaderSize || current>=end || (camera?size is <4 or >MaxVideo:size!=AudioBytes))
                throw new InvalidDataException("Invalid media record positions.");
        }
    }
}
