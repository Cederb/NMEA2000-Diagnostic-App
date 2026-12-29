using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Nmea.Diagnostics;

// Virtual instrumentation is deliberately independent of the physical scheduler.
// A channel controls a numeric field. Channels sharing a message key are packed together.
internal sealed record BenchChannel(string Name,string Format,int Id,int Bit,int Width,double From,double? To=null,
    string Unit="",double Scale=1,double Offset=0,bool Signed=false,bool BigEndian=false,int PeriodMs=100,
    int Length=8,string Wave="ramp",int CycleMs=0,int Source=201,int Priority=2,int Destination=255,double Tolerance=1)
{
    internal (string Format,int Id,int Source,int Destination) Key=>(Format,Id,Source,Destination);
    internal int Index(int bit)=>BigEndian?((Bit+Width-1-bit)^7):Bit+bit;
    internal double Value(int ms,int duration)
    {
        if(To==null)return From;
        int span=CycleMs==0?duration:CycleMs;
        double fraction=Math.Min(1d,(ms%span)/(double)Math.Max(1,span-PeriodMs));
        if(Wave=="sine")fraction=(1-Math.Cos(fraction*Math.Tau))/2;
        if(Wave=="step")fraction=fraction<.5?0:1;
        if(Wave=="bearing")return (From+Math.IEEERemainder(To.Value-From,360)*fraction+360)%360;
        return From+(To.Value-From)*fraction;
    }
    internal long Encode(double value)
    {
        double raw=Math.Round((value-Offset)/Scale);
        long bound=1L<<(Signed?Width-1:Width);
        if(!double.IsFinite(raw) || raw<(Signed?-bound:0)||raw>=bound)
            throw new ArgumentException($"Value outside the selected field in {Name}.");
        return (long)raw;
    }
    internal void Write(byte[] data,long raw)
    {
        for(int i=0;i<Width;i++)
        {
            int idx=Index(i),mask=1<<(idx%8);
            data[idx/8]=(byte)((data[idx/8]&~mask)|(((raw>>i)&1)!=0?mask:0));
        }
    }
    internal double Read(byte[] data)
    {
        long value=0;
        for(int i=0;i<Width;i++)
        {
            int ix=Bit+i;
            int bit=(data[ix/8]>>(BigEndian?7-ix%8:ix%8))&1;
            if(BigEndian)value=value*2+bit;else value|=(long)bit<<i;
        }
        if(Signed && value>=(1L<<(Width-1)))value-=1L<<Width;
        return value*Scale+Offset;
    }
}

internal static class BenchChannels
{
    internal const double Degrees=.0001*180/Math.PI, Knots=.01*3600/1852;
    internal static readonly string[] Presets=["Autopilot inputs","Heading & position","Apparent wind","Depth & water speed",
        "Battery voltage","Tank level","J1939 engine speed","Custom CAN"];
    internal static BenchChannel[] Preset(int index)
    {
        BenchChannel[] nav=[
            new("Heading","n2k",127250,8,16,350,25,"°",Degrees,Wave:"bearing"),
            new("Heading reference","n2k",127250,56,2,0),
            new("Course","n2k",129026,16,16,350,25,"°",Degrees,PeriodMs:250,Wave:"bearing"),
            new("Course reference","n2k",129026,8,2,0,PeriodMs:250),
            new("Speed over ground","n2k",129026,32,16,5,8,"kn",Knots,PeriodMs:250),
            new("Latitude","n2k",129025,0,32,57,57.0008,"°",1e-7,Signed:true),
            new("Longitude","n2k",129025,32,32,11,11.0002,"°",1e-7,Signed:true)];
        BenchChannel[] wind=[
            new("Wind angle","n2k",130306,24,16,40,65,"°",Degrees,Wave:"sine",CycleMs:8000,Source:202),
            new("Wind speed","n2k",130306,8,16,8,18,"kn",Knots,Wave:"sine",CycleMs:6000,Source:202),
            new("Wind reference","n2k",130306,40,3,2,Source:202)];
        return index switch{
            0=>[..nav,..wind],1=>nav,2=>wind,
            3=>[new("Depth","n2k",128267,8,32,15,2,"m",.01,PeriodMs:1000,Priority:3),
                new("Water speed","n2k",128259,8,16,4,8,"kn",Knots,PeriodMs:1000)],
            4=>[new("Battery instance","n2k",127508,0,8,0,PeriodMs:1000,Priority:6),
                new("Voltage","n2k",127508,8,16,12.4,14.4,"V",.01,Signed:true,PeriodMs:1000,Priority:6)],
            5=>[new("Fuel tank","n2k",127505,0,8,0,PeriodMs:1000,Priority:6),
                new("Level","n2k",127505,8,16,90,10,"%",.004,PeriodMs:1000,Priority:6),
                new("Capacity","n2k",127505,24,32,200,null,"L",.1,PeriodMs:1000,Priority:6)],
            6=>[new("Engine speed","j1939",61444,24,16,800,2300,"rpm",.125,Priority:3)],
            _=>[new("Channel 1","can11",256,0,16,0,100,"%",.01)]};
    }

    internal static void Validate(BenchSpec spec)
    {
        var channels=spec.Channels!;
        if(channels.Length>32 || channels.Select(c=>c.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=channels.Length)
            throw new ArgumentException("Use up to 32 uniquely named signals.");
        long total=0;
        foreach(var group in channels.GroupBy(c=>c.Key))
        {
            var first=group.First();
            var bits=new HashSet<int>();
            foreach(var c in group)
            {
                if(string.IsNullOrWhiteSpace(c.Name)||c.Name.Length>48||c.Name.Any(char.IsControl)||
                    c.Unit.Length>16||c.Unit.Any(char.IsControl)||c.Wave is not ("ramp" or "step" or "sine" or "bearing" or "recorded")||
                    c.Format is not ("n2k" or "j1939" or "can11" or "can29"))
                    throw new ArgumentException("Check the signal label, unit, protocol and waveform.");
                if(!double.IsFinite(c.Tolerance)||c.Tolerance<0||c.Tolerance>1e12||
                    c.Length<1 || c.Length>(c.Format=="n2k"?223:8) || c.Bit<0 || c.Width is <1 or >32 ||
                    c.Bit>c.Length*8-c.Width || c.PeriodMs is <20 or >60000 ||
                    c.CycleMs!=0 && (c.CycleMs<c.PeriodMs*2||c.CycleMs>180000) ||
                    c.Id<0 || c.Id>(c.Format switch{"can11"=>2047,"can29"=>536870911,_=>262143}) ||
                    c.Source is <0 or >253 || c.Destination is <0 or >255 || c.Priority is <0 or >7 ||
                    !double.IsFinite(c.Scale)||Math.Abs(c.Scale) is <1e-16 or >1e12 || !double.IsFinite(c.Offset) || Math.Abs(c.Offset)>1e12)
                    throw new ArgumentException($"Check the frame, scale and timing of {c.Name}.");
                if(c.Format is "n2k" or "j1939")
                {
                    bool pdu1=(c.Id>>8&255)<240;
                    if(pdu1&&(c.Id&255)!=0||!pdu1&&c.Destination!=255)
                        throw new ArgumentException("PGN destination does not match PDU format.");
                    if(c.Format=="n2k" && c.Source is 82 or 200)
                        throw new ArgumentException("Source 82 and 200 belong to the virtual peers.");
                }
                else if(c.Source!=201 || c.Destination!=255 || c.Priority!=2)
                    throw new ArgumentException("Use the complete frame ID for raw CAN. Leave SA, DA and priority at defaults.");
                if(c.PeriodMs!=first.PeriodMs || c.Length!=first.Length || c.Priority!=first.Priority)
                    throw new ArgumentException("Signals sharing a message must have equal periods, priority and length.");
                for(int bit=0;bit<c.Width;bit++)if(!bits.Add(c.Index(bit)))
                    throw new ArgumentException($"Overlapping signal at {c.Name}.");
                if(c.Wave=="recorded" && c.To!=null)throw new ArgumentException("Leave To blank when following a recording.");
                if(c.Wave!="recorded")c.Encode(c.From);
                if(c.To!=null)c.Encode(c.To.Value);
                if(c.Wave=="bearing")
                {
                    if(c.From is <0 or >=360 || c.To is <0 or >=360)throw new ArgumentException("Bearings use 0 to less than 360 degrees.");
                    c.Encode(0);c.Encode(359.999);
                }
            }
            int frames=first.Length<=8?1:1+(first.Length-6+6)/7;
            total+=(spec.Steps.Sum(s=>s.Seconds)*1000L+first.PeriodMs-1)/first.PeriodMs*frames;
        }
        if(total>32000)throw new ArgumentException("Limit custom channels to 32,000 virtual frames. Reduce duration or frequency.");
    }

    // Resolve recording selections once, before preview. Never combine fragments from
    // different network lanes. An ambiguous selection requires a narrower recording.
    internal static Dictionary<string,BenchSample[]> Extract(BenchSpec spec,BenchRecording? file,CancellationToken cancel)
    {
        Dictionary<string,BenchSample[]> selected=[];
        if(spec.Channels==null)return selected;
        int duration=spec.Steps.Sum(x=>x.Seconds)*1000,frames=0;
        foreach(var group in spec.Channels.GroupBy(c=>c.Key).Where(g=>g.Any(c=>c.Wave=="recorded")))
        {
            if(file?.Tape is not {Length:>0} trace)throw new ArgumentException("Open a recording for the recorded waveform.");
            var c=group.First();
            string? network=null;
            List<BenchSample> samples=[];
            var assembler=new MessageAssembler(TimeSpan.TicksPerSecond/4,(_,_)=>throw new ArgumentException("Incomplete recorded fast packet."));
            var context=new AdapterContext("RECORDING");
            foreach(var p in trace)
            {
                cancel.ThrowIfCancellationRequested();
                int ms=(int)Math.Min(int.MaxValue,(p.Utc-trace[0].Utc).TotalMilliseconds)-spec.Start*1000;
                if(ms<0 || ms>=duration)continue;
                if(p.Gap!=null){if(network==p.Network)assembler.Discard("Gap");continue;}
                if(p.Flags!=CanFrameFlags.None || p.CanId is not uint id || p.RemoteDlc!=null || p.Extended!=(c.Format!="can11"))continue;
                if(c.Format is "n2k" or "j1939")
                {
                    if(p.Protocol!=(c.Format=="n2k"?"nmea2000":"j1939"))continue;
                    var h=Header.Decode(id,true)!;
                    if(h.Pgn!=c.Id||h.Source!=c.Source||(h.Destination??255)!=c.Destination)continue;
                }
                else if(c.Id!=id)continue;
                if(network!=null&&network!=p.Network)throw new ArgumentException("Matching identifiers on several networks. Open one network.");
                network=p.Network;
                byte[] bytes=p.Data;
                long[] evidence=[p.Sequence];
                if(c.Length>8)
                {
                    assembler.Expire(p.Utc.Ticks);
                    var msg=assembler.Fast(new Frame(Guid.Empty,p.Sequence,p.Utc,p.Utc.Ticks,context,id,true,false,bytes.Length,bytes),0);
                    if(msg==null)continue;
                    bytes=msg.Data.ToArray();evidence=msg.Sequences.ToArray();
                }
                if(bytes.Length!=c.Length)throw new ArgumentException("Recorded and configured payload lengths differ.");
                if((frames+=evidence.Length)>32000)throw new ArgumentException("Choose a shorter recording interval.");
                samples.Add(new(ms,c.Id,bytes,evidence));
            }
            assembler.Discard("End of recording");
            if(samples.Count==0)throw new ArgumentException($"No matching reports for {c.Name}. Check source, frame type, ID and interval.");
            selected.Add(c.Name,samples.ToArray());
        }
        return selected;
    }

    internal static string Network(BenchChannel c)=>c.Format switch{"n2k"=>BenchTrace.Bus,"j1939"=>"Virtual J1939",
        "can11"=>"Virtual CAN 11","can29"=>"Virtual CAN 29",_=>throw new ArgumentException()};
    internal static void Render(BenchPlan plan,List<MarinePacket> tape,List<BenchCheck> checks,CancellationToken cancel)
    {
        if(plan.Spec.Channels is not {Length:>0} channels)return;
        long seq=tape.Count(p=>p.Network==BenchTrace.Bus);
        int[] boundaries=new int[plan.Spec.Steps.Length+1];
        for(int i=1;i<boundaries.Length;i++)boundaries[i]=boundaries[i-1]+plan.Spec.Steps[i-1].Seconds*1000;
        foreach(var group in channels.GroupBy(c=>c.Key))
        {
            var fields=group.ToArray();
            var c=fields[0];
            bool n2k=c.Format=="n2k",plain=c.Format is "can11" or "can29",extended=c.Format!="can11";
            string network=Network(c),protocol=n2k?"nmea2000":plain?"raw":"j1939";
            var settings=n2k?null:new CanSettings(new(250,extended),protocol);
            uint id=plain?(uint)c.Id:(uint)(c.Priority<<26|c.Id<<8|c.Source|((c.Id>>8&255)<240?c.Destination<<8:0));
            int series=0;
            plan.Recorded.TryGetValue(c.Name,out var recorded);
            IEnumerable<(int Ms,byte[] Data)> Data(int start,int end)
            {
                if(recorded!=null)
                {
                    foreach(var sample in recorded)
                        if(sample.Ms>=start&&sample.Ms<end)yield return (sample.Ms,[..sample.Bytes]);
                }
                else for(int t=(start+c.PeriodMs-1)/c.PeriodMs*c.PeriodMs;t<end;t+=c.PeriodMs)
                {
                    var bytes=Enumerable.Repeat((byte)255,c.Length).ToArray();
                    // Signed missing deviation / variation and depth offset use positive maximum.
                    if(n2k&&c.Length==8&&c.Id==127250)bytes[4]=bytes[6]=0x7f;
                    if(n2k&&c.Length==8&&c.Id==128267)bytes[6]=0x7f;
                    if(n2k&&c.Length==8&&c.Id==127508)bytes[4]=0x7f;
                    yield return (t,bytes);
                }
            }
            for(int step=0;step<plan.Spec.Steps.Length;step++)
            {
                int begin=boundaries[step],end=boundaries[step+1];
                var s=plan.Spec.Steps[step];
                int sampled=0,last=-1;long? evidence=null;
                double[] worst=new double[fields.Length],requested=new double[fields.Length],actual=new double[fields.Length];
                if(!s.Gap)foreach(var (ms,bytes) in Data(begin,end))
                {
                    cancel.ThrowIfCancellationRequested();
                    foreach(var f in fields)
                    {
                        if(f.Wave=="recorded" && !s.Unavailable)continue;
                        double value=f.Value(ms,plan.DurationMs);
                        f.Write(bytes,s.Unavailable?(1L<<(f.Signed?f.Width-1:f.Width))-1:f.Encode(value));
                    }
                    var parts=BenchNode.Split(bytes,series++&7,c.Length>8);
                    foreach(var part in parts)
                        tape.Add(new(network,protocol,++seq,BenchTrace.Epoch.AddMilliseconds(500+ms),part)
                            {CanId=id,Extended=extended,Can=settings});
                    if(s.Unavailable||ms-begin<plan.Spec.SettleMs)continue;
                    sampled++;last=ms;evidence=seq;
                    for(int i=0;i<fields.Length;i++)
                    {
                        var f=fields[i];
                        actual[i]=f.Read(bytes);
                        requested[i]=f.Wave=="recorded"?actual[i]:f.Value(ms,plan.DurationMs);
                        worst[i]=Math.Max(worst[i],Math.Abs(actual[i]-requested[i]));
                    }
                }
                for(int i=0;i<fields.Length;i++)
                {
                    var f=fields[i];bool present=sampled>0&&end-last<=c.PeriodMs;
                    bool panel=plan.Spec.Target=="panel";
                    bool valid=worst[i]<=Math.Abs(f.Scale)*.50001+1e-10;
                    checks.Add(new(step+1,plain?0:f.Source,end+500,f.Name,present?requested[i]:null,
                        !panel&&present?actual[i]:null,f.Unit,!present?"Inconclusive":panel?"Awaiting visual check":valid?"Pass":"Fail",
                        panel?"Panel":"Virtual field check",evidence,null,sampled,present&&!panel?worst[i]:null,
                        Network:network));
                }
            }
        }
    }
}
