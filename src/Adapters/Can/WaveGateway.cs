using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace Nmea.Diagnostics;

// One Socket A endpoint per CAN channel. TCP uses the remote port. UDP uses
// the local destination port and only accepts traffic from the selected peer.
internal sealed record WaveNetwork(bool Udp,IPAddress Address,int Port,bool Fd=false)
{
    internal const string Driver="2-CH-CAN-TO-ETH";
    internal const string FdDriver="CAN FD TO ETH";
    internal const string FdHint="CAN FD TO ETH and CAN FD ETH RS232/RS485 Converter · Standard Protocol Conversion. Gateway controls CAN and may ACK. Use Raw CAN for FD.";
    internal static bool IsGateway(string driver)=>driver is Driver or FdDriver;
    internal static string Label(bool udp,bool fd,string address,string port)=>
        $"{(udp?"UDP":"TCP")}{(fd?"-FD":"")} {address}:{port}";
    internal const string Hint="2-CH-CAN-TO-ETH · 13-byte transparent mode. Set CAN bitrate on the gateway. It may ACK frames. Monitoring only receives.";
    public override string ToString()=>Label(Udp,Fd,Address.ToString(),Port.ToString());

    internal static bool TryParse(string label,out WaveNetwork? network)
    {
        network=null;
        if(label.Length is <13 or >28)return false;
        int prefix=label.IndexOf(' ');
        if(prefix is not (3 or 6) || label[..prefix] is not ("TCP" or "UDP" or "TCP-FD" or "UDP-FD"))return false;
        int split=label.IndexOf(':');
        if(split<=prefix+1 || !IPAddress.TryParse(label.AsSpan(prefix+1,split-prefix-1),out var address) ||
            address.AddressFamily!=AddressFamily.InterNetwork || address.GetAddressBytes()[0] is 0 or >=224 ||
            !int.TryParse(label.AsSpan(split+1),NumberStyles.None,CultureInfo.InvariantCulture,out int port) || port is <1 or >65535)
            return false;
        var parsed=new WaveNetwork(label.StartsWith("UDP",StringComparison.Ordinal),address,port,prefix==6);
        if(label!=parsed.ToString())return false;
        network=parsed;
        return true;
    }

    internal static WaveNetwork Parse(string label)=>TryParse(label,out var network)?network!:
        throw new ArgumentException("Enter the gateway IPv4 address and a port from 1 to 65535.");
}

internal sealed class WaveGateway(WaveNetwork network) : IDirectCanSource
{
    bool captureFd;
    static int Size(byte info)=>(info&0x20)!=0?69:13;
    readonly byte[] buffer=new byte[65536];
    Socket? socket;
    int tail;
    EndPoint? sender;
    public string AdapterDetails=>network.Udp?"UDP listener · gateway controls CAN mode":"TCP connected · gateway controls CAN mode";

    internal void AttachOutput(Socket connected,bool fd)
    {
        if(socket!=null)throw new InvalidOperationException("Gateway already open.");
        socket=connected;captureFd=fd;
    }

    public void Open(AdapterContext options)
    {
        if(socket!=null)throw new InvalidOperationException("Gateway already open.");
        options.Can?.Validate();
        captureFd=options.Can?.Bus.DataKbps!=null;
        if(captureFd && !network.Fd || options.Mode!=CanMode.Gateway || options.Port!=network.ToString())
            throw new ArgumentException("Select the configured gateway endpoint and supported data rate.");
        var client=new Socket(AddressFamily.InterNetwork,network.Udp?SocketType.Dgram:SocketType.Stream,
            network.Udp?ProtocolType.Udp:ProtocolType.Tcp);
        try
        {
            client.ReceiveBufferSize=1024*1024;
            if(network.Udp)
            {
                client.ExclusiveAddressUse=true;
                client.Bind(new IPEndPoint(IPAddress.Any,network.Port));
            }
            else
            {
                using var timeout=new CancellationTokenSource(5000);
                try { client.ConnectAsync(new IPEndPoint(network.Address,network.Port),timeout.Token).AsTask().GetAwaiter().GetResult(); }
                catch(OperationCanceledException){throw new IOException("Gateway TCP connection timed out. Check the CAN channel port.");}
            }
            client.Blocking=false;
            socket=client;
        }
        catch { client.Dispose();throw; }
    }

    public void Configure(CanMode mode)
    {
        if(mode!=CanMode.Gateway)throw new ArgumentException("Configure the CAN controller on the gateway.");
    }

    // Standard Protocol Conversion puts FF, RTR, EDL, BRS and the DLC in one
    // byte. The original 2-CH-CAN-TO-ETH reserves both FD bits.
    bool Header(byte info)=>(info&0x20)!=0 ? network.Fd && (info&0x40)==0 :
        (info&0x10)==0 && (info&15)<=8;

    bool Valid(ReadOnlySpan<byte> frame)=>frame.Length>0 && Header(frame[0]) && frame.Length>=Size(frame[0]) &&
        BinaryPrimitives.ReadUInt32BigEndian(frame[1..])<=((frame[0]&0x80)==0?0x7ffu:0x1fffffffu);

    void Publish(ReadOnlySpan<byte> frame,Action<ParsedPacket> accept,Action<ParserIssue> reject)
    {
        int dlc=frame[0]&15;
        bool remote=(frame[0]&0x40)!=0,fd=(frame[0]&0x20)!=0;
        if(fd && !captureFd)
        {
            reject(new("CanFormat","Select Raw CAN with an FD data rate to capture CAN FD.",0));
            return;
        }
        var flags=fd?CanFrameFlags.Fd:CanFrameFlags.None;
        if((frame[0]&0x10)!=0)flags|=CanFrameFlags.BitRateSwitch;
        accept(new(BinaryPrimitives.ReadUInt32BigEndian(frame[1..]),(frame[0]&0x80)!=0,remote,dlc,
            remote?[]:frame.Slice(5,CanFd.Length(dlc)).ToArray(),flags));
    }

    public bool Poll(Action<ParsedPacket> accept,Action<ParserIssue> reject)
    {
        var input=socket??throw new InvalidOperationException("Gateway closed.");
        if(!input.Poll(0,SelectMode.SelectRead))return false;
        try
        {
            if(network.Udp)
            {
                EndPoint from=new IPEndPoint(IPAddress.Any,0);
                int length;
                if(input.Connected){from=input.RemoteEndPoint!;length=input.Receive(buffer);}
                else length=input.ReceiveFrom(buffer,ref from);
                if(!network.Address.Equals(((IPEndPoint)from).Address) || sender!=null && !sender.Equals(from))return true;
                // Datagrams stand alone. Never splice a damaged tail onto another packet.
                bool valid=length>0;
                for(int pos=0;valid && pos<length;pos+=Size(buffer[pos]))valid=Valid(buffer.AsSpan(pos,length-pos));
                if(!valid){reject(new("CanFormat","Invalid Waveshare UDP packet. Expected complete CAN records.",length));return true;}
                sender??=from;
                for(int pos=0;pos<length;pos+=Size(buffer[pos]))Publish(buffer.AsSpan(pos,length-pos),accept,reject);
            }
            else
            {
                int count=input.Receive(buffer,tail,8192,SocketFlags.None);
                if(count==0)throw new EndOfStreamException(tail==0?"Gateway closed TCP connection.":"Gateway closed during a CAN record.");
                int length=count+tail,pos=0;
                while(pos<length)
                {
                    int size=Size(buffer[pos]);
                    if(!Header(buffer[pos]))throw new InvalidDataException("Invalid gateway header. Check CAN format and disable registration and heartbeat packets.");
                    if(length-pos<size)break;
                    var frame=buffer.AsSpan(pos,size);
                    // No sync marker exists. Guessing a new alignment can manufacture plausible PGNs.
                    if(!Valid(frame))throw new InvalidDataException("Invalid gateway stream. Check CAN format and disable registration and heartbeat packets.");
                    Publish(frame,accept,reject);
                    pos+=size;
                }
                tail=length-pos;
                buffer.AsSpan(pos,tail).CopyTo(buffer);
            }
            return true;
        }
        catch(SocketException ex) when(ex.SocketErrorCode==SocketError.WouldBlock){return false;}
    }

    public void Close()
    {
        socket?.Dispose();
        socket=null;
        sender=null;
        tail=0;
    }
    public void Dispose()=>Close();
}
