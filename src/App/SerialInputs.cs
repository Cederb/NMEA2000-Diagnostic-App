using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

internal sealed partial record InputOptions
{
    internal const string Usb422="USB-RS422";
    internal static readonly string[] YachtModels=["YDWG-02 · Wi-Fi gateway","YDNR-02 · Wi-Fi router","YDEN-02 · Ethernet gateway"];
    internal static readonly string[] TextFormats=[..Formats,"7N1","7E1","7O1","7N2","7E2","7O2"];
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? YachtModel {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool GatewayClock {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public SerialFraming? Framing {get;init;}

    internal bool LocalSerial=>Transport is Usb485 or Usb422 or "Serial";
    internal bool FilterSender=>SerialServer!=null || YachtModel!=null;
    internal bool SpecialSerial=>Direct485 || Transport==Usb422 || Transport=="Serial" && SerialProfiles.Known(Protocol);
    internal static bool Supports(string link,string protocol)
    {
        if(YachtModels.Contains(link))return protocol is "ydraw" or "nmea0183";
        if(protocol=="modbus")return link is Usb485 or "TCP" || SerialServers.Contains(link);
        if(protocol is "vedirecthex" or "vebusmk3")return link is "Serial" or "TCP" or "UDP";
        if(protocol is "dmx" or "rdm")return link is Usb485 or "UDP" or "Serial";
        if(link==Usb422)return protocol is "nmea0183" or "gill" or SerialProfiles.Raw;
        return link is Usb485 or "Serial" or "TCP" or "UDP" || SerialServers.Contains(link);
    }
    void ValidateStream()
    {
        if(YachtModel!=null && (!YachtModels.Contains(YachtModel) || Transport is not ("TCP" or "UDP") ||
            SerialServer!=null || Protocol is not ("ydraw" or "nmea0183") ||
            !IPAddress.TryParse(Endpoint,out var ip) || ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork ||
            ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.Broadcast)))
            throw new ArgumentException("Enter the Yacht Devices gateway's IPv4 address and configured server port.");
        if(GatewayClock && Protocol!="ydraw")throw new ArgumentException("Only a RAW gateway line carries a gateway timestamp.");
        if(Framing!=null && Protocol!=SerialProfiles.Raw)throw new ArgumentException("Custom framing requires Raw serial.");
        Framing?.Validate();
        if(SpecialSerial)
        {
            if(Port!=0 || !(Protocol==SerialProfiles.Raw?TextFormats:Formats).Contains(LineFormat))
                throw new ArgumentException("Choose a local COM port and matching serial format.");
            if(Protocol is "dmx" or "rdm" && (Baud!=250000 || LineFormat!="8N2"))
                throw new ArgumentException("DMX and RDM require a BREAK-capable interface at 250000 baud, 8N2.");
        }
        else if(LineFormat!=null)throw new ArgumentException("Serial format requires a local serial interface.");
    }
}

// Use only the interval between consecutive RAW lines. Gateway time of day need
// not be UTC. Never let a clock reset move a live lane backwards or far ahead.
internal sealed class GatewayTimeline
{
    TimeSpan? previous;
    DateTime projected;
    internal (DateTime Utc,string? Note) Map(TimeSpan time,DateTime arrival)
    {
        var delta=time-previous.GetValueOrDefault();
        if(delta<TimeSpan.FromHours(-12))delta+=TimeSpan.FromDays(1);
        string? note=null;
        if(!previous.HasValue)projected=arrival;
        else if(delta<TimeSpan.Zero || delta>TimeSpan.FromHours(12) ||
            Math.Abs((projected+delta-arrival).TotalSeconds)>2)
        {
            projected=arrival;note="Gateway clock discontinuity · anchored again";
        }
        else projected+=delta;
        previous=time;
        return (projected,note);
    }
}

// A socket read or USB transfer can contain fractions of frames, or many frames.
internal sealed class InputFramer(InputOptions input,Action<byte[]> emit,Action<string> gap)
{
    MarineFramer legacy=new(input.Protocol);
    ISerialFramer? wire=Create(input);
    bool pending;
    long last;
    internal int IdleMs=>input.Framing?.IdleMs??40;
    static ISerialFramer? Create(InputOptions input)=>SerialProfiles.Known(input.Protocol)?
        SerialProfiles.Framer(input.Protocol,input.Framing):null;
    internal void Feed(ReadOnlySpan<byte> data,bool datagram=false)
    {
        if(wire==null)
        {
            legacy.Feed(data,emit,gap);
            if(datagram && input.SerialServer==null)legacy.DatagramEnd(emit,gap);
            return;
        }
        Idle();
        wire.Feed(data,emit,gap);
        pending=true;last=Environment.TickCount64;
        if(datagram && input.SerialServer==null)
        {
            if(input.Protocol is "dmx" or "rdm")wire.Break(emit,gap);
            else wire.Idle(emit,gap);
            pending=false;
        }
    }
    internal void Idle(bool force=false)
    {
        if(!pending || !force && Environment.TickCount64-last<IdleMs)return;
        wire?.Idle(emit,gap);pending=false;
    }
    internal void Error(SerialErrors errors)
    {
        if((errors&SerialErrors.Break)!=0 && wire!=null)
        {
            if(input.Protocol is "dmx" or "rdm")errors&=~SerialErrors.Framing;
            errors&=~SerialErrors.Break;
            if(errors==0){wire.Break(emit,gap);pending=false;return;}
        }
        Finish();
        gap(errors.ToString());
        wire=Create(input);legacy=new(input.Protocol);
    }
    internal void Finish()
    {
        if(wire is SerialCapture raw)raw.Flush(emit);
        else Idle(true);
        pending=false;
    }
    internal async Task Local(IRs485Port port,CancellationToken cancel)
    {
        var buffer=new byte[8192];
        while(true)
        {
            cancel.ThrowIfCancellationRequested();
            var q=port.Query();
            if(q.NativeError.HasValue)throw new IOException("Serial port error "+q.NativeError);
            if(q.Errors!=SerialErrors.None)Error(q.Errors);
            int count=q.QueuedBytes==0?0:port.Read(buffer,Math.Min(buffer.Length,q.QueuedBytes));
            if(count==0){Idle();await Task.Delay(3,cancel);}
            else Feed(buffer.AsSpan(0,count));
        }
    }
    internal async Task<T> Read<T>(ValueTask<T> incoming,CancellationToken cancel)
    {
        if(!pending || incoming.IsCompleted)return await incoming;
        var task=incoming.AsTask();
        try{return await task.WaitAsync(TimeSpan.FromMilliseconds(IdleMs),cancel);}
        catch(TimeoutException){Idle(true);return await task;}
    }
}

internal static class GatewayCheck
{
    internal static async Task<string> Listen(InputOptions options,CancellationToken cancel)
    {
        if(options.YachtModel==null)throw new ArgumentException("Choose a Yacht Devices gateway.");
        options.Validate();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(6));
        await using var receiver=new MarineReceiver(options);
        bool sawData=false;
        try
        {
            var decoder=new SentenceDecoder();
            while(true)
            {
                limit.Token.ThrowIfCancellationRequested();
                if(!receiver.Read(out var p))
                {
                    if(receiver.Finished)throw new IOException(receiver.Status);
                    await Task.Delay(10,limit.Token);continue;
                }
                if(p!.Gap!=null)throw new IOException(p.Gap);
                sawData=true;
                if(YachtRaw.TryParse(p.Data,out _,out var id,out _))
                    return options.Protocol=="ydraw"?$"RAW received · PGN {Header.Decode(id,true)?.Pgn} · no data sent":
                        "RAW received. Select Yacht Devices RAW to decode these frames.";
                if(p.Data.Length>0 && p.Data[0] is 36 or 33)
                {
                    if(options.Protocol=="ydraw")return "NMEA 0183 detected. Choose a server set to RAW for NMEA 2000.";
                    if(!decoder.Decode(p).Rejected)return "NMEA 0183 received · no data sent";
                }
            }
        }
        catch(OperationCanceledException)when(!cancel.IsCancellationRequested)
        {
            return sawData?"No matching receive lines. Check server format and direction.":
                "No data in six seconds. Check IP, port, direction, gateway filters and firewall.";
        }
    }
}
