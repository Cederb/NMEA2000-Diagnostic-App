using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Nmea.Diagnostics;

internal sealed partial class HistoryIndex
{
    // A compact cursor keeps the full packet locator but materializes public
    // evidence records only for observations which contribute to an event.
    internal readonly record struct Sample(string Recording,string Network,string Protocol,string Key,string Unit,
        int Reporter,byte Reference,ulong Name,long Sequence,DateTime Utc,int Part,long Offset,bool Uncertain,double? Value)
    {
        internal HistoryHit Hit()=>new(Recording,Network,Sequence,Utc,Key,Part,Offset,Uncertain,Value,Unit,Protocol);
    }
    internal readonly record struct Coverage(long Rows,long Gaps,long Uncertain,long Rejected);
    internal Coverage Visit(string recording,DateTime? from,DateTime? through,Func<string,bool> wanted,
        Action<Sample> observe,Action<long> progress,CancellationToken cancel)
    {
        var scan=Find(recording);
        Check(scan,cancel);
        long rows=0,gaps=0,uncertain=0,rejected=0,examined=0;
        var pages=scan.Pages;
        var suffix=new long[pages.Length+1];
        suffix[^1]=long.MaxValue;
        for(int i=pages.Length-1;i>=0;i--)
            suffix[i]=Math.Min(pages[i].Info.Start.Ticks,suffix[i+1]);
        var queue=new PriorityQueue<Sample,(long Ticks,int Part,long Offset,int Slot)>();
        void Drain(long throughTicks)
        {
            while(queue.TryPeek(out var item,out var priority)&&priority.Ticks<=throughTicks)
            {
                cancel.ThrowIfCancellationRequested();
                queue.Dequeue();observe(item);
            }
        }
        for(int i=0;i<pages.Length;i++)
        {
            cancel.ThrowIfCancellationRequested();
            var page=pages[i];var info=page.Info;
            examined+=info.Rows;
            if(from>info.End||through<info.Start){progress(examined);continue;}
            var batch=Read(page);
            var accepts=info.Stats.Select(s=>wanted(s.Channel.Key)).ToArray();
            bool ordered=queue.Count==0&&info.End.Ticks<=suffix[i+1];
            if(ordered)
                for(int k=1;k<batch.Points.Length;k++)
                    if(batch.Points[k-1].Ticks>batch.Points[k].Ticks){ordered=false;break;}
            void Emit(Point p,Channel c,int reporter,int slot,double? value=null,byte reference=0)
            {
                var item=new Sample(recording,c.Network,c.Protocol,p.Rejected?"rejected":c.Key,c.Unit,reporter,
                    reference,p.Name,p.Sequence,new(p.Ticks,DateTimeKind.Utc),info.Part,info.Offset+p.Offset,p.Uncertain,value);
                if(ordered)observe(item);
                else queue.Enqueue(item,(p.Ticks,info.Part,item.Offset,slot));
            }
            int j=0;
            for(int k=0;k<batch.Points.Length;k++)
            {
                if((k&1023)==0)cancel.ThrowIfCancellationRequested();
                var p=batch.Points[k];var raw=info.Stats[p.Column].Channel;
                bool selected=!(from?.Ticks>p.Ticks||through?.Ticks<p.Ticks);
                if(selected)
                {
                    rows++;
                    if(p.Uncertain)uncertain++;
                    if(raw.Key=="gap")gaps++;
                    if(p.Rejected)rejected++;
                    if(p.Rejected||accepts[p.Column]||raw.Key is "stop" or "gap")
                        Emit(p,raw,p.Reporter,0);
                }
                while(j<batch.Numbers.Length&&batch.Numbers[j].Row==k)
                {
                    var v=batch.Numbers[j++];
                    if(selected&&accepts[v.Column])Emit(p,info.Stats[v.Column].Channel,v.Reporter,j,v.Value,v.Reference);
                }
            }
            Drain(suffix[i+1]);
            if(queue.Count>262144)throw new IOException("Overlapping input clock ranges exceed the limit. Narrow the UTC interval.");
            progress(examined);
        }
        Drain(long.MaxValue);
        return new(rows,gaps,uncertain,rejected);
    }

    internal HistoryHit? Locate(string recording,StudyEvidence evidence,CancellationToken cancel=default)
    {
        var scan=Find(recording);
        Check(scan,cancel);
        foreach(var page in scan.Pages)
        {
            cancel.ThrowIfCancellationRequested();
            var info=page.Info;
            if(evidence.Utc<info.Start||evidence.Utc>info.End)continue;
            foreach(var p in Read(page).Points)
            {
                if(p.Sequence!=evidence.Sequence||p.Ticks!=evidence.Utc.Ticks)continue;
                var c=info.Stats[p.Column].Channel;
                if(c.Network==evidence.Network)return new(recording,c.Network,p.Sequence,evidence.Utc,c.Key,
                    info.Part,info.Offset+p.Offset,p.Uncertain,null,c.Unit,c.Protocol);
            }
        }
        return null;
    }
}
