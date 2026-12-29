using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Nmea.Diagnostics;

// Qualification is per fixture (adapter revision, firmware, independent observer,
// watchdog and assigned NAME). No CLI flag, COM name, imported profile or MCP
// request can register a fixture. The shipping table is deliberately empty.
internal sealed record BenchStation(string Id,int Address,int Peer,ulong Name,Func<IBenchLink> Open)
{
    internal static readonly BenchStation[] Qualified=[];
    internal const string Hold="No qualified fixture. Check controller status, external stop and independent capture on an isolated bench.";
}
internal sealed record BenchRx(long Sequence,int Ms,uint CanId,byte[] Data,bool Echo=false);
internal interface IBenchLink : IDisposable
{
    // Begin must fail unless identity, exclusive ownership, error state, no-retry
    // mode and the independent timeout/cutoff have been verified.
    void Begin(string fixture,int maximumMs);
    bool Healthy {get;}
    IEnumerable<BenchRx> Read();
    void Submit(uint id,byte[] payload);
    bool AbortAndVerifyIdle();
}

// Reviewed fixtures own the interlock and independent observation channel.
// Keep this path separate from WaveshareSource and its reconnection machinery.
internal interface IBenchInterlock : IDisposable
{
    bool Ready {get;}
    void VerifyAndEnable(string fixture,int maximumMs);
    IEnumerable<BenchRx> Observe();
    bool CutAndVerifyIdle();
}
internal sealed class WaveshareBenchLink(string port,string expectedUsb,IBenchInterlock observer) : IBenchLink
{
    readonly Win32SerialConnection connection=new();
    bool open;
    public void Begin(string fixture,int maximumMs)
    {
        if(string.IsNullOrWhiteSpace(expectedUsb)||PresentPorts.Find(port)!=expectedUsb)
            throw new IOException("Fixture identity changed.");
        connection.Open(port);
        if(PresentPorts.Find(port)!=expectedUsb)throw new IOException("Fixture identity changed.");
        connection.SetSerialOptions(2000000);connection.Purge();
        byte[] config=WaveshareSource.Configuration(CanMode.Normal);
        config[14]=1;config[19]=unchecked((byte)(config[19]+1)); // disable automatic retries
        if(connection.WriteConfiguration(config)!=config.Length)throw new IOException("Incomplete setup.");
        observer.VerifyAndEnable(fixture,maximumMs);
        open=true;
    }
    public bool Healthy=>open&&observer.Ready;
    public IEnumerable<BenchRx> Read()=>observer.Observe();
    internal static byte[] Packet(uint id,byte[] payload)
    {
        var h=Header.Decode(id,true)!;
        if(payload.Length is <1 or >8 || h.Pgn is not (59904 or 60928 or 126464 or 126993 or 126996 or 127488 or 127489))
            throw new InvalidOperationException("Unsupported bench message.");
        var data=new byte[7+payload.Length];
        data[0]=0xaa;data[1]=(byte)(0xe0|payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(2),id);
        payload.CopyTo(data,6);data[^1]=0x55;
        return data;
    }
    public void Submit(uint id,byte[] payload)
    {
        if(!Healthy)throw new IOException("Fixture unavailable.");
        var bytes=Packet(id,payload);
        if(connection.WriteConfiguration(bytes)!=bytes.Length)throw new IOException("Incomplete submission.");
    }
    public bool AbortAndVerifyIdle()
    {
        open=false;
        bool idle=observer.CutAndVerifyIdle();
        connection.Purge();
        return idle;
    }
    public void Dispose(){open=false;try{connection.Dispose();}finally{observer.Dispose();}}
}

// One worker owns timing. Requests and telemetry are bounded separately.
// No catch-up bursts, and no new transfer while a part awaits confirmation.
internal sealed class BenchScheduler(BenchPlan plan,BenchStation station,IBenchLink link)
{
    readonly BenchNode node=new(station.Address,station.Name,"Bench instrument",plan.Spec.Mode!="discovery");
    readonly Queue<BenchBurst> ready=[];
    readonly Queue<int> recent=[];
    readonly List<BenchCheck> results=[];
    readonly List<MarinePacket> evidence=[];
    readonly Dictionary<int,(long Sent,int At)> inquiries=[];
    readonly MessageAssembler assembler=new(TimeSpan.TicksPerSecond/4,(_,_)=>throw new IOException("Incomplete peer response."));
    int part,next,previous=-1,lastSend=-100,lastSeen=-1,request;
    long seq;
    bool started,claimed;
    (uint Id,byte[] Payload,int At)? pending;
    internal int Submitted {get;private set;}
    internal int Confirmed {get;private set;}
    internal int Dropped {get;private set;}
    internal BenchCheck[] Checks=>results.ToArray();
    internal MarinePacket[] Evidence=>evidence.ToArray();
    internal void Begin()
    {
        if(plan.Spec.Channels is {Length:>0} || plan.Spec.Mode=="signals")
            throw new IOException("Custom channels are virtual only.");
        if(station.Address is <0 or >253 || station.Peer is <0 or >253 || station.Peer==station.Address ||
            station.Name is 0 or BenchNode.VirtualName)throw new IOException("Invalid test identity.");
        link.Begin(station.Id,plan.DurationMs+2000);
        started=true;
    }
    void Receive(BenchRx rx,int now)
    {
        if(rx.Echo)return;
        if(rx.Ms<lastSeen || rx.Ms>now || now-rx.Ms>50 || rx.Sequence<=seq || rx.Data.Length>8)
            throw new IOException("Invalid or late evidence.");
        lastSeen=rx.Ms;seq=rx.Sequence;
        var h=Header.Decode(rx.CanId,true)!;
        if(h.Source!=station.Address && h.Source!=station.Peer)throw new IOException("Unexpected node.");
        if(evidence.Count>=16000)throw new IOException("Evidence capacity reached.");
        evidence.Add(new("Bench monitor","nmea2000",seq,BenchTrace.Epoch.AddMilliseconds(rx.Ms),[..rx.Data]){CanId=rx.CanId});
        if(h.Source==station.Address)
        {
            if(pending is not {} p || p.Id!=rx.CanId || rx.Ms<p.At || !rx.Data.AsSpan().SequenceEqual(p.Payload))
                throw new IOException("Address conflict or unexpected transmission.");
            pending=null;Confirmed++;return;
        }
        foreach(var reply in node.Receive(now,rx.CanId,rx.Data))ready.Enqueue(reply);
        if(!inquiries.TryGetValue(h.Pgn,out var asked)||rx.Ms<asked.At||rx.Ms-asked.At>1000)return;
        if(h.Pgn is 126464 or 126996)
        {
            var frame=new Frame(Guid.Empty,seq,BenchTrace.Epoch.AddMilliseconds(rx.Ms),rx.Ms*TimeSpan.TicksPerMillisecond,
                new("MONITOR"),rx.CanId,true,false,rx.Data.Length,rx.Data);
            var msg=assembler.Fast(frame,0);
            if(msg==null || (h.Pgn==126996?msg.Data.Length!=134:msg.Data.Length<4 || (msg.Data.Length-1)%3!=0))return;
        }
        else if(rx.Data.Length!=8)return;
        inquiries.Remove(h.Pgn);
        results.Add(new(1,0,now,"PGN "+h.Pgn,null,null,"","Pass","Peer response",asked.Sent,seq,1,DelayMs:rx.Ms-asked.At));
    }
    internal bool Tick(int ms,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(!started||!link.Healthy||ms<0||ms<previous||ms-previous>100)throw new IOException("Controller, watchdog or scheduling fault.");
        previous=ms;
        while(recent.TryPeek(out int stamp)&&ms-stamp>=100)recent.Dequeue();
        foreach(var rx in link.Read())
        {
            cancel.ThrowIfCancellationRequested();
            recent.Enqueue(ms);
            if(recent.Count>30)throw new IOException("Excessive bench traffic.");
            Receive(rx,ms);
        }
        if(pending is {} waiting && ms-waiting.At>30)throw new IOException("No independent confirmation.");
        if(ms>=plan.DurationMs+500)
        {
            if(pending!=null||ready.Count>0||next<plan.Messages.Length)throw new IOException("Outstanding traffic at deadline.");
            foreach(var pair in inquiries)
                results.Add(new(1,0,ms,"PGN "+pair.Key,null,null,"","Inconclusive","Timeout",pair.Value.Sent));
            return true;
        }
        if(!claimed){ready.Enqueue(node.Claim(ms));claimed=true;}
        if(node.Heartbeat(ms) is {} heartbeat)ready.Enqueue(heartbeat);
        if(plan.Spec.Mode=="discovery" && request<3 && ms>=500+request*1100 && ready.Count==0 && pending==null)
        {
            int pgn=new[]{60928,126996,126464}[request++];
            ready.Enqueue(node.Request(ms,station.Peer,pgn));
        }
        while(next<plan.Messages.Length && plan.Messages[next].Ms+500<=ms)
        {
            var message=plan.Messages[next++];
            if(ms-message.Ms-500>30){Dropped+=message.Frames;continue;}
            ready.Enqueue(node.Telemetry(ms,message));
        }
        if(ready.Count>6)throw new IOException("Output queue at capacity.");
        if(pending!=null || ms-lastSend<2 || !ready.TryPeek(out var burst))return false;
        if(ms-burst.Ms>100)throw new IOException("Late transfer.");
        if(part==0 && burst.Pgn is 127488 or 127489 && ms-burst.Ms>30)
        {Dropped+=burst.Parts.Length;ready.Dequeue();return false;}
        byte[] payload=burst.Parts[part++];
        cancel.ThrowIfCancellationRequested();
        if(!link.Healthy)throw new IOException("Interlock lost.");
        link.Submit(burst.Id,payload);lastSend=ms;Submitted++;pending=(burst.Id,payload,ms);
        if(burst.Pgn==59904)inquiries[payload[0]|payload[1]<<8|payload[2]<<16]=(Submitted,ms);
        if(part==burst.Parts.Length){ready.Dequeue();part=0;}
        return false;
    }
}
