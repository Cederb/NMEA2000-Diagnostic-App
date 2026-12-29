using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

// Correlation is mandatory. A reply contains neither address nor an identifier for the request.
// Retain at most one maximum RTU request/response pair across fragmented serial or TCP reads.
internal sealed class RtuMonitor(MeterRegister meter)
{
    readonly ModbusMap plan=ModbusMeter.Plan(meter);
    readonly byte[] window=new byte[8+5+250];
    ModbusRead? awaiting;
    int used;
    long last,requested;
    internal bool Pending=>awaiting.HasValue;
    internal void Reset(){used=0;awaiting=null;}
    internal void Feed(ReadOnlySpan<byte> bytes,long now,Action<byte[]> emit)=>Feed(bytes,now,(b,_)=>emit(b),null);
    internal void Feed(ReadOnlySpan<byte> bytes,long now,Action<byte[],double?> emit,Action<string>? gap)
    {
        if(now-last>=2000)
        {
            if(awaiting is {} pending)gap?.Invoke($"{pending} · No complete RTU reply");
            Reset();
        }
        foreach(byte b in bytes)
        {
            window[used++]=b;
            while(used>=8)
            {
                int skip=1;
                if(awaiting==null && window[1] is >=1 and <=4 && ModbusMeter.ValidRtuCrc(window.AsSpan(0,8)) &&
                    ModbusMeter.MatchRead(window.AsSpan(0,6),plan,true,out var request))
                {
                    requested=now;
                    awaiting=request;
                }
                if(awaiting is {} read)
                {
                    if((used<9 || window[8]==read.Unit) &&
                        (used<10 || window[9]==read.Function || window[9]==(read.Function|0x80)) &&
                        (used<11 || window[9]!=read.Function || window[10]==read.ByteCount))
                    {
                        int size=used>=10 && window[9]!=read.Function?13:13+read.ByteCount;
                        if(used<size)break;
                        // Preserve rejected pairs for diagnostics. Keep scanning a bad pair in
                        // case the missing reply was followed directly by another request.
                        emit(window[..size],now>requested?now-requested:null);
                        if(ModbusMeter.ValidRtuCrc(window.AsSpan(8,size-8)))skip=size;
                    }
                    else gap?.Invoke($"{read} · Expected RTU reply missing or mismatched");
                    awaiting=null;
                }
                used-=skip;
                window.AsSpan(skip,used).CopyTo(window);
            }
        }
        if(!bytes.IsEmpty)last=now;
    }
}

internal static class UsbRs485
{
    internal static async Task Run(IRs485Port port,InputOptions options,Action<byte[],double?> emit,Action<string> gap,CancellationToken cancel)
    {
        var meter=options.Register??throw new ArgumentException("Select a Modbus register or map.");
        if(!meter.MonitorOnly)
        {
            await Poll(port,meter,emit,cancel);
            return;
        }
        var monitor=new RtuMonitor(meter);
        var buffer=new byte[8192];
        while(true)
        {
            cancel.ThrowIfCancellationRequested();
            var q=port.Query();
            if(q.NativeError.HasValue)throw new IOException("USB-RS485 port error "+q.NativeError);
            if(q.Errors!=SerialErrors.None)
            {
                gap(q.Errors.ToString());
                monitor.Reset();
            }
            int count=q.QueuedBytes==0?0:port.Read(buffer,Math.Min(buffer.Length,q.QueuedBytes));
            monitor.Feed(buffer.AsSpan(0,count),Environment.TickCount64,emit,gap);
            if(count==0)await Task.Delay(4,cancel);
        }
    }

    static async Task Poll(IRs485Port port,MeterRegister meter,Action<byte[],double?> emit,CancellationToken cancel)
    {
        var blocks=ModbusMeter.Plan(meter).Blocks;
        byte[] chunk=new byte[263],reply=new byte[263];
        // Let existing traffic become visible before sending the first request.
        await Task.Delay(150,cancel);
        for(int index=0;;index=(index+1)%blocks.Count)
        {
            long start=Stopwatch.GetTimestamp();
            byte[] pair=await Exchange(port,meter,index,chunk,reply,cancel);
            emit(pair,Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            await Task.Delay(1000,cancel);
        }
    }

    // A single request for both continuous polling and a reviewed output step.
    internal static async Task<byte[]> Exchange(IRs485Port port,MeterRegister meter,int index,
        byte[] chunk,byte[] reply,CancellationToken cancel)
    {
        if(meter.MonitorOnly || !meter.SerialRtu)throw new ArgumentException("Select an active serial RTU read.");
        var block=ModbusMeter.Plan(meter).Blocks[index];
        byte[] request=ModbusMeter.Request(0,meter,index);
        if(Available(port)!=0)throw new IOException("Traffic already present. Switch to Listen only and check for another master.");
        cancel.ThrowIfCancellationRequested();
        if(port.Write(request)!=request.Length)throw new IOException("Incomplete USB-RS485 request.");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(4000);
        int used=0;
        bool echo=false;
        try
        {
            while(true)
            {
                timeout.Token.ThrowIfCancellationRequested();
                int queued=Available(port);
                if(queued>reply.Length-used)throw new IOException("Unexpected RTU traffic. Check for another master.");
                int n=queued==0?0:port.Read(chunk,queued);
                if(n==0){await Task.Delay(4,timeout.Token).ConfigureAwait(false);continue;}
                chunk.AsSpan(0,n).CopyTo(reply.AsSpan(used));
                used+=n;
                // Some auto-direction adapters return an exact local echo, possibly fragmented.
                if(!echo && reply.AsSpan(0,Math.Min(used,8)).SequenceEqual(request.AsSpan(0,Math.Min(used,8))))
                {
                    if(used<8)continue;
                    echo=true;
                    used-=8;
                    reply.AsSpan(8,used).CopyTo(reply);
                }
                if(used<3)continue;
                int expected=ModbusTcp.RtuLength(reply,block);
                if(used>expected)throw new IOException("Unexpected RTU traffic. Check for another master.");
                if(used<expected)continue;
                return [..request,..reply.AsSpan(0,used)];
            }
        }
        catch(OperationCanceledException) when(!cancel.IsCancellationRequested)
        {throw new IOException($"{block} · RTU response timeout (4 s)");}
    }

    static int Available(IRs485Port port)
    {
        var q=port.Query();
        if(q.NativeError.HasValue)throw new IOException("USB-RS485 port error "+q.NativeError);
        if(q.Errors!=SerialErrors.None)throw new IOException("USB-RS485 error · "+q.Errors);
        return q.QueuedBytes;
    }
}
