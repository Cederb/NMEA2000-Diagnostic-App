using System;
using System.IO;
using System.Threading;

namespace Nmea.Diagnostics;

// Separate from IVendorChannel. An ordinary receiver, even in normal mode,
// never enables a write path. The output runner owns its own handle.
internal interface INativeCanTransmitter : IDisposable
{
    void OpenOutput(int kbps,CancellationToken cancel);
    void Send(ParsedPacket frame,CancellationToken cancel);
}

internal interface IVendorChannel : IDisposable
{
    string Description { get; }
    void Start(int kbps, CanMode mode);
    bool Poll(Action<ParsedPacket> accept, Action<ParserIssue> reject);
}

/// <summary>One vendor handle per capture worker. Channel enumeration never puts a bus online.</summary>
internal sealed class VendorSource(Func<IVendorChannel> create,Func<int,IVendorChannel>? createFd=null) : IDirectCanSource
{
    private IVendorChannel? channel;
    private AdapterContext? context;
    public string? AdapterDetails => channel?.Description;
    public void Open(AdapterContext options)
    {
        if(context!=null)throw new InvalidOperationException("CAN channel already open.");
        options.Can?.Validate();
        if(options.Can?.Bus.DataKbps!=null && createFd==null)throw new ArgumentException("This driver uses classic CAN.");
        context=options;
    }

    public void Configure(CanMode mode)
    {
        if(context==null)throw new InvalidOperationException("Open a channel first.");
        if(mode is not (CanMode.Silent or CanMode.Normal) || context.Can!=null && mode!=CanMode.Silent)
            throw new ArgumentException("CAN profiles require silent mode.");
        var previous=channel;
        channel=null;
        previous?.Dispose();
        var next=context.Can?.Bus.DataKbps is int rate?createFd!(rate):create();
        try { next.Start(context.Can?.Bus.Kbps??250,mode);channel=next; }
        catch { next.Dispose();throw; }
    }

    public bool Poll(Action<ParsedPacket> accept,Action<ParserIssue> reject) =>
        (channel??throw new InvalidOperationException("No CAN channel.")).Poll(accept,reject);

    internal static void ValidateOutput(ParsedPacket frame,bool fd=false)
    {
        if(frame.Data==null || frame.CanId>(frame.Extended?0x1fffffffu:0x7ffu))
            throw new InvalidDataException("Invalid CAN identifier or missing payload.");
        if(frame.Flags==CanFrameFlags.None)
        {
            if(frame.Dlc is <0 or >8 || frame.Data.Length!=(frame.Remote?0:frame.Dlc))
                throw new InvalidDataException("Invalid classic CAN data or remote length.");
            return;
        }
        if(!fd || frame.Remote || (frame.Flags!=CanFrameFlags.Fd && frame.Flags!=(CanFrameFlags.Fd|CanFrameFlags.BitRateSwitch))
            || CanFd.Length(frame.Dlc)!=frame.Data.Length)
            throw new InvalidDataException("Choose a supported CAN FD length and data rate. FD remote frames and ESI injection are unavailable.");
    }

    internal static uint SocketId(ParsedPacket frame)=>frame.CanId|(frame.Extended?0x80000000u:0)|(frame.Remote?0x40000000u:0);

    internal static void Message(uint id,uint length,bool extended,bool remote,ReadOnlySpan<byte> bytes,
        Action<ParsedPacket> accept,Action<ParserIssue> reject)
    {
        if(length>8 || id>(extended?0x1fffffffu:0x7ffu) || length>bytes.Length)
        {
            reject(new("CanFormat","Invalid classic CAN identifier or length.",0));
            return;
        }
        accept(new(id,extended,remote,(int)length,remote ? [] : bytes[..(int)length].ToArray()));
    }

    public void Close()
    {
        var current=channel;
        channel=null;context=null;
        current?.Dispose();
    }
    public void Dispose()=>Close();
}
