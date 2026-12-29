using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace Nmea.Diagnostics;

public sealed record MarineWire(MarinePacket Packet,string Kind,string Detail,bool Rejected);
public sealed record FeedStatus(string Network,string Protocol,long Count,long Rejected,DateTime Last,string Status);
public sealed record NetworkIssue(string Network,Finding Finding);

public sealed class MarineRun
{
    sealed class Lane(MarinePacket first,EngineDatabase? engineDb)
    {
        readonly Guid session=Guid.NewGuid();
        readonly VirtualClock clock=new(first.Utc);
        readonly Dictionary<string,MarineValue> latest=[];
        IMarineDecoder? decoder;
        IAnalysisSession? can;
        public long Count,Rejected,Sequence;
        public DateTime Last;
        public string Status="Waiting";
        public string Protocol=>first.Protocol;
        public string Profile=>Protocol=="ydraw"?"nmea2000":Protocol;
        public AnalysisSnapshot? Snapshot,FrozenSnapshot;
        public MarineValue[] Frozen=[];
        public void Gap()
        {
            can=null;decoder=null;Snapshot=null;latest.Clear();
        }
        public string Describe()=>Status;
        long Time(DateTime utc)=>Math.Max(0,(utc-first.Utc).Ticks);
        public DecodedPacket Accept(MarinePacket p)
        {
            if(p.Protocol!=Protocol || p.Can!=first.Can || p.Register!=first.Register)
                throw new InvalidDataException("Input configuration changed on "+p.Network);
            if(p.Sequence<=Sequence || p.Utc<Last) throw new InvalidDataException("Input order changed on "+p.Network);
            Last=p.Utc;Sequence=p.Sequence;
            if(p.Gap==MarinePacket.OperatorStop)
            {
                // Keep the last reading available for inspection only. The decoder,
                // histories and energy integrators still stop at the boundary.
                Frozen=Read(p.Utc).Select(v=>v with {Stale=true}).ToArray();
                FrozenSnapshot=Snapshot;
                return new("Boundary",MarinePacket.OperatorStop,[]);
            }
            Frozen=[];FrozenSnapshot=null;
            if(p.Gap!=null) return DecodedPacket.Reject(p.Gap);
            Count++;
            if(Protocol is "nmea0183" or "vedirect" or "modbus" || SerialProfiles.Known(Protocol))
            {
                decoder??=Protocol switch {"nmea0183"=>new SentenceDecoder(),"vedirect"=>new VeDirectDecoder(),"modbus"=>new ModbusMeter(),_=>SerialProfiles.Create(Protocol)};
                var result=decoder.Decode(p);
                foreach(var v in result.Signals)
                {
                    if(latest.Count>=4096 && !latest.ContainsKey(v.Id)) latest.Remove(latest.Keys.First());
                    latest[v.Id]=v;
                }
                return result;
            }
            if(Protocol=="ydraw")
            {
                if(!YachtRaw.TryParse(p.Data,out _,out uint id,out var data))
                    return DecodedPacket.Reject("Expected Yacht Devices RAW receive data (R). Check server format and direction.");
                p=p with {CanId=id,Data=data};
            }
            clock.Ticks=Time(p.Utc);
            var context=new AdapterContext("MULTI") {Can=p.Can};
            if(Profile!="nmea2000")
            {
                var profile=CanProfiles.Find(Profile);
                var config=p.Can??new CanSettings(profile.Defaults,Profile);
                if(profile.Key!=Profile || config.Profile!=Profile || profile.RequiresAddress && config.Address==null)
                    throw new InvalidDataException("Unknown or incomplete CAN profile");
                context=context with {Can=config};
                can??=profile==CanProfiles.Marine ? new J1939Analysis(clock,engineDb) : profile.Create(clock,config);
            }
            else can??=new NetworkAnalysis(clock);
            if(p.CanId is not uint canId) throw new InvalidDataException("CAN identifier missing");
            var frame=new Frame(session,p.Sequence,p.Utc,clock.Ticks,context,canId,p.Extended,p.RemoteDlc.HasValue,
                p.RemoteDlc??CanFd.Code(p.Data.Length),p.Data,p.Flags);
            can.Accept(frame);
            var h=frame.Header??(p.Extended && Profile=="j1939"?Header.Decode(canId,true):null);
            string description=h==null?$"CAN 0x{canId:X}":$"PGN {h.Pgn} · SA {h.Source} · 0x{canId:X8}";
            if(frame.IsFd)description+=$" · {frame.Flags} · {frame.Data.Length} bytes";
            if(h!=null && Profile=="nmea2000") description+=" · "+PgnCatalog.Name(h.Pgn);
            return new("CAN",description,[]);
        }
        public IEnumerable<MarineValue> Read(DateTime utc)
        {
            if(can==null) return latest.Values;
            clock.Ticks=Time(utc);
            can.Tick(clock.Ticks);
            Snapshot=can.SnapshotAt(clock.Ticks);
            return MarineMeasurements.Project(Snapshot,Profile);
        }
        public MarineValue[] Fresh(MarinePacket packet,DecodedPacket result)
        {
            if(packet.Gap!=null||result.Rejected)return [];
            var fresh=can==null?result.Signals:can is NetworkAnalysis nmea?
                nmea.Fresh(packet.Sequence):Read(packet.Utc);
            return fresh.Where(value=>value.Sequence==packet.Sequence)
                .Select(value=>MarineInput.Scope(packet.Network,value)).ToArray();
        }
    }

    readonly Dictionary<string,Lane> lanes=[];
    readonly Queue<MarineWire> wire=[];
    readonly EngineDatabase? engineDb;
    public MarineRun(EngineDatabase? engineDb=null)=>this.engineDb=engineDb;
    public MarineRun ForReplay()
    {
        var next=new MarineRun(engineDb){CapacityAh=CapacityAh,ChargeSign=ChargeSign};
        next.Diagnostics.Rules=Diagnostics.Rules;
        foreach(var link in Diagnostics.Links)next.Diagnostics.Link(link);
        return next;
    }
    public MarineDiagnostics Diagnostics {get;}=new();
    public EnergyLedger Energy {get;}=new();
    public CircuitMonitor Switches {get;}=new();
    public EnergyFlow[] Flows {get;private set;}=[];
    public MarineValue[] Signals {get;private set;}=[];
    public FeedStatus[] Inputs {get;private set;}=[];
    public NetworkIssue[] Findings {get;private set;}=[];
    public DateTime Now {get;private set;}
    public DateTime Start {get;private set;}
    public double? CapacityAh {get;set;}
    public int ChargeSign {get;set;}
    public IEnumerable<MarineWire> Traffic=>wire.Reverse();
    public AnalysisSnapshot? SnapshotFor(string network)=>lanes.TryGetValue(network,out var lane)?lane.Snapshot??lane.FrozenSnapshot:null;
    public void Clear(bool keepLinks=false)
    {
        lanes.Clear();wire.Clear();Diagnostics.Reset(keepLinks);Switches.Clear();Energy.Clear();
        Now=Start=default;Signals=[];Inputs=[];Findings=[];Flows=[];
    }
    public void Accept(MarinePacket packet)=>AcceptPacket(packet);
    public MarineWire AcceptPacket(MarinePacket packet)=>AcceptCore(packet,false,out _);
    // Use on a separate ordered decoder, without publishing dashboard snapshots.
    public MarineWire AcceptFresh(MarinePacket packet,out MarineValue[] readings)=>AcceptCore(packet,true,out readings);
    MarineWire AcceptCore(MarinePacket packet,bool fresh,out MarineValue[] readings)
    {
        MarineTape.Validate(packet);
        if(Start==default) Start=packet.Utc;
        if(!lanes.TryGetValue(packet.Network,out var lane))
        {
            if(lanes.Count>=16) throw new InvalidDataException("16 input limit reached");
            lanes.Add(packet.Network,lane=new(packet,engineDb));
        }
        var result=lane.Accept(packet);
        readings=fresh?lane.Fresh(packet,result):[];
        if(packet.Gap!=null)
        {
            lane.Gap();
            Diagnostics.Interrupt(packet.Network,packet.Utc);
            Switches.Interrupt(packet.Network);
            Energy.Break(packet.Network);
        }
        if(result.Rejected) lane.Rejected++;
        lane.Status=result.Summary;
        if(packet.Protocol=="ydraw")
            packet=packet with {CanId=YachtRaw.TryParse(packet.Data,out _,out uint canId,out _)?canId:null};
        var item=new MarineWire(packet,result.Kind,result.Summary,result.Rejected);
        wire.Enqueue(item);
        if(wire.Count>4096) wire.Dequeue();
        return item;
    }

    public void Publish(DateTime utc)
    {
        if(Now!=default && utc<Now) throw new InvalidOperationException("Reset the run before rewinding.");
        var readings=new List<MarineValue>();
        var status=new List<FeedStatus>();
        var issues=new List<NetworkIssue>();
        foreach(var (name,lane) in lanes)
        {
            foreach(var value in lane.Read(utc))
            {
                double age=value.Utc==default?value.AgeSeconds:Math.Max(0,(utc-value.Utc).TotalSeconds);
                readings.Add(MarineInput.Scope(name,value with {AgeSeconds=age,Stale=value.Stale||age>=Diagnostics.Rules.StaleSeconds}));
            }
            if(lane.Snapshot is {} snap)
                issues.AddRange(snap.Findings.Select(f=>new NetworkIssue(name,f)));
            status.Add(new(name,lane.Protocol,lane.Count,lane.Rejected,lane.Last,lane.Describe()));
        }
        Set(utc,readings.ToArray(),status.ToArray(),issues.ToArray());
        if(lanes.Values.Any(l=>l.Frozen.Length!=0))
        {
            foreach(var (name,lane) in lanes)
                foreach(var v in lane.Frozen)
                    readings.Add(MarineInput.Scope(name,v with {AgeSeconds=Math.Max(0,(utc-v.Utc).TotalSeconds)}));
            Signals=readings.ToArray();
        }
    }

    public void Follow(DateTime utc,string profile,AnalysisSnapshot data,IReadOnlyList<MarineValue>? readings=null)
    {
        if(Start==default) Start=data.FirstFrameUtc??utc;
        if(utc<Now) Clear(true);
        var signals=(readings??MarineMeasurements.Project(data,profile)).Select(v=>MarineInput.Scope("Current",
            v.AgeSeconds>=Diagnostics.Rules.StaleSeconds?v with {Stale=true}:v)).ToArray();
        Set(utc,signals,[new("Current",profile,data.TotalFrames,data.Can?.Rejected??data.FailedTransfers,
            data.RawFrames.FirstOrDefault()?.Utc??utc,"Following diagnostic workspace")],
            data.Findings.Select(f=>new NetworkIssue("Current",f)).ToArray());
        wire.Clear();
        foreach(var f in data.RawFrames.OrderBy(f=>f.Sequence).TakeLast(4096))
            wire.Enqueue(new(new("Current",profile,f.Sequence,f.Utc,f.Data.ToArray()){CanId=f.CanId,Extended=f.Extended},
                "CAN",$"0x{f.CanId:X}"+(f.Header==null?"":$" · PGN {f.Header.Pgn} · SA {f.Header.Source}"),false));
    }
    void Set(DateTime utc,MarineValue[] readings,FeedStatus[] status,NetworkIssue[] issues)
    {
        Now=utc;Signals=readings;Inputs=status;Findings=issues;
        Diagnostics.Update(utc,Signals);Switches.Observe(Signals);Flows=Energy.Update(Signals,CapacityAh,ChargeSign);
    }
}

public static class MarineTape
{
    public const int Limit=500000;
    public static void Validate(MarinePacket p)
    {
        if(p==null || string.IsNullOrWhiteSpace(p.Network) || p.Network.Length>64 || p.Network.Any(c=>c=='|'||char.IsControl(c)) ||
            p.Protocol==null || p.Data==null || p.Data.Length>4096 || p.Sequence<1 || p.Utc.Kind!=DateTimeKind.Utc ||
            p.ArrivalUtc is {Kind:not DateTimeKind.Utc} || p.ClockNote?.Length>100 ||
            p.ModbusLatencyMs is double delay && (delay<0 || !double.IsFinite(delay)) ||
            p.Utc==default || p.Gap?.Length>1024 || p.Register?.Metric==null && p.Register!=null)
            throw new InvalidDataException("Invalid input identity, time or packet.");
        bool native=p.Protocol=="nmea2000" || CanProfiles.All.Any(c=>c.Key==p.Protocol);
        if(!native && !SerialProfiles.Known(p.Protocol) && p.Protocol is not ("nmea0183" or "vedirect" or "modbus" or "ydraw"))
            throw new InvalidDataException("Unsupported input "+p.Protocol);
        if(p.Can!=null)
        {
            p.Can.Validate();
            if(p.Protocol=="nmea2000" || p.Can.Profile!=p.Protocol) throw new InvalidDataException("Mismatched CAN configuration");
        }
        bool fd=p.Flags!=CanFrameFlags.None;
        if(fd && (!CanFd.Valid(p.Can,p.Flags) || p.RemoteDlc!=null || CanFd.Code(p.Data.Length)<0 || p.Gap!=null))
            throw new InvalidDataException("Invalid CAN FD packet.");
        if(p.Gap==null && native && (p.CanId==null || p.CanId>(p.Extended?0x1fffffff:0x7ff) || !fd && p.Data.Length>8 ||
                p.RemoteDlc is <0 or >8 || p.RemoteDlc!=null && p.Data.Length!=0))
            throw new InvalidDataException("Invalid CAN packet");
    }

    public static MarinePacket[] Read(string path,string name,CancellationToken cancel=default)
    {
        if(new FileInfo(path).Length>256L*1024*1024) throw new InvalidDataException("Use recordings of up to 256 MiB or export a shorter range.");
        var result=new List<MarinePacket>();
        void Add(MarinePacket p)
        {
            cancel.ThrowIfCancellationRequested();
            Validate(p);
            if(result.Count>=Limit) throw new InvalidDataException("Use recordings of up to 500,000 packets.");
            result.Add(p);
        }
        long seq=0;
        var suffix=Path.GetExtension(path).ToLowerInvariant();
        if(suffix==".csv")
        {
            var info=TrafficLog.Inspect(path,cancel);
            var profile=info.RecordedCan?.Profile??"nmea2000";
            foreach(var r in TrafficLog.Read(path,Guid.Empty,cancel))
            {
                if(r.Frame is {} f)
                    Add(new(name,profile,++seq,f.Utc,f.Data.ToArray()) {CanId=f.CanId,Extended=f.Extended,Can=f.Context.Can,Flags=f.Flags,RemoteDlc=f.Remote?f.Dlc:null});
                else if(r.Warning!=null)
                    Add(new(name,profile,++seq,info.StartUtc.AddTicks(r.Ticks),[]){Gap=r.Warning,Can=info.RecordedCan});
            }
        }
        else
        {
            foreach(var line in File.ReadLines(path))
            {
                if(line.Length>16384) throw new InvalidDataException("Oversized capture row");
                if(string.IsNullOrWhiteSpace(line)) continue;
                if(suffix is ".nmea" or ".txt" or ".log")
                {
                    long next=++seq;
                    Add(new(name,"nmea0183",next,DateTime.UnixEpoch.AddMilliseconds(100*(next-1)),Encoding.ASCII.GetBytes(line)));
                }
                else Add(JsonSerializer.Deserialize<MarinePacket>(line)??throw new InvalidDataException("Empty packet"));
            }
        }
        if(result.Count==0) throw new InvalidDataException("No packets");
        return result.ToArray();
    }

    public static MarinePacket[] Merge(IEnumerable<MarinePacket[]> inputs,bool alignStart)
    {
        var all=new List<MarinePacket[]>();
        int available=Limit;
        foreach(var input in inputs)
        {
            if(input.Length==0)continue;
            if(input.Length>available || all.Count==16)throw new InvalidDataException("Select up to 16 inputs and 500,000 packets in total.");
            available-=input.Length;
            all.Add(input);
        }
        if(all.Count==0) throw new InvalidDataException("Empty recording");
        DateTime first=all.Min(t=>t.Min(p=>p.Utc));
        var names=new HashSet<string>();
        var result=new List<MarinePacket>();
        foreach(var tape in all)
        {
            var offset=alignStart?first-tape.Min(p=>p.Utc):TimeSpan.Zero;
            foreach(var g in tape.GroupBy(p=>p.Network))
            {
                if(!names.Add(g.Key) || names.Count>16) throw new InvalidDataException("Select distinct input names, up to 16.");
                long seq=0;DateTime last=default;
                foreach(var p in g)
                {
                    Validate(p);
                    if(p.Utc<last || p.Sequence<=seq || p.Protocol!=g.First().Protocol || p.Can!=g.First().Can || p.Register!=g.First().Register)
                        throw new InvalidDataException("Out-of-order or inconsistent input "+g.Key);
                    last=p.Utc;seq=p.Sequence;
                    result.Add(p with {Utc=p.Utc+offset});
                }
            }
        }
        return result.OrderBy(p=>p.Utc).ToArray();
    }
}

public sealed class FleetReplay
{
    readonly Func<IEnumerable<MarinePacket>> source;
    IEnumerator<MarinePacket>? cursor;
    DateTime previous;
    public long Position {get;private set;}
    public int Consumed=>(int)Math.Min(int.MaxValue,Position);
    public long Count {get;}
    public DateTime Start {get;}
    public DateTime End {get;}
    public bool AtEnd=>Position==Count;
    internal IEnumerable<MarinePacket> Rows()=>source();
    public FleetReplay Fork()=>new(source,Start,End,Count);
    internal BenchRecording EngineTracks(CancellationToken token=default)
    {
        if(Count>MarineTape.Limit)throw new InvalidDataException("Choose a shorter recording for the virtual bench (500,000 rows maximum).");
        return BenchRecording.Read(Rows(),token);
    }
    public FleetReplay(MarinePacket[] sorted)
    {
        if(sorted.Length==0)throw new ArgumentException("Empty run");
        source=()=>sorted;Start=sorted[0].Utc;End=sorted[^1].Utc;Count=sorted.Length;
    }
    FleetReplay(Func<IEnumerable<MarinePacket>> source,DateTime start,DateTime end,long count)
    {
        this.source=source;Start=start;End=end;Count=count;
    }
    public static FleetReplay Open(string[] paths,bool alignStart,CancellationToken cancel=default,bool anonymizeNames=false)
    {
        if(paths.Length is <1 or >16)throw new InvalidDataException("Choose between one and 16 recording files.");
        var networks=new HashSet<string>();
        var sources=new List<FleetReplay>();
        int available=MarineTape.Limit;
        foreach(var file in paths)
        {
            cancel.ThrowIfCancellationRequested();
            IEnumerable<string> names;
            if(MarineArchive.Indexed(file))
            {
                var index=new MarinePageIndex(file,cancel);
                sources.Add(new(index.Rows,index.Start,index.End,index.Count));
                names=index.Networks;
            }
            else
            {
                string name=anonymizeNames?"Input "+(sources.Count+1):Path.GetFileNameWithoutExtension(file);
                var tape=MarineTape.Read(file,name,cancel);
                available-=tape.Length;
                if(available<0)throw new InvalidDataException("Choose at most 500,000 legacy rows in total.");
                sources.Add(new(MarineTape.Merge([tape],false)));
                names=tape.Select(p=>p.Network).Distinct();
            }
            foreach(string name in names)
                if(!networks.Add(name) || networks.Count>16)throw new InvalidDataException("Select distinct input names, up to 16.");
        }
        if(sources.Count==1)return sources[0];
        var first=sources.Min(s=>s.Start);
        TimeSpan Offset(FleetReplay s)=>alignStart?first-s.Start:TimeSpan.Zero;
        IEnumerable<MarinePacket> Aligned(FleetReplay s)
        {
            var offset=Offset(s);
            return offset==TimeSpan.Zero?s.Rows():s.Rows().Select(p=>p with {Utc=p.Utc+offset});
        }
        return new(()=>MarinePageIndex.Merge(sources.Select(Aligned)),first,sources.Max(s=>s.End+Offset(s)),sources.Sum(s=>s.Count));
    }

    public void Advance(MarineRun run,DateTime target,bool reset=false,CancellationToken token=default)
    {
        target=target<Start?Start:target>End?End:target;
        if(reset || target<run.Now)
        {
            cursor?.Dispose();cursor=null;Position=0;previous=default;run.Clear(true);
        }
        if(cursor==null && !AtEnd)
        {
            token.ThrowIfCancellationRequested();
            cursor=Rows().GetEnumerator();
            if(!cursor.MoveNext())throw new InvalidDataException("Empty recording");
        }
        DateTime checkpoint=run.Now==default?Start:run.Now;
        while(!AtEnd && cursor!.Current.Utc<=target)
        {
            token.ThrowIfCancellationRequested();
            var stamp=cursor.Current.Utc;
            if((stamp-checkpoint).TotalMilliseconds>=250)
            {
                if(Position>0)run.Publish(previous>checkpoint?previous:checkpoint);
                if((stamp-checkpoint).TotalSeconds>run.Diagnostics.Rules.StaleSeconds)
                    run.Publish(stamp.AddTicks(-1));
                checkpoint=stamp;
            }
            run.Accept(cursor.Current);
            Position++;previous=stamp;
            if(!cursor.MoveNext())
            {
                cursor.Dispose();cursor=null;
                if(!AtEnd)throw new InvalidDataException("Recording ended unexpectedly.");
            }
        }
        run.Publish(target);
    }
}
