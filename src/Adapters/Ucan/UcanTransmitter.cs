using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace Nmea.Diagnostics;

// One classic host frame outstanding at a time. A matching USB echo means
// the firmware returned this slot. It does not prove a remote node received it.
internal sealed class GsUsbTransmitter(string name,Func<string,IUcanTransmitConnection>? create=null) : INativeCanTransmitter
{
    readonly byte[] incoming=new byte[64];
    GsUsbSource? controller;
    IUcanTransmitConnection? channel;
    uint slot;
    Action<ParsedPacket>? accept;
    Action<ParserIssue>? reject;
    internal void Observe(Action<ParsedPacket> frame,Action<ParserIssue> issue){accept=frame;reject=issue;}
    internal bool Poll()
    {
        var usb=channel??throw new InvalidOperationException("UCAN output is closed.");
        int n=usb.Receive(incoming);
        if(n==0)return false;
        controller!.Decode(incoming.AsSpan(0,n),accept!,reject!);
        return true;
    }

    public void OpenOutput(int kbps,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(controller!=null)throw new InvalidOperationException("UCAN output is already open.");
        controller=new(label=>channel=create==null?new WinUsbCan(label,output:true):create(label));
        try
        {
            controller.OpenOutputController(name,kbps);
            cancel.ThrowIfCancellationRequested();
            controller.ConfigureOutput(cancel);
        }
        catch {Dispose();throw;}
    }

    internal static byte[] Encode(ParsedPacket frame,uint echo)
    {
        VendorSource.ValidateOutput(frame);
        if(echo>=10)throw new ArgumentOutOfRangeException(nameof(echo));
        var bytes=new byte[20];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes,echo);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4),VendorSource.SocketId(frame));
        bytes[8]=(byte)frame.Dlc;
        // Channel 0, classic frame flags and reserved byte stay zero.
        frame.Data.CopyTo(bytes,12);
        return bytes;
    }

    public void Send(ParsedPacket frame,CancellationToken cancel)
    {
        var usb=channel??throw new InvalidOperationException("UCAN output is closed.");
        var data=Encode(frame,slot);
        cancel.ThrowIfCancellationRequested();
        if(usb.Transmit(data)!=data.Length)throw new IOException("Incomplete UCAN write. Delivery is unknown.");
        long start=Stopwatch.GetTimestamp();
        while(Stopwatch.GetElapsedTime(start)<TimeSpan.FromMilliseconds(150))
        {
            cancel.ThrowIfCancellationRequested();
            int n=usb.Receive(incoming);
            if(n==0)continue;
            if(n is not (20 or 24) || incoming[9]!=0 || incoming[10]!=0)
                throw new IOException("Invalid UCAN reply or overflow while waiting for transmit echo.");
            uint id=BinaryPrimitives.ReadUInt32LittleEndian(incoming.AsSpan(4));
            if((id&0x20000000)!=0)throw new IOException("UCAN reported a controller error during output.");
            uint echo=BinaryPrimitives.ReadUInt32LittleEndian(incoming);
            if(echo==uint.MaxValue)
            {
                if(accept!=null)controller!.Decode(incoming.AsSpan(0,n),accept,reject!);
                continue;
            }
            if(echo!=slot)throw new IOException("Unexpected UCAN transmit echo.");
            slot=(slot+1)%10;
            return;
        }
        throw new TimeoutException("UCAN transmit echo timed out. Delivery is unknown.");
    }

    public void Dispose()
    {
        var current=controller;
        controller=null;
        channel=null;
        current?.Dispose();
    }
}
