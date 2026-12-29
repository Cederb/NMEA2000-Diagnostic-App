using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;

namespace Nmea.Diagnostics;

internal sealed partial class HistoryIndex
{
    static Batch Read(Page page)
    {
        using var stream=MarineManifest.LocalFile(page.File).OpenRead();
        if(stream.Length!=page.StoredBytes)throw Invalid();
        stream.Position=page.HeaderBytes;
        byte[] packed=new byte[stream.Length-page.HeaderBytes];
        stream.ReadExactly(packed);
        var info=page.Info;
        if(Hash(packed)!=info.Payload)throw Invalid();
        using var inflater=new DeflateStream(new MemoryStream(packed),CompressionMode.Decompress);
        byte[] raw=new byte[info.Expanded];
        inflater.ReadExactly(raw);
        if(inflater.ReadByte()!=-1)throw Invalid();
        using var input=new BinaryReader(new MemoryStream(raw),Encoding.UTF8);
        int n=input.ReadInt32(),m=input.ReadInt32();
        if(n!=info.Rows||m is <0 or >MaxNumbers||8+n*PointSize+m*NumberSize!=raw.Length)throw Invalid();
        var rows=new Point[n];
        var values=new Number[m];
        for(int i=0;i<n;i++)
        {
            var p=new Point(input.ReadInt64(),input.ReadInt64(),input.ReadInt32(),input.ReadUInt16(),input.ReadByte(),input.ReadInt32(),input.ReadUInt64());
            if(p.Column>=info.Stats.Length||p.Ticks<info.Start.Ticks||p.Ticks>info.End.Ticks||p.Sequence<1||
               p.Flags>3||p.Offset<0||p.Offset>=info.Length||i>0&&p.Offset<=rows[i-1].Offset)throw Invalid();
            rows[i]=p;
        }
        for(int i=0;i<m;i++)
        {
            var v=new Number(input.ReadInt32(),input.ReadUInt16(),input.ReadDouble(),input.ReadInt32(),input.ReadByte());
            if(v.Reference>2||v.Column>=info.Stats.Length||v.Row<0||v.Row>=n||!double.IsFinite(v.Value)||i>0&&v.Row<values[i-1].Row)throw Invalid();
            values[i]=v;
        }
        return new(rows,values);
    }
    static bool Candidate(Stats s,HistoryQuery q)=>Matches(s.Channel,q)&&!(q.Through<s.First||q.From>s.Last)&&
        (!q.Above.HasValue||s.Maximum>q.Above)&&(!q.Below.HasValue||s.Minimum<q.Below);

    readonly record struct SpanInfo(Page Page,DateTime First,DateTime Last,bool SingleNetwork);
    static IEnumerable<SpanInfo> SelectPages(Page[] pages,HistoryQuery q,bool episodes,CancellationToken cancel)
    {
        foreach(var page in pages)
        {
            cancel.ThrowIfCancellationRequested();
            if(q.From>page.Info.End||q.Through<page.Info.Start)continue;
            DateTime first=DateTime.MaxValue,last=DateTime.MinValue;
            string? network=null;
            bool single=true,boundary=false;
            foreach(var s in page.Info.Stats)
            {
                if(q.From>s.Last||q.Through<s.First||q.Network!=null&&q.Network!=s.Channel.Network)continue;
                if(episodes&&s.Channel.Key is "gap" or "stop")boundary=true;
                // Out-of-range points are significant for episode boundaries.
                // Unrelated clocks must not widen the sort window for a query.
                if(episodes?!Matches(s.Channel,q):!Candidate(s,q))continue;
                network??=s.Channel.Network;
                if(network!=s.Channel.Network)single=false;
                if(s.First<first)first=s.First;
                if(s.Last>last)last=s.Last;
            }
            if(network!=null||boundary)yield return new(page,first,last,single);
        }
    }

    internal HistoryPage Search(HistoryQuery query,CancellationToken cancel=default)
    {
        var q=query;
        if(q.Offset<0||q.Limit is <1 or >1000||q.Offset>int.MaxValue-q.Limit||q.From>q.Through||
           q.QuietMs is <1 or >86400000||q.Above>=q.Below||q.Recurring&&q.Interruptions||
           !double.IsFinite(q.Above??0)||!double.IsFinite(q.Below??0)||
           q.From is {Kind:not DateTimeKind.Utc}||q.Through is {Kind:not DateTimeKind.Utc})
            throw new ArgumentException("Check the UTC interval, filters, occurrence mode and page bounds.");
        cancel.ThrowIfCancellationRequested();
        bool episodes=q.Recurring||q.Interruptions;
        bool metrics=q.Key!=null&&Numeric(q.Key);
        if((q.Above!=null||q.Below!=null)&&!metrics)
            throw new ArgumentException("Numeric comparisons require a metric or alarm stream.");
        if(metrics&&q.Unit==null&&Streams.Where(s=>s.Key==q.Key&&(q.Recording==null||s.Recording==q.Recording)&&
            (q.Network==null||s.Network==q.Network)).Select(s=>s.Unit).Distinct().Take(2).Count()>1)
            throw new ArgumentException("This metric has different units. Select a network or unit.");
        long total=0;
        var result=new List<HistoryHit>(q.Limit);
        foreach(var scan in data)
        {
            var rec=scan.Summary;
            if(q.Recording!=null&&q.Recording!=rec.Id)continue;
            Check(scan,cancel);
            // Pages can overlap in UTC between lanes. Keep an ordered cursor per
            // lane only for overlapping spans. Ordinary pages are read once.
            var pages=SelectPages(scan.Pages,q,episodes,cancel).ToArray();
            if(pages.Length==0)continue;
            var suffix=new DateTime[pages.Length+1];
            suffix[^1]=DateTime.MaxValue;
            for(int i=pages.Length-1;i>=0;i--)
                suffix[i]=pages[i].First<suffix[i+1]?pages[i].First:suffix[i+1];
            var prior=new Dictionary<(Channel,int),long>();
            bool Take(Channel c,int reporter,long ticks,double? value)
            {
                if(!Within(q,value))
                {
                    if(episodes)prior.Remove((c,reporter));
                    return false;
                }
                if(!episodes)return true;
                bool had=prior.TryGetValue((c,reporter),out long before);
                if(!had&&prior.Count>=65536)throw new IOException("Filter by network and message to limit the number of sources.");
                prior[(c,reporter)]=ticks;
                bool pause=had&&ticks-before>=q.QuietMs*TimeSpan.TicksPerMillisecond;
                return q.Interruptions?pause:!had||pause;
            }
            void Record(Page page,Point p,int id,double? value,int slot,
                PriorityQueue<HistoryHit,(long Utc,int Part,long Offset,int Slot)>? sorted)
            {
                if(sorted==null&&(total<q.Offset||result.Count==q.Limit)){total++;return;}
                var c=page.Info.Stats[id].Channel;
                var hit=new HistoryHit(rec.Id,c.Network,p.Sequence,new(p.Ticks,DateTimeKind.Utc),c.Key,
                    page.Info.Part,page.Info.Offset+p.Offset,p.Uncertain,value,c.Unit,c.Protocol);
                if(sorted!=null)sorted.Enqueue(hit,(p.Ticks,page.Info.Part,hit.Offset,slot));
                else{total++;result.Add(hit);}
            }
            void ReadHits(Page page,PriorityQueue<HistoryHit,(long,int,long,int)>? sorted)
            {
                var info=page.Info;
                var batch=Read(page);
                bool[] accepts=info.Stats.Select(s=>Matches(s.Channel,q)).ToArray();
                int j=0;
                for(int i=0;i<batch.Points.Length;i++)
                {
                    if((i&1023)==0)cancel.ThrowIfCancellationRequested();
                    var p=batch.Points[i];
                    var channel=info.Stats[p.Column].Channel;
                    bool included=Includes(q,new DateTime(p.Ticks,DateTimeKind.Utc));
                    if(episodes&&channel.Key is "stop" or "gap")
                    {
                        foreach(var item in prior.Keys.Where(k=>k.Item1.Network==channel.Network).ToArray())prior.Remove(item);
                    }
                    if(!metrics)
                    {
                        if(included&&accepts[p.Column]&&Take(channel,p.Reporter,p.Ticks,null))Record(page,p,p.Column,null,0,sorted);
                        continue;
                    }
                    while(j<batch.Numbers.Length&&batch.Numbers[j].Row==i)
                    {
                        var v=batch.Numbers[j++];
                        if(included&&accepts[v.Column]&&Take(info.Stats[v.Column].Channel,v.Reporter,p.Ticks,v.Value))
                            Record(page,p,v.Column,v.Value,j,sorted);
                    }
                }
            }
            var queue=new PriorityQueue<HistoryHit,(long Utc,int Part,long Offset,int Slot)>();
            for(int i=0;i<pages.Length;i++)
            {
                cancel.ThrowIfCancellationRequested();
                var span=pages[i];var page=span.Page;var info=page.Info;
                bool ordered=result.Count==q.Limit||queue.Count==0&&span.Last<=suffix[i+1];
                if(!episodes&&ordered)
                {
                    bool all=true;
                    long count=0;
                    foreach(var s in info.Stats)
                    {
                        if(!Candidate(s,q))continue;
                        if(!Includes(q,s.First)||!Includes(q,s.Last)){all=false;break;}
                        if(Within(q,s.Minimum)&&Within(q,s.Maximum))count+=s.Count;
                        else if(s.Levels is {} bins)
                        {
                            foreach(var b in bins)if(Within(q,b.Value))count+=b.Count;
                        }
                        else {all=false;break;}
                    }
                    if(all&&(total+count<=q.Offset||result.Count==q.Limit)){total+=count;continue;}
                }
                bool direct=ordered&&(result.Count==q.Limit||span.SingleNetwork);
                ReadHits(page,direct?null:queue);
                while(queue.TryPeek(out var hit,out var sort)&&sort.Utc<=suffix[i+1].Ticks)
                {
                    queue.Dequeue();
                    if(total++>=q.Offset&&result.Count<q.Limit)result.Add(hit);
                    if(result.Count==q.Limit)
                    {
                        total+=queue.Count;
                        queue.Clear();
                        break;
                    }
                }
                if(queue.Count>262144)throw new IOException("Input timestamps overlap beyond the history merge limit. Select one network or a shorter interval.");
            }
        }
        return new(result.ToArray(),total,total>q.Offset+q.Limit);
    }

    internal MarinePacket Resolve(HistoryHit hit,CancellationToken cancel=default)
    {
        var scan=Find(hit.Recording);
        Check(scan,cancel);
        var page=scan.Pages.FirstOrDefault(p=>p.Info.Part==hit.Part&&p.Info.Offset<=hit.Offset&&p.Info.Offset+p.Info.Length>hit.Offset)
            ??throw Invalid();
        byte[] bytes=SourcePage(page,scan.Files[hit.Part-1]);
        var line=bytes.AsSpan((int)(hit.Offset-page.Info.Offset));
        int end=line.IndexOf((byte)10);
        var packet=Parse(end<0?line:line[..end]);
        if(packet.Network!=hit.Network||packet.Sequence!=hit.Sequence||packet.Utc!=hit.Utc||packet.Protocol!=hit.Protocol)
            throw Invalid();
        return packet;
    }

    // Only selected pages are decoded. Merge each input's ordered cursor by UTC,
    // preserving its sequence even when several frames share a timestamp.
    internal IEnumerable<MarinePacket> Window(string recording,DateTime from,DateTime through,CancellationToken cancel=default)
    {
        if(from.Kind!=DateTimeKind.Utc||through.Kind!=DateTimeKind.Utc||through<from)
            throw new ArgumentException("Choose an ordered UTC interval.");
        var scan=Find(recording);
        Check(scan,cancel);
        var pages=scan.Pages.Where(p=>p.Info.Start<=through&&p.Info.End>=from).ToArray();
        Page? current=null;
        List<MarinePacket> rows=[];
        IEnumerable<MarinePacket> Lane(string network)
        {
            foreach(var page in pages)
            {
                cancel.ThrowIfCancellationRequested();
                if(!page.Info.Stats.Any(s=>s.Channel.Network==network&&s.First<=through&&s.Last>=from))continue;
                if(current!=page)
                {
                    var bytes=SourcePage(page,scan.Files[page.Info.Part-1]);
                    rows=[];
                    Lines(bytes,true,(packet,_)=>{if(packet.Utc>=from&&packet.Utc<=through)rows.Add(packet);},null,cancel);
                    current=page;
                }
                foreach(var p in rows)
                {
                    cancel.ThrowIfCancellationRequested();
                    if(p.Network==network)yield return p;
                }
            }
        }
        return MarinePageIndex.Merge(scan.Streams.Select(s=>s.Network).Distinct().Select(Lane));
    }
}
