using System;
using System.Collections.Generic;
using System.Linq;

namespace Nmea.Diagnostics;

internal sealed partial class AgentSession
{
    AgentReply Evidence(AgentCall c)
    {
        bool raw=c.Flag("includeRaw");
        if(raw&&!Private)return Denied();
        var issue=c.Get("finding") is string id?FindIssue(id):null;
        var reading=FindSignal(c.Get("signal"));
        if(issue==null&&reading==null)return Missing();
        MarineValue[] values=reading!=null?[reading]:issue!.Readings.Where(Visible).ToArray();
        var refs=new List<(string Network,long Sequence)>();
        void Add(string network,long? n)
        {
            if(n is >0)refs.Add((network,n.Value));
        }
        if(issue?.NetworkIssue is {} networkIssue)
        {
            Add(networkIssue.Network,networkIssue.Finding.FirstSequence);
            Add(networkIssue.Network,networkIssue.Finding.LastSequence);
        }
        foreach(var v in values)
        {
            foreach(var sequence in v.Frames)Add(v.Network,sequence);
            Add(v.Network,v.Sequence);
        }
        var keys=refs.Distinct().ToArray();
        var packets=new Dictionary<(string,long),MarineWire>();
        foreach(var w in Run.Traffic)packets.TryAdd((w.Packet.Network,w.Packet.Sequence),w);
        int missing=0,remaining=16384;
        var frames=new List<object>();
        foreach(var key in keys.Take(32))
        {
            bool retained=packets.TryGetValue(key,out var w);
            if(!retained)missing++;
            string? hex=null;
            bool truncated=false;
            if(raw&&w!=null)
            {
                int count=Math.Min(w.Packet.Data.Length,remaining);
                truncated=count<w.Packet.Data.Length;
                hex=Convert.ToHexString(w.Packet.Data.AsSpan(0,count));
                remaining-=count;
            }
            frames.Add(new{network=Network(key.Network),key.Sequence,retained,metadata=w==null?null:PacketInfo(w),
                rawHex=hex,rawTruncated=truncated});
        }
        return Result(new{finding=issue==null?null:Describe(issue,true),readings=values.Take(4).Select(Reading),
            trend=reading==null?null:Trend(reading,Samples(reading)),withheld=(issue?.Readings.Length??values.Length)-values.Length,
            frames,missing,referenced=keys.Length,truncated=keys.Length>frames.Count||values.Length>4,
            scope="Retained packet references only. Missing frames may have expired. Inspect individual packets with marine_packet."});
    }
}
