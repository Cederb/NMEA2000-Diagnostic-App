using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Nmea.Diagnostics;

// Device indices follow Windows. The front panel names the connectors CAN1 and CAN2.
internal readonly record struct WavePort(string Driver,int Index,int Connector)
{
    internal const string Classic="USB-CAN-B", Fd="USB-CAN-FD-B";
    internal bool IsFd=>Driver==Fd;
    internal uint Channel=>(uint)(Connector-1);
    public override string ToString()=>$"{(IsFd?"FD-B":"CAN-B")} {Index}:{Connector}";

    internal static string[] Choices(string driver)=>[
        ..from index in Enumerable.Range(0,8) from connector in new[]{1,2}
          select new WavePort(driver,index,connector).ToString()];

    internal static bool TryParse(string name,out WavePort port)
    {
        port=default;
        if(name.Length is not (8 or 9) || name[^2]!=':' || name[^1] is <'1' or >'2' || name[^3] is <'0' or >'7')
            return false;
        string driver=name[..^3] switch {"CAN-B "=>Classic,"FD-B "=>Fd,_=>""};
        if(driver=="")return false;
        port=new(driver,name[^3]-'0',name[^1]-'0');
        return true;
    }

    internal static VendorSource Source(string name,WavePool? pool=null)
    {
        if(!TryParse(name,out var port))throw new ArgumentException("Select a Waveshare device and channel.");
        pool??=WavePool.Shared;
        return new(()=>new WaveChannel(pool,port,null),port.IsFd?rate=>new WaveChannel(pool,port,rate):null);
    }
}

internal interface IWaveDevice : IDisposable
{
    void Open(byte[] info);
    void Initialize(uint channel,byte[] config,int nominalBps,int dataBps);
    void Start(uint channel);
    uint Receive(uint channel,bool fd,byte[] frames,uint capacity);
    void Reset(uint channel);
}

internal interface IWaveTransmit
{
    uint Transmit(uint channel,bool fd,byte[] frame);
}

// Both APIs allow opening a device only once. Serialize native calls and keep the
// handle alive across independently started/stopped Marine receivers.
internal sealed class WavePool(Func<WavePort,IWaveDevice> factory)
{
    internal static readonly WavePool Shared=new(port=>port.IsFd ?
        new WaveFdDevice((uint)port.Index) : new WaveClassicDevice((uint)port.Index));
    internal readonly object Gate=new();
    sealed class Board(IWaveDevice device)
    {
        internal readonly IWaveDevice Device=device;
        internal readonly byte[] Info=new byte[80];
        internal readonly HashSet<uint> Channels=[];
    }
    readonly Dictionary<(string,int),Board> boards=[];

    internal IWaveDevice Acquire(WavePort port,out ushort firmware)
    {
        lock(Gate)
        {
            var key=(port.Driver,port.Index);
            if(!boards.TryGetValue(key,out var board))
            {
                board=new(factory(port));
                try
                {
                    board.Device.Open(board.Info);
                    if(board.Info[10]!=2)throw new IOException("Expected a dual-channel Waveshare adapter. Check the driver and device index.");
                    boards.Add(key,board);
                }
                catch { board.Device.Dispose();throw; }
            }
            if(!board.Channels.Add(port.Channel))throw new IOException($"{port} is already in use.");
            firmware=BinaryPrimitives.ReadUInt16LittleEndian(board.Info.AsSpan(2));
            return board.Device;
        }
    }

    internal void Release(WavePort port,bool initialized)
    {
        lock(Gate)
        {
            var key=(port.Driver,port.Index);
            var board=boards[key];
            board.Channels.Remove(port.Channel);
            try { if(initialized)board.Device.Reset(port.Channel); }
            finally
            {
                if(board.Channels.Count==0)
                {
                    boards.Remove(key);
                    board.Device.Dispose();
                }
            }
        }
    }
}

internal sealed class WaveChannel(WavePool pool,WavePort port,int? dataKbps) : IVendorChannel,INativeCanTransmitter
{
    // USB-CAN-B API manual 2.2.10 requires a receive array above 2,500 entries.
    readonly int capacity=port.IsFd?256:3000;
    readonly byte[] classic=new byte[24*(port.IsFd?256:3000)];
    readonly byte[] fd=port.IsFd?new byte[80*256]:[];
    IWaveDevice? device;
    bool initialized,transmitting;
    public string Description {get;private set;}="Waveshare "+port.Driver;

    internal static byte[] Config(bool isFd,int kbps,CanMode mode)
    {
        if(mode is not (CanMode.Silent or CanMode.Normal) || !CanBus.Rates.Contains(kbps))throw new ArgumentException("Invalid Waveshare configuration.");
        byte listen=(byte)(mode==CanMode.Silent?1:0);
        // ZCAN_CHANNEL_INIT_CONFIG uses the CANFD union member even on a classic bus.
        var config=new byte[isFd?32:16];
        if(isFd)config[0]=1;
        config.AsSpan(isFd?8:4,4).Fill(0xff);
        config[isFd?24:12]=1; // Both identifier widths.
        if(!isFd)
        {
            config[13]=(byte)(kbps switch {125=>3,250=>1,_=>0});
            config[14]=(byte)(kbps==1000?0x14:0x1c);
        }
        config[isFd?25:15]=listen;
        return config;
    }

    public void Start(int kbps,CanMode mode)=>StartCore(kbps,mode,default);
    void StartCore(int kbps,CanMode mode,CancellationToken cancel)
    {
        var config=Config(port.IsFd,kbps,mode);
        if(device!=null)throw new InvalidOperationException("Channel already open.");
        lock(pool.Gate)
        {
            cancel.ThrowIfCancellationRequested();
            device=pool.Acquire(port,out var firmware);
            try
            {
                cancel.ThrowIfCancellationRequested();
                device.Initialize(port.Channel,config,kbps*1000,(dataKbps??2000)*1000);
                initialized=true;
                cancel.ThrowIfCancellationRequested();
                device.Start(port.Channel);
                Description=$"Waveshare {port.Driver} · device {port.Index} · CAN{port.Connector} · FW {firmware>>8:X}.{firmware&255:X2} · {mode} requested";
            }
            catch { Dispose();throw; }
        }
    }

    public void OpenOutput(int kbps,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(dataKbps!=null && (!port.IsFd || dataKbps is not (2000 or 5000)))
            throw new ArgumentException("Unsupported Waveshare FD data rate.");
        StartCore(kbps,CanMode.Normal,cancel);
        if(device is not IWaveTransmit)throw new IOException("This Waveshare driver lacks transmit support.");
        transmitting=true;
    }

    internal static byte[] Encode(ParsedPacket frame,bool zcan,bool allowFd)
    {
        VendorSource.ValidateOutput(frame,zcan && allowFd);
        if(!zcan)
        {
            var bytes=new byte[24]; // VCI_CAN_OBJ
            BinaryPrimitives.WriteUInt32LittleEndian(bytes,frame.CanId);
            bytes[9]=1; // Single send, no self reception.
            bytes[10]=(byte)(frame.Remote?1:0);
            bytes[11]=(byte)(frame.Extended?1:0);
            bytes[12]=(byte)frame.Dlc;
            frame.Data.CopyTo(bytes,13);
            return bytes;
        }
        bool fdFrame=frame.Flags!=CanFrameFlags.None;
        // ZCAN_Transmit_Data or ZCAN_TransmitFD_Data ends with UINT transmit_type.
        var buffer=new byte[fdFrame?76:20];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer,VendorSource.SocketId(frame));
        buffer[4]=(byte)(fdFrame?frame.Data.Length:frame.Dlc);
        if((frame.Flags&CanFrameFlags.BitRateSwitch)!=0)buffer[5]=1;
        frame.Data.CopyTo(buffer,8);
        buffer[^4]=1; // Single send.
        return buffer;
    }

    public void Send(ParsedPacket frame,CancellationToken cancel)
    {
        var bytes=Encode(frame,port.IsFd,dataKbps!=null);
        lock(pool.Gate)
        {
            if(!transmitting || device is not IWaveTransmit output)throw new InvalidOperationException("Waveshare output is closed.");
            cancel.ThrowIfCancellationRequested();
            uint result=output.Transmit(port.Channel,frame.Flags!=CanFrameFlags.None,bytes);
            if(result!=1)throw new IOException($"Waveshare expected one transmitted frame, received count {result}. Check the channel and adapter.");
        }
    }

    int Read(bool extendedData,byte[] buffer)
    {
        uint count=device!.Receive(port.Channel,extendedData,buffer,(uint)capacity);
        if(count>capacity)throw new IOException($"{port} receive failed. Check USB and reconnect.");
        return (int)count;
    }

    public bool Poll(Action<ParsedPacket> accept,Action<ParserIssue> reject)
    {
        int n,m;
        lock(pool.Gate)
        {
            if(device==null)throw new InvalidOperationException("Channel closed.");
            n=Read(false,classic);
            m=port.IsFd?Read(true,fd):0;
        }
        if(!port.IsFd)
        {
            for(int i=0;i<n;i++)
            {
                var frame=classic.AsSpan(i*24,24);
                if(frame[10]>1 || frame[11]>1)reject(new("CanFormat","Invalid USB-CAN-B frame flags.",0));
                else VendorSource.Message(BinaryPrimitives.ReadUInt32LittleEndian(frame),frame[12],frame[11]==1,
                    frame[10]==1,frame.Slice(13,8),accept,reject);
            }
            return n!=0;
        }
        bool active=n+m!=0;
        if(m>0 && dataKbps==null)
        {
            reject(new("CanFormat",$"Skipped {m} CAN FD frame(s). Select a Raw CAN FD rate to capture them.",0));
            m=0;
        }
        // Merge the two queues using SDK microseconds within each poll. Capture
        // timestamps remain on the host clock shared with the other inputs.
        int a=0,b=0;
        while(a<n || b<m)
        {
            bool isFd=b<m && (a==n || BinaryPrimitives.ReadUInt64LittleEndian(fd.AsSpan(b*80+72)) <
                BinaryPrimitives.ReadUInt64LittleEndian(classic.AsSpan(a*24+16)));
            Decode(isFd?fd.AsSpan(b++*80,80):classic.AsSpan(a++*24,24),isFd,accept,reject);
        }
        return active;
    }

    static void Decode(ReadOnlySpan<byte> frame,bool isFd,Action<ParsedPacket> accept,Action<ParserIssue> reject)
    {
        uint value=BinaryPrimitives.ReadUInt32LittleEndian(frame),id=value&0x1fffffff;
        bool extended=(value&0x80000000)!=0,remote=(value&0x40000000)!=0;
        int len=frame[4];
        if((value&0x20000000)!=0){reject(new("CanStatus","Waveshare controller error frame.",0));return;}
        if(!isFd)
        {
            VendorSource.Message(id,(uint)len,extended,remote,frame.Slice(8,8),accept,reject);
            return;
        }
        int dlc=CanFd.Code(len);
        if(remote || !extended && id>0x7ff || dlc<0 || (frame[5]&~3)!=0)
        {
            reject(new("CanFormat","Invalid Waveshare CAN FD frame.",0));
            return;
        }
        var flags=CanFrameFlags.Fd;
        if((frame[5]&1)!=0)flags|=CanFrameFlags.BitRateSwitch;
        if((frame[5]&2)!=0)flags|=CanFrameFlags.ErrorStateIndicator;
        accept(new(id,extended,false,dlc,frame.Slice(8,len).ToArray(),flags));
    }

    public void Dispose()
    {
        if(device==null)return;
        device=null;
        bool reset=initialized;
        initialized=transmitting=false;
        pool.Release(port,reset);
    }
}
