using System;
using System.Collections.Generic;

namespace Nmea.Diagnostics;

public static partial class PowerSerial
{
    // A Pylon reply substitutes the return code for CID2. Never infer the
    // requested operation from the byte count or from another unit's traffic.
    sealed class Pylon:IMarineDecoder
    {
        MarinePacket? pending;
        byte unit,command,target;
        public DecodedPacket Decode(MarinePacket packet)
        {
            var previous=pending;
            pending=null;
            ReadOnlySpan<byte> b=packet.Data;
            if(b.Length is <18 or >4096 || b[0]!='~' || b[^1]!=13 || !TryHex(b[1..^1],out var decoded))
                return DecodedPacket.Reject("Invalid Pylontech ASCII envelope");
            int length=Be(decoded.AsSpan(4));
            if((length&4095)!=b.Length-18 || ((length+(length>>4)+(length>>8)+(length>>12))&15)!=0)
                return DecodedPacket.Reject("Pylontech payload length or length checksum");
            if(((Sum(b[1..^5])+Be(decoded.AsSpan(decoded.Length-2)))&65535)!=0)
                return DecodedPacket.Reject("Pylontech ASCII checksum");
            if(decoded[0]!=0x20 || decoded[2]!=0x46)return DecodedPacket.Reject("Expected Pylontech LV version 20, CID1 46");
            byte address=decoded[1],code=decoded[3];
            ReadOnlySpan<byte> info=decoded.AsSpan(6,decoded.Length-8);
            if(code is 0x42 or 0x44 or 0x92)
            {
                if(info.Length>1)return DecodedPacket.Reject("Unsupported Pylontech request length");
                pending=packet;unit=address;command=code;target=info.Length==1?info[0]:address;
                return new(Label(packet.Protocol),$"Pylontech {unit} · request {command:X2}",[]);
            }
            if(code is >0 and <0x40)return DecodedPacket.Reject($"Pylontech {address} · error 0x{code:X2}");
            if(code!=0)return new(Label(packet.Protocol),$"Pylontech {address} · command 0x{code:X2}",[]);
            if(!Consecutive(previous,packet) || address!=unit)
                return new(Label(packet.Protocol),$"Pylontech {address} · reply without a supported request",[]);
            string source=$"Pylontech {address}";
            string definition=$"Pylontech LV · CID2 0x{command:X2}";
            long seq=previous!.Sequence;
            if(command==0x92)
            {
                if(info.Length!=10 || target!=255 && info[0]!=target)return DecodedPacket.Reject("Pylontech management fields");
                var values=new Output(packet,source,definition);
                values.Add("battery.chargeVoltageLimit","Charge voltage limit","V",Be(info[1..])*.001,request:seq);
                values.Add("battery.dischargeVoltageLimit","Discharge voltage limit","V",Be(info[3..])*.001,request:seq);
                values.Add("battery.chargeCurrentLimit","Charge current limit","A",SignedBe(info[5..])*.1,request:seq);
                values.Add("battery.dischargeCurrentLimit","Discharge current limit","A",SignedBe(info[7..])*.1,request:seq);
                values.Add("battery.chargeEnabled","Charging enabled","",info[9]>>7,request:seq);
                values.Add("battery.dischargeEnabled","Discharging enabled","",(info[9]>>6)&1,request:seq);
                return values.Packet();
            }
            if(info.Length<3 || target!=255 && info[1]!=target)return DecodedPacket.Reject("Pylontech module mismatch");
            var rest=info[2..];
            if(command==0x44)
            {
                var values=new Output(packet,source,definition);
                int cells=rest[0];
                if(cells is <1 or >32 || rest.Length<cells+2)return DecodedPacket.Reject("Pylontech cell alarms");
                int probes=rest[1+cells];
                if(probes>16 || rest.Length!=2+cells+probes+8)return DecodedPacket.Reject("Pylontech alarm fields");
                for(int i=1;i<=cells;i++)
                    values.Add("battery.alarm",$"Cell {i} alarm","",rest[i],rest[i]!=0,request:seq);
                for(int i=0;i<probes;i++)
                {
                    int alarm=rest[2+cells+i];
                    values.Add("battery.alarm",$"Temperature {i+1} alarm","",alarm,alarm!=0,request:seq);
                }
                string[] titles=["Charge current","Module voltage","Discharge current"];
                for(int i=0;i<3;i++)
                {
                    int alarm=rest[rest.Length-8+i];
                    values.Add("battery.alarm",titles[i]+" alarm","",alarm,alarm!=0,request:seq);
                }
                for(int i=0;i<5;i++)values.Add("battery.status",$"Status {i+1}","flags",rest[rest.Length-5+i],request:seq);
                return values.Packet();
            }

            // In a group reply the second byte is a count. Some packs instead
            // answer FF with one module and its ID. Distinguish by actual payload.
            List<MarineValue> signals=[];
            int modules=0;
            while(rest.Length>0)
            {
                if(++modules>16 || rest[0] is <1 or >32)return DecodedPacket.Reject("Pylontech cell count");
                int cells=rest[0],tempIndex=1+2*cells;
                if(rest.Length<=tempIndex || rest[tempIndex]>16)return DecodedPacket.Reject("Pylontech temperature count");
                int probes=rest[tempIndex],offset=tempIndex+1+2*probes;
                if(rest.Length<offset+11 || rest[offset+6] is not (2 or 4))return DecodedPacket.Reject("Pylontech capacity fields");
                int size=offset+(rest[offset+6]==4?17:11);
                if(rest.Length<size)return DecodedPacket.Reject("Truncated Pylontech extended capacity");
                bool group=modules>1 || rest.Length>size;
                if(group && (target!=255 || info[1] is <2 or >16))return DecodedPacket.Reject("Unexpected Pylontech module data");
                var values=new Output(packet,group?source+" · module "+modules:source,definition);
                for(int i=0;i<cells;i++)values.Cell(i+1,Be(rest[(1+2*i)..]),seq);
                for(int i=0;i<probes;i++)
                    values.Add("battery.temperature",$"Temperature {i+1}","°C",(SignedBe(rest[(tempIndex+1+2*i)..])-2731)*.1,request:seq);
                var fields=rest[offset..size];
                double current=SignedBe(fields)*.1,voltage=Be(fields[2..])*.001;
                values.Add("battery.current","Bank current","A",current,request:seq);
                values.Add("battery.voltage","Bank voltage","V",voltage,request:seq);
                values.Add("battery.power","Battery power","W",voltage*current,request:seq,detail:"Voltage × current");
                int remaining=fields[6]==4?Be24(fields[11..]):Be(fields[4..]);
                int total=fields[6]==4?Be24(fields[14..]):Be(fields[7..]);
                values.Add("battery.remainingCapacity","Remaining capacity","Ah",remaining*.001,request:seq);
                values.Add("battery.capacity","Full capacity","Ah",total*.001,request:seq);
                values.Add("battery.cycles","Cycles","",Be(fields[9..]),request:seq);
                if(total!=0 && remaining<=total)
                    values.Add("battery.soc","State of charge","%",remaining*100d/total,request:seq,detail:"Remaining / full capacity");
                signals.AddRange(values.Packet().Signals);
                rest=rest[size..];
            }
            if(modules>1 && info[1]!=modules)return DecodedPacket.Reject("Truncated Pylontech module list");
            return new(Label(packet.Protocol),$"{source} · {modules} module(s) · {signals.Count} readings",signals);
        }
    }
}
