using System;
using System.Collections.Generic;

namespace Nmea.Diagnostics;

// Fan-in from the selected receiver producers. No disk IO, UI, decoder or
// recorder lock is held under this gate. A dropped row consumes its original
// sequence as a loss marker, even when that receiver never sends again.
internal sealed class FlightInbox(int capacity=16384)
{
    const long MaxBytes=16*1024*1024;
    readonly object gate=new();
    readonly Queue<MarinePacket> queue=[];
    readonly Dictionary<string,(MarinePacket First,long Count)> lost=[];
    long bytes,missed;
    bool closed;
    internal long Lost {get{lock(gate)return missed;}}
    internal int Pending {get{lock(gate)return queue.Count+lost.Count;}}
    internal bool Drained {get{lock(gate)return closed&&queue.Count==0&&lost.Count==0;}}
    internal void Close(){lock(gate)closed=true;}
    internal static long Cost(MarinePacket p)=>256+p.Data.Length+2*(p.Gap?.Length??0);
    internal void Post(MarinePacket p)
    {
        lock(gate)
        {
            if(closed)return;
            if(lost.TryGetValue(p.Network,out var pending))
            {
                if(Add(Gap(pending)))lost.Remove(p.Network);
                else {lost[p.Network]=(pending.First,pending.Count+1);missed++;return;}
            }
            if(Add(p))return;
            lost[p.Network]=(p,1);missed++;
        }
    }
    bool Add(MarinePacket p)
    {
        long size=Cost(p);
        if(queue.Count>=capacity||bytes+size>MaxBytes)return false;
        queue.Enqueue(p);bytes+=size;
        return true;
    }
    static MarinePacket Gap((MarinePacket First,long Count) pending)
    {
        var p=pending.First;
        return new(p.Network,p.Protocol,p.Sequence,p.Utc,[])
        {
            ArrivalUtc=p.ArrivalUtc,Can=p.Can,Register=p.Register,
            Gap=$"Flight recorder queue full · {pending.Count} rows lost"
        };
    }
    internal bool TryRead(out MarinePacket packet)
    {
        lock(gate)
        {
            if(queue.TryDequeue(out packet!)){bytes-=Cost(packet);return true;}
            foreach(var pair in lost)
            {
                packet=Gap(pair.Value);
                lost.Remove(pair.Key);
                return true;
            }
            return false;
        }
    }
}
