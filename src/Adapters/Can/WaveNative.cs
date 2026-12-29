using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Nmea.Diagnostics;

// Use the specific x64 SDKs documented for these boards. Several incompatible
// drivers have the same file/export names. Never search PATH or the working directory.
internal sealed class WaveLibrary(string file,string sha256)
{
    internal static readonly WaveLibrary Classic=new("ControlCAN.dll","EB34F679DDD8C0A71D902647E3982AC5DAB10B111B1EB8C2524B63F9C235FB65");
    internal static readonly WaveLibrary Fd=new("ControlCANFD.dll","990276C7B922B6B40B16C264D198A2035DD5715309F40472760CBA8B64CFCF18");
    string PathName=>Path.Combine(AppContext.BaseDirectory,"Waveshare",file);
    internal string Status=>File.Exists(PathName)?"Library present · manual selection":"Missing "+file;
    nint module;

    internal void Verify(Stream stream)
    {
        if(stream.Length>1024*1024 || Convert.ToHexString(SHA256.HashData(stream))!=sha256)
            throw new IOException($"Unexpected {file}. Use the matching Waveshare x64 SDK from Install-WaveshareLibraries.ps1.");
    }

    // Only called on explicit connect under WavePool.Gate. Hold the verified file
    // open while loading and retain the module as long as delegates can reference it.
    internal T Bind<T>(string export) where T:Delegate
    {
        if(module==0)
        {
            if(!Environment.Is64BitProcess || !File.Exists(PathName))
                throw new IOException($"Missing Waveshare/{file} beside the app. Run Install-WaveshareLibraries.ps1 and install the Waveshare driver.");
            using var stream=File.OpenRead(PathName);
            Verify(stream);
            module=LoadLibraryExW(PathName,0,0x800); // LOAD_LIBRARY_SEARCH_SYSTEM32 for dependencies
            if(module==0)throw new IOException($"Cannot load {file} (Windows {Marshal.GetLastWin32Error()}). Check the Waveshare x64 runtime.");
        }
        return Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(module,export));
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    static extern nint LoadLibraryExW(string path,nint reserved,uint flags);

    internal static void Check(uint status,string operation)
    {
        if(status!=1)throw new IOException($"Waveshare {operation} failed (0x{status:X}). Check driver, device index and channel availability.");
    }
}

// Windows x64 Winapi delegates. Bind transmit only on the active output path.
internal sealed class WaveClassicDevice(uint index) : IWaveDevice,IWaveTransmit
{
    const uint Type=4; // VCI_USBCAN2
    delegate uint Command(uint type,uint index,uint argument);
    delegate uint Info(uint type,uint index,[Out] byte[] info);
    delegate uint Init(uint type,uint index,uint channel,[In] byte[] config);
    delegate uint Read(uint type,uint index,uint channel,[Out] byte[] frames,uint capacity,int timeout);
    delegate uint Write(uint type,uint index,uint channel,[In] byte[] frame,uint count);
    Write? write;
    delegate uint Close(uint type,uint index);

    readonly Command open=WaveLibrary.Classic.Bind<Command>("VCI_OpenDevice");
    readonly Close close=WaveLibrary.Classic.Bind<Close>("VCI_CloseDevice");
    readonly Info info=WaveLibrary.Classic.Bind<Info>("VCI_ReadBoardInfo");
    readonly Init init=WaveLibrary.Classic.Bind<Init>("VCI_InitCAN");
    readonly Command clear=WaveLibrary.Classic.Bind<Command>("VCI_ClearBuffer");
    readonly Command start=WaveLibrary.Classic.Bind<Command>("VCI_StartCAN");
    readonly Command reset=WaveLibrary.Classic.Bind<Command>("VCI_ResetCAN");
    readonly Read read=WaveLibrary.Classic.Bind<Read>("VCI_Receive");
    bool opened;

    public void Open(byte[] board)
    {
        WaveLibrary.Check(open(Type,index,0),"USB-CAN-B open");
        opened=true;
        WaveLibrary.Check(info(Type,index,board),"board information");
    }

    public void Initialize(uint channel,byte[] config,int nominalBps,int dataBps)=>
        WaveLibrary.Check(init(Type,index,channel,config),"channel initialization");

    public void Start(uint channel)
    {
        WaveLibrary.Check(clear(Type,index,channel),"clear channel");
        WaveLibrary.Check(start(Type,index,channel),"start");
    }

    public uint Receive(uint channel,bool fd,byte[] frames,uint capacity)=>
        read(Type,index,channel,frames,capacity,0);
    public uint Transmit(uint channel,bool fd,byte[] frame)
    {
        if(!opened || fd || frame.Length!=24 || channel>1)throw new InvalidOperationException("Invalid USB-CAN-B transmit request.");
        return (write??=WaveLibrary.Classic.Bind<Write>("VCI_Transmit"))(Type,index,channel,frame,1);
    }
    public void Reset(uint channel)=>WaveLibrary.Check(reset(Type,index,channel),"reset channel");
    public void Dispose()
    {
        if(!opened)return;
        opened=false;
        WaveLibrary.Check(close(Type,index),"close");
    }
}

internal sealed class WaveFdDevice(uint index) : IWaveDevice,IWaveTransmit
{
    const uint Type=41; // ZCAN_USBCANFD_200U
    delegate nint OpenBoard(uint type,uint index,uint reserved);
    delegate uint Info(nint handle,[Out] byte[] info);
    delegate uint Command(nint handle);
    delegate uint Set(nint device,uint channel,uint value);
    delegate nint Init(nint device,uint channel,[In] byte[] config);
    delegate uint Available(nint channel,byte type);
    delegate uint Read(nint channel,[Out] byte[] frames,uint capacity,int timeout);
    delegate uint Write(nint channel,[In] byte[] frame,uint count);
    Write? write,writeFd;

    readonly OpenBoard open=WaveLibrary.Fd.Bind<OpenBoard>("ZCAN_OpenDevice");
    readonly Command close=WaveLibrary.Fd.Bind<Command>("ZCAN_CloseDevice");
    readonly Info info=WaveLibrary.Fd.Bind<Info>("ZCAN_GetDeviceInf");
    readonly Command online=WaveLibrary.Fd.Bind<Command>("ZCAN_IsDeviceOnLine");
    readonly Set nominal=WaveLibrary.Fd.Bind<Set>("ZCAN_SetAbitBaud");
    readonly Set data=WaveLibrary.Fd.Bind<Set>("ZCAN_SetDbitBaud");
    readonly Set standard=WaveLibrary.Fd.Bind<Set>("ZCAN_SetCANFDStandard");
    readonly Init init=WaveLibrary.Fd.Bind<Init>("ZCAN_InitCAN");
    readonly Command clear=WaveLibrary.Fd.Bind<Command>("ZCAN_ClearBuffer");
    readonly Command start=WaveLibrary.Fd.Bind<Command>("ZCAN_StartCAN");
    readonly Command reset=WaveLibrary.Fd.Bind<Command>("ZCAN_ResetCAN");
    readonly Available available=WaveLibrary.Fd.Bind<Available>("ZCAN_GetReceiveNum");
    readonly Read read=WaveLibrary.Fd.Bind<Read>("ZCAN_Receive");
    readonly Read readFd=WaveLibrary.Fd.Bind<Read>("ZCAN_ReceiveFD");

    nint device;
    readonly nint[] channels=new nint[2];
    long nextCheck;
    public void Open(byte[] board)
    {
        device=open(Type,index,0);
        if(device==0)throw new IOException("Cannot open USB-CAN-FD / FD-B. Check the Waveshare driver, device index and other applications.");
        WaveLibrary.Check(info(device,board),"board information");
    }

    public void Initialize(uint channel,byte[] config,int nominalBps,int dataBps)
    {
        WaveLibrary.Check(nominal(device,channel,(uint)nominalBps),"nominal bitrate");
        WaveLibrary.Check(data(device,channel,(uint)dataBps),"data bitrate");
        WaveLibrary.Check(standard(device,channel,0),"ISO CAN FD");
        channels[channel]=init(device,channel,config);
        if(channels[channel]==0)throw new IOException("Waveshare FD channel initialization failed.");
    }

    public void Start(uint channel)
    {
        WaveLibrary.Check(clear(channels[channel]),"clear channel");
        WaveLibrary.Check(start(channels[channel]),"start");
    }

    public uint Receive(uint channel,bool fd,byte[] frames,uint capacity)
    {
        long now=Environment.TickCount64;
        if(now>=nextCheck)
        {
            nextCheck=now+1000;
            if(online(device)==3)throw new IOException("Waveshare FD device disconnected.");
        }
        var handle=channels[channel];
        uint queued=available(handle,(byte)(fd?1:0));
        if(queued==uint.MaxValue)throw new IOException("Cannot read Waveshare FD queue.");
        return queued==0?0:(fd?readFd:read)(handle,frames,Math.Min(queued,capacity),0);
    }

    public uint Transmit(uint channel,bool fd,byte[] frame)
    {
        if(channel>1 || channels[channel]==0 || frame.Length!=(fd?76:20))
            throw new InvalidOperationException("Invalid USB-CAN-FD transmit request.");
        var send=fd?(writeFd??=WaveLibrary.Fd.Bind<Write>("ZCAN_TransmitFD")):
            (write??=WaveLibrary.Fd.Bind<Write>("ZCAN_Transmit"));
        return send(channels[channel],frame,1);
    }

    public void Reset(uint channel)
    {
        var handle=channels[channel];
        channels[channel]=0;
        WaveLibrary.Check(reset(handle),"reset channel");
    }

    public void Dispose()
    {
        var handle=device;
        device=0;
        if(handle!=0)WaveLibrary.Check(close(handle),"close");
    }
}
