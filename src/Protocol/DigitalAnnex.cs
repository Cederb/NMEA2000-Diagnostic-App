using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.VisualBasic.FileIO;

namespace Nmea.Diagnostics;

public sealed partial class EngineDatabase
{
    // Bounded data-only reader. No Excel automation, evaluation or external relationships.
    static IEnumerable<string[]> Delimited(string text)
    {
        using var parser=new TextFieldParser(new StringReader(text));
        string header=text.Split('\n',20).Take(19).FirstOrDefault(l=>l.Contains("PGN",StringComparison.OrdinalIgnoreCase))??"";
        parser.SetDelimiters(new[]{",",";","\t"}.MaxBy(c=>header.Count(ch=>ch==c[0]))!);
        while(!parser.EndOfData)
            if(parser.ReadFields() is string[] cells) yield return cells;
    }

    static IEnumerable<XElement> Elements(ZipArchiveEntry entry,string tag)
    {
        using var input=entry.Open();
        using var xml=XmlReader.Create(input,new XmlReaderSettings
        {
            DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=192L*1024*1024
        });
        while(xml.Read())
        {
            if(xml.NodeType!=XmlNodeType.Element || xml.LocalName!=tag) continue;
            using var subtree=xml.ReadSubtree();
            yield return XElement.Load(subtree);
        }
    }

    static string Runs(XElement element)=>string.Concat(element.Descendants().Where(e=>e.Name.LocalName=="t").Select(e=>e.Value));

    static IEnumerable<string[]> Workbook(string path)
    {
        using var file=File.OpenRead(path);
        if(file.Length>FileLimit) throw new InvalidDataException("Workbook exceeds 32 MiB.");
        using var zip=new ZipArchive(file,ZipArchiveMode.Read);
        if(zip.Entries.Count>2048 || zip.Entries.Sum(e=>e.Length)>256L*1024*1024)
            throw new InvalidDataException("Workbook too large after expansion.");
        List<string> strings=[];
        if(zip.GetEntry("xl/sharedStrings.xml") is {} table)
            foreach(var item in Elements(table,"si"))
            {
                if(strings.Count>=500000) throw new InvalidDataException("Shared string limit exceeded.");
                strings.Add(Runs(item));
            }
        foreach(var sheet in zip.Entries.Where(e=>e.FullName.StartsWith("xl/worksheets/",StringComparison.Ordinal)
                && e.Name.EndsWith(".xml",StringComparison.Ordinal)))
        {
            int scanned=0;
            bool matched=false;
            foreach(var row in Elements(sheet,"row"))
            {
                if(!matched && ++scanned>20) break;
                List<string> cells=[];
                foreach(var cell in row.Elements().Where(e=>e.Name.LocalName=="c"))
                {
                    int column=0;
                    foreach(char ch in (string?)cell.Attribute("r")??"")
                    {
                        if(ch<'A'||ch>'Z') break;
                        column=column*26+ch-'A'+1;
                        if(column>512) break;
                    }
                    if(column>512) continue;
                    if(column==0) column=cells.Count+1;
                    if(column<=cells.Count || column>512) throw new InvalidDataException("Invalid workbook column.");
                    while(cells.Count<column-1) cells.Add("");
                    string? type=(string?)cell.Attribute("t");
                    string value=cell.Elements().FirstOrDefault(e=>e.Name.LocalName=="v")?.Value??"";
                    if(cell.Elements().Any(e=>e.Name.LocalName=="f")) value="#formula";
                    else if(type=="inlineStr") value=Runs(cell);
                    else if(type=="s")
                    {
                        if(!int.TryParse(value,Inv,out int i) || i<0 || i>=strings.Count)
                            throw new InvalidDataException("Bad shared string index.");
                        value=strings[i];
                    }
                    cells.Add(value.Trim());
                }
                if(!matched && !IsHeader(cells)) continue;
                matched=true;
                yield return cells.ToArray();
            }
            if(matched) yield break;
        }
    }

    static string Key(string value)=>new(value.ToUpperInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());
    static bool IsHeader(IEnumerable<string> cells)
    {
        var names=cells.Select(Key).ToHashSet();
        return names.Contains("PGN") && names.Contains("SPN") &&
            names.Overlaps(["SPNPOSITIONINPGN","SPPOSITIONINPG","SPNPOSITIONINPG","POSITION","STARTPOSITION"]);
    }

    static readonly Regex Width=Pattern(@"^(\d+)(?:\.0+)?\s*(bytes?|bits?)?$");
    static readonly Regex Position=Pattern(@"^(\d+)(?:\.([1-8]))?(?:\s*(?:-|,|to)\s*(\d+)(?:\.([1-8]))?)?$");
    static readonly Regex Quantity=Pattern(@"^([+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?)(?:\s*/\s*(\d+(?:\.\d+)?))?(?:\s*(?:[a-zA-Z°%µΩ/][^=;*]*)?)$");

    static int Bits(string text,bool bytes)
    {
        var m=Width.Match(text.ToLowerInvariant()).Groups;
        if(!m[0].Success) throw new FormatException("Variable or unknown length.");
        bool inBytes=m[2].Success?m[2].Value.StartsWith("byte",StringComparison.Ordinal):bytes;
        return checked(int.Parse(m[1].Value,Inv)*(inBytes?8:1));
    }

    static int Start(string text,int width)
    {
        var m=Position.Match(text.ToLowerInvariant().Replace('–','-')).Groups;
        if(!m[0].Success) throw new FormatException("Unsupported SPN position.");
        int Bit(int group,int fallback)=>checked((int.Parse(m[group].Value,Inv)-1)*8+
            (m[group+1].Success?int.Parse(m[group+1].Value,Inv):fallback)-1);
        int start=Bit(1,1);
        if(m[3].Success && Bit(3,8)!=start+width-1) throw new FormatException("Non-contiguous SPN position.");
        return start;
    }

    static double Scale(string text,bool offset)
    {
        if(offset && string.IsNullOrWhiteSpace(text)) return 0;
        var m=Quantity.Match(text.Replace('−','-')).Groups;
        if(!m[0].Success || text.Contains("states",StringComparison.OrdinalIgnoreCase))
            throw new FormatException(offset?"Unsupported offset.":"Non-numeric scaling.");
        double result=double.Parse(m[1].Value,NumberStyles.Float,Inv);
        if(m[2].Success) result/=double.Parse(m[2].Value,NumberStyles.Float,Inv);
        if(!double.IsFinite(result) || !offset && result==0) throw new FormatException("Invalid factor or offset.");
        return result;
    }

    static void Annex(IEnumerable<string[]> rows,Preview preview)
    {
        Dictionary<int,(string Title,int Length,List<EngineSignal> Fields)> groups=[];
        string[]? header=null;
        int line=0,pgn=0,spn=0,title=0,position=0,bits=0,name=0,unit=0,factor=0,offset=0,length=0;
        int Column(params string[] labels)=>Array.FindIndex(header!,s=>labels.Contains(s));
        foreach(var row in rows)
        {
            if(++line>150000) throw new InvalidDataException("Annex exceeds 150,000 rows.");
            if(header==null)
            {
                if(!IsHeader(row)) continue;
                header=row.Select(Key).ToArray();
                pgn=Column("PGN"); spn=Column("SPN"); title=Column("PARAMETERGROUPLABEL","PGLABEL","PGNNAME","PGNLABEL","PGACRONYM","ACRONYM");
                name=Column("SPNNAME","SPLABEL","SPNLABEL","NAME");
                position=Column("SPNPOSITIONINPGN","SPPOSITIONINPG","SPNPOSITIONINPG","POSITION","STARTPOSITION");
                bits=Column("SPNLENGTH","SPLENGTH","BITLENGTH");
                length=Column("PGNDATALENGTH","PGDATALENGTH","PGNLENGTH","DLC");
                unit=Column("UNITS","UNIT"); factor=Column("RESOLUTION","SCALING","FACTOR"); offset=Column("OFFSET");
                if(name<0 || bits<0 || factor<0 || offset<0)
                    throw new InvalidDataException("Expected SPN name, length, scaling and offset columns.");
                continue;
            }
            string Cell(int i)=>i>=0 && i<row.Length ? row[i].Trim():"";
            if(row.All(string.IsNullOrWhiteSpace)) continue;
            try
            {
                int pg=int.Parse(Cell(pgn),Inv),id=int.Parse(Cell(spn),Inv);
                int size=length<0?64:Bits(Cell(length),true);
                if(size is <8 or >64 || size%8!=0) throw new FormatException("Only classic CAN lengths are supported.");
                int width=Bits(Cell(bits),false),start=Start(Cell(position),width);
                string label=Cell(name);
                if(!Clean(label,240) || label.StartsWith('#') || Cell(unit).StartsWith('#') ||
                    label.StartsWith("Reserved",StringComparison.OrdinalIgnoreCase))
                    throw new FormatException("Reserved or missing label.");
                var signal=new EngineSignal(label,start,width,Scale(Cell(factor),false),Scale(Cell(offset),true),
                    Cell(unit),id,Indicators:true);
                Mask(signal,size/8);
                if(!groups.TryGetValue(pg,out var group))
                    groups[pg]=group=(Clean(Cell(title),200)?Cell(title):$"PGN {pg}",size/8,[]);
                if(group.Length!=size/8) throw new FormatException("Inconsistent PGN length.");
                group.Fields.Add(signal);
            }
            catch(Exception e) when(e is FormatException or OverflowException or InvalidDataException)
            {
                preview.Skip($"Annex row {line} · {e.Message}");
            }
        }
        if(header==null) throw new InvalidDataException("Missing the SPNs & PGNs / SPs & PGs table or equivalent CSV headers.");
        foreach(var (pg,group) in groups) preview.Include(pg,group.Title,group.Length,group.Fields);
    }
}
