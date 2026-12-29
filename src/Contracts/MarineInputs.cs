using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Nmea.Diagnostics;

// One real input per network. Decoder instances belong to a single input, never to the fleet.
public sealed partial record MarinePacket(string Network,string Protocol,long Sequence,DateTime Utc,byte[] Data)
{
    public uint? CanId { get; init; }
    public bool Extended { get; init; }=true;
    public CanSettings? Can { get; init; }
    public CanFrameFlags Flags { get; init; }
    public int? RemoteDlc { get; init; }
    public const string OperatorStop="Input stopped by operator";
    public string? Gap { get; init; }
    public MeterRegister? Register { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public double? ModbusLatencyMs {get;init;}
}

public sealed record MeterRegister(byte Unit,ushort Address,string Metric,double Scale,bool Signed=false)
{
    public bool RtuOverTcp {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool SerialRtu {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool MonitorOnly {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? Map {get;init;}
    [JsonIgnore]
    public string ReadLabel=>Map==null?"FC03":ModbusMap.Describe(Map);
}

public sealed record DecodedPacket(string Kind,string Summary,IReadOnlyList<MarineValue> Signals,bool Rejected=false)
{
    public static DecodedPacket Reject(string reason)=>new("Rejected",reason,[],true);
}

public interface IMarineDecoder
{
    DecodedPacket Decode(MarinePacket packet);
}

public static class MarineInput
{
    // Decoder-specific Id and EquipmentId are local. Namespace both at the merge boundary.
    public static MarineValue Scope(string network,MarineValue signal)=>signal with
    {
        Network=network, Id=network+"|"+signal.Id, EquipmentId=network+"|"+signal.EquipmentId
    };
    public static MarineValue Reading(MarinePacket packet,VesselSystem system,string source,string metric,
        string label,string unit,double? number,string? text=null,string definition="",bool alarm=false,
        FieldValidity validity=FieldValidity.Valid,int? instance=null)
    {
        string id=$"{source.Length}:{source}:{instance}:{metric}:{label}";
        return new(id,system,metric,label,source,source,packet.Protocol,unit,number,text,null,null,
            0,false,validity,alarm,packet.Utc,packet.Sequence)
        {
            RawHex=Convert.ToHexString(packet.Data),Definition=definition,Frames=[packet.Sequence],Instance=instance
        };
    }
}
