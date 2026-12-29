using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Nmea.Diagnostics;

internal sealed record AdapterFeatures(string Driver,string Interface,bool ListenOnly,bool Normal,bool RawFd,
    bool StatusEvents,bool AutomaticReconnect)
{
    // These describe enabled driver operations, not claims about the attached electronics.
    // The monitoring handle cannot send. An isolated output run opens its own handle.
    public bool CanTransmit => false;
    public bool LocalOutputSupported {get;init;}
    public bool LocalFdOutput {get;init;}
    public bool LocalRemoteFrames {get;init;}
    public bool TransmissionConfirmation => false;
    public bool EmergencyStop => false;
    public bool HardwareTimestamps => false;
    public bool HardwareFilters => false;
    public int[] NominalKbps => CanBus.Rates.ToArray();
    public int[] DataKbps => RawFd ? [2000,5000] : [];
}

internal static class CanAdapters
{
    internal const string Help="Adapters… lists USB devices and manual Waveshare options. Only Connect opens a channel.";
    internal static readonly string[] SerialDrivers=["Waveshare","CANable","SLCAN","Seeed"];
    internal static readonly string[] Drivers=[..SerialDrivers,"UCAN","PCAN","Kvaser",WavePort.Classic,WavePort.Fd,WaveNetwork.Driver,WaveNetwork.FdDriver];

    internal static AdapterFeatures Features(string driver)=>CaptureFeatures(driver) with {LocalOutputSupported=OutputRegistry.Can(driver),LocalFdOutput=OutputRegistry.Fd(driver),LocalRemoteFrames=OutputRegistry.Remote(driver)};
    static AdapterFeatures CaptureFeatures(string driver)=>driver switch
    {
        "Waveshare"=>new("Waveshare USB-CAN-A","Serial",true,true,false,false,true),
        "CANable"=>new("CANable SLCAN","Serial",true,true,true,false,false),
        "SLCAN"=>new("LAWICEL SLCAN","Serial",true,true,false,true,false),
        "Seeed"=>new("Seeed Studio USB-CAN","Serial",true,true,false,false,false),
        "UCAN"=>new("candleLight / gs_usb","WinUSB",true,true,false,true,false),
        "PCAN"=>new("PEAK PCAN-USB","PCAN-Basic",true,true,false,true,false),
        "Kvaser"=>new("Kvaser","CANlib",true,true,false,true,false),
        WavePort.Classic=>new("Waveshare USB-CAN-B","ControlCAN",true,true,false,false,false),
        WavePort.Fd=>new("Waveshare USB-CAN-FD / FD-B","ControlCANFD",true,true,true,false,false),
        WaveNetwork.FdDriver=>new("Waveshare CAN FD Ethernet","TCP / UDP",false,false,true,false,false),
        WaveNetwork.Driver=>new("Waveshare 2-CH-CAN-TO-ETH","TCP / UDP",false,false,false,false,false),
        _=>throw new ArgumentException("Choose a CAN driver.")
    };

    internal static string Hint(string driver)=>driver switch
    {
        "CANable"=>"Stock CANable or CANable 2.0. The version response must identify CANable. FD requires recognized 2.0 firmware in Raw CAN.",
        "SLCAN"=>"LAWICEL-style firmware with acknowledged S commands and L for listen-only. Select the correct serial speed.",
        "Waveshare"=>"USB-CAN-A with variable-length frames. Default serial rate 2,000,000 baud.",
        "Seeed"=>"Seeed Studio USB-CAN Analyzer with variable frames. Default 2,000,000 baud. Uses Seeed silent mode.",
        "PCAN"=>"PEAK USB channels require 64-bit PCAN-Basic. Only available USB channels are listed.",
        "Kvaser"=>"Install 64-bit Kvaser CANlib. The code identifies the board and connector. Silent support is checked on open.",
        "UCAN"=>"FYSETC, CANable, CANtact or compatible single-channel candleLight firmware with WinUSB. Check termination.",
        WavePort.Classic=>"USB-CAN-B · device 0 is the first adapter. 0:1 means CAN1. Requires the Windows driver and Waveshare/ControlCAN.dll.",
        WavePort.Fd=>"USB-CAN-FD or FD-B · 0:1 means device 0, CAN1. Use Raw CAN for FD. Requires Waveshare/ControlCANFD.dll.",
        WaveNetwork.FdDriver=>WaveNetwork.FdHint,
        WaveNetwork.Driver=>WaveNetwork.Hint,
        _=>Help
    };

    private static bool Number(string name,string prefix,int first,int last,out int value)
    {
        value=0;
        return name.StartsWith(prefix,StringComparison.Ordinal) &&
            int.TryParse(name.AsSpan(prefix.Length),NumberStyles.None,CultureInfo.InvariantCulture,out value) &&
            value>=first && value<=last && name==prefix+value;
    }

    internal static string Driver(string name)
    {
        if(WaveshareSource.IsPortName(name))return "Waveshare";
        if(UcanDevices.IsLabel(name))return "UCAN";
        if(Number(name,"PCAN USB",1,16,out _))return "PCAN";
        if(WavePort.TryParse(name,out var wave))return wave.Driver;
        if(WaveNetwork.TryParse(name,out var net))return net!.Fd?WaveNetwork.FdDriver:WaveNetwork.Driver;
        if(KvaserChannel.IsLabel(name))return "Kvaser";
        int pos=name.IndexOf(' ');
        if(pos<0 || !WaveshareSource.IsPortName(name[(pos+1)..]))return "";
        return name[..pos] switch { "Wave"=>"Waveshare","CANable"=>"CANable","SLCAN"=>"SLCAN","Seeed"=>"Seeed",_=>"" };
    }

    internal static bool Manual(string driver)=>driver is WavePort.Classic or WavePort.Fd or WaveNetwork.Driver or WaveNetwork.FdDriver;
    internal static bool HasFd(string driver)=>driver is "CANable" or WavePort.Fd or WaveNetwork.FdDriver;
    internal static CanMode Mode(string name)=>WaveNetwork.IsGateway(Driver(name))?CanMode.Gateway:CanMode.Silent;
    internal static bool Available(string name)=>Driver(name)!="";
    internal static bool Serial(string driver)=>Array.IndexOf(SerialDrivers,driver)>=0;
    internal static string Endpoint(string name)=>Serial(Driver(name)) ? name[(name.IndexOf(' ')+1)..] : name;
    internal static string Label(string driver,string endpoint)=>Serial(driver)?
        (driver=="Waveshare"?"Wave":driver)+" "+endpoint:endpoint;
    internal static string ContextName(string name)=>Driver(name)=="Waveshare"?Endpoint(name):name;
    internal static int Baud(string name,int serialRate)=>Serial(Driver(name))?serialRate:0;
    internal static IFrameSource Create(string name)=>Driver(name) switch
    {
        WavePort.Classic or WavePort.Fd=>WavePort.Source(name),
        WaveNetwork.Driver or WaveNetwork.FdDriver=>new WaveGateway(WaveNetwork.Parse(name)),
        "UCAN"=>new GsUsbSource(),
        "Waveshare"=>new WaveshareSource(),
        "Seeed"=>new WaveshareSource {Seeed=true},
        "CANable"=>new SlcanSource(true),
        "SLCAN"=>new SlcanSource(false),
        "PCAN"=>new VendorSource(()=>new PeakChannel(int.Parse(name.AsSpan(8),CultureInfo.InvariantCulture))),
        "Kvaser"=>new VendorSource(()=>new KvaserChannel(name)),
        _=>throw new ArgumentException("Select a CAN adapter.")
    };

    internal static string[] Channels(string driver)
    {
        string? dll=driver=="PCAN"?PeakChannel.Library:driver=="Kvaser"?KvaserChannel.Library:null;
        if(dll!=null && !File.Exists(Path.Combine(Environment.SystemDirectory,dll)))
            throw new IOException(dll+" not installed");
        return driver switch
        {
            WavePort.Classic or WavePort.Fd=>WavePort.Choices(driver),
            WaveNetwork.Driver or WaveNetwork.FdDriver=>[],
            "UCAN"=>UcanDevices.Names(),
            "PCAN"=>PeakChannel.Names().ToArray(),
            "Kvaser"=>KvaserChannel.Names().ToArray(),
            _ when Serial(driver)=>WaveshareSource.GetPortNames(),
            _=>throw new ArgumentException("Select a CAN driver.")
        };
    }

    internal static string[] Scan(out string status,bool physicalOnly=false,string selected="")
    {
        List<string> options=[];
        List<string> notices=[];
        foreach(string driver in new[]{"Waveshare","UCAN","PCAN","Kvaser"})
        {
            string kind=driver=="Waveshare"?"COM":driver;
            try
            {
                var devices=Channels(driver);
                if(kind=="COM" && !physicalOnly)
                    foreach(string endpoint in devices)
                        foreach(string serial in SerialDrivers)options.Add(Label(serial,endpoint));
                else options.AddRange(devices);
                notices.Add($"{devices.Length} {kind}");
            }
            catch(Exception ex) when(ex is Win32Exception or IOException or UnauthorizedAccessException or
                System.Security.SecurityException or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
            {
                notices.Add($"{kind} · {ex.Message}");
            }
        }
        if(!physicalOnly && Manual(Driver(selected)))options.Add(selected);
        status=string.Join("    /    ",notices);
        return options.ToArray();
    }
}
