using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace Nmea.Diagnostics;

internal sealed partial class HistoryIndex
{
    sealed record Plan(string Id,string CacheKey,MarineManifest? Manifest,Stamp[] Files);
    static void CheckFolder(string folder)
    {
        for(var part=new DirectoryInfo(folder);part!=null;part=part.Parent)
            if(!part.Exists||(part.Attributes&FileAttributes.ReparsePoint)!=0)
                throw new IOException("Choose a local index folder without redirected directories.");
    }
    static string Hash(ReadOnlySpan<byte> data)=>Convert.ToHexString(SHA256.HashData(data));
    static string Fingerprint(string file,CancellationToken cancel)
    {
        using var input=MarineManifest.LocalFile(file).OpenRead();
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] bytes=new byte[128*1024];
        int n;
        while((n=input.Read(bytes))!=0){cancel.ThrowIfCancellationRequested();hash.AppendData(bytes,0,n);}
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    static Plan OpenPlan(string input,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        string path=MarineManifest.Base(input);
        if(!path.EndsWith(".marine",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Choose original .marine recordings.");
        MarineManifest? doc=null;
        List<Stamp> files=[];
        string id,source;
        var index=path+MarineManifest.Suffix;
        if(File.Exists(index))
        {
            var stamp=Stamp.Read(index);
            doc=MarineManifest.Load(path);
            if(doc.ClosedUtc==null)throw new InvalidDataException("Recover or finish the recording before building its history.");
            id=doc.RunId.ToString("N");
            source=Fingerprint(index,cancel);
            stamp.Check();
            for(int i=0;i<doc.Parts.Count;i++)
            {
                cancel.ThrowIfCancellationRequested();
                var f=Stamp.Read(MarineManifest.Name(path,i+1));
                var part=doc.Parts[i];
                if(f.Length!=part.Bytes||part.Digest?.Length!=64)throw Invalid();
                files.Add(f);
            }
            files.Add(stamp);
        }
        else
        {
            // Unindexed legacy tapes are single-file JSONL. Fingerprint all bytes
            // so renaming a tape does not silently change its evidence identity.
            var stamp=Stamp.Read(path);
            source=Fingerprint(path,cancel);
            stamp.Check();
            id=source[..32].ToLowerInvariant();
            files.Add(stamp);
        }
        string code=typeof(HistoryIndex).Module.ModuleVersionId.ToString("N")+typeof(MarineRun).Module.ModuleVersionId.ToString("N");
        string key=Hash(Encoding.UTF8.GetBytes($"{Version}|{source}|{code}|{Canboat.Current.Stamp}"));
        return new(id,key,doc,files.ToArray());
    }
    sealed class Counter(Channel channel)
    {
        int count;
        DateTime first,last;
        double? min,max;
        Dictionary<double,int>? levels;
        bool dense;
        internal void Add(DateTime time,double? number=null)
        {
            if(count==0||time<first)first=time;
            if(count==0||time>last)last=time;
            if(number is double n)
            {
                if(!dense&&min is double before&&(min!=max||before!=n))
                {
                    // Counts for sparse values let the search engine page
                    // past entire blocks even for a mixed pass/fail threshold.
                    levels??=new(){{before,count}};
                    if(levels.TryGetValue(n,out int hits))levels[n]=hits+1;
                    else if(levels.Count<MaxLevels)levels[n]=1;
                    else{dense=true;levels=null;}
                }
                if(!min.HasValue||number<min)min=number;
                if(!max.HasValue||number>max)max=number;
            }
            count++;
        }
        internal Stats Read(bool sparse)=>new(channel,count,first,last,min,max,
            sparse?levels?.Select(x=>new Bin(x.Key,x.Value)).ToArray():null);
    }
    sealed class Packer(MarineRun run)
    {
        readonly MarineOrder order=new();
        readonly Dictionary<(string Network,uint Id,ulong Data),MarineValue[]> observed=[];
        // These native, single-frame measurements have no transfer or temporal
        // state. An identical payload on the same lane and source has identical
        // numeric fields. Keep its actual timestamp, sequence and locator below.
        // Never reuse across gaps, management frames, user maps or FD traffic.
        MarinePacket Decode(MarinePacket p,out MarineValue[] values,out bool invalid)
        {
            order.Accept(p);
            if(p.Gap==null&&p.CanId is uint id&&p.Extended&&p.RemoteDlc==null&&
                p.Flags==CanFrameFlags.None&&p.Data.Length==8&&p.Can==null&&
                (p.Protocol=="nmea2000"&&((id>>8)&0x3ffff) is 127250 or 127508 or 127488||
                 p.Protocol=="j1939"&&((id>>8)&0x3ffff)==61444))
            {
                var key=(p.Network,id,BitConverter.ToUInt64(p.Data));
                if(observed.TryGetValue(key,out values!)){invalid=false;return p;}
                var message=run.AcceptFresh(p,out values);
                invalid=message.Rejected;
                if(observed.Count>=4096)observed.Clear();
                if(!invalid)observed.Add(key,values);
                return message.Packet;
            }
            if(p.Gap!=null||p.CanId is uint can&&((can>>8)&0x3ff00)==60928)observed.Clear();
            var read=run.AcceptFresh(p,out values);
            invalid=read.Rejected;
            return read.Packet;
        }
        readonly Dictionary<Channel,ushort> ids=[];
        readonly List<Counter> counters=[];
        readonly List<Point> points=[];
        readonly List<Number> numbers=[];
        readonly Dictionary<int,string> pgn=[];
        readonly Dictionary<string,string> metrics=[];
        readonly Dictionary<string,string> alarms=[];
        int packets,gaps,rejected,uncertain;
        bool limited;
        DateTime start,end;
        internal bool Full=>points.Count>=PageRows||numbers.Count>=MaxNumbers-4096||ids.Count>=MaxColumns-256;
        ushort Column(MarinePacket p,string key,string unit)
        {
            var c=new Channel(p.Network,p.Protocol,key,unit);
            if(!ids.TryGetValue(c,out var id))
            {
                if(ids.Count>=MaxColumns)throw new InvalidDataException("Too many streams in one history page.");
                id=(ushort)ids.Count;ids.Add(c,id);counters.Add(new Counter(c));
            }
            return id;
        }
        string Message(MarinePacket p)
        {
            if(p.Gap!=null)return p.Gap==MarinePacket.OperatorStop?"stop":"gap";
            if(p.CanId is uint can)
            {
                if(p.Protocol is "nmea2000" or "ydraw" or "j1939"&&Header.Decode(can,p.Extended) is {} h)
                {
                    if(h.Pgn==60928)return "claim";
                    if(!pgn.TryGetValue(h.Pgn,out string? text))
                    {
                        text="pgn:"+h.Pgn.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        if(pgn.Count<4096)pgn.Add(h.Pgn,text);
                    }
                    return text;
                }
                return "can:"+can.ToString("X");
            }
            if(p.Protocol=="nmea0183"&&p.Data.Length>=6&&p.Data[0] is 33 or 36)
            {
                var name=p.Data.AsSpan(1,5);
                if(name.IndexOfAnyExceptInRange((byte)32,(byte)126)<0)return "sentence:"+Encoding.ASCII.GetString(name);
            }
            return "protocol:"+p.Protocol;
        }
        static string Cached(Dictionary<string,string> cache,string metric,string prefix)
        {
            if(cache.TryGetValue(metric,out string? key))return key;
            key=prefix+metric;
            if(cache.Count<4096)cache.Add(metric,key);
            return key;
        }
        internal void Add(MarinePacket p,int offset)
        {
            var wire=Decode(p,out var fresh,out bool invalid);
            if(start==default||p.Utc<start)start=p.Utc;
            if(p.Utc>end)end=p.Utc;
            if(p.Gap==null)
            {
                packets++;
                if(invalid)rejected++;
            }
            else if(p.Gap!=MarinePacket.OperatorStop)gaps++;
            bool suspect=p.ClockNote!=null||p.ArrivalUtc.HasValue&&p.ArrivalUtc!=p.Utc;
            if(suspect)uncertain++;
            string key=Message(wire);
            ushort column=Column(p,key,"");
            int row=points.Count;
            int reporterId=wire.CanId is uint can&&p.Extended&&p.Protocol is "nmea2000" or "ydraw" or "j1939"?(int)(can&255)+1:0;
            ulong name=0;
            if(key=="claim"&&wire.RemoteDlc==null)
            {
                var bytes=wire.Data;
                if(wire.Protocol=="ydraw"&&YachtRaw.TryParse(bytes,out _,out _,out var raw))bytes=raw;
                if(bytes.Length==8)name=BitConverter.ToUInt64(bytes);
            }
            byte flags=(byte)((suspect?1:0)|(invalid&&p.Gap==null?2:0));
            points.Add(new(p.Utc.Ticks,p.Sequence,offset,column,flags,reporterId,name));
            counters[column].Add(p.Utc);
            if(invalid)return;
            foreach(var value in fresh)
            {
                if(value.Tentative||value.Stale||value.Validity!=FieldValidity.Valid)continue;
                if(value.Metric.Length>256||value.Unit.Length>64||numbers.Count>=MaxNumbers-2||ids.Count>=MaxColumns-2)
                {limited=true;break;}
                int reporter=((value.Address??-1)+1)*65536+((value.Instance??-1)+1);
                if(value.Value is double n&&double.IsFinite(n))
                {
                    var id=Column(p,Cached(metrics,value.Metric,"metric:"),value.Unit);
                    counters[id].Add(p.Utc,n);
                    byte reference=0;
                    if(value.Metric is "navigation.heading" or "navigation.magneticHeading")
                        reference=MarineDiagnostics.ComparisonKey(value).Reference switch {"True"=>1,"Magnetic"=>2,_=>(byte)0};
                    numbers.Add(new(row,id,n,reporter,reference));
                }
                if(value.Alarm||value.LimitAlert)
                {
                    var id=Column(p,Cached(alarms,value.Metric,"alarm:"),"");
                    counters[id].Add(p.Utc,1);
                    numbers.Add(new(row,id,1,reporter,0));
                }
            }
        }
        internal Page Save(string path,int part,long offset,ReadOnlySpan<byte> raw,bool resumed)
        {
            using var payload=new MemoryStream();
            int expanded=8+points.Count*PointSize+numbers.Count*NumberSize;
            using(var output=new BinaryWriter(new DeflateStream(payload,CompressionLevel.Fastest,true)))
            {
                output.Write(points.Count);output.Write(numbers.Count);
                foreach(var p in points)
                {
                    output.Write(p.Ticks);output.Write(p.Sequence);output.Write(p.Offset);
                    output.Write(p.Column);output.Write(p.Flags);output.Write(p.Reporter);output.Write(p.Name);
                }
                foreach(var v in numbers)
                {
                    output.Write(v.Row);output.Write(v.Column);output.Write(v.Value);output.Write(v.Reporter);output.Write(v.Reference);
                }
            }
            var body=payload.GetBuffer().AsSpan(0,(int)payload.Length);
            var info=new PageInfo(Version,part,offset,raw.Length,points.Count,packets,gaps,uncertain,rejected,limited||resumed,
                start,end,counters.Select(s=>s.Read(counters.Count<=256)).ToArray(),Hash(raw),Hash(body),expanded);
            var header=JsonSerializer.SerializeToUtf8Bytes(info);
            if(header.Length>MaxHeader)throw new IOException("A history page exceeds the summary size limit.");
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            bool created=false;
            try
            {
                using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    created=true;
                    output.Write(BitConverter.GetBytes(header.Length));
                    output.Write(SHA256.HashData(header));
                    output.Write(header);
                    output.Write(body);
                    output.Flush(true);
                }
                File.Move(temp,path);
            }
            finally{if(created&&File.Exists(temp))File.Delete(temp);}
            points.Clear();numbers.Clear();counters.Clear();ids.Clear();
            packets=gaps=rejected=uncertain=0;limited=false;start=end=default;
            return new(path,info,36+header.Length,36+header.Length+body.Length);
        }
    }
    static Page LoadPage(string path,int part,long offset)
    {
        using var stream=MarineManifest.LocalFile(path).OpenRead();
        Span<byte> prefix=stackalloc byte[36];
        stream.ReadExactly(prefix);
        int size=BitConverter.ToInt32(prefix);
        if(size is <1 or >MaxHeader||stream.Length<=size+36||stream.Length>size+36+MaxHeader)throw Invalid();
        var header=new byte[size];
        stream.ReadExactly(header);
        if(!SHA256.HashData(header).AsSpan().SequenceEqual(prefix[4..]))throw Invalid();
        var p=JsonSerializer.Deserialize<PageInfo>(header)??throw Invalid();
        if(p.Version!=Version||p.Part!=part||p.Offset!=offset||p.Length is <1 or >PageBytes||p.Rows is <1 or >PageRows||
           p.Packets<0||p.Gaps<0||p.Packets+p.Gaps>p.Rows||p.Rejected<0||p.Rejected>p.Packets||
           p.Uncertain<0||p.Uncertain>p.Rows||p.Start.Kind!=DateTimeKind.Utc||p.End.Kind!=DateTimeKind.Utc||p.End<p.Start||
           p.Hash?.Length!=64||p.Payload?.Length!=64||p.Expanded is <8 or >MaxHeader||p.Stats==null||
           p.Stats.Length is <1 or >MaxColumns||p.Stats.Any(s=>s?.Channel==null||s.Channel.Network==null||s.Channel.Protocol==null||
               s.Channel.Key==null||s.Channel.Unit==null||s.Count is <1 or >MaxNumbers||s.First<p.Start||s.Last>p.End||s.Last<s.First||
               s.Levels is {} bins&&(bins.Length is <2 or >MaxLevels||bins.Any(b=>b.Count<1||b.Count>s.Count)||
                   bins.Sum(b=>b.Count)!=s.Count||bins.Min(b=>b.Value)!=s.Minimum||bins.Max(b=>b.Value)!=s.Maximum||
                   bins.Select(b=>b.Value).Distinct().Count()!=bins.Length)))
            throw Invalid();
        return new(path,p,36+size,stream.Length);
    }
    static MarinePacket Parse(ReadOnlySpan<byte> line)
    {
        if(line.Length is <=0 or >16384)throw Invalid();
        return JsonSerializer.Deserialize<MarinePacket>(line)??throw Invalid();
    }
    static int Lines(ReadOnlySpan<byte> bytes,bool tail,Action<MarinePacket,int> add,Func<bool>? full,CancellationToken cancel)
    {
        int position=0;
        while(position<bytes.Length)
        {
            cancel.ThrowIfCancellationRequested();
            var span=bytes[position..];
            int n=span.IndexOf((byte)10);
            if(n<0&&!tail)break;
            add(Parse(n<0?span:span[..n]),position);
            position+=n<0?span.Length:n+1;
            if(full?.Invoke()==true)break;
        }
        if(position==0)throw Invalid();
        return position;
    }
    static byte[] SourcePage(Page page,Stamp stamp)
    {
        stamp.Check();
        using var input=MarineManifest.LocalFile(stamp.File).OpenRead();
        input.Position=page.Info.Offset;
        var raw=new byte[page.Info.Length];
        input.ReadExactly(raw);
        if(Hash(raw)!=page.Info.Hash)throw Invalid();
        return raw;
    }
    static Recording Scan(Plan plan,string folder,State state,CancellationToken cancel,Action<string,long> report)
    {
        var pages=new List<Page>();
        var cache=Directory.CreateDirectory(Path.Combine(folder,"history-"+plan.CacheKey)).FullName;
        CheckFolder(cache);
        var drive=new DriveInfo(Path.GetPathRoot(cache)!);
        var probe=new MarineRun();
        var packer=new Packer(probe);
        var buffer=new byte[PageBytes];
        int reused=0;
        bool started=false;
        for(int part=1;part<=(plan.Manifest?.Parts.Count??1);part++)
        {
            cancel.ThrowIfCancellationRequested();
            var stamp=plan.Files[part-1];
            var expected=plan.Manifest?.Parts[part-1];
            stamp.Check();
            using var stream=MarineManifest.LocalFile(stamp.File).OpenRead();
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long offset=0;
            long rows=0,packets=0,gaps=0;
            DateTime? start=null,end=null;
            while(offset<stamp.Length)
            {
                cancel.ThrowIfCancellationRequested();
                string path=Path.Combine(cache,$"{part:D5}-{offset:D12}.h68");
                stream.Position=offset;
                Page page;
                if(!started&&File.Exists(path))
                {
                    page=LoadPage(path,part,offset);
                    stream.ReadExactly(buffer,0,page.Info.Length);
                    if(Hash(buffer.AsSpan(0,page.Info.Length))!=page.Info.Hash)throw Invalid();
                    reused++;
                    report("Verifying saved pages",0);
                }
                else
                {
                    bool resumed=!started&&pages.Count!=0;
                    if(resumed)
                    {
                        // Restore recent transfer and decoder context without
                        // replaying an entire multi-day capture. Flag the boundary.
                        foreach(var saved in pages.TakeLast(2))
                        {
                            var raw=SourcePage(saved,plan.Files[saved.Info.Part-1]);
                            Lines(raw,true,(packet,_)=>probe.AcceptPacket(packet),null,cancel);
                        }
                    }
                    started=true;
                    if(state.Disk>=MaxDisk||drive.AvailableFreeSpace<Reserve+2*MaxHeader)
                        throw new IOException("History storage limit reached. Leave 512 MiB free and choose a smaller set.");
                    int size=stream.ReadAtLeast(buffer,Math.Min(PageBytes,2*1024*1024),false);
                    int n=0;
                    int count=Lines(buffer.AsSpan(0,size),expected==null&&offset+size==stamp.Length,(packet,at)=>{
                        packer.Add(packet,at);
                        if((++n&2047)==0)report("Indexing packets",n);
                    },()=>packer.Full,cancel);
                    cancel.ThrowIfCancellationRequested();
                    page=packer.Save(path,part,offset,buffer.AsSpan(0,count),resumed);
                }
                var info=page.Info;
                hash.AppendData(buffer,0,info.Length);
                state.Include(page);
                rows+=info.Rows;packets+=info.Packets;gaps+=info.Gaps;
                if(!start.HasValue||info.Start<start)start=info.Start;
                if(!end.HasValue||info.End>end)end=info.End;
                offset+=info.Length;
                pages.Add(page);
                report(started?"Indexed page":"Reused page",0);
            }
            stamp.Check();
            var digest=Convert.ToHexString(hash.GetHashAndReset());
            if(expected==null?digest[..32].ToLowerInvariant()!=plan.Id:
                expected.Digest!=digest||rows!=expected.Rows||packets!=expected.Packets||gaps!=expected.Gaps||
                rows>0&&(expected.Start!=start||expected.End!=end))throw Invalid();
        }
        if(pages.Count==0)throw new InvalidDataException("This recording contains no packets.");
        foreach(var f in plan.Files)f.Check();
        var all=pages.Select(p=>p.Info).ToArray();
        var recording=new HistoryRecording(plan.Id,plan.Files[0].File,all.Min(p=>p.Start),all.Max(p=>p.End),
            all.Sum(p=>(long)p.Rows),all.Sum(p=>(long)p.Packets),all.Sum(p=>(long)p.Gaps),all.Sum(p=>(long)p.Uncertain),
            plan.Manifest?.Recovered==true,all.Sum(p=>(long)p.Rejected),all.Any(p=>p.Limited));
        var streams=all.SelectMany(p=>p.Stats).GroupBy(s=>s.Channel).Select(g=>{
            if(++state.Streams>MaxStreams)throw new IOException("Too many distinct streams. Select fewer recordings.");
            return new HistoryStream(plan.Id,g.Key.Network,g.Key.Protocol,g.Key.Key,g.Sum(s=>(long)s.Count),
                g.Min(s=>s.First),g.Max(s=>s.Last),g.Min(s=>s.Minimum),g.Max(s=>s.Maximum),g.Key.Unit);
        }).ToArray();
        return new(recording,streams,plan.Files,pages.ToArray(),reused);
    }
}
