using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Nmea.Diagnostics;

// The local reviewed output session owns this connection exclusively. It never
// promotes a receiver to normal mode, redials a device or retries a frame.
internal sealed class FramedCanOutput(Func<ICanSerialOutput>? factory=null) : IExchangePort
{
    internal static bool Supports(string driver)=>driver is "Waveshare" or "Seeed" or "SLCAN" or "CANable"
        or WaveNetwork.Driver or WaveNetwork.FdDriver;
    internal static bool Fd(string driver)=>driver is "CANable" or WaveNetwork.FdDriver;
    internal static bool Remote(string driver)=>driver is "Waveshare" or "SLCAN" or "CANable" or WaveNetwork.Driver or WaveNetwork.FdDriver;

    string driver="";
    bool ready,fdEnabled,incomplete;
    ICanSerialOutput? serial;
    Socket? socket;
    byte[]? close;
    readonly byte[] incoming=new byte[8192];
    ICanSerialOutput Port=>serial??throw new InvalidOperationException("The serial output is closed.");

    OutputInbox? inbox;
    WaveGateway? gateway;
    SlcanSource? lines;
    WaveshareParser? variable;
    readonly byte[] fixedFrame=new byte[20];
    int used;
    public void Observe(OutputInbox sink)=>inbox=sink;
    public bool Poll(CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(inbox==null)return false;
        if(gateway!=null)return gateway.Poll(inbox.Frame,inbox.Issue);
        if(PendingInput()==0)return false;
        DrainInput(cancel);
        return true;
    }
    void Decode(ReadOnlySpan<byte> bytes)
    {
        if(inbox==null)return;
        if(lines!=null){lines.Decode(bytes,inbox.Frame,inbox.Issue);return;}
        if(variable!=null){variable.Feed(bytes,inbox.Frame,inbox.Issue);return;}
        foreach(byte b in bytes)
        {
            fixedFrame[used++]=b;
            if(used<20)continue;
            used=0;
            int sum=0;
            for(int i=2;i<19;i++)sum+=fixedFrame[i];
            if(fixedFrame[0]!=0xaa||fixedFrame[1]!=0x55||fixedFrame[2]!=1||
               fixedFrame[3] is not (1 or 2)||fixedFrame[4] is not (1 or 2)||unchecked((byte)sum)!=fixedFrame[19])
                throw new IOException("Unexpected USB-CAN-A fixed frame or checksum.");
            VendorSource.Message(BinaryPrimitives.ReadUInt32LittleEndian(fixedFrame.AsSpan(5)),fixedFrame[9],
                fixedFrame[3]==2,fixedFrame[4]==2,fixedFrame.AsSpan(10,8),inbox.Frame,inbox.Issue);
        }
    }

    internal static byte[] Encode(string driver,MarinePacket packet)
    {
        bool fd=packet.Flags.HasFlag(CanFrameFlags.Fd),brs=packet.Flags.HasFlag(CanFrameFlags.BitRateSwitch);
        bool remote=packet.RemoteDlc.HasValue;
        int dlc=packet.RemoteDlc??CanFd.Code(packet.Data.Length);
        if(!Supports(driver) || packet.Gap!=null || packet.CanId is not uint id ||
            id>(packet.Extended?0x1fffffffu:0x7ffu) ||
            (packet.Flags & ~(CanFrameFlags.Fd|CanFrameFlags.BitRateSwitch))!=0 || brs && !fd ||
            fd && !Fd(driver) || dlc<0 || dlc>(fd?15:8) ||
            remote && (fd || !Remote(driver) || packet.Data.Length!=0))
            throw new ArgumentException("Unsupported CAN identifier, flags, remote request or data length.");

        if(WaveNetwork.IsGateway(driver))
        {
            // Fixed-size standard protocol conversion, including a zero-filled tail.
            byte[] frame=new byte[fd?69:13];
            frame[0]=(byte)((packet.Extended?0x80:0)|(remote?0x40:0)|(fd?0x20:0)|(brs?0x10:0)|dlc);
            BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(1),id);
            packet.Data.CopyTo(frame,5);
            return frame;
        }
        if(driver=="Waveshare")
        {
            // The fixed format has separate RTR and DLC fields. It always has
            // eight host data slots, including when no data is sent on the bus.
            byte[] frame=new byte[20];
            frame[0]=0xaa;
            frame[1]=0x55;
            frame[2]=1;
            frame[3]=packet.Extended?(byte)2:(byte)1;
            frame[4]=remote?(byte)2:(byte)1;
            BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(5),id);
            frame[9]=(byte)dlc;
            packet.Data.CopyTo(frame,10);
            return WithChecksum(frame);
        }
        if(driver=="Seeed")
        {
            int header=packet.Extended?6:4;
            byte[] frame=new byte[header+packet.Data.Length+1];
            frame[0]=0xaa;
            frame[1]=(byte)((packet.Extended?0xe0:0xc0)|dlc);
            if(packet.Extended)BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(2),id);
            else BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(2),(ushort)id);
            packet.Data.CopyTo(frame,header);
            frame[^1]=0x55;
            return frame;
        }

        char command=remote?'r':brs?'b':fd?'d':'t';
        if(packet.Extended)command=char.ToUpperInvariant(command);
        string identifier=id.ToString(packet.Extended?"X8":"X3",CultureInfo.InvariantCulture);
        // Both stock CANable parsers consume DLC bytes even for RTR. Supply
        // dummy zeros to the parser only. LAWICEL expects the DLC alone.
        string payload=remote && driver=="CANable"?new string('0',2*dlc):Convert.ToHexString(packet.Data);
        return Encoding.ASCII.GetBytes($"{command}{identifier}{dlc:X1}{payload}\r");
    }

    public void Open(InputOptions target,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(driver.Length!=0)throw new InvalidOperationException("Create a new output session to reconnect.");
        OutputRegistry.Validate(target);
        if(!Supports(target.Transport))throw new ArgumentException("Choose a supported CAN output driver.");
        driver=target.Transport;
        fdEnabled=target.Can?.Bus.DataKbps!=null;
        try
        {
            if(WaveNetwork.IsGateway(driver))
            {
                var endpoint=WaveNetwork.Parse(target.Endpoint);
                socket=new Socket(AddressFamily.InterNetwork,endpoint.Udp?SocketType.Dgram:SocketType.Stream,
                    endpoint.Udp?ProtocolType.Udp:ProtocolType.Tcp);
                if(!endpoint.Udp)socket.NoDelay=true;
                // Both modes have a reviewed REMOTE port. UDP uses a fresh ephemeral local port.
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel);
                deadline.CancelAfter(2000);
                try { socket.ConnectAsync(new IPEndPoint(endpoint.Address,endpoint.Port),deadline.Token).AsTask().GetAwaiter().GetResult(); }
                catch(OperationCanceledException e) when(!cancel.IsCancellationRequested)
                { throw new IOException("CAN gateway connection timed out.",e); }
                if(inbox!=null){gateway=new WaveGateway(endpoint);gateway.AttachOutput(socket,fdEnabled);}
            }
            else
            {
                if(inbox!=null)
                {
                    if(driver=="Seeed")variable=new WaveshareParser();
                    else if(driver is "CANable" or "SLCAN")
                    {
                        lines=new SlcanSource(driver=="CANable");lines.SetDecodeProfile(target.Can);
                    }
                }
                serial=factory?.Invoke()??new Win32SerialConnection();
                serial.Open(target.Endpoint);
                serial.SetSerialOptions(target.Baud);
                serial.Purge();
                if(driver is "Waveshare" or "Seeed")
                {
                    Pause(100,cancel);
                    serial.Purge();
                    close=UsbConfiguration(target.Can?.Bus,active:false);
                    Write(UsbConfiguration(target.Can?.Bus,active:true),false,cancel);
                    Pause(20,cancel);
                }
                else OpenSlcan(target.Can?.Bus,cancel);
            }
            cancel.ThrowIfCancellationRequested();
            ready=true;
        }
        catch { Dispose();throw; }
    }

    byte[] UsbConfiguration(CanBus? bus,bool active)
    {
        byte[] bytes=WaveshareSource.Configuration(CanMode.Silent,bus);
        // Restore the variable receive format on normal release.
        if(driver=="Waveshare" && active)bytes[2]=0x02;
        bytes[13]=active?(byte)0:driver=="Seeed"?(byte)2:(byte)1;
        bytes[14]=1; // Single attempt on both firmware variants.
        return WithChecksum(bytes);
    }

    static byte[] WithChecksum(byte[] bytes)
    {
        bytes[19]=0;
        for(int i=2;i<19;++i)bytes[19]=unchecked((byte)(bytes[19]+bytes[i]));
        return bytes;
    }

    public void Send(MarinePacket packet,CancellationToken cancel)
    {
        if(!ready)throw new InvalidOperationException("CAN output is closed.");
        ready=false; // A cancelled or failed write cannot be resumed.
        cancel.ThrowIfCancellationRequested();
        if(packet.Flags.HasFlag(CanFrameFlags.Fd) && !fdEnabled)
            throw new ArgumentException("Enable a CAN FD data rate on the target first.");
        byte[] bytes=Encode(driver,packet);
        if(socket!=null)SendGateway(socket,bytes,cancel);
        else
        {
            if(driver!="SLCAN")DrainInput(cancel);
            Write(bytes,true,cancel);
            if(driver=="SLCAN")Reply(cancel,frame:true);
            if(driver=="CANable")DrainInput(cancel);
        }
        ready=true;
    }

    void SendGateway(Socket connection,byte[] bytes,CancellationToken cancel)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(500);
        try
        {
            bool udp=connection.SocketType==SocketType.Dgram;
            // Do not block a full-duplex TCP peer on unsolicited bus traffic.
            if(gateway==null && !udp && connection.Poll(0,SelectMode.SelectRead) &&
                connection.ReceiveAsync(incoming.AsMemory(),SocketFlags.None,deadline.Token).AsTask().GetAwaiter().GetResult()==0)
                throw new IOException("The CAN gateway disconnected.");
            int sent=0;
            while(sent<bytes.Length)
            {
                deadline.Token.ThrowIfCancellationRequested();
                int count=connection.SendAsync(bytes.AsMemory(sent),SocketFlags.None,deadline.Token).AsTask().GetAwaiter().GetResult();
                if(count<=0 || udp && count!=bytes.Length)throw new IOException("Incomplete CAN gateway write.");
                sent+=count;
            }
        }
        catch(OperationCanceledException e) when(!cancel.IsCancellationRequested)
        { throw new IOException("CAN gateway write timed out. Delivery is unknown.",e); }
    }

    static void Pause(int ms,CancellationToken cancel)
    {
        if(cancel.WaitHandle.WaitOne(ms))cancel.ThrowIfCancellationRequested();
    }

    void Write(byte[] bytes,bool frame,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        incomplete=true;
        try
        {
            int count=frame?Port.WriteFrame(bytes):Port.WriteConfiguration(bytes);
            if(count!=bytes.Length)throw new IOException("Incomplete serial CAN write.");
            var clock=Stopwatch.StartNew();
            while(Port.PendingBytes()!=0)
            {
                if(clock.ElapsedMilliseconds>=500)throw new IOException("Serial CAN transmit queue timed out.");
                Pause(1,cancel);
            }
            incomplete=false;
        }
        catch(Exception ex) when(ex is IOException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            throw new IOException(ex.Message+" Adapter state unknown. Disconnect the bench before continuing.");
        }
    }

    int PendingInput()
    {
        var status=Port.Query();
        if(status.NativeError.HasValue || status.Errors!=0)throw new IOException("Serial CAN communication error.");
        return status.QueuedBytes;
    }

    void DrainInput(CancellationToken cancel,bool configuring=false)
    {
        // Bound each drain, even if an adapter supplies a continuous stream.
        int pending=PendingInput();
        if(pending>incoming.Length)throw new IOException("CAN adapter input backlog. Stop and check the connection.");
        for(int read=0;read<pending;)
        {
            cancel.ThrowIfCancellationRequested();
            int count=Port.Read(incoming,pending-read);
            if(count<=0)throw new IOException("Serial CAN read failed.");
            if(driver=="CANable")
                foreach(byte b in incoming.AsSpan(0,count))
                    if(b==7 || configuring && b is not (10 or 13))
                        throw new IOException("CANable rejected a command or returned an unexpected response.");
            if(!configuring)Decode(incoming.AsSpan(0,count));
            read+=count;
        }
    }

    string Reply(CancellationToken cancel,bool closed=false,bool version=false,bool frame=false)
    {
        var clock=Stopwatch.StartNew();
        var value=new StringBuilder();
        while(clock.ElapsedMilliseconds<750)
        {
            cancel.ThrowIfCancellationRequested();
            if(PendingInput()==0 || Port.Read(incoming,1)==0){Pause(2,cancel);continue;}
            byte b=incoming[0];
            if(b==7)
            {
                if(closed)return ""; // C may report a channel already closed.
                throw new IOException("SLCAN rejected the command.");
            }
            if(b==13)
            {
                if(frame&&lines!=null&&(value.Length>0||lines.BufferedBytes!=0)&&value.ToString() is not ("z" or "Z"))
                {
                    Decode(Encoding.ASCII.GetBytes(value+"\r"));
                    value.Clear();continue;
                }
                if(version ? value.Length>0 : value.Length==0 || frame && value.ToString() is "z" or "Z")
                    return value.ToString();
                value.Clear(); // An incoming bus frame is not an acknowledgement.
            }
            else if(b!=10)
            {
                if(b<32 || b>126 || value.Length>=240)throw new IOException("Invalid serial CAN reply.");
                value.Append((char)b);
            }
        }
        throw new IOException("Timed out waiting for the CAN adapter. Check the firmware and serial speed.");
    }

    void OpenSlcan(CanBus? bus,CancellationToken cancel)
    {
        void Command(string command)=>Write(Encoding.ASCII.GetBytes(command+"\r"),false,cancel);
        void ConfigureCanable(string command)
        {
            Command(command);
            Pause(20,cancel);
            DrainInput(cancel,configuring:true);
        }

        string rate=SlcanSource.Rate(bus?.Kbps??250);
        Command("C");
        if(driver=="SLCAN")Reply(cancel,closed:true);
        Pause(30,cancel);
        Port.Purge();
        if(driver=="CANable")
        {
            // Stock CANable responds to V but does not acknowledge individual writes.
            Command("V");
            SlcanSource.VerifyCanable(Reply(cancel,version:true),fdEnabled);
            ConfigureCanable(rate);
            if(bus?.DataKbps is int data)ConfigureCanable(data==2000?"Y2":"Y5");
            ConfigureCanable("M0");
            ConfigureCanable("A0");
        }
        else { Command(rate);Reply(cancel); }

        close="C\r"u8.ToArray();
        Command("O");
        if(driver=="SLCAN")Reply(cancel);
        else { Pause(20,cancel);DrainInput(cancel); }
    }

    public void Dispose()
    {
        ready=false;
        socket?.Dispose();
        socket=null;
        if(serial==null)return;
        try
        {
            if(close!=null || incomplete)
            {
                // A command terminator could commit an interrupted frame, especially
                // with serial firmware that trusts a message's advertised DLC.
                serial.AbortWrite();
                if(!incomplete && close!=null)Write(close,false,CancellationToken.None);
            }
        }
        finally
        {
            serial.Dispose();
            serial=null;
        }
    }
}
