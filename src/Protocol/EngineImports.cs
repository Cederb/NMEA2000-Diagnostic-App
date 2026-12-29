using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Nmea.Diagnostics;

public sealed partial class EngineDatabase
{
    internal static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
    static Regex Pattern(string expression)=>new(expression,RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(300));

    // One import builds a separate candidate. No active session is modified on failure.
    sealed class Preview(EngineDatabase basis,string? make,string? model,string reference)
    {
        readonly List<string> notes=[];
        readonly List<EngineDefinition> accepted=[];
        readonly EngineDatabase candidate=new(basis.local);
        int skipped,added;
        public void Skip(string reason,int count=1)
        {
            skipped+=count;
            if(notes.Count<60) notes.Add(reason);
        }

        public void Include(int pgn,string name,int length,IEnumerable<EngineSignal> fields)
        {
            var signals=fields.ToArray();
            if(signals.Length==0) return;
            void Reject(string reason)=>Skip($"PGN {pgn} · {reason}",signals.Length);
            if(!Canonical(pgn) || Reserved(pgn)) { Reject("Protected or invalid PGN."); return; }
            if(Private(pgn) && make==null) { Reject("Select a make to include private PGNs."); return; }
            if(length is <1 or >8) { Reject("Only fixed 1–8 byte frames are supported."); return; }
            var item=new EngineDefinition(pgn,name,signals,reference,make,model,Length:length);
            if(candidate.For(pgn).Any(e=>Intersects(item,e))) { Reject("Scope already defined."); return; }
            try
            {
                ulong existing=BuiltInMask(pgn);
                if(existing!=0)
                {
                    if(signals.Any(s=>s.Selector)) { Reject("Multiplexing conflicts with a standard layout."); return; }
                    var fresh=signals.Where(s=>(Mask(s,length)&existing)==0).ToArray();
                    if(fresh.Length<signals.Length) Skip($"PGN {pgn} · kept existing CANboat fields.",signals.Length-fresh.Length);
                    if(fresh.Length==0) return;
                    item=item with { Signals=fresh };
                }
                candidate.Register(item);
                accepted.Add(item);
                added+=item.Signals.Length;
            }
            catch(InvalidDataException ex) { Skip(ex.Message,item.Signals.Length); }
        }
        public EngineImport Finish()
        {
            if(added==0) throw new InvalidDataException("No usable new fields. "+string.Join(" ",notes.Take(4)));
            return new(new([..basis.local,..accepted]),added,skipped,notes.AsReadOnly());
        }
    }

    public EngineImport Import(string path,string? make=null,string? model=null)
    {
        make=MakeName(make);
        model=string.IsNullOrWhiteSpace(model)?null:model.Trim();
        string reference=Path.GetFileName(path);
        string format=Path.GetExtension(path).ToLowerInvariant();
        if(format==".json")
        {
            var next=Parse(ReadText(path),this);
            if(next.LocalCount==LocalCount) throw new InvalidDataException("No definitions in this file.");
            return new(next,next.LocalCount-LocalCount,0,[]);
        }
        if(model!=null && make==null) throw new InvalidDataException("Choose a make for model-specific definitions.");
        var preview=new Preview(this,make,model,reference);
        switch(format)
        {
            case ".dbc": Dbc(ReadText(path),preview); break;
            case ".csv": Annex(Delimited(ReadText(path)),preview); break;
            case ".xlsx": Annex(Workbook(path),preview); break;
            default: throw new InvalidDataException("Use J1939 DBC, Digital Annex XLSX or CSV, or a J1939 JSON database.");
        }
        return preview.Finish();
    }

    sealed class Block(int pgn,string title,int length)
    {
        public readonly int Pgn=pgn,Length=length;
        public readonly string Name=title;
        public readonly List<EngineSignal> Fields=[];
        public string? Error;
    }

    static readonly Regex MessageLine=Pattern(@"^BO_\s+(\d+)\s+(\w+)\s*:\s*(\d+)\s+\S+");
    static readonly Regex FieldLine=Pattern("""^SG_\s+(\w+)(?:\s+(M|m\d+))?\s*:\s*(\d+)\|(\d+)@([01])([+-])\s*\(\s*([^,]+),\s*([^)]+)\)\s*\[[^\]]*\]\s*"([^"]*)"(?:\s+.*)?$""");
    static readonly Regex AttributeLine=Pattern("""^BA_\s+"SPN"\s+SG_\s+(\d+)\s+(\w+)\s+(\d+)\s*;""");
    static readonly Regex TableLine=Pattern(@"^VAL_\s+(\d+)\s+(\w+)\s+(.+);$");
    static readonly Regex EnumPair=Pattern("""\G\s*(-?\d+)\s+"([^"]*)"\s*""");
    static readonly Regex Special=Pattern(@"^(SIG_VALTYPE_|SG_MUL_VAL_)\s+(\d+)\s+(\w+)\s*(.+);");
    static void Dbc(string text,Preview preview)
    {
        Dictionary<uint,Block> messages=[];
        Block? current=null;
        using var lines=new StringReader(text);
        int row=0;
        while(lines.ReadLine() is string line)
        {
            row++;
            if(line.Length>65536) throw new InvalidDataException($"DBC line {row} too long.");
            line=line.Trim().Replace('\t',' ');
            if(line.Length==0) continue;
            if(line.StartsWith("BO_ ",StringComparison.Ordinal) || line.StartsWith("BO_\t",StringComparison.Ordinal))
            {
                var m=MessageLine.Match(line).Groups;
                if(!m[0].Success) throw new InvalidDataException($"Invalid DBC message at line {row}.");
                uint raw=uint.Parse(m[1].Value,Inv);
                var id=raw&0x7FFFFFFF;
                if(id>0x1FFFFFFF || (raw<2048))
                {
                    current=null;
                    preview.Skip($"Line {row} · not an extended J1939 message.");
                    continue;
                }
                current=new(Header.Decode(id,true)!.Pgn,m[2].Value,int.Parse(m[3].Value,Inv));
                if(!messages.TryAdd(raw,current)) throw new InvalidDataException($"Duplicate message at line {row}.");
            }
            else if(current!=null && (line.StartsWith("SG_ ",StringComparison.Ordinal) || line.StartsWith("SG_\t",StringComparison.Ordinal)))
            {
                var m=FieldLine.Match(line).Groups;
                if(!m[0].Success) { current.Error=$"Unsupported signal at line {row}."; continue; }
                string mux=m[2].Value;
                current.Fields.Add(new(m[1].Value,int.Parse(m[3].Value,Inv),int.Parse(m[4].Value,Inv),
                    double.Parse(m[7].Value,NumberStyles.Float,Inv),double.Parse(m[8].Value,NumberStyles.Float,Inv),
                    m[9].Value,Signed:m[6].Value=="-",Motorola:m[5].Value=="0",Selector:mux=="M",
                    Case:mux.StartsWith('m') ? uint.Parse(mux.AsSpan(1),Inv) : null));
                if(current.Fields.Count>256) throw new InvalidDataException($"Too many signals at line {row}.");
            }
            else if(line.StartsWith("BA_ ",StringComparison.Ordinal) || line.StartsWith("VAL_ ",StringComparison.Ordinal) ||
                line.StartsWith("SIG_VALTYPE_",StringComparison.Ordinal) || line.StartsWith("SG_MUL_VAL_",StringComparison.Ordinal))
            {
                var other=Special.Match(line).Groups;
                if(other[0].Success)
                {
                    if(messages.TryGetValue(uint.Parse(other[2].Value,Inv),out var unsupported) &&
                        (other[1].Value=="SG_MUL_VAL_" || other[4].Value.Replace(" ","")!=":0"))
                        unsupported.Error=$"Extended multiplexing or floating-point signal at line {row}.";
                    continue;
                }
                bool spn=line.StartsWith("BA_",StringComparison.Ordinal);
                var m=(spn?AttributeLine:TableLine).Match(line).Groups;
                if(!m[0].Success || !messages.TryGetValue(uint.Parse(m[1].Value,Inv),out var block)) continue;
                int index=block.Fields.FindIndex(f=>f.Name==m[2].Value);
                if(index<0) continue;
                var field=block.Fields[index];
                if(spn) block.Fields[index]=field with { Spn=int.Parse(m[3].Value,Inv) };
                else
                {
                    Dictionary<long,string> labels=[];
                    string raw=m[3].Value;
                    int pos=0;
                    while(pos<raw.Length)
                    {
                        var pair=EnumPair.Match(raw,pos);
                        if(!pair.Success) { block.Error=$"Unsupported value table at line {row}."; break; }
                        labels.Add(long.Parse(pair.Groups[1].Value,Inv),pair.Groups[2].Value);
                        pos+=pair.Length;
                    }
                    block.Fields[index]=field with { Labels=labels };
                }
            }
        }
        foreach(var group in messages.Values.GroupBy(b=>b.Pgn))
        {
            if(group.Count()>1)
            {
                preview.Skip($"Multiple DBC IDs map to PGN {group.Key}.",group.Sum(b=>b.Fields.Count));
                continue;
            }
            var b=group.First();
            if(b.Error!=null) preview.Skip(b.Error,Math.Max(1,b.Fields.Count));
            else preview.Include(b.Pgn,b.Name,b.Length,b.Fields);
        }
    }
}
