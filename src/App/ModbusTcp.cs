using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

internal static class ModbusTcp
{
    internal static int RtuLength(ReadOnlySpan<byte> prefix,ModbusRead block)
    {
        if(prefix[0]==block.Unit)
        {
            if(prefix[1]==(block.Function|0x80))return 5;
            if(prefix[1]==block.Function && prefix[2]==block.ByteCount)return 5+block.ByteCount;
        }
        throw new IOException($"{block} · Unexpected RTU response. Check unit, framing and other traffic.");
    }

    internal static async Task Run(Stream stream,MeterRegister meter,Action<byte[],double?> emit,CancellationToken cancel,Action<string>? gap=null)
    {
        var blocks=ModbusMeter.Plan(meter).Blocks;
        if(meter.MonitorOnly)
        {
            var monitor=new RtuMonitor(meter);
            byte[] data=new byte[8192];
            while(true)
            {
                int n;
                if(monitor.Pending)
                {
                    using var wait=CancellationTokenSource.CreateLinkedTokenSource(cancel);
                    wait.CancelAfter(2000);
                    try{n=await stream.ReadAsync(data,wait.Token);}
                    catch(OperationCanceledException) when(!cancel.IsCancellationRequested)
                    {
                        monitor.Feed([],Environment.TickCount64,emit,gap);
                        continue;
                    }
                }
                else n=await stream.ReadAsync(data,cancel);
                if(n==0)throw new EndOfStreamException("RTU tunnel disconnected");
                monitor.Feed(data.AsSpan(0,n),Environment.TickCount64,emit,gap);
            }
        }

        byte[] response=new byte[259];
        ushort transaction=0;
        for(int index=0;;index=(index+1)%blocks.Count)
        {
            var block=blocks[index];
            var request=ModbusMeter.Request(++transaction,meter,index);
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(4000);
            try
            {
                cancel.ThrowIfCancellationRequested();
                long start=Stopwatch.GetTimestamp();
                await stream.WriteAsync(request,timeout.Token);
                int size=await ReadReply(stream,block,meter.RtuOverTcp,response,timeout.Token);
                emit([..request,..response.AsSpan(0,size)],Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
            catch(OperationCanceledException) when(!cancel.IsCancellationRequested)
            {throw new IOException($"{block} · Modbus response timeout (4 s)");}
            await Task.Delay(1000,cancel);
        }
    }

    internal static async Task<int> ReadReply(Stream stream,ModbusRead block,bool rtu,byte[] response,CancellationToken cancel)
    {
        int size;
        if(rtu)
        {
            await stream.ReadExactlyAsync(response.AsMemory(0,3),cancel).ConfigureAwait(false);
            size=RtuLength(response,block);
            await stream.ReadExactlyAsync(response.AsMemory(3,size-3),cancel).ConfigureAwait(false);
        }
        else
        {
            await stream.ReadExactlyAsync(response.AsMemory(0,7),cancel).ConfigureAwait(false);
            size=6+BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(4,2));
            if(size!=9 && size!=9+block.ByteCount)throw new IOException($"{block} · Invalid Modbus TCP length");
            await stream.ReadExactlyAsync(response.AsMemory(7,size-7),cancel).ConfigureAwait(false);
        }
        return size;
    }
}
