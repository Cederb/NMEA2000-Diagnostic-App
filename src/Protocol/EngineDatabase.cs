using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nmea.Diagnostics;

// Additive, read-only snapshot for one J1939 session. Bit positions are zero-based.
// Motorola fields use DBC sawtooth numbering and start at their most significant bit.
public sealed record EngineSignal(string Name,int Start,int Bits,double Factor=1,double Offset=0,
    string Unit="",int? Spn=null,bool Signed=false,bool Motorola=false,bool Indicators=false,
    bool Selector=false,uint? Case=null,Dictionary<long,string>? Labels=null,uint? MaximumRaw=null)
{
    internal int Next(int bit)=>!Motorola ? bit+1 : bit%8==0 ? bit+15 : bit-1;

    internal uint Raw(ReadOnlySpan<byte> data)
    {
        int bit=Start;
        uint result=0;
        for(int i=0;i<Bits;i++,bit=Next(bit))
            result|=(uint)((data[bit/8]>>(bit%8))&1)<<(Motorola ? Bits-1-i : i);
        return result;
    }

    internal CanReading Read(ReadOnlySpan<byte> data,EngineDefinition layout,string device,Frame frame)
    {
        uint raw=Raw(data);
        long number=Signed && (raw&(1u<<(Bits-1)))!=0 ? (long)raw-(1L<<Bits) : raw;
        string? text=Labels?.GetValueOrDefault(number);
        if(Indicators && text==null && Bits>=8)
            text=(raw>>(Bits-8)) switch {255=>"Unavailable",254=>"Error",253 or 252=>"Reserved",251=>"Parameter specific",_=>null};
        if(Indicators && text==null && Bits<8 && raw==(1u<<Bits)-1) text="Unavailable";
        if(text==null && raw>MaximumRaw) text="Out of range";
        if(text==null && Labels!=null) text=$"Other ({number})";
        return new(device,Name,Unit,text==null ? number*Factor+Offset : null,text,null,null,frame)
            { Pgn=layout.Pgn,Spn=Spn,Tentative=true,Definition=layout.Reference };
    }
}

public sealed record EngineDefinition(int Pgn,string Name,EngineSignal[] Signals,string Reference,
    string? Make=null,string? Model=null,int? Source=null,int Length=8)
{
    internal bool Applies(int address,string? make,string? model)=>
        (Source==null || Source==address) && (Make==null || Make.Equals(make,StringComparison.OrdinalIgnoreCase)) &&
        (Model==null || Model.Equals(model,StringComparison.OrdinalIgnoreCase));
}

public sealed record EngineFile(int Version,EngineDefinition[] Messages);
public sealed record EngineImport(EngineDatabase Database,int Added,int Skipped,IReadOnlyList<string> Notes);

public sealed partial class EngineDatabase
{
    static readonly JsonSerializerOptions Options=new()
    {
        MaxDepth=12, AllowDuplicateProperties=false, RespectNullableAnnotations=true,
        RespectRequiredConstructorParameters=true, UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition=JsonIgnoreCondition.WhenWritingNull
    };
    public static string DefaultPath=>Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData),"NmeaDiagnostics","j1939-local.json");
    public static EngineDatabase Default { get; }=new([]);
    const int FileLimit=32*1024*1024, FieldLimit=60000;
    readonly EngineDefinition[] local;
    readonly Dictionary<int,List<EngineDefinition>> messages=[];
    readonly Dictionary<int,string> parameters=[];
    public int LocalCount { get; }
    public IEnumerable<EngineDefinition> Local=>local;
    public IEnumerable<EngineDefinition> Definitions=>messages.Values.SelectMany(list=>list);
    public string? Parameter(int spn)=>parameters.GetValueOrDefault(spn);
    public string Json=>JsonSerializer.Serialize(new EngineFile(1,local),Options);

    EngineDatabase(EngineDefinition[] selected)
    {
        local=selected;
        foreach(var item in MarineExtensions.Messages) Register(item);
        foreach(var item in local)
        {
            Register(item);
            LocalCount+=item.Signals.Length;
            if(LocalCount>FieldLimit) throw new InvalidDataException("Too many local signals.");
        }
    }

    internal IReadOnlyList<EngineDefinition> For(int pgn)=>messages.TryGetValue(pgn,out var found)?found:[];
    static bool Common(string? a,string? b)=>a==null || b==null || string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    static bool Intersects(EngineDefinition a,EngineDefinition b)=>Common(a.Make,b.Make) && Common(a.Model,b.Model) &&
        (a.Source==null || b.Source==null || a.Source==b.Source);
    static bool Private(int pgn)=>(pgn&65535) is 61184 or >=65280;
    static bool Reserved(int pgn)=>pgn is 59392 or 59904 or 60160 or 60416 or 60928 or 65226 or 65227 or 65240 or 65242 or 65259;
    static bool Canonical(int pgn)=>pgn is >=0 and <=262143 && ((pgn&0xFF00)>=0xF000 || (pgn&255)==0);
    static bool Clean(string? value,int max)=>!string.IsNullOrWhiteSpace(value) && value.Length<=max && !value.Any(char.IsControl);
    static string? MakeName(string? value)=>string.IsNullOrWhiteSpace(value) ? null :
        J1939Catalog.Identify(value.Trim())?.Make??value.Trim();

    static ulong Mask(EngineSignal signal,int length)
    {
        ulong mask=0;
        if(signal.Bits is <1 or >32) throw new InvalidDataException($"Invalid width for {signal.Name}.");
        int bit=signal.Start;
        for(int i=0;i<signal.Bits;i++,bit=signal.Next(bit))
        {
            if(bit<0 || bit>=length*8) throw new InvalidDataException($"Field outside payload for {signal.Name}.");
            mask|=1UL<<bit;
        }
        return mask;
    }

    static ulong BuiltInMask(int pgn)
    {
        if(!J1939Catalog.Layouts.TryGetValue(pgn,out var layout)) return 0;
        ulong result=0;
        foreach(var f in layout.Fields) result|=((1UL<<f.BitLength)-1)<<f.BitOffset;
        return result;
    }

    void Register(EngineDefinition item)
    {
        var pgn=item.Pgn;
        void Require(bool ok,string detail)
        {
            if(!ok) throw new InvalidDataException($"PGN {pgn} · {detail}");
        }
        Require(Canonical(pgn) && !Reserved(pgn),"Invalid or protected group.");
        Require(item.Length is >=1 and <=8 && (item.Length==8 || !J1939Catalog.Layouts.ContainsKey(pgn)),"Invalid length.");
        Require(item.Source is null or >=0 and <=253 && Clean(item.Reference,300) && Clean(item.Name,200),"Invalid source or description.");
        Require((item.Make==null || Clean(item.Make,80)) && (item.Model==null || Clean(item.Model,80)) &&
            (item.Make!=null || item.Model==null && !Private(pgn)),"Private groups and models require a make.");
        Require(item.Signals.Length is >=1 and <=256 && item.Signals.All(f=>f!=null),"Expected 1–256 signals.");
        Require(!For(pgn).Any(e=>Intersects(item,e)),"Overlapping message scopes.");
        var mux=item.Signals.FirstOrDefault(s=>s.Selector);
        Require(item.Signals.Count(s=>s.Selector)<=1 && (mux==null || !mux.Signed && mux.Case==null),"Invalid multiplex selector.");
        ulong fixedMask=BuiltInMask(pgn),allMask=fixedMask;
        Dictionary<uint,ulong> cases=[];
        HashSet<string> names=new(StringComparer.OrdinalIgnoreCase);
        foreach(var f in item.Signals)
        {
            Require(Clean(f.Name,240) && names.Add(f.Name) && f.Unit.Length<=80 && !f.Unit.Any(char.IsControl),"Duplicate or invalid signal name or unit.");
            Require(f.Spn is null or >=0 and <=524287 && f.Factor!=0 && double.IsFinite(f.Offset) &&
                double.IsFinite(Math.Abs(f.Factor)*uint.MaxValue+Math.Abs(f.Offset)) && !(f.Signed && f.Indicators),"Invalid signal type or scale.");
            var bits=Mask(f,item.Length);
            Require(!f.MaximumRaw.HasValue || !f.Signed && f.MaximumRaw.Value<(1UL<<f.Bits),"Invalid upper limit.");
            if(f.Case is uint value)
            {
                Require(mux!=null && value<(1UL<<mux.Bits),"Missing selector or invalid multiplex value.");
                ulong occupied=cases.GetValueOrDefault(value);
                Require(((fixedMask|occupied)&bits)==0,"Overlapping multiplexed fields.");
                cases[value]=occupied|bits;
            }
            else
            {
                Require((allMask&bits)==0,$"Overlapping bits for {f.Name}.");
                fixedMask|=bits;
            }
            allMask|=bits;
            if(f.Labels!=null)
            {
                long range=1L<<(f.Signed?f.Bits-1:f.Bits);
                Require(f.Labels.Count is >=1 and <=1024 && f.Labels.All(v=>v.Key>=(f.Signed?-range:0) &&
                    v.Key<range && Clean(v.Value,180)),"Invalid label table.");
            }
            if(item.Make==null && f.Spn is int id) parameters.TryAdd(id,f.Name);
        }
        if(!messages.TryGetValue(pgn,out var list)) messages[pgn]=list=[];
        list.Add(item);
    }

    public static EngineDatabase Parse(string text,EngineDatabase? basis=null)
    {
        if(Encoding.UTF8.GetByteCount(text)>FileLimit) throw new InvalidDataException("Database exceeds 32 MiB.");
        var file=JsonSerializer.Deserialize<EngineFile>(text,Options);
        if(file==null || file.Version!=1 || file.Messages.Any(m=>m==null))
            throw new InvalidDataException("Expected version 1 J1939 definitions.");
        return new([..(basis??Default).local,..file.Messages.Select(m=>m with { Make=MakeName(m.Make) })]);
    }

    public static EngineDatabase Load(string path)=>File.Exists(path) ? Parse(ReadText(path)) : Default;
    static string ReadText(string path)
    {
        using var input=File.OpenRead(path);
        if(input.Length>FileLimit) throw new InvalidDataException("File exceeds 32 MiB.");
        try
        {
            using var reader=new StreamReader(input,new UTF8Encoding(false,true),leaveOpen:true);
            return reader.ReadToEnd();
        }
        catch(DecoderFallbackException) when(Path.GetExtension(path).ToLowerInvariant() is ".dbc" or ".csv")
        {
            input.Position=0;
            using var reader=new StreamReader(input,CodePagesEncodingProvider.Instance.GetEncoding(1252)!);
            return reader.ReadToEnd();
        }
    }

    public void Save(string path)
    {
        string json=Json;
        if(Encoding.UTF8.GetByteCount(json)>FileLimit) throw new InvalidDataException("Database exceeds 32 MiB.");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllText(temp,json,new UTF8Encoding(false));
            File.Move(temp,path,true);
        }
        finally { if(File.Exists(temp)) File.Delete(temp); }
    }
}
