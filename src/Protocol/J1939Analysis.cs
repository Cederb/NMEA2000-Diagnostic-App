using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Nmea.Diagnostics;

// One instance per bus. Source address is scoped to the current NAME binding.
// Nothing in this session sends a request, a claim or a transport acknowledgement.
public sealed class J1939Analysis : IAnalysisSession
{
    sealed class Ecu(int address)
    {
        public readonly int Address=address;
        public readonly string Device=$"SA 0x{address:X2}";
        public ulong? Name;
        public string? Make, Model, Serial, Unit, Software;
        public readonly Dictionary<int,(EngineGroup Group,long Time)> Groups=[];
        public readonly Dictionary<(int Pgn,int Offset,uint? Case),CanReading> Values=[];
        public (EngineDiagnostics? Report,long Time) Active, Previous;
    }

    readonly Dictionary<int,Ecu> sources=[];
    readonly Queue<Frame> raw=[];
    readonly MessageAssembler assembler;
    readonly IClock clock;
    long total,decoded,failed,gaps,now,lastGap=-1;
    string? issue;

    readonly EngineDatabase database;
    readonly Dictionary<int,string> assignments;
    readonly HashSet<int> retired=[];

    public J1939Analysis(IClock clock,EngineDatabase? database=null,IReadOnlyDictionary<int,string>? bindings=null)
    {
        if(clock.Frequency<=0) throw new ArgumentOutOfRangeException(nameof(clock));
        this.clock=clock;
        this.database=database??EngineDatabase.Default;
        assignments=bindings==null?[]:new(bindings);
        assembler=new(clock.Frequency,Reject);
    }

    void Reject(Frame f,string reason)
    {
        failed++;
        issue=$"#{f.Sequence} · {reason}";
    }

    void Retire(int address)
    {
        assembler.Discard("J1939 source binding changed.",address);
        sources.Remove(address);
        retired.Add(address);
    }

    public void Accept(Frame frame)
    {
        total++;
        if(raw.Count==500) raw.Dequeue();
        raw.Enqueue(frame);
        Tick(frame.Ticks);
        if(!frame.Extended || frame.Remote) return;
        var h=Header.Decode(frame.CanId,true)!;
        if(h.Source==255 || h.Source==254 && h.Pgn!=60928) return;
        var bytes=frame.Data.AsSpan();
        ulong? name=null;
        if(h.Pgn==60928)
        {
            if(bytes.Length!=8 || h.Destination!=255) { Reject(frame,"Invalid address claim."); return; }
            name=BinaryPrimitives.ReadUInt64LittleEndian(bytes);
            if(name==ulong.MaxValue) { Reject(frame,"Invalid NAME."); return; }
            var other=sources.Values.FirstOrDefault(e=>e.Name==name && e.Address!=h.Source);
            if(other!=null) Retire(other.Address);
            if(h.Source==254) return; // Cannot claim an address.
            if(sources.TryGetValue(h.Source,out var current) && current.Name.HasValue && current.Name!=name)
                Retire(h.Source);
        }
        string? sequences=null;
        if(h.Pgn is 60160 or 60416)
        {
            var message=assembler.Iso(frame,0,h);
            if(message==null) return;
            h=message.Header;
            bytes=message.Data.AsSpan();
            sequences=string.Join(", ",message.Sequences.Select(n=>"#"+n));
        }
        if(!sources.TryGetValue(h.Source,out var ecu))
            sources.Add(h.Source,ecu=new(h.Source));
        int pgn=h.Pgn;
        string evidence=sequences??$"#{frame.Sequence}";
        if(pgn==65259)
        {
            var fields=Delimit(bytes);
            if(fields==null || fields.Length>4) { Reject(frame,"Malformed component identification."); return; }
            string? Get(int i) => i>=fields.Length || fields[i].Length==0 ? null : fields[i];
            string? make=Get(0),model=Get(1),serial=Get(2);
            if(Changed(ecu.Serial,serial) || Changed(ecu.Make,make) || Changed(ecu.Model,model) ||
                Assigned(ecu) is string prior && make!=null &&
                !string.Equals(prior,J1939Catalog.Identify(make)?.Make??make,StringComparison.OrdinalIgnoreCase))
            {
                Retire(h.Source);
                sources.Add(h.Source,ecu=new(h.Source));
            }
            ecu.Make=make;
            ecu.Model=model;
            ecu.Serial=serial;
            ecu.Unit=Get(3);
        }
        else if(pgn==65242)
        {
            var fields=bytes.Length>1 ? Delimit(bytes[1..]) : null;
            if(fields==null || fields.Length!=bytes[0]) { Reject(frame,"Malformed software identification."); return; }
            ecu.Software=string.Join(" · ",fields);
        }
        else if(pgn==60928)
        {
            if(!name.HasValue) { Reject(frame,"Invalid transported address claim."); return; }
            ecu.Name=name;
        }
        else if(pgn is 65226 or 65227)
        {
            var report=J1939Decoder.Faults(pgn,bytes,evidence,database);
            if(report==null) { Reject(frame,"Malformed DM1/DM2 payload."); return; }
            if(pgn==65226) ecu.Active=(report,now);
            else ecu.Previous=(report,now);
        }
        else
        {
            J1939Catalog.Layouts.TryGetValue(pgn,out var layout);
            var extension=Find(ecu,pgn);
            if(pgn==0xFF81 && extension?.Make=="Scania" && bytes.Length==8 && bytes[0]!=0xA1)
            {
                Remember(ecu,pgn,frame,bytes.Length,evidence,"DLN2 · unknown version, raw");
                return;
            }
            if(extension?.Make=="Cummins Onan" && pgn==65280 && bytes.Length==8 && bytes[1]!=3)
                ecu.Values.Remove((65280,16,3));
            if(extension?.Make=="Cummins Onan" && pgn==65280 && bytes.Length==8 && bytes[1] is <1 or >3)
            {
                Remember(ecu,pgn,frame,bytes.Length,evidence,"Onan · unknown type, raw");
                return;
            }
            if(layout==null && extension==null)
            {
                Remember(ecu,pgn,frame,bytes.Length,evidence);
                return;
            }
            int expected=extension?.Length??8;
            if(bytes.Length!=expected) { Reject(frame,$"PGN {pgn} requires {expected} bytes."); return; }
            if(layout!=null)
            {
                ulong bits=BinaryPrimitives.ReadUInt64LittleEndian(bytes);
                foreach(var field in layout.Fields)
                    Record(ecu,(pgn,field.BitOffset,null),J1939Decoder.Signal(layout,field,ecu.Device,frame,bits));
            }
            if(extension!=null)
            {
                uint? selector=extension.Signals.FirstOrDefault(f=>f.Selector)?.Raw(bytes);
                foreach(var f in extension.Signals)
                    if(f.Case==null || f.Case==selector)
                        Record(ecu,(pgn,f.Start,f.Case),f.Read(bytes,extension,ecu.Device,frame));
            }
        }
        Remember(ecu,pgn,frame,bytes.Length,evidence);
        decoded++;
    }

    static void Record(Ecu ecu,(int Pgn,int Offset,uint? Case) key,CanReading value)
    {
        ecu.Values.TryGetValue(key,out var old);
        ecu.Values[key]=value with
        {
            Minimum=value.Value is double min ? Math.Min(old?.Minimum??min,min) : old?.Minimum,
            Maximum=value.Value is double max ? Math.Max(old?.Maximum??max,max) : old?.Maximum
        };
    }

    string? Assigned(Ecu ecu)=>retired.Contains(ecu.Address)?null:assignments.GetValueOrDefault(ecu.Address);

    EngineDefinition? Find(Ecu ecu,int pgn)
    {
        var choices=database.For(pgn);
        if(choices.Count==0) return null;
        string? make=J1939Catalog.Identify(ecu.Make)?.Make??ecu.Make??Assigned(ecu);
        if(pgn==65280 && MarineExtensions.IsOnan(make,ecu.Model))
        {
            if(ecu.Address is not (234 or 158 or 179 or 203)) return null;
            make="Cummins Onan";
        }
        foreach(var m in choices)
        {
            if(!m.Applies(ecu.Address,make,ecu.Model)) continue;
            if(m.Make=="MTU" && pgn==65284)
            {
                string model=ecu.Model?.ToUpperInvariant()??"";
                if(model.Contains("MDEC") || model.Contains("ADEC")) continue;
                if(Assigned(ecu)!="MTU" && model is not ("ECU8" or "ECU9" or "SMART CONNECT")) continue;
            }
            return m;
        }
        return null;
    }

    static bool Changed(string? previous,string? latest) => previous!=null &&
        !string.Equals(previous,latest,StringComparison.OrdinalIgnoreCase);

    static string[]? Delimit(ReadOnlySpan<byte> bytes)
    {
        while(!bytes.IsEmpty && bytes[^1] is 0 or 0xFF) bytes=bytes[..^1];
        if(bytes.IsEmpty || bytes[^1]!='*' || bytes.ContainsAnyExceptInRange((byte)32,(byte)126)) return null;
        return Encoding.ASCII.GetString(bytes[..^1]).Split('*',StringSplitOptions.TrimEntries);
    }

    void Remember(Ecu ecu,int pgn,Frame frame,int length,string frames,string? description=null)
    {
        long count=0;
        if(ecu.Groups.TryGetValue(pgn,out var prior)) count=prior.Group.Count;
        else if(ecu.Groups.Count>=128) ecu.Groups.Remove(ecu.Groups.MinBy(x=>x.Value.Time).Key);
        string? supplement=null;
        if(MarineExtensions.VolvoGroups.TryGetValue(pgn,out string? group) &&
            (J1939Catalog.Identify(ecu.Make)?.Make??Assigned(ecu))=="Volvo Penta") supplement=group+" · raw";
        string label=J1939Catalog.Layouts.ContainsKey(pgn) ? J1939Catalog.Description(pgn) :
            Find(ecu,pgn)?.Name??supplement??J1939Catalog.Description(pgn);
        ecu.Groups[pgn]=(new(pgn,description??label,count+1,0,frame.Sequence,length,frames),now);
    }

    public void Tick(long ticks)
    {
        now=ticks;
        assembler.Expire(ticks);
    }
    public void EndOfInput() => assembler.Discard("J1939 transport incomplete at end of recording.");
    public void Observe(Observation observation)
    {
        if(observation.IsGap) Reset(ResetReason.Gap);
        if(observation.Severity!=Severity.Info) issue=observation.Reason;
    }
    public void Reset(ResetReason reason)
    {
        assembler.Discard("J1939 transport interrupted.");
        if(reason==ResetReason.Disconnect) return;
        sources.Clear();
        if(reason==ResetReason.Gap)
        {
            retired.UnionWith(assignments.Keys);
            if(lastGap!=total) gaps++;
            lastGap=total;
            return;
        }
        retired.Clear();
        total=decoded=failed=gaps=now=0;
        lastGap=-1;
        issue=null;
        raw.Clear();
    }

    public AnalysisSnapshot Snapshot() => SnapshotAt(Math.Max(now,clock.Ticks));
    public AnalysisSnapshot SnapshotAt(long ticks)
    {
        double Age(long time) => Math.Max(0,ticks-time)/(double)clock.Frequency;
        EngineDiagnostics? Report((EngineDiagnostics? Report,long Time) data) =>
            data.Report==null ? null : data.Report with { AgeSeconds=Age(data.Time) };
        var readings=new List<CanReading>();
        var controllers=new List<EngineSource>();
        foreach(var ecu in sources.Values.OrderBy(e=>e.Address))
        {
            int? code=ecu.Name is ulong name ? (int)((name>>21)&2047) : null;
            string? manufacturer=code==null ? null : J1939Catalog.Manufacturers.GetValueOrDefault(code.Value);
            controllers.Add(new(ecu.Address,ecu.Device,ecu.Name?.ToString("X16"),code,manufacturer,
                ecu.Make,ecu.Model,ecu.Serial,ecu.Unit,ecu.Software,J1939Catalog.Identify(ecu.Make)?.Make,
                ecu.Groups.Values.OrderBy(g=>g.Group.Pgn).Select(g=>g.Group with { AgeSeconds=Age(g.Time) }).ToArray(),
                Report(ecu.Active),Report(ecu.Previous)) { AssignedMake=Assigned(ecu) });
            foreach(var signal in ecu.Values.Values)
                readings.Add(signal with { AgeSeconds=Age(signal.Evidence.Ticks) });
        }
        return AnalysisSnapshot.Empty with
        {
            TotalFrames=total,CompletedMessages=decoded,FailedTransfers=failed,
            RawFrames=raw.Reverse().ToArray(),
            Can=new CanSnapshot(readings.ToArray(),[],failed,issue,gaps) { Engines=controllers.ToArray() }
        };
    }
}
