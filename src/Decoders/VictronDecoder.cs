using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace Nmea.Diagnostics;

internal static class VictronDecoder
{
    internal static SensorReading Decode(ReadOnlySpan<byte> data,bool fast,int? destination)
    {
        if (data.Length<4 || data.Length>(fast?223:8)) throw new FormatException("Invalid Victron register envelope.");
        int id=BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
        var spec=VictronRegisters.Find(id);
        var body=data[4..];
        bool directed=destination is <255;
        string role=id switch {
            1 or 0xDF12=>"Request",2=>"Acknowledgement",3=>"Ping",
            _ when spec?.Command==true=>"Command", _ when directed=>"Directed write",_=>"Report"
        };
        string reference=$"Victron · {role} · 0x{id:X4}";
        var fields=new List<FieldValue> {
            new("Register Id",(ulong)id,16,16,false,id,"",FieldValidity.Valid) {
                Meaning=spec?.Title ?? $"0x{id:X4} · Unknown register" }
        };
        if (spec==null || spec.Opaque)
        {
            if (!body.IsEmpty)
                fields.Add(new("Register data (hex)",0,32,body.Length*8,false,null,"",FieldValidity.Valid)
                    { Meaning=Convert.ToHexString(body),IsText=true });
            return new(null,reference,fields.ToArray()) { Partial=true, Opaque=true };
        }
        reference+=" · "+spec.Name;
        if (spec.TextLimit>0)
        {
            int end=body.IndexOf((byte)0);
            if (end<0) end=body.Length;
            if (body.IsEmpty || end>spec.TextLimit || (id==0xE3E2 && end!=2) ||
                body[..end].IndexOfAnyExceptInRange((byte)32,(byte)126)>=0 ||
                end<body.Length && body[(end+1)..].IndexOfAnyExcept((byte)0,(byte)255)>=0)
                throw Invalid(id,"invalid ASCII length, content or padding");
            fields.Add(new(spec.Name,0,32,body.Length*8,false,null,"",end==0 ? FieldValidity.Unavailable : FieldValidity.Valid)
                { Meaning=Encoding.ASCII.GetString(body[..end]),IsText=true });
            return new(null,reference,fields.ToArray());
        }
        if (body.Length<spec.Bytes || fast && body.Length!=spec.Bytes)
            throw Invalid(id,$"expected {spec.Bytes} data bytes, received {body.Length}");
        // Single-frame firmware may send a short DLC or pad the register out to eight bytes.
        // Undocumented bytes remain visible and are counted as limited coverage.
        bool partial=false;
        if (body.Length>spec.Bytes && body[spec.Bytes..].IndexOfAnyExcept((byte)0)>=0)
        {
            var tail=body[spec.Bytes..];
            fields.Add(new("Trailing bytes (hex)",0,32+spec.Bytes*8,tail.Length*8,false,null,"",FieldValidity.Valid)
                { Meaning=Convert.ToHexString(tail),IsText=true });
            partial=true;
        }
        int? instance=null;
        string context=id switch {
            0x0381=>$"B{body[0]} C{body[1]}",
            >=0xDF00 and <=0xDF13 when spec.Parts.Length>0 && spec.Parts[0].Key=>$"Ch {body[0]}",
            0x0100 or 0x0101 or 0x0102 or 0x0103=>$"ID {body[0]}",
            _=>""
        };
        if (role=="Directed write") context="Write "+context;
        context=(context.Length>0 ? context.TrimEnd()+" · " : "")+$"0x{id:X4}";
        int offset=32;
        foreach (var part in spec.Parts)
        {
            int bit=offset;
            offset+=part.Width;
            if (part.Name.Length==0) continue;
            double scale=part.Scale;
            if (id is 0xDF09 or 0xDF0E or 0xDF0F or 0xDF10 && part.Width==32)
                scale=Math.Pow(10,(sbyte)body[1]);
            var value=SensorDecoder.Read(data,part.Name,bit,part.Width,scale,part.Unit,part.Signed,flags:true);
            uint raw=(uint)value.Raw;
            if (part.Key)
            {
                if (part.Width==8) instance??=(int)raw;
                reference+=part.Width==16 ? $" · 0x{raw:X4}" : $" · {part.Name} {raw}";
            }
            if (raw==part.NA)
            {
                string? special=id switch {
                    0x0214 or 0x0224 when !directed=>"Internal limit",
                    0xEDE6=>"Charger maximum",_=>null
                };
                value=value with { Value=null, Meaning=special, IsText=special!=null,
                    Validity=special==null ? FieldValidity.Unavailable : FieldValidity.Valid };
            }
            else if (value.Value<part.Min || value.Value>part.Max)
                value=value with { Value=null,Validity=FieldValidity.Unknown };
            else
            {
                string? label=(id,bit) switch {
                    (1 or 2,32)=>VictronRegisters.Find((int)raw)?.Title ?? $"0x{raw:X4}",
                    (1,48)=>raw==65535 ? "0xFFFF · Single register" : $"0x{raw:X4}",
                    (2,48)=>Acknowledgement((int)raw,BinaryPrimitives.ReadUInt16LittleEndian(body)),
                    (0x0100,40)=>$"0x{raw:X4}",
                    _=>part.Label?.Invoke(raw)
                };
                if (label!=null) value=value with { Meaning=label };
            }
            fields.Add(value with { DisplayContext=context });
        }
        return new(instance,reference,fields.ToArray()) { Partial=partial };
    }

    private static FormatException Invalid(int id,string reason) =>
        new($"Victron VREG 0x{id:X4} · {reason}.");

    private static string Acknowledgement(int code,int target)
    {
        string reason=(code>>8) switch {
            0=>"ACK",0x80=>"NACK · Unsupported register",0x81=>"NACK · Unsupported request",
            0x82=>"NACK · Unsupported command",0x83=>"NACK · Invalid value or command",
            0x85=>"NACK · No resources",0x86=>"NACK · Not initialized",
            0xC0 when code==0xC001 && target is 0x0200 or 0x0214 or 0x0224=>"NACK · Another panel has control",
            >=128=>"NACK",_=>"ACK"
        };
        return $"0x{code:X4} · {reason}";
    }
}
