using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Nmea.Diagnostics;

internal sealed class PeakChannel(int index) : IVendorChannel,INativeCanTransmitter
{
    internal const string Library="PCANBasic.dll";
    private const byte Condition=0x0d, ListenOnly=8, HardwareName=0x0e;
    private const uint Available=1, Empty=0x20;
    private readonly ushort handle=Handle(index);
    private bool active;
    private bool transmitting;
    public string Description {get;private set;}="PEAK PCAN-USB";

    internal static ushort Handle(int number) => number switch
    {
        >=1 and <=8 => (ushort)(0x50+number),
        >=9 and <=16 => (ushort)(0x500+number),
        _=>throw new ArgumentOutOfRangeException(nameof(number))
    };

    internal static ushort Bitrate(int kbps)=>kbps switch
    {125=>0x031c,250=>0x011c,500=>0x001c,1000=>0x0014,_=>throw new ArgumentException("Invalid PCAN bitrate.")};

    private static bool Free(ushort bus)=>Get(bus,Condition,out uint condition,4)==0 && condition==Available;
    internal static IEnumerable<string> Names()
    {
        for(int i=1;i<=16;i++)if(Free(Handle(i)))yield return "PCAN USB"+i;
    }

    private static void Check(uint result,string operation)
    {
        if(result!=0)throw new IOException($"PCAN {operation} failed (0x{result:X}). Check PCAN-Basic, channel and bus status.");
    }

    public void Start(int kbps, CanMode mode)=>StartCore(kbps,mode,default);
    void StartCore(int kbps,CanMode mode,CancellationToken cancel)
    {
        if(!Free(handle))throw new IOException("PCAN-USB channel is unavailable or in use. Refresh adapters.");
        uint silent=mode==CanMode.Silent?1u:0u;
        // Set the pre-initialization parameter before CAN_Initialize can take the controller online.
        cancel.ThrowIfCancellationRequested();
        Check(Set(handle,ListenOnly,ref silent,4),"setting listen-only");
        cancel.ThrowIfCancellationRequested();
        uint result=Initialize(handle,Bitrate(kbps),0,0,0);
        active=result is 0 or 0x02000000; // PCAN_ERROR_CAUTION can still allocate a channel.
        Check(result,"initialization");
        Check(Get(handle,ListenOnly,out uint applied,4),"mode readback");
        if(applied!=silent)throw new IOException("PCAN driver did not confirm the requested mode.");
        var text=new byte[64];
        if(Name(handle,HardwareName,text,64)==0)
            Description="PEAK "+Encoding.ASCII.GetString(text).Split('\0')[0]+" · "+mode+" driver setting";
    }

    // TPCANMsg starts with a 32-bit ID, message flags, DLC, then eight data bytes.
    private readonly byte[] message=new byte[16];
    public bool Poll(Action<ParsedPacket> accept,Action<ParserIssue> reject)
    {
        uint result=Read(handle,message,0);
        if(result==Empty)return false;
        if((result&0x10)!=0)throw new IOException("PCAN controller is bus-off. Check the network and reconnect.");
        if(result!=0 && (result&~0x6eu)==0)
        {
            reject(new("CanStatus",$"PCAN status 0x{result:X}. Input may be incomplete.",0));
            return false;
        }
        Check(result,"receive");
        Decode(message,accept,reject);
        return true;
    }

    internal static void Decode(byte[] frame,Action<ParsedPacket> accept,Action<ParserIssue> reject)
    {
        byte flags=frame[4];
        if((flags&0xdc)!=0){reject(new("CanStatus",$"PCAN flags 0x{flags:X2}. No classic data.",0));return;}
        if((flags&0x20)!=0)return; // Local echo.
        VendorSource.Message(BitConverter.ToUInt32(frame),frame[5],(flags&2)!=0,(flags&1)!=0,frame.AsSpan(6,8),accept,reject);
    }

    public void OpenOutput(int kbps,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        StartCore(kbps,CanMode.Normal,cancel);
        transmitting=true;
    }

    internal static byte[] Encode(ParsedPacket frame)
    {
        VendorSource.ValidateOutput(frame);
        var bytes=new byte[16];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes,frame.CanId);
        bytes[4]=(byte)((frame.Remote?1:0)|(frame.Extended?2:0));
        bytes[5]=(byte)frame.Dlc;
        frame.Data.CopyTo(bytes,6);
        return bytes;
    }

    public void Send(ParsedPacket frame,CancellationToken cancel)
    {
        if(!active || !transmitting)throw new InvalidOperationException("PCAN output is closed.");
        var bytes=Encode(frame);
        cancel.ThrowIfCancellationRequested();
        Check(Write(handle,bytes),"write");
    }

    public void Dispose()
    {
        if(!active)return;
        active=transmitting=false;
        Check(Uninitialize(handle),"release");
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library,EntryPoint="CAN_GetValue",ExactSpelling=true)]
    private static extern uint Get(ushort channel,byte parameter,out uint value,uint size);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library,EntryPoint="CAN_GetValue",ExactSpelling=true)]
    private static extern uint Name(ushort channel,byte parameter,[Out] byte[] value,uint size);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library,EntryPoint="CAN_SetValue",ExactSpelling=true)]
    private static extern uint Set(ushort channel,byte parameter,ref uint value,uint size);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library,EntryPoint="CAN_Initialize",ExactSpelling=true)]
    private static extern uint Initialize(ushort channel,ushort baud,byte type,uint io,ushort irq);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library,EntryPoint="CAN_Uninitialize",ExactSpelling=true)]
    private static extern uint Uninitialize(ushort channel);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library,EntryPoint="CAN_Read",ExactSpelling=true)]
    private static extern uint Read(ushort channel,[Out] byte[] data,nint timestamp);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library,EntryPoint="CAN_Write",ExactSpelling=true)]
    private static extern uint Write(ushort channel,[In] byte[] data);
}
