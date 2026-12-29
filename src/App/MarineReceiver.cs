using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

internal sealed partial record InputOptions(string Network,string Protocol,string Transport,string Endpoint,
    int Port,int Baud,CanSettings? Can=null,MeterRegister? Register=null)
{
    internal static readonly string[] SerialServers=["2-CH RS485 TO ETH","4-CH RS485 TO ETH","8-CH RS485 TO ETH (B)"];
    internal const string Usb485="USB-RS485";
    internal static readonly int[] UsbRates=[1200,2400,4800,9600,11000,19200,28800,38400,57600,115200,230400,250000,460800,921600];
    internal static readonly string[] Formats=["8N1","8E1","8O1","8N2","8E2","8O2"];
    public string? SerialServer {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? LineFormat {get;init;}
    internal bool Direct485=>Transport==Usb485;
    internal bool NeedsPolling=>Register is {MonitorOnly:false};
    internal bool IsAdapter=>CanAdapters.Drivers.Contains(Transport);
    internal string Adapter=>CanAdapters.ContextName(CanAdapters.Label(Transport,Endpoint));
    internal (string Kind,string Host,int Port)? SocketAddress()
    {
        if(WaveNetwork.TryParse(Endpoint,out var wave))
            return (wave!.Udp?"UDP":"TCP",wave.Address.ToString(),wave.Port);
        return Transport is "TCP" or "UDP"?(Transport,Endpoint,Port):null;
    }
    internal bool Conflicts(InputOptions other)
    {
        if(SocketAddress() is {} a && other.SocketAddress() is {} b)
            return a.Kind==b.Kind && a.Port==b.Port && (a.Kind=="UDP" || a.Host.Equals(b.Host,StringComparison.OrdinalIgnoreCase));
        return (IsAdapter || LocalSerial) && (other.IsAdapter || other.LocalSerial) &&
            Endpoint.Equals(other.Endpoint,StringComparison.OrdinalIgnoreCase);
    }
    internal void Validate()
    {
        if(string.IsNullOrWhiteSpace(Network)||Network.Length>64||Network.Any(c=>c=='|'||char.IsControl(c)))
            throw new ArgumentException("Enter a distinct network name of up to 64 characters.");
        if(string.IsNullOrWhiteSpace(Transport) || string.IsNullOrWhiteSpace(Protocol) ||
            string.IsNullOrWhiteSpace(Endpoint) || Endpoint.Length>160 || Endpoint.Any(char.IsControl) ||
            Endpoint!=Endpoint.Trim() || Network!=Network.Trim())
            throw new ArgumentException("Select a protocol and enter a valid endpoint.");
        ValidateStream();
        if(Protocol=="nmea2000" && Can!=null)throw new ArgumentException("NMEA 2000 requires 250 kbit/s.");
        if(SerialServer!=null && (!SerialServers.Contains(SerialServer) || Transport is not ("TCP" or "UDP") ||
            !WaveNetwork.TryParse(WaveNetwork.Label(Transport=="UDP",false,Endpoint,Port.ToString()),out _)))
            throw new ArgumentException("Choose the RS485 channel IPv4 address and configured port.");
        if(Protocol!="modbus" && Register!=null)
            throw new ArgumentException("Only a Modbus channel can send a read request.");
        if(!IsAdapter && Can!=null || Can!=null && Can.Profile!=Protocol)
            throw new ArgumentException("The selected CAN profile does not match the input.");
        if(IsAdapter && !CanAdapters.Serial(Transport))
        {
            if(CanAdapters.Driver(Endpoint)!=Transport || Baud!=0 || Port!=0) throw new ArgumentException("Choose a channel for this CAN driver.");
        }
        else if(LocalSerial || CanAdapters.Serial(Transport))
        {
            if(LocalSerial ? Baud is <300 or >3000000 : Baud is not (4800 or 9600 or 19200 or 38400 or 57600 or 115200 or 1228800 or 2000000))
                throw new ArgumentException("Choose a supported serial rate.");
            if(!Endpoint.StartsWith("COM",StringComparison.OrdinalIgnoreCase) || Endpoint.Length is <4 or >8 ||
                !Endpoint[3..].All(char.IsAsciiDigit) || Endpoint[3]=='0') throw new ArgumentException("Select a COM port.");
        }
        else if(Port is <1 or >65535 || string.IsNullOrWhiteSpace(Endpoint)) throw new ArgumentException("Enter the host and TCP or UDP port.");
        if(Transport=="UDP" && !IPAddress.TryParse(Endpoint,out _))
            throw new ArgumentException("Enter a local IP address for the UDP listener.");
        if(Protocol=="modbus")
        {
            if(Register==null || (Direct485 ? !Register.SerialRtu : Transport!="TCP" || Register.SerialRtu))
                throw new ArgumentException("Choose USB-RS485 for serial RTU or TCP for a gateway, and configure a register or map.");
            ModbusMeter.Validate(Register);
        }
        else if(Protocol is "vedirect" or "ydraw" or "nmea0183" || SerialProfiles.Known(Protocol))
        {
            if(!Supports(YachtModel??SerialServer??Transport,Protocol))throw new ArgumentException("Choose a compatible serial interface or gateway for this protocol.");
        }
        else if(!IsAdapter || Protocol!="nmea2000" && Can==null)
            throw new ArgumentException("Select a CAN adapter and profile.");
        if(Can!=null)
        {
            var profile=CanProfiles.Find(Protocol);
            if(profile.Key!=Protocol || profile.RequiresAddress && Can.Address is null or >0x7ff)
                throw new ArgumentException("Unknown profile or missing CAN cell address.");
            Can.Validate();
            if(Can.Bus.DataKbps!=null && !CanAdapters.HasFd(Transport))throw new ArgumentException("Select a CAN FD interface for the chosen data rate.");
        }
    }
}

internal sealed class MarineFramer(string protocol)
{
    readonly List<byte> buffer=[];
    bool discard;
    static readonly byte[] end="\r\nChecksum\t"u8.ToArray();
    internal void Feed(ReadOnlySpan<byte> data,Action<byte[]> publish,Action<string> gap)
    {
        foreach(byte b in data)
        {
            if(protocol=="vedirect")
            {
                if(buffer.Count>=4096){buffer.Clear();gap("VE.Direct block too long");}
                if(buffer.Count>=end.Length && buffer[^1]==9 && buffer.TakeLast(end.Length).SequenceEqual(end))
                {
                    buffer.Add(b);publish(buffer.ToArray());buffer.Clear();continue;
                }
                if(buffer.Count!=0 || b==13) buffer.Add(b);
            }
            else if(b==10 || b==13)
            {
                if(!discard && buffer.Count>0) publish(buffer.ToArray());
                buffer.Clear();discard=false;
            }
            else if(!discard)
            {
                if(buffer.Count>=1024){gap("Oversized sentence");discard=true;buffer.Clear();}
                else buffer.Add(b);
            }
        }
    }
    internal void DatagramEnd(Action<byte[]> publish,Action<string> gap)
    {
        if(protocol!="vedirect") Feed([10],publish,gap);
        else if(buffer.Count!=0) {buffer.Clear();gap("Incomplete VE.Direct datagram");}
    }
}

// One worker per endpoint, bounded handoff. No device discovery or CAN data writes.
internal sealed class MarineReceiver : IAsyncDisposable
{
    readonly CancellationTokenSource stop=new();
    const int DisplayCapacity=8192;
    readonly Channel<MarinePacket> queue=Channel.CreateBounded<MarinePacket>(DisplayCapacity);
    readonly Task worker;
    long seq,dropped,totalDropped;
    readonly object boundary=new();
    MarineWriter? recorder;
    FlightInbox? flight;
    internal long Lost=>Interlocked.Read(ref totalDropped);
    internal int PendingCount=>queue.Reader.Count+(Volatile.Read(ref terminalGap)==null?0:1);
    // The boundary is in the producer, before the independent display queue.
    // Changing the destination never waits for the UI, disk, or a full queue.
    internal void SetRecorder(MarineWriter? value){lock(boundary)recorder=value;}
    internal void SetFlight(FlightInbox? value){lock(boundary)flight=value;}
    internal void RecordOperatorStop(MarinePacket packet)
    {
        lock(boundary)
        {
            recorder?.Offer(packet);
            recorder=null;
            flight?.Post(packet);
            flight=null;
        }
    }
    internal void RequestStop()
    {
        try {stop.Cancel();}
        catch(ObjectDisposedException) { }
    }
    readonly GatewayTimeline timeline=new();
    MarinePacket? terminalGap;
    DateTime last;
    string status="Opening";
    internal InputOptions Options {get;}
    internal string Status=>Volatile.Read(ref status);
    internal bool Finished=>worker.IsCompleted;
    internal bool Read(out MarinePacket? p)
    {
        if(queue.Reader.TryRead(out p)) return true;
        if(!queue.Reader.Completion.IsCompleted) return false;
        p=Interlocked.Exchange(ref terminalGap,null);
        return p!=null;
    }
    internal MarineReceiver(InputOptions options,Func<string,IFrameSource>? createAdapter=null,long startSequence=0,DateTime previousUtc=default,
        Func<IRs485Port>? serialFactory=null,bool allowSerialPolling=false,MarineWriter? recorder=null,FlightInbox? flight=null)
    {
        options.Validate();
        if(options.Direct485 && options.NeedsPolling && !allowSerialPolling)
            throw new InvalidOperationException("Start polling explicitly for this meter.");
        Options=options;seq=startSequence;last=previousUtc;this.recorder=recorder;this.flight=flight;
        worker=Task.Run(()=>Run(stop.Token,createAdapter??CanAdapters.Create,serialFactory));
    }
    MarinePacket Packet(byte[] bytes)
    {
        var arrival=DateTime.UtcNow;
        var utc=arrival;
        string? note=null;
        if(Options.GatewayClock && YachtRaw.TryParse(bytes,out var t,out _,out _))
            (utc,note)=timeline.Map(t,arrival);
        if(utc>last)last=utc;
        return new(Options.Network,Options.Protocol,++seq,last,bytes)
            {Can=Options.Can,Register=Options.Register,ArrivalUtc=Options.GatewayClock?arrival:null,ClockNote=note};
    }
    void Send(byte[] bytes,uint? canId=null,bool extended=true,int? remote=null,string? gap=null,CanFrameFlags flags=CanFrameFlags.None,double? modbusLatencyMs=null)
    {
        lock(boundary)
        {
            if(dropped>0 && queue.Reader.Count<DisplayCapacity &&
                queue.Writer.TryWrite(Packet([]) with {Gap=$"Input backlog · {dropped} lost from display"}))
                dropped=0;
            var p=Packet(bytes) with {CanId=canId,Extended=extended,RemoteDlc=remote,Gap=gap,Flags=flags,ModbusLatencyMs=modbusLatencyMs};
            recorder?.Offer(p);
            flight?.Post(p);
            if(dropped>0 || !queue.Writer.TryWrite(p))
            {
                dropped++;
                if(gap==null)Interlocked.Increment(ref totalDropped);
                Volatile.Write(ref status,"Input backlog · display loss");
            }
        }
    }
    async Task Run(CancellationToken cancel,Func<string,IFrameSource> createAdapter,Func<IRs485Port>? serialFactory)
    {
        var o=Options;
        void Emit(byte[] bytes)=>Send(bytes);
        void Timed(byte[] bytes,double? ms)=>Send(bytes,modbusLatencyMs:ms);
        void Gap(string reason)=>Send([],gap:reason);
        var framer=new InputFramer(o,Emit,Gap);
        try
        {
            if(o.SpecialSerial)
            {
                using var port=serialFactory==null?new Win32SerialConnection():serialFactory();
                port.Open(o.Endpoint);
                port.ConfigureRs485(o.Baud,o.LineFormat!);
                Volatile.Write(ref status,$"{o.Endpoint} · {o.Baud} {o.LineFormat} · "+(o.NeedsPolling?"Polling RTU · "+o.Register!.ReadLabel:"Listening"));
                if(o.Register!=null)await UsbRs485.Run(port,o,Timed,Gap,cancel);
                else await framer.Local(port,cancel);
                return;
            }
            var buffer=new byte[8192];
            if(o.Transport=="Serial" || o.IsAdapter)
            {
                using var receiver=o.Transport=="Serial"?null:createAdapter(o.Adapter);
                void Accept(ParsedPacket p)=>Send(p.Data,p.CanId,p.Extended,p.Remote?p.Dlc:null,flags:p.Flags);
                void Reject(ParserIssue error)=>Gap(error.Reason);
                using var serial=receiver==null?new Win32SerialConnection():null;
                var parser=new WaveshareParser();
                if(receiver!=null)
                {
                    var mode=CanAdapters.Mode(o.Adapter);
                    receiver.Open(new(o.Adapter,o.Baud,mode){Can=o.Can});
                    ((IConfigurableSource)receiver).Configure(mode);
                    Volatile.Write(ref status,(mode==CanMode.Gateway?"":"Silent requested · unverified · ")+receiver.AdapterDetails);
                }
                else
                {
                    serial!.Open(o.Endpoint);
                    serial.SetSerialOptions(o.Baud);
                    Volatile.Write(ref status,"Serial open");
                }
                while(!cancel.IsCancellationRequested)
                {
                    if(receiver is IDirectCanSource direct)
                    {
                        // CANlib handles must remain on the thread that opened them.
                        if(!direct.Poll(Accept,Reject))Thread.Sleep(2);
                        continue;
                    }
                    var q=receiver?.Query()??serial!.Query();
                    if(q.NativeError.HasValue) throw new IOException("Adapter error "+q.NativeError);
                    if(q.Errors!=SerialErrors.None){Gap(q.Errors.ToString());parser.Reset();(receiver as IPacketSource)?.ResetDecoder();framer=new(o,Emit,Gap);}
                    if(q.QueuedBytes==0){await Task.Delay(5,cancel);continue;}
                    int count=Math.Min(buffer.Length,q.QueuedBytes);
                    int n=receiver?.Read(buffer,count)??serial!.Read(buffer,count);
                    if(receiver is IPacketSource packets) packets.Decode(buffer.AsSpan(0,n),Accept,Reject);
                    else if(receiver!=null) parser.Feed(buffer.AsSpan(0,n),Accept,Reject);
                    else framer.Feed(buffer.AsSpan(0,n));
                }
            }
            else if(o.Transport=="UDP")
            {
                var address=IPAddress.Parse(o.Endpoint);
                using var socket=new UdpClient(new IPEndPoint(o.FilterSender?IPAddress.Any:address,o.Port));
                IPEndPoint? sender=null;
                Volatile.Write(ref status,(o.SerialServer==null?"":o.SerialServer+" · ")+"UDP listening");
                while(true)
                {
                    var message=await framer.Read(socket.ReceiveAsync(cancel),cancel);
                    if(o.FilterSender && !message.RemoteEndPoint.Address.Equals(address))continue;
                    sender??=message.RemoteEndPoint;
                    if(!message.RemoteEndPoint.Equals(sender)) { Volatile.Write(ref status,"Other UDP sender ignored");continue; }
                    framer.Feed(message.Buffer,true);
                }
            }
            else
            {
                using var socket=new TcpClient();
                using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel))
                {
                    timeout.CancelAfter(8000);
                    await socket.ConnectAsync(o.Endpoint,o.Port,timeout.Token);
                }
                using var stream=socket.GetStream();
                string operation=o.Register==null?"TCP connected":o.NeedsPolling?"Polling · "+o.Register.ReadLabel:"Listening · "+o.Register.ReadLabel;
                Volatile.Write(ref status,(o.SerialServer==null?"":o.SerialServer+" · ")+operation);
                if(o.Register is {} register)
                {
                    await ModbusTcp.Run(stream,register,Timed,cancel,Gap);
                    return;
                }
                while(true)
                {
                    int n=await framer.Read(stream.ReadAsync(buffer.AsMemory(),cancel),cancel);
                    if(n==0) throw new EndOfStreamException("Gateway closed connection");
                    framer.Feed(buffer.AsSpan(0,n));
                }
            }
        }
        catch(OperationCanceledException) when(cancel.IsCancellationRequested) { }
        catch(Exception ex)
        {
            framer.Finish();
            string reason=ex is OperationCanceledException?"Response timeout":ex.GetBaseException().Message;
            if(reason.Length>450) reason=reason[..450];
            Volatile.Write(ref status,"Stopped · "+reason);
            Send([],gap:reason);
        }
        finally
        {
            if(cancel.IsCancellationRequested)framer.Finish();
            // A full queue at shutdown cannot accept the normal in-band loss marker.
            // Surface it once the UI or recorder drains the already accepted packets.
            if(dropped>0) terminalGap=Packet([]) with {Gap=$"Input backlog at close · {dropped} lost from display"};
            queue.Writer.TryComplete();
        }
    }
    public async ValueTask DisposeAsync()
    {
        RequestStop();
        await worker;
        stop.Dispose();
    }
}

