using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nmea.Diagnostics;

public sealed record EquipmentItem(string Id,string Protocol)
{
    public string Manufacturer { get; init; }="";
    public string Make { get; init; }="";
    public string Role { get; init; }="";
    public string Model { get; init; }="";
    public string Serial { get; init; }="";
    public string Firmware { get; init; }="";
    public string Installation { get; init; }="";
    public string Nickname { get; init; }="";
    public string Location { get; init; }="";
    public string Notes { get; init; }="";
    public string Service { get; init; }="";
    public DateTime? FirstUtc { get; init; }
    public DateTime? LastUtc { get; init; }
    public IReadOnlyList<int> AddressHistory { get; init; }=[];
    public IReadOnlyList<int> ObservedPgns { get; init; }=[];
    public IReadOnlyList<int> TransmittedPgns { get; init; }=[];
    public IReadOnlyList<int> ReceivedPgns { get; init; }=[];
    public IReadOnlyList<string> Sensors { get; init; }=[];

    // Current associations and cadence are session evidence.
    [JsonIgnore] public bool Seen { get; init; }
    [JsonIgnore] public bool Active { get; init; }
    [JsonIgnore] public int? Address { get; init; }
    [JsonIgnore] public IReadOnlyList<StreamSnapshot> Streams { get; init; }=[];
    [JsonIgnore] public bool Confirmed=>Protocol is "nmea2000" or "j1939" &&
        Id.Length==Protocol.Length+22 && Id.StartsWith(Protocol+":name:",StringComparison.Ordinal) &&
        ulong.TryParse(Id.AsSpan(Id.Length-16),NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out ulong name) &&
        name is not (0 or ulong.MaxValue) && Id.EndsWith(name.ToString("X16"),StringComparison.Ordinal);
    [JsonIgnore] public string NameHex=>Confirmed?"0x"+Id[^16..]:"";
    [JsonIgnore] public string Title=>new[]{Nickname,Model,Role,Make,Manufacturer}.FirstOrDefault(s=>!string.IsNullOrWhiteSpace(s)) ??
        (Confirmed ? NameHex : Address.HasValue?$"Source {Address}":"Unidentified device");
}

// One register per vessel. All observations remain in memory until the user chooses
// Apply or Save. A seek or a new connection starts again from the reviewed entries.
public sealed class EquipmentRegister
{
    const int MaxBytes=8*1024*1024,MaxDevices=2048;
    sealed record FileData(int Version,EquipmentItem[] Devices);
    static readonly JsonSerializerOptions Options=new()
    {
        RespectRequiredConstructorParameters=true,RespectNullableAnnotations=true,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        MaxDepth=10,AllowDuplicateProperties=false,WriteIndented=true
    };
    Dictionary<string,EquipmentItem> reviewed=[];
    Dictionary<string,EquipmentItem> current=[];
    public IReadOnlyList<EquipmentItem> Items=>current.Values.ToArray();
    public int Count=>current.Count;
    public string? Alias(string equipmentId)=>current.TryGetValue(equipmentId,out var item) &&
        item.Nickname.Length>0 ? item.Nickname:null;

    public static string DefaultPath(string vesselName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(vesselName);
        var key=SHA256.HashData(Encoding.UTF8.GetBytes(vesselName.Trim().ToUpperInvariant()));
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NmeaDiagnostics","equipment",Convert.ToHexString(key)+".json");
    }

    static bool Clean(string? value,int limit,bool multi=false)=>value!=null && value.Length<=limit &&
        !value.Any(ch=>char.IsControl(ch) && !(multi && ch is '\n' or '\r' or '\t'));

    static void Check(EquipmentItem item)
    {
        static bool PgnList(IReadOnlyList<int> values)=>values.Count<=4096 &&
            values.All(n=>n is >=0 and <=262143) && values.Distinct().Count()==values.Count;
        if(!item.Confirmed || item.FirstUtc?.Kind is not (null or DateTimeKind.Utc) ||
            item.LastUtc?.Kind is not (null or DateTimeKind.Utc) || item.FirstUtc>item.LastUtc ||
            !Clean(item.Nickname,100) || !Clean(item.Location,150) ||
            !Clean(item.Notes,4096,true) || !Clean(item.Service,8192,true) ||
            !new[]{item.Manufacturer,item.Make,item.Role,item.Model,item.Serial,item.Firmware,item.Installation}.All(s=>Clean(s,2048)) ||
            item.AddressHistory.Count>256 || item.AddressHistory.Any(a=>a is <0 or >255) ||
            !PgnList(item.ObservedPgns) || !PgnList(item.TransmittedPgns) || !PgnList(item.ReceivedPgns) ||
            item.Sensors.Count>1024 || item.Sensors.Any(s=>!Clean(s,480) || string.IsNullOrWhiteSpace(s)))
            throw new InvalidDataException("Invalid equipment identity, timestamps or metadata.");
    }

    public static EquipmentRegister Load(string path)
    {
        var result=new EquipmentRegister();
        if(!File.Exists(path)) return result;
        using var input=File.OpenRead(path);
        if(input.Length>MaxBytes) throw new InvalidDataException("The equipment file exceeds 8 MiB.");
        var file=JsonSerializer.Deserialize<FileData>(input,Options);
        if(file==null || file.Version!=1 || file.Devices.Length>MaxDevices)
            throw new InvalidDataException("Unsupported equipment register.");
        foreach(var item in file.Devices)
        {
            if(item==null) throw new InvalidDataException("Empty equipment record.");
            Check(item);
            if(!result.reviewed.TryAdd(item.Id,item)) throw new InvalidDataException("Duplicate equipment identity.");
        }
        result.ResetSession();
        return result;
    }

    public void Save(string path)=>Apply(Items,path);

    // Stage changes against the dialog's snapshot. New frames may arrive while it is open.
    // Replace the reviewed layer only after successful validation and disk replacement.
    public void Apply(IEnumerable<EquipmentItem> snapshot,string? path=null)
    {
        Dictionary<string,EquipmentItem> next=[];
        foreach(var item in snapshot.Where(i=>i.Confirmed))
        {
            Check(item);
            if(!next.TryAdd(item.Id,item with { Seen=false,Active=false,Address=null,Streams=[] }))
                throw new InvalidDataException("Duplicate equipment identity.");
        }
        if(next.Count>MaxDevices) throw new InvalidDataException("The equipment list exceeds 2,048 confirmed devices.");
        if(path!=null)
        {
            string json=JsonSerializer.Serialize(new FileData(1,next.Values.OrderBy(i=>i.Id,StringComparer.Ordinal).ToArray()),Options);
            if(Encoding.UTF8.GetByteCount(json)>MaxBytes) throw new InvalidDataException("The equipment file exceeds 8 MiB.");
            OutputFiles.Write(path,writer=>writer.Write(json));
        }
        reviewed=next;
        foreach(var (id,item) in reviewed)
            current[id]=current.TryGetValue(id,out var live) ? live with
                {Nickname=item.Nickname,Location=item.Location,Notes=item.Notes,Service=item.Service} : item;
    }

    public void ResetSession()=>current=new(reviewed);

    static string Plain(string? text,int max=2048)
    {
        if(string.IsNullOrWhiteSpace(text)) return "";
        if(text.Length<=max && !text.Any(char.IsControl)) return text.Trim();
        return new string(text.Take(max).Select(ch=>char.IsControl(ch)?' ':ch).ToArray()).Trim();
    }

    static int[] Groups(IEnumerable<int> pg)=>pg.Distinct().Order().Take(4096).ToArray();
    static EquipmentItem Merge(EquipmentItem old,EquipmentItem observed)
    {
        bool newer=old.LastUtc==null || observed.LastUtc>=old.LastUtc;
        string Known(string previous,string recent)=>(newer && recent!="" || previous=="") ? recent:previous;
        var addresses=newer ? old.AddressHistory.Concat(observed.AddressHistory) :
            observed.AddressHistory.Concat(old.AddressHistory);
        return observed with
        {
            Nickname=old.Nickname,Location=old.Location,Notes=old.Notes,Service=old.Service,
            Manufacturer=Known(old.Manufacturer,observed.Manufacturer),Make=Known(old.Make,observed.Make),
            Role=Known(old.Role,observed.Role),Model=Known(old.Model,observed.Model),
            Serial=Known(old.Serial,observed.Serial),Firmware=Known(old.Firmware,observed.Firmware),
            Installation=Known(old.Installation,observed.Installation),
            FirstUtc=old.FirstUtc==null || observed.FirstUtc<old.FirstUtc ? observed.FirstUtc:old.FirstUtc,
            LastUtc=newer ? observed.LastUtc:old.LastUtc,
            AddressHistory=addresses.Reverse().Distinct().Reverse().ToArray(),
            ObservedPgns=Groups(old.ObservedPgns.Concat(observed.ObservedPgns)),
            TransmittedPgns=Groups(old.TransmittedPgns.Concat(observed.TransmittedPgns)),
            ReceivedPgns=Groups(old.ReceivedPgns.Concat(observed.ReceivedPgns)),
            Sensors=old.Sensors.Union(observed.Sensors).Order(StringComparer.Ordinal).Take(1024).ToArray()
        };
    }

    public void Observe(AnalysisSnapshot data,string protocol,IReadOnlyList<MarineValue> values)
    {
        var readings=values.Where(v=>v.Protocol==protocol).ToLookup(v=>v.EquipmentId,StringComparer.Ordinal);
        Dictionary<string,EquipmentItem> next=[];
        void Add(EquipmentItem device)
        {
            var signals=readings[device.Id];
            var item=device with
            {
                Seen=true,
                Sensors=signals.Select(v=>Plain(v.Label+(v.Instance is int n?$" · instance {n}":"")+
                    (v.Pgn.HasValue?$" · PGN {v.Pgn}":"")+(v.Spn.HasValue?$" · SPN {v.Spn}":""),480))
                    .Where(s=>s!="").Distinct().Order(StringComparer.Ordinal).Take(1024).ToArray()
            };
            if(item.Confirmed && current.TryGetValue(item.Id,out var prior)) item=Merge(prior,item);
            next[item.Id]=item;
        }

        if(protocol=="nmea2000")
        {
            var streams=data.Streams.ToLookup(s=>(s.Key.Source,s.Key.Epoch));
            foreach(var d in data.Devices)
            {
                int address=d.Address??d.AddressHistory.LastOrDefault();
                var id=MarineMeasurements.NmeaId(address,d.Epoch,d.NameHex);
                Add(new(id,protocol)
                {
                    Active=d.Active,Address=d.Address,Manufacturer=Plain(d.Manufacturer),
                    Role=Plain(d.Function.Length>0 ? d.Function:d.DeviceClass),Model=Plain(d.Model),
                    Serial=Plain(d.Serial),Firmware=Plain(d.Firmware),Installation=Plain(d.Installation),
                    FirstUtc=d.FirstUtc,LastUtc=d.LastUtc,AddressHistory=d.AddressHistory.ToArray(),
                    ObservedPgns=Groups(d.ObservedPgns),TransmittedPgns=Groups(d.TransmittedPgns),
                    ReceivedPgns=Groups(d.ReceivedPgns),Streams=streams[(address,d.Epoch)].ToArray()
                });
            }
        }
        else if(protocol=="j1939" && data.Can!=null)
        {
            var timestamps=data.RawFrames.ToLookup(f=>f.Sequence,f=>(DateTime?)f.Utc);
            foreach(var e in data.Can.Engines)
            {
                var id=MarineMeasurements.J1939Id(e);
                var times=e.Groups.SelectMany(g=>timestamps[g.Sequence])
                    .Concat(readings[id].Where(v=>v.Utc!=default).Select(v=>(DateTime?)v.Utc)).ToArray();
                Add(new(id,protocol)
                {
                    Active=e.Groups.Any(g=>g.AgeSeconds<10),Address=e.Address,AddressHistory=[e.Address],
                    Manufacturer=Plain(e.Manufacturer),Make=Plain(e.Make),Model=Plain(e.Model),Role="Engine controller",
                    Serial=Plain(e.Serial),Firmware=Plain(e.Software),Installation=Plain(e.Unit),
                    ObservedPgns=Groups(e.Groups.Select(g=>g.Pgn)),FirstUtc=times.Min(),LastUtc=times.Max()
                });
            }
        }
        else if(data.Can!=null && CanProfiles.Find(protocol)!=CanProfiles.Raw)
        {
            foreach(var device in data.Can.Readings.GroupBy(r=>r.Device))
                Add(new(MarineMeasurements.BatteryId(protocol,device.Key),protocol)
                {
                    Role=Plain(device.Key),Active=device.Any(r=>!r.Stale),
                    FirstUtc=device.Min(r=>r.Evidence.Utc),LastUtc=device.Max(r=>r.Evidence.Utc)
                });
        }

        // A noisy bus can churn through claims indefinitely. Bound the backlog of
        // retired discoveries while always retaining user-reviewed equipment.
        foreach(var prior in current.Values)
            if(prior.Confirmed && !next.ContainsKey(prior.Id) && (next.Count<MaxDevices || reviewed.ContainsKey(prior.Id)))
                next.Add(prior.Id,prior.Active || prior.Address.HasValue ? prior with {Active=false,Address=null,Streams=[]}:prior);
        current=next;
    }
}
