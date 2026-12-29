using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nmea.Diagnostics;

public sealed record MarineArchiveInfo(string Path,Guid RunId,DateTime Start,DateTime End,long Bytes,long Packets,long Gaps,
    int Parts,string[] Networks,string[] Protocols,string Quality,bool Complete,int MediaMask=0);

internal sealed record MarineRange(string Network,string Protocol,long First,long Last,long Packets);

internal sealed class MarinePart
{
    public string File {get;set;}="";
    public long Bytes {get;set;}
    public int Rows {get;set;}
    public int Packets {get;set;}
    public int Gaps {get;set;}
    public DateTime Start {get;set;}
    public DateTime End {get;set;}
    public string? Digest {get;set;}
    public Dictionary<string,MarineRange> Ranges {get;set;}=new();
    public void Add(MarinePacket p,int length)
    {
        if(p.Gap==null)Packets++;
        else if(p.Gap!=MarinePacket.OperatorStop)Gaps++;
        Bytes+=length;Rows++;
        if(Start==default || p.Utc<Start)Start=p.Utc;
        if(p.Utc>End)End=p.Utc;
        Ranges.TryGetValue(p.Network,out var previous);
        Ranges[p.Network]=new(p.Network,p.Protocol,previous?.First??p.Sequence,p.Sequence,(previous?.Packets??0)+(p.Gap==null?1:0));
    }
}

// Data files remain ordinary JSON lines. All part paths are derived from the
// selected filename. A manifest can never redirect a read to a different file.
internal sealed class MarineManifest
{
    public const int MaxParts=10000;
    public const int MaxIndex=64*1024*1024;
    public const string Suffix=".index.json";
    public int Version {get;set;}
    public Guid RunId {get;set;}
    public DateTime CreatedUtc {get;set;}
    public DateTime? ClosedUtc {get;set;}
    public bool Recovered {get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public int MediaMask {get;set;}
    public List<MarinePart> Parts {get;set;}=[];
    public static string Base(string path)
    {
        var full=Path.GetFullPath(path);
        if(full.EndsWith(Suffix,StringComparison.OrdinalIgnoreCase))full=full[..^Suffix.Length];
        return full;
    }
    public static string Name(string path,int n)=>n==1?path:
        Path.Combine(Path.GetDirectoryName(path)!,Path.GetFileNameWithoutExtension(path)+".part"+n.ToString("D5",System.Globalization.CultureInfo.InvariantCulture)+Path.GetExtension(path));
    public static FileInfo LocalFile(string path)
    {
        var file=new FileInfo(path);
        if(!file.Exists)throw new FileNotFoundException("Missing recording part "+file.Name,path);
        if((file.Attributes&FileAttributes.ReparsePoint)!=0)
            throw new InvalidDataException("A recording part must be a regular file in this directory.");
        return file;
    }
    public static MarineManifest Load(string path)
    {
        var index=LocalFile(path+Suffix);
        if(index.Length>MaxIndex)throw new InvalidDataException("Recording index is too large.");
        using var stream=index.OpenRead();
        var doc=JsonSerializer.Deserialize<MarineManifest>(stream);
        if(doc==null || doc.Version!=1 || doc.RunId==Guid.Empty || doc.CreatedUtc.Kind!=DateTimeKind.Utc ||
            doc.Parts==null || doc.Parts.Count is 0 or >MaxParts)
            throw new InvalidDataException("Invalid or unsupported recording index.");
        for(int i=0;i<doc.Parts.Count;i++)
        {
            var p=doc.Parts[i];
            if(p==null || p.File!=Path.GetFileName(Name(path,i+1)) || p.Bytes is <0 or >256L*1024*1024 ||
                p.Rows is <0 or >MarineTape.Limit || p.Packets<0 || p.Packets>p.Rows || p.Gaps<0 || p.Gaps>p.Rows-p.Packets ||
                p.Ranges==null || p.Ranges.Count>16 || p.Ranges.Any(r=>r.Value==null || r.Value.Network!=r.Key ||
                    r.Value.Protocol==null || r.Key.Length>64 || r.Value.First<1 || r.Value.Last<r.Value.First))
                throw new InvalidDataException("Invalid recording part or path in the index.");
        }
        return doc;
    }
    public void Save(string path,bool create=false)
    {
        string index=path+Suffix;
        string temp=index+"."+Guid.NewGuid().ToString("N")+".tmp";
        bool created=false;
        try
        {
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                created=true;
                JsonSerializer.Serialize(stream,this);
                if(stream.Position>MaxIndex)throw new IOException("Recording index size limit reached.");
                stream.Flush(true);
            }
            File.Move(temp,index,!create);
        }
        finally {if(created && File.Exists(temp))File.Delete(temp);}
    }
    public MarineArchiveInfo Describe(string path,bool intact)
    {
        bool complete=ClosedUtc.HasValue && intact;
        var first=Parts.Where(p=>p.Rows>0).Select(p=>p.Start).DefaultIfEmpty(CreatedUtc).Min();
        var last=Parts.Where(p=>p.Rows>0).Select(p=>p.End).DefaultIfEmpty(CreatedUtc).Max();
        var ranges=Parts.SelectMany(p=>p.Ranges.Values).ToArray();
        long packets=Parts.Sum(p=>(long)p.Packets),gaps=Parts.Sum(p=>(long)p.Gaps);
        return new(path,RunId,first,last,Parts.Sum(p=>p.Bytes),packets,gaps,Parts.Count,
            ranges.Select(r=>r.Network).Distinct().ToArray(),ranges.Select(r=>r.Protocol).Distinct().ToArray(),
            !complete?"Incomplete":Recovered?"Recovered · check gaps":packets==0?"No packets":gaps>0?"Saved with gaps":"Saved",complete,
            MediaMask is >=1 and <=3?MediaMask:0);
    }
}

internal sealed class MarineOrder
{
    readonly Dictionary<string,MarinePacket> latest=[];
    internal void Accept(MarinePacket p)
    {
        MarineTape.Validate(p);
        if(latest.TryGetValue(p.Network,out var last))
        {
            if(p.Sequence<=last.Sequence || p.Utc<last.Utc || p.Protocol!=last.Protocol || p.Can!=last.Can || p.Register!=last.Register)
                throw new InvalidDataException("Out-of-order or inconsistent input "+p.Network);
        }
        else if(latest.Count>=16) throw new InvalidDataException("Recording exceeds the 16-input limit.");
        latest[p.Network]=p;
    }
}
