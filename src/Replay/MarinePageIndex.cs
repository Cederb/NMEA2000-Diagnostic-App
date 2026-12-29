using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;

namespace Nmea.Diagnostics;

// A set can exceed the old array limit. Keep a sparse per-lane directory and
// decode one small page per active lane while merging by packet UTC. This also
// covers uneven inputs whose receive order differs from timestamp order.
internal sealed class MarinePageIndex
{
    const int Window=128*1024;
    sealed record Page(string File,long Offset,int Length,byte[] Digest);
    readonly Dictionary<string,List<Page>> lanes=[];
    readonly MarineOrder order=new();
    internal DateTime Start {get;private set;}
    internal DateTime End {get;private set;}
    internal long Count {get;private set;}
    internal IEnumerable<string> Networks=>lanes.Keys;
    internal MarinePageIndex(string source,CancellationToken cancel)
    {
        string path=MarineManifest.Base(source);
        var index=MarineManifest.Load(path);
        if(!index.ClosedUtc.HasValue)throw new InvalidDataException("This recording was not finalized. Recover to a new file to inspect valid ranges.");
        var block=new byte[Window];
        for(int i=0;i<index.Parts.Count;i++)
        {
            cancel.ThrowIfCancellationRequested();
            var expected=index.Parts[i];
            var file=MarineManifest.LocalFile(MarineManifest.Name(path,i+1));
            if(file.Length!=expected.Bytes)throw Damaged(file.Name);
            using var input=file.OpenRead();
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var observed=new MarinePart();
            while(input.Position<input.Length)
            {
                cancel.ThrowIfCancellationRequested();
                long offset=input.Position;
                int n=input.ReadAtLeast(block,block.Length,throwOnEndOfStream:false);
                int length=block.AsSpan(0,n).LastIndexOf((byte)10)+1;
                if(length==0)throw Damaged(file.Name);
                input.Position=offset+length;
                var data=block.AsSpan(0,length);
                hash.AppendData(data);
                var page=new Page(file.FullName,offset,length,SHA256.HashData(data));
                var rows=Decode(data);
                foreach(var p in rows)
                {
                    order.Accept(p);
                    observed.Add(p,0);
                    if(observed.Rows>MarineTape.Limit)throw Damaged(file.Name);
                    if(!lanes.TryGetValue(p.Network,out var list))lanes.Add(p.Network,list=[]);
                    if(list.Count==0 || !ReferenceEquals(list[^1],page))list.Add(page);
                }
            }
            if(expected.Digest!=Convert.ToHexString(hash.GetHashAndReset()) ||
                observed.Rows!=expected.Rows || observed.Packets!=expected.Packets || observed.Gaps!=expected.Gaps ||
                observed.Start!=expected.Start || observed.End!=expected.End ||
                observed.Ranges.Count!=expected.Ranges.Count ||
                observed.Ranges.Any(r=>!expected.Ranges.TryGetValue(r.Key,out var value) || r.Value!=value))
                throw Damaged(file.Name);
            Count+=observed.Rows;
            if(observed.Rows==0)continue;
            if(Start==default || observed.Start<Start)Start=observed.Start;
            if(observed.End>End)End=observed.End;
        }
        if(Count==0)throw new InvalidDataException("No packets");
    }
    static InvalidDataException Damaged(string name)=>new($"Recording part {name} changed or has an invalid index. Recover to a new file.");
    static MarinePacket[] Decode(ReadOnlySpan<byte> bytes)
    {
        var rows=new List<MarinePacket>();
        while(!bytes.IsEmpty)
        {
            int n=bytes.IndexOf((byte)10);
            if(n is <=0 or >16384)throw new InvalidDataException("Invalid capture row length.");
            rows.Add(JsonSerializer.Deserialize<MarinePacket>(bytes[..n])??throw new InvalidDataException("Missing packet"));
            bytes=bytes[(n+1)..];
        }
        return rows.ToArray();
    }
    static MarinePacket[] Read(Page page)
    {
        var data=new byte[page.Length];
        using(var input=MarineManifest.LocalFile(page.File).OpenRead())
        {
            input.Position=page.Offset;
            input.ReadExactly(data);
        }
        if(!SHA256.HashData(data).AsSpan().SequenceEqual(page.Digest))throw Damaged(Path.GetFileName(page.File));
        return Decode(data);
    }
    internal IEnumerable<MarinePacket> Rows()
    {
        Page? current=null;
        MarinePacket[] buffer=[];
        IEnumerable<MarinePacket> Lane(string network)
        {
            foreach(var page in lanes[network])
            {
                if(!ReferenceEquals(current,page)){buffer=Read(page);current=page;}
                foreach(var row in buffer)
                    if(row.Network==network)yield return row;
            }
        }
        return Merge(lanes.Keys.Select(Lane));
    }
    internal static IEnumerable<MarinePacket> Merge(IEnumerable<IEnumerable<MarinePacket>> sources)
    {
        var readers=sources.Select(x=>x.GetEnumerator()).ToArray();
        var next=new PriorityQueue<int,(DateTime,int)>();
        void ReadNext(int i)
        {
            if(readers[i].MoveNext())next.Enqueue(i,(readers[i].Current.Utc,i));
        }
        try
        {
            for(int i=0;i<readers.Length;i++)ReadNext(i);
            while(next.TryDequeue(out var i,out _))
            {
                yield return readers[i].Current;
                ReadNext(i);
            }
        }
        finally {foreach(var reader in readers)reader.Dispose();}
    }
}
