using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

internal static class OutputRegistry
{
    internal static bool Can(string driver)=>NativeCanOutput.Supports(driver)||FramedCanOutput.Supports(driver);
    internal static bool Fd(string driver)=>NativeCanOutput.Fd(driver)||FramedCanOutput.Fd(driver);
    internal static bool Remote(string driver)=>NativeCanOutput.Remote(driver)||FramedCanOutput.Remote(driver);
    internal static bool Supported(InputOptions target)=>target.IsAdapter?Can(target.Transport):StreamOutput.Supports(target);
    internal static IOutputPort Create(InputOptions target)
    {
        if(NativeCanOutput.Supports(target.Transport))return new NativeCanOutput();
        if(FramedCanOutput.Supports(target.Transport))return new FramedCanOutput();
        if(StreamOutput.Supports(target))return new StreamOutput();
        throw new NotSupportedException("No transmit implementation for this target.");
    }
    internal static bool CanFrames(InputOptions target)=>target.IsAdapter||target.Protocol=="ydraw";
    internal static string Destination(InputOptions o)=>o.SocketAddress() is {} remote?
        $"{remote.Kind} {remote.Host}:{remote.Port}":o.Endpoint;
    internal static void Validate(InputOptions target)
    {
        target.Validate();
        if(!Supported(target))throw new NotSupportedException("Select a transmit-capable target. Modbus needs an explicit read profile.");
        if(target.SocketAddress() is {} socket)
        {
            if(!IPAddress.TryParse(socket.Host,out var ip)||ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork||
                ip.GetAddressBytes()[0] is 0 or >=224||ip.GetAddressBytes()[3]==255)
                throw new ArgumentException("Enter a specific remote unicast IPv4 address and destination port.");
        }
    }
}

internal sealed record OutputStep(int AtMs,MarinePacket Packet);
internal sealed class OutputPlan
{
    internal const int MaximumMessages=50000, MaximumMs=120000;
    internal InputOptions Target {get;}
    internal IReadOnlyList<OutputStep> Steps {get;}
    internal string Endpoint=>OutputRegistry.Destination(Target);
    internal int Duration=>Steps[^1].AtMs;
    internal int Skipped {get;}
    internal int Stretched {get;}
    internal static string DescribeTarget(InputOptions o)
    {
        var connection=new LiveConnection(o);
        string endpoint=OutputRegistry.Destination(o);
        return (endpoint.StartsWith(connection.Driver+" ",StringComparison.Ordinal)?"":connection.Driver+" · ")+endpoint;
    }
    internal string Summary=>$"{DescribeTarget(Target)} · {Target.Protocol}"+
        (new LiveConnection(Target).Settings is string detail && detail!=Target.Protocol?" · "+detail:"")+"\r\n"+
        $"{Steps.Count:N0} submissions · {Duration/1000d:0.###} s · {Skipped:N0} excluded · {Stretched:N0} intervals extended for pacing";
    OutputPlan(InputOptions target,List<OutputStep> steps,int skipped,int stretched)
    {
        Target=target;Steps=steps.AsReadOnly();Skipped=skipped;Stretched=stretched;
    }
    internal static MarinePacket CanMessage(InputOptions target,string text)
    {
        string[] fields=text.Trim().Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(fields.Length==0)throw new FormatException("Enter a CAN identifier in hexadecimal.");
        string[] spec=fields[0].Split(':');
        if(spec.Length>2||!uint.TryParse(spec[^1],NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out uint id))
            throw new FormatException("Use HEX_ID followed by hexadecimal data. Prefix an ID with x: to force extended format.");
        string format=spec.Length==1?(id>0x7ff||spec[0].Length>3?"x":"s"):spec[0].ToLowerInvariant();
        if(format is not ("x" or "s" or "fx" or "fs" or "bx" or "bs"))
            throw new FormatException("Use s: or x: for classic CAN, fs: or fx: for FD, bs: or bx: for FD with BRS.");
        var flags=format[0] switch {'f'=>CanFrameFlags.Fd,'b'=>CanFrameFlags.Fd|CanFrameFlags.BitRateSwitch,_=>CanFrameFlags.None};
        string data=string.Concat(fields.Skip(1));
        int? dlc=null;
        if(data.StartsWith('?')){if(!int.TryParse(data[1..],out var n)||n is <0 or >8)throw new FormatException("Use ?0 through ?8 for remote DLC.");dlc=n;data="";}
        if(data.Length>128)throw new ArgumentException("CAN payload exceeds 64 bytes.");
        return new(target.Network,target.Protocol,1,DateTime.UnixEpoch,Convert.FromHexString(data)){
            CanId=id,Extended=format.EndsWith('x'),Flags=flags,RemoteDlc=dlc,Can=target.Can};
    }
    internal static string Text(MarinePacket p)
    {
        if(p.CanId is not uint id)return Convert.ToHexString(p.Data);
        string prefix=p.Flags.HasFlag(CanFrameFlags.BitRateSwitch)?"b":p.Flags.HasFlag(CanFrameFlags.Fd)?"f":"";
        return prefix+(p.Extended?"x:":"s:")+id.ToString(p.Extended?"X8":"X3")+" "+
            (p.RemoteDlc is int n?"?"+n:Convert.ToHexString(p.Data));
    }
    internal static IEnumerable<MarinePacket> Manual(InputOptions target,string lines,int intervalMs)
    {
        if(intervalMs is <1 or >MaximumMs)throw new ArgumentOutOfRangeException(nameof(intervalMs));
        int at=0,line=0,count=0;
        foreach(var raw in lines.Split('\n'))
        {
            string text=raw.Trim();line++;
            if(text==""||text.StartsWith('#'))continue;
            if(text.StartsWith('@'))
            {
                int space=text.IndexOf(' ');
                if(space<2||!int.TryParse(text[1..space],out at)||at is <0 or >MaximumMs)
                    throw new FormatException($"Line {line} · expected @milliseconds and a message.");
                text=text[(space+1)..].Trim();
            }
            MarinePacket p;
            try {p=OutputRegistry.CanFrames(target)?CanMessage(target,text):StreamOutput.Manual(target,text);}
            catch(Exception e){throw new FormatException($"Line {line} · {e.Message}",e);}
            yield return p with {Sequence=++count,Utc=DateTime.UnixEpoch.AddMilliseconds(at)};
            at=checked(at+intervalMs);
        }
    }
    internal static int ValidatePacket(InputOptions target,MarinePacket p)
    {
        // Conservative lower bounds allow for framing and stuffing. An adapter may
        // take longer, in which case the scheduler stretches the remaining run.
        if(!target.IsAdapter)
        {
            var bytes=StreamOutput.Encode(target,p);
            if(bytes.Length==0)throw new InvalidDataException("Empty serial output.");
            if(target.Protocol=="modbus")return 1000;
            return target.Baud>0?Math.Max(1,(int)Math.Ceiling(bytes.Length*12000d/target.Baud)):2;
        }
        if(p.CanId is not uint id||id>(p.Extended?0x1fffffff:0x7ff))throw new InvalidDataException("Invalid CAN identifier for the selected width.");
        if(target.Protocol is "nmea2000" or "j1939" && !p.Extended)throw new InvalidDataException("Use 29-bit messages for this profile or select raw CAN.");
        bool fd=p.Flags.HasFlag(CanFrameFlags.Fd);
        if((p.Flags&~(CanFrameFlags.Fd|CanFrameFlags.BitRateSwitch))!=0)
            throw new InvalidDataException("Cannot replay error indicators. Exclude these packets.");
        if(fd)
        {
            if(target.Can?.Bus.DataKbps==null||!OutputRegistry.Fd(target.Transport))throw new InvalidDataException("Select an FD output and configure its data bitrate.");
            if(p.RemoteDlc!=null||p.Data.Length is not (<=8 or 12 or 16 or 20 or 24 or 32 or 48 or 64))
                throw new InvalidDataException("Use a valid CAN FD length and data frame.");
        }
        else if(p.Data.Length>8||p.Flags!=CanFrameFlags.None)throw new InvalidDataException("Invalid classic CAN payload or flags.");
        if(p.RemoteDlc is int n && (n is <0 or >8||p.Data.Length!=0||!OutputRegistry.Remote(target.Transport)))
            throw new InvalidDataException("This driver or frame does not support a remote request.");
        int bits=100+10*(p.RemoteDlc??p.Data.Length);
        int pace=(int)Math.Ceiling(bits*4d/(target.Can?.Bus.Kbps??250));
        if(target.Baud>0)pace=Math.Max(pace,(int)Math.Ceiling(Math.Max(20,16+2*(p.RemoteDlc??p.Data.Length))*12000d/target.Baud));
        return Math.Max(1,pace);
    }
    internal static OutputPlan Build(InputOptions target,IEnumerable<MarinePacket> source,int repeats=1,int intervalMs=100,
        string filter="",int? address=null,double speed=1,CancellationToken cancel=default,DateTime? scheduledOrigin=null,
        int scheduledExclusions=0)
    {
        OutputRegistry.Validate(target);
        if(repeats is <1 or >1000||intervalMs is <1 or >MaximumMs||speed is <0.1 or >5||!double.IsFinite(speed))
            throw new ArgumentOutOfRangeException(nameof(repeats),"Check count, interval and playback speed.");
        if(address.HasValue && (address is <0 or >253 || !OutputRegistry.CanFrames(target)))
            throw new InvalidDataException("Choose a CAN source address from 0 to 253.");
        List<OutputStep> all=[];
        var terms=filter.Trim().Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(filter.Length>0&&!OutputRegistry.CanFrames(target))throw new ArgumentException("CAN filters require a CAN or Yacht Devices target.");
        var selectors=terms.Select(ParseSelector).ToArray();
        if(scheduledExclusions<0)throw new ArgumentOutOfRangeException(nameof(scheduledExclusions));
        int excluded=scheduledExclusions,stretched=0,lastAt=0,minGap=0;
        DateTime previous=default;
        foreach(var entry in source)
        {
            cancel.ThrowIfCancellationRequested();
            var row=entry.Protocol=="ydraw"&&entry.Gap==null?StreamOutput.ToCan(entry):entry;
            if(row.Gap!=null||selectors.Any(select=>!select(row))){excluded++;continue;}
            if((all.Count+1)*repeats>MaximumMessages)throw new InvalidDataException($"Select a shorter interval or fewer than {MaximumMessages:N0} messages per run.");
            if(row.CanId.HasValue!=OutputRegistry.CanFrames(target))
                throw new InvalidDataException("The selected source and output use different frame formats.");
            var p=row with {Data=row.Data.ToArray()};
            if(address.HasValue)
            {
                if(!p.Extended||p.CanId==null)throw new InvalidDataException("A source override requires extended CAN frames.");
                p=p with {CanId=(p.CanId.Value&0x1fffff00u)|(uint)address};
            }
            if(target.IsAdapter&&p.Protocol!=target.Protocol&&target.Protocol!="raw"&&!(p.Protocol=="nmea2000"&&target.Protocol=="ydraw"))
                throw new InvalidDataException("Profile mismatch. Use a matching target or choose Raw CAN and review its timing.");
            double delta=all.Count==0?0:(p.Utc-previous).TotalMilliseconds/speed;
            if(scheduledOrigin is {} origin)
            {
                if(origin.Kind!=DateTimeKind.Utc||speed!=1||repeats!=1||p.Utc<origin||p.Utc<previous)
                    throw new InvalidDataException("A scheduled trace requires ordered UTC times at original speed, once.");
                // Keep initial silence and round absolute offsets before
                // differencing so fractional intervals cannot accumulate drift.
                delta=Math.Round((p.Utc-origin).TotalMilliseconds)-
                    (all.Count==0?0:Math.Round((previous-origin).TotalMilliseconds));
            }
            if(delta<0||delta>MaximumMs)throw new InvalidDataException("Out-of-order time or gap beyond the run limit.");
            if(delta<minGap)stretched++;
            lastAt+=Math.Max(minGap,(int)Math.Round(delta));
            if(lastAt>MaximumMs)throw new InvalidDataException("Select a shorter segment. A reviewed run is limited to 120 seconds.");
            minGap=ValidatePacket(target,p);previous=p.Utc;
            all.Add(new(lastAt,p));
        }
        if(all.Count==0)throw new InvalidDataException("The selection contains no messages. Check source, time and filters.");
        int one=all.Count,period=lastAt+Math.Max(intervalMs,minGap);
        if((long)period*(repeats-1)+lastAt>MaximumMs)throw new InvalidDataException("Reduce the repeats or interval to fit 120 seconds.");
        for(int repeat=1;repeat<repeats;repeat++)
            for(int i=0;i<one;i++)all.Add(all[i] with {AtMs=all[i].AtMs+period*repeat});
        return new(target,all,excluded,stretched*repeats);
    }
    internal static Func<MarinePacket,bool> ParseSelector(string text)
    {
        bool invert=text.StartsWith('!');
        string[] pair=text.TrimStart('!').Split('=');
        if(pair.Length!=2)throw new FormatException("Use pgn=127488, id=1F112233 or src=20. Prefix ! to exclude.");
        string key=pair[0].ToLowerInvariant();
        if(!uint.TryParse(pair[1],key=="id"?NumberStyles.HexNumber:NumberStyles.None,CultureInfo.InvariantCulture,out uint n))
            throw new FormatException("CAN ID is hexadecimal. PGN and source are decimal.");
        Func<MarinePacket,bool> test=key switch{
            "id"=>p=>p.CanId==n,
            "src" when n<=255=>p=>p.Extended&&(p.CanId&255)==n,
            "pgn" when n<=0x3ffff=>p=>p.CanId is uint id&&p.Extended&&Header.Decode(id,true)?.Pgn==n,
            _=>throw new FormatException("Use id, pgn or src with a valid value.")};
        return p=>invert!=test(p);
    }
}

// Approval is one-use and holds the reviewed snapshot. It is not stored in a
// setup, serialized to disk, or exposed on an agent session.
internal sealed class OutputApproval
{
    readonly OutputPlan plan;
    readonly long expires;
    int consumed;
    internal OutputApproval(OutputPlan plan,string confirmedEndpoint,bool isolated)
    {
        if(!isolated||!string.Equals(confirmedEndpoint.Trim(),plan.Endpoint,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Type the displayed destination and confirm an isolated test setup.");
        this.plan=plan;expires=Environment.TickCount64+30000;
    }
    internal bool Valid=>Volatile.Read(ref consumed)==0 && Environment.TickCount64<expires;
    internal OutputPlan Take()
    {
        if(!Valid||Interlocked.Exchange(ref consumed,1)!=0)throw new InvalidOperationException("Approval expired. Review and arm the run again.");
        return plan;
    }
}

internal sealed record OutputResult(int Submitted,int Requested,bool Stopped,string? Fault);

internal sealed class OutputExecution : IDisposable
{
    readonly CancellationTokenSource stop=new();
    readonly Func<InputOptions,IOutputPort> factory;
    long heartbeat;
    int submitted,started;
    volatile bool lostUi;
    internal bool StopRequested=>stop.IsCancellationRequested;
    internal int Submitted=>Volatile.Read(ref submitted);
    internal void Pulse()=>Interlocked.Exchange(ref heartbeat,Environment.TickCount64);
    internal OutputExecution(Func<InputOptions,IOutputPort>? factory=null)=>this.factory=factory??OutputRegistry.Create;
    internal Task<OutputResult> Start(OutputApproval approval)
    {
        var plan=approval.Take();
        if(Interlocked.Exchange(ref started,1)!=0)throw new InvalidOperationException("This output run already started.");
        Pulse();
        return Task.Factory.StartNew(()=>Run(plan),CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
    }
    internal void Stop()
    {
        try{stop.Cancel();}catch(ObjectDisposedException){}
    }
    OutputResult Run(OutputPlan plan)
    {
        string? error=null;
        using var watch=new Timer(_=>{
            if(Environment.TickCount64-Interlocked.Read(ref heartbeat)>2000){lostUi=true;Stop();}
        },null,250,250);
        var token=stop.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            using var link=factory(plan.Target);
            link.Open(plan.Target,token);
            var clock=Stopwatch.StartNew();
            double due=0;int last=0;
            foreach(var frame in plan.Steps)
            {
                // Preserve intervals even when opening, OS scheduling or the driver
                // takes longer. Never flush a backlog of overdue commands in a burst.
                due+=frame.AtMs-last;
                while(clock.Elapsed.TotalMilliseconds<due)
                {
                    var ms=(int)(due-clock.Elapsed.TotalMilliseconds);
                    if(ms>2)token.WaitHandle.WaitOne(ms-1);
                    else Thread.Yield();
                    token.ThrowIfCancellationRequested();
                }
                token.ThrowIfCancellationRequested();
                if(clock.ElapsedMilliseconds>OutputPlan.MaximumMs+2000)throw new TimeoutException("Run exceeded its time budget. No catch-up attempted.");
                due=clock.Elapsed.TotalMilliseconds;
                link.Send(frame.Packet,token);
                Interlocked.Increment(ref submitted);
                last=frame.AtMs;
            }
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception ex){error=ex.GetBaseException().Message;}
        if(lostUi)error="Output stopped because the review window stopped responding. "+error;
        return new(Submitted,plan.Steps.Count,token.IsCancellationRequested,error);
    }
    public void Dispose(){Stop();stop.Dispose();}
}
