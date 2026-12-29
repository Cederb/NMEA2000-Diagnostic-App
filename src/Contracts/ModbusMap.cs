using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace Nmea.Diagnostics;

public sealed record ModbusPoint(byte Unit,byte Function,ushort Address,string Type,string Order,string Metric,
    string Symbol,double Scale,double Offset,string States)
{
    public int Width=>Type switch {"U32" or "S32" or "F32"=>2,"U64" or "S64" or "F64"=>4,_=>1};
    internal string Row=>string.Join(',',Unit,Function,Address,Type,Order,Metric,Symbol,
        Scale.ToString("R",CultureInfo.InvariantCulture),Offset.ToString("R",CultureInfo.InvariantCulture),States);
}

public readonly record struct ModbusRead(byte Unit,byte Function,ushort Address,ushort Count)
{
    public int ByteCount=>Function<=2?(Count+7)/8:2*Count;
    public bool Covers(ModbusPoint p)=>Unit==p.Unit && Function==p.Function && Address<=p.Address &&
        Address+Count>=p.Address+p.Width;
    public override string ToString()=>$"Unit {Unit} · FC{Function:D2} · {Address}"+(Count==1?"":$"–{Address+Count-1}");
}

// A compact, value-comparable snapshot is stored inside the input and each recorded packet.
// Importing a different file cannot change past evidence. Group only adjacent fields so a poll
// never silently spans unused addresses.
public sealed class ModbusMap
{
    public const string Header="unit,fc,address,type,order,metric,symbol,scale,offset,states";
    public const string Inventory="#observe";
    public const int Limit=64;
    public static readonly string[] Types=["U16","S16","U32","S32","U64","S64","F32","F64","BOOL",
        ..Enumerable.Range(0,16).Select(n=>"BIT"+n)];
    public static readonly string[] Orders=["BE","SWAP","LE","BYTE"];
    public IReadOnlyList<ModbusPoint> Points {get;}
    public IReadOnlyList<ModbusRead> Blocks {get;}
    public bool ObserveAll=>Points.Count==0;
    public string Snapshot=>ObserveAll?Inventory:Header+"\n"+string.Join('\n',Points.Select(p=>p.Row));
    public string Summary=>ObserveAll?"Observe all · FC01–04":$"{Blocks.Count} block{(Blocks.Count==1?"":"s")} · {Points.Count} field{(Points.Count==1?"":"s")}";
    public static string Describe(string text)
    {
        try{return Parse(text).Summary;}
        catch(ArgumentException){return "Invalid register map";}
    }

    ModbusMap(List<ModbusPoint> fields)
    {
        Points=fields.AsReadOnly();
        List<ModbusRead> blocks=[];
        foreach(var p in fields.OrderBy(x=>x.Unit).ThenBy(x=>x.Function).ThenBy(x=>x.Address))
        {
            if(blocks.Count!=0)
            {
                var prev=blocks[^1];
                int end=Math.Max(prev.Address+prev.Count,p.Address+p.Width);
                if(p.Unit==prev.Unit && p.Function==prev.Function && p.Address<=prev.Address+prev.Count &&
                    end-prev.Address<=(p.Function<=2?2000:125))
                {
                    blocks[^1]=prev with {Count=(ushort)(end-prev.Address)};
                    continue;
                }
            }
            blocks.Add(new(p.Unit,p.Function,p.Address,(ushort)p.Width));
        }
        Blocks=blocks.AsReadOnly();
    }

    internal static ModbusMap Single(MeterRegister meter,string symbol)=>new([new(meter.Unit,3,meter.Address,
        meter.Signed?"S16":"U16","BE",meter.Metric,symbol,meter.Scale,0,"")]);

    public static ModbusMap Parse(string text)
    {
        if(text==Inventory)return new([]);
        if(string.IsNullOrWhiteSpace(text) || text.Length>8192 || JsonSerializer.SerializeToUtf8Bytes(text).Length>8192)
            throw new ArgumentException("Supply a register map of up to 8 KiB including JSON escaping.");
        var lines=text.Replace("\r\n","\n").TrimEnd('\n').Split('\n');
        if(!string.Equals(lines[0],Header,StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected CSV header "+Header);
        if(lines.Length is <2 or >Limit+1)throw new ArgumentException($"A register map needs 1–{Limit} fields.");
        List<ModbusPoint> points=[];
        HashSet<(byte,string)> names=[];
        for(int i=1;i<lines.Length;i++)
        {
            ArgumentException Error(string why)=>new($"Row {i+1} · {why}");
            var cells=lines[i].Split(',').Select(s=>s.Trim()).ToArray();
            if(cells.Length!=10 || lines[i].Any(char.IsControl) || lines[i].Contains('"'))
                throw Error("Use ten comma-separated fields without quoting.");
            if(!byte.TryParse(cells[0],out byte unit) || unit==0)throw Error("Select unit 1–255.");
            if(!byte.TryParse(cells[1],out byte fc) || fc is <1 or >4)throw Error("Use read function 1, 2, 3 or 4.");
            if(!ushort.TryParse(cells[2],out ushort address))throw Error("Enter a zero-based address from 0 to 65535.");
            string type=cells[3].ToUpperInvariant(),order=cells[4].ToUpperInvariant();
            if(!Types.Contains(type) || (fc<=2)!=(type=="BOOL"))
                throw Error("Use BOOL for FC01 or FC02. Choose a register type for FC03 or FC04.");
            if(!Orders.Contains(order))throw Error("Choose BE, SWAP, LE or BYTE order.");
            if(cells[5].Length is 0 or >64 || !char.IsAsciiLetter(cells[5][0]) ||
                cells[5].Any(c=>!char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')) ||
                !names.Add((unit,cells[5].ToLowerInvariant())))
                throw Error("Give each field a distinct metric per unit, such as battery.voltage.");
            if(cells[6].Length>16 || cells[6].Any(c=>!char.IsLetterOrDigit(c) && !"°%/ .²³µΩ".Contains(c)))
                throw Error("Use a short unit symbol such as V, A, kWh or °C.");
            double Scalar(int cell)
            {
                if(!double.TryParse(cells[cell],NumberStyles.Float,CultureInfo.InvariantCulture,out double n) ||
                    !double.IsFinite(n) || Math.Abs(n)>1e12 || cell==7 && n==0)
                    throw Error("Enter a finite scale and offset using a decimal point. The scale cannot be zero.");
                return n;
            }
            var p=new ModbusPoint(unit,fc,address,type,order,cells[5],cells[6],Scalar(7),Scalar(8),cells[9]);
            if(p.Address+p.Width>65536)throw Error("The field extends beyond the last register.");
            if((type=="BOOL" || type.StartsWith("BIT",StringComparison.Ordinal)) && (p.Scale!=1 || p.Offset!=0 || type=="BOOL" && p.Order!="BE"))
                throw Error("Use scale 1 and offset 0 for bits, with BE order for BOOL.");
            if(p.States.Length!=0)
            {
                var codes=new HashSet<long>();
                foreach(string pair in p.States.Split('|'))
                {
                    var item=pair.Split('=');
                    if(p.States.Length>160 || item.Length!=2 || !long.TryParse(item[0],NumberStyles.Integer,CultureInfo.InvariantCulture,out long n) ||
                        !codes.Add(n) || item[1].TrimStart('!','?').Trim().Length==0)
                        throw Error("States use raw codes, e.g. 0=Off|1=On|2=!Fault.");
                }
            }
            points.Add(p);
        }
        return new(points);
    }
}
