using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Security.Cryptography;
using System.Threading;

namespace Nmea.Diagnostics;

internal sealed class KvaserChannel(string selected) : IVendorChannel,INativeCanTransmitter
{
    internal const string Library="canlib32.dll";
    private const int ChannelCaps=1, DescriptionAscii=26, NoMessage=-2;
    private const uint SilentCap=0x00200000, Virtual=0x10000;
    private static readonly object libraryLock=new();
    private static bool initialized;
    private int handle=-1;
    private bool online,transmitting;
    private readonly byte[] data=new byte[64];
    public string Description {get;private set;}="Kvaser CANlib";

    private static void EnsureInitialized()
    {
        lock(libraryLock)
        {
            if(initialized)return;
            canInitializeLibrary();
            initialized=true;
        }
    }

    private static void Check(int result,string operation)
    {
        if(result<0)throw new IOException($"Kvaser {operation} failed ({result}). Check CANlib, channel and bus status.");
    }

    private static uint Capabilities(int number)
    {
        byte[] caps=new byte[4];
        Check(canGetChannelData(number,ChannelCaps,caps,4),"capabilities");
        return BitConverter.ToUInt32(caps);
    }

    // CANlib can renumber every channel when a device is attached. Identify the selected
    // board and connector separately from its temporary index, without logging its serial.
    internal static bool IsLabel(string name)=>name.Length==15 && name.StartsWith("Kvaser ",StringComparison.Ordinal)
        && name.AsSpan(7).IndexOfAnyExcept("0123456789ABCDEF")<0;
    internal static string Label(byte[] identity)=>"Kvaser "+Convert.ToHexString(SHA256.HashData(identity),0,4);
    private static string Identify(int number,bool byHandle)
    {
        byte[] Field(int key,int length)
        {
            var bytes=new byte[length];
            Check(byHandle?canGetHandleData(number,key,bytes,(nuint)length):canGetChannelData(number,key,bytes,(nuint)length),"identity");
            return bytes;
        }
        return Label([..Field(11,8),..Field(7,8),..Field(6,4)]); // EAN, serial, connector on card
    }

    private static Dictionary<string,int> Enumerate()
    {
        EnsureInitialized();
        var found=new Dictionary<string,int>();
        lock(libraryLock)
        {
            Check(canEnumHardwareEx(out int count),"enumeration");
            for(int i=0;i<Math.Min(count,256);i++)
            {
                if((Capabilities(i)&Virtual)!=0)continue;
                string name=Identify(i,false);
                if(!found.TryAdd(name,i))found[name]=-1;
            }
        }
        return found;
    }

    internal static IEnumerable<string> Names()
    {
        foreach(var item in Enumerate())if(item.Value>=0)yield return item.Key;
    }

    internal static int Bitrate(int kbps)=>kbps switch
    {125=>-4,250=>-3,500=>-2,1000=>-1,_=>throw new ArgumentException("Invalid Kvaser bitrate.")};

    public void Start(int kbps,CanMode mode)=>StartCore(kbps,mode,default);
    void StartCore(int kbps,CanMode mode,CancellationToken cancel)
    {
        EnsureInitialized();
        if(!Enumerate().TryGetValue(selected,out int channel) || channel<0)
            throw new IOException("Kvaser channel missing or ambiguous. Refresh adapters.");
        uint caps=Capabilities(channel);
        if((caps&Virtual)!=0)throw new IOException("Select a physical Kvaser channel.");
        if(mode==CanMode.Silent && (caps&SilentCap)==0)
            throw new IOException("This Kvaser channel does not advertise silent operation.");
        cancel.ThrowIfCancellationRequested();
        handle=canOpenChannel(channel,0x0008|0x0080); // Exclusive, require initialization access.
        Check(handle,"open");
        if(Identify(handle,true)!=selected)throw new IOException("Kvaser selection changed. Refresh adapters.");
        Check(canSetBusParams(handle,Bitrate(kbps),0,0,0,0,0),"bitrate");
        uint driver=mode==CanMode.Silent?1u:4u;
        Check(canSetBusOutputControl(handle,driver),"output mode");
        Check(canGetBusOutputControl(handle,out uint applied),"mode readback");
        if(applied!=driver)throw new IOException("CANlib did not confirm the requested mode.");
        var text=new byte[128];
        if(canGetChannelData(channel,DescriptionAscii,text,128)>=0)
            Description=Encoding.ASCII.GetString(text).Split('\0')[0]+" · "+mode+" driver setting";
        cancel.ThrowIfCancellationRequested();
        Check(canBusOn(handle),"bus on");
        online=true;
    }

    public bool Poll(Action<ParsedPacket> accept,Action<ParserIssue> reject)
    {
        int result=canRead(handle,out uint id,data,out uint dlc,out uint flags,out _);
        if(result==NoMessage)return false;
        Check(result,"receive");
        Decode(id,dlc,flags,data,accept,reject);
        return true;
    }

    internal static void Decode(uint id,uint dlc,uint flags,byte[] buffer,Action<ParsedPacket> accept,Action<ParserIssue> reject)
    {
        if((flags&0x0600)!=0)reject(new("CanOverflow","Kvaser hardware or software receive overflow.",0));
        if((flags&0x0201f920)!=0){reject(new("CanStatus",$"Kvaser flags 0x{flags:X}. No classic data.",0));return;}
        if((flags&0xc0)!=0)return; // TX acknowledgement or request.
        if((flags&6) is not (2 or 4)){reject(new("CanFormat","Missing or conflicting Kvaser frame width.",0));return;}
        VendorSource.Message(id,dlc,(flags&4)!=0,(flags&1)!=0,buffer,accept,reject);
    }

    public void OpenOutput(int kbps,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        StartCore(kbps,CanMode.Normal,cancel);
        transmitting=true;
    }

    internal static uint OutputFlags(ParsedPacket frame)
    {
        VendorSource.ValidateOutput(frame);
        return (frame.Extended?4u:2u)|(frame.Remote?1u:0u);
    }

    public void Send(ParsedPacket frame,CancellationToken cancel)
    {
        if(!online || !transmitting)throw new InvalidOperationException("Kvaser output is closed.");
        uint flags=OutputFlags(frame);
        // CANlib receives a valid payload address even for DLC-only remote requests.
        var bytes=new byte[8];
        frame.Data.CopyTo(bytes,0);
        cancel.ThrowIfCancellationRequested();
        Check(canWriteWait(handle,frame.CanId,bytes,(uint)frame.Dlc,flags,100),"write or wait for transmit");
    }

    public void Dispose()
    {
        if(handle<0)return;
        transmitting=false;
        int previous=handle;handle=-1;
        try { if(online)Check(canBusOff(previous),"bus off"); }
        finally { online=false;Check(canClose(previous),"release"); }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library,ExactSpelling=true)] private static extern void canInitializeLibrary();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library,ExactSpelling=true)] private static extern int canEnumHardwareEx(out int count);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library,ExactSpelling=true)] private static extern int canGetHandleData(int handle,int item,[Out] byte[] value,nuint size);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library,ExactSpelling=true)] private static extern int canGetChannelData(int channel,int item,[Out] byte[] value,nuint size);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library,ExactSpelling=true)] private static extern int canOpenChannel(int channel,int flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library,ExactSpelling=true)] private static extern int canSetBusParams(int h,int rate,uint tseg1,uint tseg2,uint sjw,uint samples,uint syncMode);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library,ExactSpelling=true)] private static extern int canSetBusOutputControl(int h,uint mode);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library,ExactSpelling=true)] private static extern int canGetBusOutputControl(int h,out uint mode);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library,ExactSpelling=true)] private static extern int canBusOn(int h);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library,ExactSpelling=true)] private static extern int canBusOff(int h);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library,ExactSpelling=true)] private static extern int canClose(int h);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library,ExactSpelling=true)] private static extern int canRead(int h,out uint id,[Out] byte[] bytes,out uint dlc,out uint flags,out uint time);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library,ExactSpelling=true)] private static extern int canWriteWait(int h,uint id,[In] byte[] bytes,uint dlc,uint flags,uint timeout);
}
