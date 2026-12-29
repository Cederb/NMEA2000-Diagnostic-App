using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using static Nmea.Diagnostics.VesselSystem;

namespace Nmea.Diagnostics;

// FC01–04 reads only. The decoder validates entire request/reply pairs again on replay.
public sealed class ModbusMeter : IMarineDecoder
{
    public static readonly IReadOnlyDictionary<string,string> Units=new Dictionary<string,string>
    {
        ["battery.voltage"]="V",["battery.current"]="A",["battery.soc"]="%",["battery.power"]="W",
        ["solar.power"]="W",["shore.power"]="W",["generator.power"]="W",["inverter.power"]="W",
        ["alternator.power"]="W",["charger.power"]="W",["load.power"]="W",["electrical.frequency"]="Hz"
    };
    // RTU uses a low-byte-first CRC over address, function and payload.
    static ushort Crc(ReadOnlySpan<byte> bytes)
    {
        ushort crc=0xffff;
        foreach(byte b in bytes)
        {
            crc^=b;
            for(int bit=0;bit<8;bit++)crc=(ushort)((crc>>1)^((crc&1)!=0?0xa001:0));
        }
        return crc;
    }
    public static bool ValidRtuCrc(ReadOnlySpan<byte> message)=>message.Length>=4 && Crc(message)==0;
    public static void Validate(MeterRegister meter)=>Plan(meter);
    public static ModbusMap Plan(MeterRegister meter)
    {
        bool rtu=meter.SerialRtu || meter.RtuOverTcp;
        if(meter.SerialRtu && meter.RtuOverTcp || meter.MonitorOnly && !rtu)
            throw new ArgumentException("Listen only requires serial RTU or a transparent RTU tunnel.");
        if(meter.Map is {} csv)
        {
            var map=ModbusMap.Parse(csv);
            if(map.ObserveAll && !meter.MonitorOnly)throw new ArgumentException("Observe all requires Listen only. Select an explicit register map to poll.");
            if(rtu && map.Points.Any(p=>p.Unit>247))throw new ArgumentException("All RTU unit IDs must be in 1–247.");
            return map;
        }
        if(meter.Unit==0 || string.IsNullOrEmpty(meter.Metric) || !Units.TryGetValue(meter.Metric,out var symbol) ||
            !double.IsFinite(meter.Scale) || meter.Scale==0 || Math.Abs(meter.Scale)>1e6)
            throw new ArgumentException("Select unit 1–255, a metric and a nonzero register scale.");
        if(rtu && meter.Unit>247)throw new ArgumentException("Select an RTU unit from 1 to 247.");
        return ModbusMap.Single(meter,symbol);
    }

    public static bool MatchRead(ReadOnlySpan<byte> command,ModbusMap map,bool passive,out ModbusRead read)
    {
        read=default;
        if(command.Length!=6 || command[0]==0 || command[1] is <1 or >4)return false;
        var block=new ModbusRead(command[0],command[1],BinaryPrimitives.ReadUInt16BigEndian(command[2..]),
            BinaryPrimitives.ReadUInt16BigEndian(command[4..]));
        if(block.Count==0 || block.Count>(block.Function<=2?2000:125) || block.Count+block.Address>65536)return false;
        if(!passive && !map.Blocks.Contains(block))return false;
        if(passive && (block.Unit>247 || !map.ObserveAll && !map.Points.Any(block.Covers)))return false;
        read=block;
        return true;
    }

    public static int RtuReadCount(ReadOnlySpan<byte> request,MeterRegister meter,out int index)
    {
        index=0;
        var map=Plan(meter);
        if(request.Length!=8 || !ValidRtuCrc(request) || !MatchRead(request[..6],map,meter.MonitorOnly,out var read))return 0;
        if(!map.ObserveAll)index=map.Points.First(read.Covers).Address-read.Address;
        return read.Count;
    }

    public static byte[] Request(ushort transaction,MeterRegister meter,int block=0)
    {
        var map=Plan(meter);
        if((uint)block>=map.Blocks.Count)throw new ArgumentException("Choose a mapped Modbus read block.");
        var b=map.Blocks[block];
        byte[] command=[b.Unit,b.Function,(byte)(b.Address>>8),(byte)b.Address,(byte)(b.Count>>8),(byte)b.Count];
        if(meter.RtuOverTcp || meter.SerialRtu)
        {
            ushort crc=Crc(command);
            return [..command,(byte)crc,(byte)(crc>>8)];
        }
        return [(byte)(transaction>>8),(byte)transaction,0,0,0,6,..command];
    }

    MeterRegister? previous;
    ModbusMap? plan;
    readonly Dictionary<byte,Queue<double>> latencyByUnit=[];
    string Timing(byte unit,double? ms,bool active)
    {
        if(ms is not (>=0 and <=60000))return "";
        if(!active)return $" · observed gap {ms:0.##} ms";
        if(!latencyByUnit.TryGetValue(unit,out var times))latencyByUnit.Add(unit,times=new Queue<double>());
        if(times.Count==32)times.Dequeue();
        times.Enqueue(ms.Value);
        return $" · {ms:0.##} ms · last {times.Count} avg {times.Average():0.##} / max {times.Max():0.##} ms";
    }
    public DecodedPacket Decode(MarinePacket packet)
    {
        if(packet.Register is not {} meter)return DecodedPacket.Reject("Modbus register required");
        try
        {
            if(meter!=previous)
            {
                plan=Plan(meter);
                previous=meter;
                latencyByUnit.Clear();
            }
        }
        catch(ArgumentException e){return DecodedPacket.Reject(e.Message);}
        var map=plan!;
        ReadOnlySpan<byte> data=packet.Data;
        bool rtu=meter.SerialRtu || meter.RtuOverTcp;
        string transport=meter.SerialRtu?"Modbus RTU · USB-RS485 · "+(meter.MonitorOnly?"observed":"polled"):
            meter.RtuOverTcp?(meter.MonitorOnly?"Modbus RTU over TCP · observed":"Modbus RTU over TCP"):"Modbus TCP";
        ReadOnlySpan<byte> command,reply;
        if(rtu)
        {
            if(data.Length is <13 or >263 || !ValidRtuCrc(data[..8]) || !ValidRtuCrc(data[8..]))
                return DecodedPacket.Reject("Modbus RTU length or CRC mismatch");
            command=data[..6];reply=data[8..^2];
        }
        else
        {
            if(data.Length is <21 or >271 || !data[..4].SequenceEqual(data[12..16]) ||
                data[2]!=0 || data[3]!=0 || data[4]!=0 || data[5]!=6 ||
                BinaryPrimitives.ReadUInt16BigEndian(data[16..])!=data.Length-18)
                return DecodedPacket.Reject("Invalid Modbus TCP length, protocol or transaction");
            command=data[6..12];reply=data[18..];
        }
        if(!MatchRead(command,map,meter.MonitorOnly,out var read) || reply[0]!=read.Unit)
            return DecodedPacket.Reject("Modbus request, address or unit mismatch");
        if(reply.Length==3 && reply[1]==(read.Function|0x80))
        {
            string reason=reply[2] switch {1=>"illegal function",2=>"illegal address",3=>"illegal value",4=>"device failure",
                5=>"acknowledged",6=>"device busy",10=>"gateway path unavailable",11=>"target did not respond",_=>"device exception"};
            return DecodedPacket.Reject($"{read} · Modbus exception {reply[2]} ({reason}){Timing(read.Unit,packet.ModbusLatencyMs,!meter.MonitorOnly)}");
        }
        if(reply[1]!=read.Function || reply[2]!=read.ByteCount || reply.Length!=3+read.ByteCount)
            return DecodedPacket.Reject("Invalid Modbus function or byte count");
        string origin=$"Unit {read.Unit}";
        string detail=$"{read}{Timing(read.Unit,packet.ModbusLatencyMs,!meter.MonitorOnly)}";
        if(map.ObserveAll)
        {
            var activity=MarineInput.Reading(packet,Other,origin,$"modbus.fc{read.Function:D2}",$"Last FC{read.Function:D2} read","",
                null,$"{read.Address} · count {read.Count}",transport+" · "+detail);
            return new(transport,detail,[activity]);
        }
        List<MarineValue> signals=[];
        foreach(var p in map.Points)
        {
            if(!read.Covers(p))continue;
            int offset=p.Address-read.Address;
            ReadOnlySpan<byte> payload=reply[3..];
            ulong bits;
            if(p.Type=="BOOL")bits=(ulong)(payload[offset/8]>>(offset%8)&1);
            else
            {
                bits=Assemble(payload.Slice(offset*2,p.Width*2),p.Order);
                if(p.Type.StartsWith("BIT",StringComparison.Ordinal))bits=bits>>int.Parse(p.Type[3..],CultureInfo.InvariantCulture)&1;
            }
            double raw=p.Type switch
            {
                "S16"=>(short)bits,"S32"=>(int)bits,"S64"=>(long)bits,"F32"=>BitConverter.UInt32BitsToSingle((uint)bits),
                "F64"=>BitConverter.UInt64BitsToDouble(bits),_=>bits
            };
            string rawText=p.Type switch {"U64"=>bits.ToString(CultureInfo.InvariantCulture),"S64"=>((long)bits).ToString(CultureInfo.InvariantCulture),
                _=>raw.ToString("R",CultureInfo.InvariantCulture)};
            double value=raw*p.Scale+p.Offset;
            if(!double.IsFinite(value))return DecodedPacket.Reject($"{read} · Non-finite {p.Metric}");
            bool alarm=false,missing=false;
            string? state=null;
            if(p.States!="")
            {
                foreach(string pair in p.States.Split('|'))
                {
                    var item=pair.Split('=');
                    if(!long.TryParse(rawText,NumberStyles.Integer,CultureInfo.InvariantCulture,out long n) ||
                        n!=long.Parse(item[0],CultureInfo.InvariantCulture))continue;
                    alarm=item[1].StartsWith('!');missing=item[1].StartsWith('?');
                    state=item[1].TrimStart('!','?');break;
                }
            }
            if(p.Type is "S64" or "U64" && p.Scale==1 && p.Offset==0 && Math.Abs(raw)>=9007199254740992d)
                state??=(rawText+" "+p.Symbol).Trim();
            var system=p.Metric.Split('.')[0] switch {"battery"=>Batteries,"generator"=>Generators,"tank"=>Tanks,"engine"=>Propulsion,
                "switch"=>Switching,"wind" or "weather"=>Weather,"hvac" or "modbus"=>Other,_=>Electrical};
            string source=meter.Map==null?$"{origin} · register {p.Address}":origin;
            string definition=$"{transport} · {detail} · address {p.Address} · {p.Type} {p.Order} · {rawText} × {p.Scale} + {p.Offset}";
            signals.Add(MarineInput.Reading(packet,system,source,p.Metric,p.Metric,p.Symbol,missing?null:value,state,definition,alarm,
                missing?FieldValidity.Unavailable:FieldValidity.Valid));
        }
        return new(transport,detail+" · "+(signals.Count==1?signals[0].Display:$"{signals.Count} fields"),signals);
    }

    static ulong Assemble(ReadOnlySpan<byte> data,string order)
    {
        ulong result=0;
        for(int word=0;word<data.Length/2;word++)
        {
            int at=order is "LE" or "SWAP"?data.Length-2-word*2:word*2;
            ushort part=order is "LE" or "BYTE"?BinaryPrimitives.ReadUInt16LittleEndian(data[at..]):
                BinaryPrimitives.ReadUInt16BigEndian(data[at..]);
            result=result<<16 | part;
        }
        return result;
    }
}
