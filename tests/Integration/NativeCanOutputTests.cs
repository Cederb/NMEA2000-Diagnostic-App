using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace Nmea.Diagnostics;

internal static class NativeCanOutputTests
{
    static void Check(bool value,string reason){if(!value)throw new Exception(reason);}
    static void Reject<T>(Action action) where T:Exception
    {
        try {action();}catch(T){return;}
        throw new Exception("Expected "+typeof(T).Name);
    }
    static readonly ParsedPacket Data=new(0x09f11215,true,false,3,[1,2,3]);
    static readonly ParsedPacket Rtr=new(0x7ff,false,true,8,[]);
    static readonly ParsedPacket Fd=new(0x123,false,false,9,Enumerable.Range(0,12).Select(i=>(byte)i).ToArray(),
        CanFrameFlags.Fd|CanFrameFlags.BitRateSwitch);
    static MarinePacket Packet(ParsedPacket p)=>new("Output","raw",1,DateTime.UnixEpoch,p.Data)
        {CanId=p.CanId,Extended=p.Extended,RemoteDlc=p.Remote?p.Dlc:null,Flags=p.Flags};
    static InputOptions Target(string driver,string name,int? rate=null)=>new("Output","raw",driver,name,0,0,
        new(new CanBus(500,true){DataKbps=rate},"raw"));

    sealed class Board : IWaveDevice,IWaveTransmit
    {
        internal readonly List<(uint Channel,bool Fd,byte[] Bytes)> Sent=[];
        internal int ResetCount,Closes,Starts;
        internal Action? OnInitialize;
        internal uint Result=1;
        public void Open(byte[] info){info[10]=2;}
        public void Initialize(uint channel,byte[] config,int nominalBps,int dataBps)
        {
            Check(nominalBps==500000 && dataBps==2000000 && config[config.Length==16?15:25]==0,"Wave timing or output mode");
            OnInitialize?.Invoke();
        }
        public void Start(uint channel)=>Starts++;
        public uint Receive(uint channel,bool fd,byte[] frames,uint capacity)=>0;
        public uint Transmit(uint channel,bool fd,byte[] frame){Sent.Add((channel,fd,frame));return Result;}
        public void Reset(uint channel)=>ResetCount++;
        public void Dispose()=>Closes++;
    }
    sealed class Usb : IUcanTransmitConnection
    {
        internal readonly List<byte[]> Sent=[];
        internal readonly Queue<byte[]> Replies=[];
        internal int Closed,Resets;
        internal bool Short,Timeout,Wrong;
        public int Control(bool input,byte request,byte[] data)
        {
            if(input && request==4)new uint[]{1,48000000,1,16,1,8,4,1,1024,1}.SelectMany(BitConverter.GetBytes).ToArray().CopyTo(data,0);
            if(!input && request==1)Check(data.SequenceEqual(GsUsbSource.ComputeTiming(
                new uint[]{1,48000000,1,16,1,8,4,1,1024,1}.SelectMany(BitConverter.GetBytes).ToArray(),500)),"Wrong UCAN timing");
            if(!input && request==2)
            {
                if(data[0]==0)Resets++;
                else Check(data[0]==1 && data[4]==0,"UCAN not in normal mode");
            }
            return data.Length;
        }
        public int Transmit(byte[] data)
        {
            Sent.Add(data);
            if(!Timeout)
            {
                var rx=data.ToArray();rx.AsSpan(0,4).Fill(255);
                Replies.Enqueue(rx);
                var echo=data.ToArray();if(Wrong)echo[0]++;
                Replies.Enqueue(echo);
            }
            return Short?19:20;
        }
        public int Receive(byte[] buffer)
        {
            if(!Replies.TryDequeue(out var reply)){Thread.Sleep(1);return 0;}
            reply.CopyTo(buffer,0);return reply.Length;
        }
        public void Dispose()=>Closed++;
    }
    sealed class Stub : INativeCanTransmitter
    {
        internal int ThreadId,Closed,Calls;
        internal bool Fail,Stall;
        public void OpenOutput(int kbps,CancellationToken cancel)
        {
            ThreadId=Environment.CurrentManagedThreadId;
            Check(kbps==250,"Implicit NMEA rate");
        }
        public void Send(ParsedPacket frame,CancellationToken cancel)
        {
            Check(ThreadId==Environment.CurrentManagedThreadId,"Changed native owner thread");
            Calls++;
            if(Fail)throw new IOException("Simulated driver failure");
            if(Stall){cancel.WaitHandle.WaitOne(1200);cancel.ThrowIfCancellationRequested();}
        }
        public void Dispose(){Check(ThreadId==Environment.CurrentManagedThreadId,"Closed on wrong thread");Closed++;}
    }

    internal static void Run()
    {
        foreach(string driver in new[]{"PCAN","Kvaser","UCAN",WavePort.Classic,WavePort.Fd})
            Check(NativeCanOutput.Supports(driver) && NativeCanOutput.Remote(driver) &&
                NativeCanOutput.Fd(driver)==(driver==WavePort.Fd),"Native capability declaration");
        Check(!NativeCanOutput.Supports("SLCAN") && !NativeCanOutput.Supports("unknown"),"Accepted non-native transport");
        Check(Convert.ToHexString(PeakChannel.Encode(Data))=="1512F109020301020300000000000000","TPCANMsg data layout");
        Check(Convert.ToHexString(PeakChannel.Encode(Rtr))=="FF070000010800000000000000000000","TPCANMsg RTR layout");
        Check(KvaserChannel.OutputFlags(Data)==4 && KvaserChannel.OutputFlags(Rtr)==3,"CANlib flags");
        Reject<InvalidDataException>(()=>PeakChannel.Encode(Fd));
        Reject<InvalidDataException>(()=>KvaserChannel.OutputFlags(Rtr with {CanId=0x800}));
        Reject<InvalidDataException>(()=>VendorSource.ValidateOutput(Data with {Dlc=4}));
        Reject<InvalidDataException>(()=>VendorSource.ValidateOutput(Fd with {Remote=true},true));
        Reject<InvalidDataException>(()=>VendorSource.ValidateOutput(Fd with {Flags=CanFrameFlags.Fd|CanFrameFlags.ErrorStateIndicator},true));

        var board=new Board();
        var pool=new WavePool(_=>board);
        using(var receive=new WaveChannel(pool,new(WavePort.Classic,0,1),null))
        {
            receive.Start(500,CanMode.Normal);
            Reject<InvalidOperationException>(()=>receive.Send(Data,default));
        }
        using(var wave=new NativeCanOutput(_=>new WaveChannel(pool,new(WavePort.Classic,0,2),null)))
        {
            wave.Open(Target(WavePort.Classic,"CAN-B 0:2"),default);
            wave.Send(Packet(Data),default);
            wave.Send(Packet(Rtr),default);
            Reject<InvalidDataException>(()=>wave.Send(Packet(Fd),default));
        }
        Check(board.Sent.Count==2 && board.Sent[0].Channel==1 && Convert.ToHexString(board.Sent[0].Bytes)==
            "1512F1090000000000010001030102030000000000000000","VCI_CAN_OBJ layout");
        Check(board.Sent[1].Bytes[10]==1 && board.Sent[1].Bytes[12]==8,"VCI remote");
        using(var wave=new NativeCanOutput(_=>new WaveChannel(pool,new(WavePort.Fd,0,1),2000)))
        {
            wave.Open(Target(WavePort.Fd,"FD-B 0:1",2000),default);
            wave.Send(Packet(Rtr),default);wave.Send(Packet(Fd),default);
            var classic=board.Sent[2];var fd=board.Sent[3];
            Check(!classic.Fd && classic.Bytes.Length==20 && BinaryPrimitives.ReadUInt32LittleEndian(classic.Bytes)==0x400007ff &&
                classic.Bytes[4]==8 && classic.Bytes[16]==1,"ZCAN_Transmit_Data");
            Check(fd.Fd && fd.Channel==0 && fd.Bytes.Length==76 && fd.Bytes[4]==12 && fd.Bytes[5]==1 &&
                fd.Bytes.AsSpan(8,12).SequenceEqual(Fd.Data) && fd.Bytes[72]==1,"ZCAN_TransmitFD_Data");
            board.Result=0;
            Reject<IOException>(()=>wave.Send(Packet(Data),default));
            Reject<InvalidOperationException>(()=>wave.Send(Packet(Data),default));
        }
        Check(board.Closes==3 && board.ResetCount==3,"Wave release");
        using(var stop=new CancellationTokenSource())
        {
            board.OnInitialize=stop.Cancel;
            using(var wave=new NativeCanOutput(_=>new WaveChannel(pool,new(WavePort.Classic,0,1),null)))
                Reject<OperationCanceledException>(()=>wave.Open(Target(WavePort.Classic,"CAN-B 0:1"),stop.Token));
            Check(board.Starts==3 && board.Closes==4 && board.ResetCount==4,"Stop during initialization still started CAN");
        }
        var usb=new Usb();
        using(var port=new NativeCanOutput(_=>new GsUsbTransmitter("UCAN A123BC",_=>usb)))
        {
            var inbox=new OutputInbox(Target("UCAN","UCAN A123BC"));
            port.Observe(inbox);
            port.Open(inbox.Target,default);
            port.Send(Packet(Data),default);port.Send(Packet(Rtr),default);
            inbox.Pump();
            Check(inbox.Decoded==2&&inbox.Observed.Traffic.First().Packet.RemoteDlc==8,"UCAN lost traffic or returned an echo");
            Check(Convert.ToHexString(usb.Sent[0])=="000000001512F189030000000102030000000000" &&
                Convert.ToHexString(usb.Sent[1])=="01000000FF070040080000000000000000000000","gs_usb frames and echo slots");
        }
        Check(usb.Closed==1 && usb.Resets==2,"UCAN release");
        foreach(var faulty in new[]{new Usb{Short=true},new Usb{Wrong=true},new Usb{Timeout=true}})
        {
            using var channel=new GsUsbTransmitter("UCAN A123BC",_=>faulty);
            channel.OpenOutput(500,default);
            if(faulty.Timeout)Reject<TimeoutException>(()=>channel.Send(Data,default));
            else Reject<IOException>(()=>channel.Send(Data,default));
            Check(faulty.Sent.Count==1,"UCAN retried an uncertain send");
        }
        var target=new InputOptions("Helm","nmea2000","PCAN","PCAN USB9",0,0);
        var native=new Stub();
        using(var output=new NativeCanOutput(_=>native))
        {
            Reject<OperationCanceledException>(()=>output.Open(target,new CancellationToken(true)));
            Check(native.ThreadId==0,"Cancelled open");
            output.Open(target,default);
            using(var conflict=new NativeCanOutput(_=>new Stub()))Reject<IOException>(()=>conflict.Open(target,default));
            Reject<OperationCanceledException>(()=>output.Send(Packet(Data),new CancellationToken(true)));
            Reject<InvalidDataException>(()=>output.Send(Packet(Rtr),default));
            Reject<InvalidDataException>(()=>output.Send(Packet(Data) with {Gap="Interrupted"},default));
            output.Send(Packet(Data),default);
            native.Fail=true;
            Reject<IOException>(()=>output.Send(Packet(Data),default));
        }
        Check(native.Calls==2 && native.Closed==1,"Native close or unexpected write");
        var stalled=new Stub{Stall=true};
        var watch=Stopwatch.StartNew();
        using(var output=new NativeCanOutput(_=>stalled,100))
        {
            output.Open(target,default);
            Reject<TimeoutException>(()=>output.Send(Packet(Data),default));
        }
        Check(stalled.Calls==1 && stalled.Closed==1 && watch.ElapsedMilliseconds<1100,"Missing native deadline");
    }
}
