using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

// This is a separate, single-owner transmitter. The receiver and saved inputs
// never acquire it. Validation and preview use the same encoder as Send.
internal sealed class StreamOutput(Func<IStreamSerialOutput>? serialFactory=null) : IExchangePort
{
    InputOptions? target;
    IStreamSerialOutput? serial;
    Socket? socket;
    NetworkStream? tcp;
    bool closed;
    OutputInbox? inbox;
    InputFramer? framer;
    byte[]? receive;
    public void Observe(OutputInbox sink)
    {
        inbox=sink;
        receive=new byte[65536];
        framer=new InputFramer(sink.Target,sink.Bytes,sink.Gap);
    }

    public bool Poll(CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(framer==null||receive==null||target?.Register!=null)return false;
        int n;
        if(serial!=null)
        {
            var status=serial.Query();
            if(status.NativeError.HasValue)throw new IOException("Serial receive failure.");
            if(status.Errors!=SerialErrors.None)framer.Error(status.Errors);
            if(status.QueuedBytes==0){framer.Idle();return false;}
            n=serial.Read(receive,Math.Min(8192,status.QueuedBytes));
            if(n<=0)throw new IOException("Serial device returned an empty read.");
        }
        else
        {
            if(socket==null||!socket.Poll(0,SelectMode.SelectRead)){framer.Idle();return false;}
            n=socket.Receive(receive);
            if(n==0&&tcp!=null)throw new IOException("TCP peer disconnected.");
        }
        framer.Feed(receive.AsSpan(0,n),target?.Transport=="UDP");
        return true;
    }

    internal static bool RequiresRemote(InputOptions target)=>target.Transport is "TCP" or "UDP";
    internal static bool Supports(InputOptions target)=>
        (target.LocalSerial || RequiresRemote(target)) &&
        InputOptions.Supports(target.YachtModel??target.SerialServer??target.Transport,target.Protocol) &&
        (target.Protocol switch
        {
            "modbus"=>target.NeedsPolling && (target.Direct485 || target.Transport=="TCP"),
            "nmea0183" or "ydraw" or "vedirect"=>true,
            _=>SerialProfiles.Known(target.Protocol)
        });

    internal static bool CanConvert(string protocol)=>protocol is "ydraw" or "nmea2000" ||
        CanProfiles.All.Any(profile=>profile.Key==protocol);

    // Saved gateway traffic carries the timestamp, direction and identifier
    // inside Data. Manual CAN messages already hold a binary data field.
    internal static MarinePacket ToCan(MarinePacket packet)
    {
        if(packet.Protocol!="ydraw")return packet;
        if(packet.Data.Length<=8 && packet.CanId!=null)return packet with {Protocol="nmea2000"};
        if(!YachtRaw.TryParse(packet.Data,out _,out uint id,out byte[] payload) ||
            packet.CanId.HasValue && packet.CanId!=id)
            throw new InvalidDataException("Expected one Yacht Devices RAW receive line with a matching identifier.");
        return packet with {Protocol="nmea2000",CanId=id,Data=payload};
    }

    static byte[] Gateway(MarinePacket packet)
    {
        var p=ToCan(packet);
        if(!CanConvert(p.Protocol) || !p.Extended || p.CanId is not uint id || id>0x1fffffff ||
            p.Data.Length is <1 or >8)
            throw new InvalidDataException("Yacht Devices RAW requires a 29-bit classic CAN identifier and 1–8 data bytes.");
        var line=new StringBuilder(id.ToString("X8"));
        foreach(byte b in p.Data)line.Append(' ').Append(b.ToString("X2"));
        return Encoding.ASCII.GetBytes(line.Append("\r\n").ToString());
    }

    // Validate the sentence independently of the payload decoder. A valid AIS
    // continuation fragment can be sent without storing a decoder in the editor.
    static string Sentence(string text,bool addChecksum)
    {
        string line=text.TrimEnd('\r','\n');
        if(line.Length is <5 or >1024 || line[0] is not ('$' or '!') ||
            line.Any(c=>c is <' ' or >'~') || line.AsSpan(1).ContainsAny('$','!'))
            throw new FormatException("Enter one ASCII sentence starting with $ or !.");
        if(addChecksum && !line.Contains('*'))line+="*"+SentenceDecoder.Checksum(line[1..]);
        if(line.Length is <9 or >1024 || line.IndexOf('*')!=line.Length-3 ||
            !SentenceDecoder.Checksum(line[1..^3]).Equals(line[^2..],StringComparison.OrdinalIgnoreCase))
            throw new FormatException("Invalid NMEA 0183 checksum. Provide a correct *HH or omit it in the editor.");
        string name=line[1..^3].Split(',')[0];
        if(name.Length<4 || !name.All(char.IsAsciiLetterOrDigit))
            throw new FormatException("Invalid NMEA 0183 address.");
        return line;
    }

    internal static MarinePacket Manual(InputOptions target,string text)
    {
        if(target.Protocol is "modbus" or "ydraw")
            throw new ArgumentException("Choose a Modbus read profile or enter a CAN message for Yacht Devices RAW.");
        if(text.Length>16384)throw new FormatException("Enter one frame of at most 4096 bytes.");
        byte[] bytes;
        if(target.Protocol=="nmea0183")bytes=Encoding.ASCII.GetBytes(Sentence(text,true));
        else
        {
            string hex=string.Concat(text.Where(c=>!char.IsWhiteSpace(c)));
            if(hex.Length is 0 or >8192 || hex.Length%2!=0 || !hex.All(char.IsAsciiHexDigit))
                throw new FormatException("Enter 1–4096 hexadecimal bytes, with optional spaces between bytes.");
            bytes=Convert.FromHexString(hex);
        }
        var packet=new MarinePacket(target.Network,target.Protocol,1,DateTime.UnixEpoch,bytes);
        Encode(target,packet);
        return packet;
    }

    internal static MarinePacket[] ModbusReads(InputOptions target)
    {
        target.Validate();
        if(target.Protocol!="modbus" || !Supports(target) || target.Register is not {} meter)
            throw new ArgumentException("Select an explicit Modbus read profile. Listen only cannot transmit.");
        return ModbusMeter.Plan(meter).Blocks.Select((_,index)=>new MarinePacket(target.Network,"modbus",
            index+1,DateTime.UnixEpoch.AddSeconds(index),ModbusMeter.Request(0,meter,index)){Register=meter}).ToArray();
    }

    static int ReadIndex(MeterRegister meter,byte[] request)
    {
        var map=ModbusMeter.Plan(meter);
        bool rtu=meter.SerialRtu || meter.RtuOverTcp;
        if(!meter.MonitorOnly && request.Length==(rtu?8:12) &&
            ModbusMeter.MatchRead(request.AsSpan(rtu?0:6,6),map,false,out var block))
        {
            for(int i=0;i<map.Blocks.Count;i++)
                if(map.Blocks[i]==block && request.AsSpan().SequenceEqual(ModbusMeter.Request(0,meter,i)))return i;
        }
        throw new InvalidDataException("Only FC01–04 requests from the selected read profile can be sent. Exclude captured replies.");
    }

    internal static byte[] Encode(InputOptions target,MarinePacket packet)
    {
        if(!Supports(target))throw new NotSupportedException("Choose a supported serial output or active Modbus read profile.");
        if(packet.Gap!=null || packet.Data.Length is 0 or >4096 || packet.RemoteDlc!=null ||
            packet.Flags!=CanFrameFlags.None)
            throw new InvalidDataException("Expected one complete data message of 1–4096 bytes.");
        if(target.Protocol=="ydraw")return Gateway(packet);
        if(packet.Protocol!=target.Protocol || packet.CanId!=null || packet.Can!=null ||
            packet.Register!=target.Register)
            throw new InvalidDataException("Choose a source matching the output protocol and register profile.");

        byte[] data=packet.Data;
        switch(packet.Protocol)
        {
            case "modbus":
                var meter=target.Register!;
                return ModbusMeter.Request(0,meter,ReadIndex(meter,data));
            case "nmea0183":
                if(data.Any(b=>b>127))throw new InvalidDataException("Expected ASCII NMEA 0183.");
                return Encoding.ASCII.GetBytes(Sentence(Encoding.ASCII.GetString(data),false)+"\r\n");
            case SerialProfiles.Raw:
                if(target.LineFormat?.StartsWith('7')==true && data.Any(b=>b>127))
                    throw new InvalidDataException("Choose an 8-bit line format to send bytes above 7F.");
                return data.ToArray();
            case "dmx":
                // A full DMX frame expands to 512 signal objects in the receiver.
                // Output only needs to check the start code and slot count.
                if(data.Length is <2 or >513 || data[0]!=0)
                    throw new InvalidDataException("Expected a DMX zero start code and 1–512 slots.");
                return data.ToArray();
            case "vebusmk3" when data.Length<4 || data[1] is not (0xff or 0x20 or 0x41 or 0x3c):
                throw new InvalidDataException("Unrecognized Victron MK host-side frame.");
            case "jkpb" when data.Length!=8:
                // A captured FC03 response may be replayed independently of the
                // preceding request. Never allow an arbitrary RTU function here.
                if(data.Length is <7 or >255 || data[0] is 0 or >247 || data[1]!=3 ||
                    data[2]!=data.Length-5 || data[2]%2!=0 || !ModbusMeter.ValidRtuCrc(data))
                    throw new InvalidDataException("Invalid JK-PB FC03 reply, register count or CRC.");
                return data.ToArray();
        }
        bool line=packet.Protocol=="gill" || (packet.Protocol is "dfm" or "lls" && data[0] is (byte)'Q' or (byte)'F');
        if(line && data.AsSpan().EndsWith("\r\n"u8))data=data[..^2];
        IMarineDecoder decoder=packet.Protocol=="vedirect"?new VeDirectDecoder():SerialProfiles.Create(packet.Protocol);
        var decoded=decoder.Decode(packet with {Data=data});
        if(decoded.Rejected)throw new InvalidDataException(decoded.Summary);
        return line?[..data,13,10]:data.ToArray();
    }

    public void Open(InputOptions target,CancellationToken cancel)
    {
        if(closed || this.target!=null)throw new InvalidOperationException("Use a new port for each run.");
        cancel.ThrowIfCancellationRequested();
        OutputRegistry.Validate(target);
        if(!Supports(target))throw new ArgumentException("Expected a serial or socket output.");
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(3000);
            if(target.LocalSerial)
            {
                serial=OpenSerial(target,timeout.Token);
            }
            else
            {
                bool udp=target.Transport=="UDP";
                var endpoint=new IPEndPoint(IPAddress.Parse(target.Endpoint),target.Port);
                socket=new Socket(AddressFamily.InterNetwork,udp?SocketType.Dgram:SocketType.Stream,
                    udp?ProtocolType.Udp:ProtocolType.Tcp);
                socket.ConnectAsync(endpoint,timeout.Token).AsTask().GetAwaiter().GetResult();
                if(!udp)
                {
                    socket.NoDelay=true;
                    tcp=new NetworkStream(socket,false);
                }
            }
            // Make unsolicited RTU traffic visible to the pre-send queue check.
            if(target.Register is {SerialRtu:true} or {RtuOverTcp:true})
                timeout.Token.WaitHandle.WaitOne(150);
            timeout.Token.ThrowIfCancellationRequested();
            this.target=target;
        }
        catch(OperationCanceledException) when(!cancel.IsCancellationRequested)
        {
            Dispose();
            throw new IOException("Output did not open within 3 seconds.");
        }
        catch {Dispose();throw;}
    }

    IStreamSerialOutput OpenSerial(InputOptions options,CancellationToken cancel)
    {
        // CreateFile can block inside a USB driver. A late-opened handle can
        // only be disposed by the cleanup continuation, never used to send.
        var opening=Task.Run(()=>
        {
            cancel.ThrowIfCancellationRequested();
            IStreamSerialOutput port=serialFactory==null?new Win32SerialConnection():serialFactory();
            try
            {
                port.Open(options.Endpoint);
                cancel.ThrowIfCancellationRequested();
                port.ConfigureRs485(options.Baud,options.LineFormat??"8N1");
                return port;
            }
            catch {port.Dispose();throw;}
        },cancel);
        try{return opening.WaitAsync(cancel).GetAwaiter().GetResult();}
        catch
        {
            _=opening.ContinueWith(t=>
            {
                if(t.IsCompletedSuccessfully)t.Result.Dispose();
                else _=t.Exception;
            },CancellationToken.None,TaskContinuationOptions.None,TaskScheduler.Default);
            throw;
        }
    }

    public void Send(MarinePacket packet,CancellationToken cancel)
    {
        var options=target??throw new InvalidOperationException("Open a new output before sending.");
        cancel.ThrowIfCancellationRequested();
        byte[] bytes=Encode(options,packet);
        try
        {
            if(options.Register is {} meter)
            {
                int index=ReadIndex(meter,bytes);
                byte[] pair=serial!=null?
                    UsbRs485.Exchange(serial,meter,index,new byte[263],new byte[263],cancel).GetAwaiter().GetResult():
                    NetworkWrite(bytes,cancel,meter,index);
                var decoded=new ModbusMeter().Decode(packet with {Data=pair});
                if(decoded.Rejected)throw new InvalidDataException(decoded.Summary);
                inbox?.Bytes(pair);
            }
            else if(serial!=null)SerialWrite(serial,options,bytes,cancel);
            else NetworkWrite(bytes,cancel);
        }
        catch(OperationCanceledException) when(!cancel.IsCancellationRequested)
        {
            Dispose();
            throw new IOException(options.Register==null?"Output write timed out.":"Modbus exchange timed out after 4 seconds.");
        }
        catch
        {
            try{serial?.AbortWrite();}
            finally{Dispose();}
            throw;
        }
    }

    byte[] NetworkWrite(byte[] bytes,CancellationToken cancel,MeterRegister? meter=null,int index=0)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(meter==null?1000:4000);
        var token=limit.Token;
        token.ThrowIfCancellationRequested();
        if(tcp==null)
        {
            int n=socket!.SendAsync(bytes,SocketFlags.None,token).AsTask().GetAwaiter().GetResult();
            if(n!=bytes.Length)throw new IOException("Incomplete UDP datagram.");
            return [];
        }
        if(meter!=null && socket!.Available!=0)
            throw new IOException("Unexpected Modbus traffic. Check for another master or a delayed response.");
        tcp.WriteAsync(bytes,token).AsTask().GetAwaiter().GetResult();
        if(meter==null)return [];
        var block=ModbusMeter.Plan(meter).Blocks[index];
        byte[] reply=new byte[259];
        int size=ModbusTcp.ReadReply(tcp,block,meter.RtuOverTcp,reply,token).GetAwaiter().GetResult();
        return [..bytes,..reply.AsSpan(0,size)];
    }

    static void SerialWrite(IStreamSerialOutput port,InputOptions options,byte[] bytes,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(options.Protocol is "dmx" or "rdm")
        {
            // Request a BREAK and mark before the start code. These are host
            // minimums only. USB scheduling cannot guarantee RDM upper limits.
            static void Hold(int microseconds)
            {
                long start=Stopwatch.GetTimestamp();
                while(Stopwatch.GetElapsedTime(start).TotalMicroseconds<microseconds)Thread.SpinWait(8);
            }
            port.SetBreak(true);
            try{Hold(200);}
            finally{port.SetBreak(false);}
            Hold(16);
        }

        // At most ~200 ms of data per driver call at 12 bits per character.
        // WriteFile has its own 500 ms timeout. Do not retry a partial write.
        int maximum=Math.Max(1,options.Baud/60);
        for(int at=0;at<bytes.Length;at+=maximum)
        {
            cancel.ThrowIfCancellationRequested();
            var chunk=bytes.Length<=maximum?bytes:bytes[at..Math.Min(at+maximum,bytes.Length)];
            if(port.Write(chunk)!=chunk.Length)throw new IOException("Incomplete serial output. Check baud rate and adapter.");
            long deadline=Environment.TickCount64+750;
            while(port.PendingBytes()!=0)
            {
                cancel.ThrowIfCancellationRequested();
                if(Environment.TickCount64>=deadline)throw new IOException("Serial transmit queue did not drain.");
                cancel.WaitHandle.WaitOne(2);
            }
        }
        cancel.ThrowIfCancellationRequested();
    }

    public void Dispose()
    {
        if(closed)return;
        closed=true;
        target=null;
        serial?.Dispose();
        tcp?.Dispose();
        socket?.Dispose();
    }
}
