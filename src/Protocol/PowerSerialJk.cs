using System;
using System.Buffers.Binary;

namespace Nmea.Diagnostics;

public static partial class PowerSerial
{
    static bool JkCheck(ReadOnlySpan<byte> b)=>b.Length is >=20 and <=4096 && b[0]==0x4e && b[1]==0x57 &&
        Be(b[2..])+2==b.Length && b[^5]==0x68 && b[^4]==0 && b[^3]==0 && (Sum(b[..^2])&0xffff)==Be(b[^2..]);

    sealed class LegacyJk:IMarineDecoder
    {
        public DecodedPacket Decode(MarinePacket packet)
        {
            ReadOnlySpan<byte> b=packet.Data;
            if(!JkCheck(b))return DecodedPacket.Reject("JK 4E57 length, terminator or checksum");
            string source=$"JK {BinaryPrimitives.ReadUInt32BigEndian(b[4..]):X8}";
            var values=new Output(packet,source,"JK 4E57 · read all");
            if(b[8]!=6 || b[10] is not (1 or 2))
                return values.Packet($"{source} · function {b[8]:X2} · no status reply");
            var data=b[11..^9];
            if(data.Length<2 || data[0]!=0x79 || data[1] is 0 or >96 || data[1]%3!=0 || data.Length<2+data[1]+17)
                return DecodedPacket.Reject("JK 4E57 cell table or length");
            uint seen=0;
            for(int i=2;i<2+data[1];i+=3)
            {
                int cell=data[i];
                if(cell is <1 or >32 || (seen&(1u<<(cell-1)))!=0)return DecodedPacket.Reject("JK cell index");
                seen|=1u<<(cell-1);
                values.Cell(cell,Be(data[(i+1)..]));
            }
            var fields=data[(2+data[1])..];
            if(fields[0]!=0x80 || fields[3]!=0x81 || fields[6]!=0x82 || fields[9]!=0x83 ||
                fields[12]!=0x84 || fields[15]!=0x85 || fields[16]>100)
                return DecodedPacket.Reject("Unexpected JK status tags or state of charge");
            for(int i=0;i<3;i++)
            {
                int t=Be(fields[(3*i+1)..]);
                if(t<=199)values.Add(i==0?"battery.mosTemperature":"battery.temperature",i==0?"MOS temperature":$"Temperature {i}","°C",t>99?99-t:t);
            }
            double volts=Be(fields[10..])*.01;
            values.Add("battery.voltage","Bank voltage","V",volts);
            values.Add("battery.soc","State of charge","%",fields[16]);
            // Protocol version C0 selects one of two incompatible signed-current layouts.
            if(fields[^2]==0xc0 && fields[^1] is 0 or 1)
            {
                int raw=Be(fields[13..]);
                double current=(fields[^1]==0?10000-raw:(raw&0x7fff)*((raw&0x8000)!=0?1:-1))*.01;
                values.Add("battery.current","Bank current","A",current);
                values.Add("battery.power","Battery power","W",volts*current);
            }
            if(fields.Length>=33 && fields[17]==0x86 && fields[19]==0x87 && fields[22]==0x89 &&
                fields[27]==0x8a && fields[30]==0x8b)
            {
                values.Add("battery.cycles","Cycles","",Be(fields[20..]));
                int warnings=Be(fields[31..]);
                values.Add("battery.alarm","Warning mask","flags",warnings,warnings!=0);
            }
            return values.Packet();
        }
    }

    sealed class JkPb:IMarineDecoder
    {
        MarinePacket? pending;
        public DecodedPacket Decode(MarinePacket packet)
        {
            var previous=pending;
            pending=null;
            ReadOnlySpan<byte> b=packet.Data;
            if(b.Length is <5 or >255 || b[0] is 0 or >247 || !Rtu(b))return DecodedPacket.Reject("JK-PB RTU unit, length or CRC");
            string origin="JK-PB "+b[0];
            if(b[1]==0x83 && b.Length==5)return DecodedPacket.Reject($"{origin} · FC03 exception {b[2]}");
            if(b[1]!=3)return DecodedPacket.Reject("JK-PB requires FC03");
            if(b.Length==8)
            {
                int first=Be(b[2..]),words=Be(b[4..]);
                if(words is <1 or >125 || first+2*words>65536)return DecodedPacket.Reject("JK-PB address range");
                pending=packet;
                return new(Label(packet.Protocol),$"{origin} · read {words} words at 0x{first:X4}",[]);
            }
            if(b.Length!=5+b[2] || (b[2]&1)!=0 || b[2]==0)return DecodedPacket.Reject("Invalid JK-PB reply length");
            if(!Consecutive(previous,packet) || previous!.Data[0]!=b[0] || 2*Be(previous.Data.AsSpan(4))!=b[2])
                return DecodedPacket.Reject("JK-PB reply needs a matching FC03 request");
            // JK uses byte offsets, even though its request quantity counts 16-bit words.
            int start=Be(previous.Data.AsSpan(2));
            if((start&1)!=0)return DecodedPacket.Reject("Unaligned JK-PB register address");
            var data=b[3..^2];
            var output=new Output(packet,origin,$"JK-PB · FC03 · 0x{start:X4}");
            for(int i=0;i<data.Length;i+=2)
            {
                int addr=start+i,word=Be(data[i..]),signed=SignedBe(data[i..]);
                if(addr is >=0x1200 and <0x1240)
                {
                    output.Cell(1+(addr-0x1200)/2,word,previous.Sequence);
                    continue;
                }
                void Report(string metric,string label,string unit,double value,bool alarm=false)=>
                    output.Add(metric,label,unit,value,alarm,request:previous.Sequence,detail:$"0x{addr:X4}");
                switch(addr)
                {
                    case 0x128a: Report("battery.mosTemperature","MOS temperature","°C",signed*.1);break;
                    case 0x129c: case 0x129e: Report("battery.temperature",addr==0x129c?"Temperature 1":"Temperature 2","°C",signed*.1);break;
                    case 0x12a4: Report("battery.balanceCurrent","Balance current","A",signed*.001);break;
                    case 0x12a6:
                        if((word&255)<=100)Report("battery.soc","State of charge","%",word&255);
                        Report("battery.balanceState","Balance state","",word>>8);
                        break;
                    case 0x12b8:
                        if((word>>8)<=100)Report("battery.soh","State of health","%",word>>8);
                        break;
                }
                if(data.Length-i<4)continue; // Never stitch a partial 32-bit value across replies.
                uint wide=BinaryPrimitives.ReadUInt32BigEndian(data[i..]);
                switch(addr)
                {
                    case 0x1290: Report("battery.voltage","Bank voltage","V",wide*.001);break;
                    case 0x1298: Report("battery.current","Bank current","A",unchecked((int)wide)*.001);break;
                    case 0x12a0: Report("battery.alarm","Alarm mask","flags",wide,wide!=0);break;
                    case 0x12a8: Report("battery.remainingCapacity","Remaining capacity","Ah",wide*.001);break;
                    case 0x12ac: Report("battery.capacity","Full capacity","Ah",wide*.001);break;
                    case 0x12b0: Report("battery.cycles","Cycles","",wide);break;
                }
            }
            if(start<=0x1290 && start+data.Length>=0x129c)
            {
                double voltage=BinaryPrimitives.ReadUInt32BigEndian(data[(0x1290-start)..])*.001;
                double current=BinaryPrimitives.ReadInt32BigEndian(data[(0x1298-start)..])*.001;
                output.Add("battery.power","Battery power","W",voltage*current,request:previous.Sequence,detail:"Voltage × current in this reply");
            }
            return output.Packet();
        }
    }
}
