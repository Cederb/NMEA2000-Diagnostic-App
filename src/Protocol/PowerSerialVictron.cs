using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using static Nmea.Diagnostics.VesselSystem;

namespace Nmea.Diagnostics;

public static partial class PowerSerial
{
    static int Le(ReadOnlySpan<byte> b)=>BinaryPrimitives.ReadUInt16LittleEndian(b);
    static int SignedLe(ReadOnlySpan<byte> b)=>BinaryPrimitives.ReadInt16LittleEndian(b);
    static int Le24(ReadOnlySpan<byte> b)=>Le(b)|(b[2]<<16);

    sealed class VeHex:IMarineDecoder
    {
        readonly record struct Field(string Metric,string Label,string Unit,int Width,double Scale=1,double Offset=0);
        static readonly Dictionary<int,Field> map=new()
        {
            // VE.Direct HEX, BMV-7xx and BlueSolar MPPT. Negative widths are signed.
            [0xed8d]=new("battery.voltage","Bank voltage","V",-2,.01),
            [0xed7d]=new("battery.auxVoltage","Auxiliary voltage","V",-2,.01),
            [0xed8f]=new("battery.current","Bank current","A",-2,.1),
            [0xed8c]=new("battery.current","Bank current","A",-4,.001),
            [0xed8e]=new("battery.power","Battery power","W",-2),
            [0xeeff]=new("battery.consumed","Consumed charge","Ah",-4,.1),
            [0x0fff]=new("battery.soc","State of charge","%",2,.01),
            [0x0ffe]=new("battery.timeRemaining","Time to go","h",2,1d/60),
            [0xed8b]=new("battery.ripple","Battery ripple","V",2,.01),
            [0xedec]=new("battery.temperature","Battery temperature","°C",2,.01,-273.15),
            [0xedbb]=new("solar.voltage","Panel voltage","V",2,.01),
            [0xedbc]=new("solar.power","Solar production","W",4,.01),
            [0xedbd]=new("solar.current","Panel current","A",2,.1),
            [0xedd7]=new("charger.current","Charger current","A",2,.1),
            [0xedd5]=new("charger.voltage","Charger voltage","V",2,.01),
            [0xedd2]=new("solar.maxPower","Peak power today","W",2),
            [0xedd0]=new("solar.maxPowerYesterday","Peak power yesterday","W",2),
            [0xeddd]=new("solar.yield","Lifetime yield","kWh",4,.01),
            [0xeddb]=new("charger.temperature","Charger temperature","°C",-2,.01),
            [0xedda]=new("charger.error","Error code","",1)
        };
        public DecodedPacket Decode(MarinePacket packet)
        {
            ReadOnlySpan<byte> b=packet.Data;
            if(b.Length<5 || b.Length>4096 || b[0]!=':' || b[^1]!=10)return DecodedPacket.Reject("Invalid VE.Direct HEX envelope");
            b=b[..^1];
            if(b[^1]==13)b=b[..^1];
            if(!char.IsAsciiHexDigit((char)b[1]) || !TryHex(b[2..],out var bytes) || bytes.Length==0)
                return DecodedPacket.Reject("VE.Direct HEX digits or length");
            int command=Convert.ToInt32(((char)b[1]).ToString(),16);
            if(((command+Sum(bytes))&255)!=0x55)return DecodedPacket.Reject("VE.Direct HEX checksum");
            if(command==4)return DecodedPacket.Reject("VE.Direct HEX device error");
            // A SET frame could be a request. Only GET replies and Async packets
            // constitute evidence of an actual value.
            if(command is not (7 or 10))return new(Label(packet.Protocol),$"VE.Direct HEX · command {command:X}",[]);
            if(bytes.Length<4)return DecodedPacket.Reject("Missing VE.Direct register or flags");
            int id=Le(bytes);
            string description=$"VE.Direct HEX · 0x{id:X4}";
            if(bytes[2]!=0)return DecodedPacket.Reject($"{description} · flags 0x{bytes[2]:X2}");
            if(command==7 && bytes.Length==4)return new(Label(packet.Protocol),description+" · GET request",[]);
            if(!map.TryGetValue(id,out var field))
                return new(Label(packet.Protocol),description+" · unmapped register",[]);
            if(bytes.Length!=4+Math.Abs(field.Width))return DecodedPacket.Reject(description+" · unexpected register size");
            var data=bytes.AsSpan(3,bytes.Length-4);
            double raw=field.Width switch
            {
                1=>data[0],2=>Le(data),-2=>SignedLe(data),
                4=>BinaryPrimitives.ReadUInt32LittleEndian(data),-4=>BinaryPrimitives.ReadInt32LittleEndian(data),
                _=>throw new InvalidOperationException()
            };
            if(id is 0xedec or 0x0ffe or 0x0fff && raw==65535)return new(Label(packet.Protocol),description+" · unavailable",[]);
            if(id==0x0fff && raw>10000)return DecodedPacket.Reject(description+" · invalid state of charge");
            var values=new Output(packet,"VE.Direct",description);
            values.Add(field.Metric,field.Label,field.Unit,raw*field.Scale+field.Offset,id==0xedda && raw!=0,
                field.Metric.StartsWith("battery.",StringComparison.Ordinal)?Batteries:Electrical);
            return values.Packet(description+" · "+field.Label);
        }
    }

    sealed class Mk:IMarineDecoder
    {
        readonly record struct Calibration(int Sc,int Offset)
        {
            public double Scale=>Math.Abs(Sc)<0x4000?Math.Abs(Sc):1d/(0x8000-Math.Abs(Sc));
            public double Read(int raw)=>Scale*((Sc<0?unchecked((short)raw):raw)+Offset);
        }
        readonly Dictionary<int,Calibration> calibration=[];
        MarinePacket? pending;
        int ram,savedSc;
        bool waitingOffset;

        public DecodedPacket Decode(MarinePacket packet)
        {
            var previous=pending;
            pending=null;
            ReadOnlySpan<byte> b=packet.Data;
            if(b.Length is <4 or >129 || b.Length!=(b[0]&127)+2 || (Sum(b)&255)!=0)
            {
                calibration.Clear();
                return DecodedPacket.Reject("Victron MK length or checksum");
            }
            var body=b[1..^1];
            string kind=Label(packet.Protocol);
            var data=body[1..];
            if(body[0]==0xff)
            {
                if(data[0]=='R')calibration.Clear();
                if(data[0]=='L' && data.Length>=3)
                {
                    if(data[1]==31 && data[2]==31)return new(kind,"VE.Bus LED status unavailable",[]);
                    var values=new Output(packet,"VE.Bus","MK · LEDs");
                    string[] names=["Mains","Absorption","Bulk","Float","Inverter","Overload","Low battery","Temperature"];
                    for(int i=0;i<8;i++)
                    {
                        bool on=(data[1]&(1<<i))!=0,blink=(data[2]&(1<<i))!=0;
                        values.Add("vebus.led",names[i]+" LED","",blink?2:on?1:0,i>=5 && (on || blink),Electrical,
                            detail:"0 off · 1 on · 2 blinking");
                    }
                    return values.Packet("VE.Bus · front panel LEDs");
                }
                if(data[0]=='W' && data.Length>=4)
                {
                    // Winmon CommandGetRAMVarInfo 0x36. Capture the request too,
                    // because a response has no RAM identifier of its own.
                    if(data[1]==0x36)
                    {
                        ram=Le(data[2..]);
                        calibration.Remove(ram);
                        pending=packet;waitingOffset=false;
                        return new(kind,$"VE.Bus · scale request for RAM {ram}",[]);
                    }
                    if(Consecutive(previous,packet))
                    {
                        if(data[1]==0x8e && !waitingOffset)
                        {
                            savedSc=SignedLe(data[2..]);
                            if(data.Length==4)
                            {
                                waitingOffset=true;pending=packet;
                                return new(kind,$"VE.Bus · scale for RAM {ram}",[]);
                            }
                            if(data.Length>=7 && data[4]==0x8f)return Calibrate(kind,SignedLe(data[5..]));
                            if(data.Length==6)return Calibrate(kind,SignedLe(data[4..]));
                        }
                        if(data[1]==0x8f && waitingOffset)return Calibrate(kind,SignedLe(data[2..]));
                    }
                }
                return new(kind,$"Victron MK · interface message 0x{data[0]:X2}",[]);
            }
            if(body[0]==0x41)
            {
                if(data.Length<11)return DecodedPacket.Reject("Truncated VE.Bus limit frame");
                var values=new Output(packet,"VE.Bus","MK · mains limits");
                values.Add("vebus.input","Last active input","",data[4]&3,system:Electrical);
                if((data[4]&8)==0)
                {
                    values.Add("vebus.inputMinimum","Minimum input limit","A",Le(data[5..])*.1,system:Electrical);
                    values.Add("vebus.inputMaximum","Maximum input limit","A",Le(data[7..])*.1,system:Electrical);
                    values.Add("vebus.inputLimit","Actual input limit","A",Le(data[9..])*.1,system:Electrical);
                }
                return values.Packet();
            }
            if(body[0]!=0x20)return new(kind,$"VE.Bus · frame 0x{body[0]:X2}",[]);
            if(data.Length<14 || data[4] is <5 or >12)return DecodedPacket.Reject("Invalid VE.Bus info phase or length");
            return Info(packet,data);
        }

        DecodedPacket Calibrate(string kind,int offset)
        {
            if(ram>8 || savedSc is 0 or -32768 || offset==-32768)
                return new(kind,$"VE.Bus · RAM {ram} outside monitored range or unavailable",[]);
            calibration[ram]=new(savedSc,offset);
            return new(kind,$"VE.Bus · scale and offset learned for RAM {ram}",[]);
        }

        DecodedPacket Info(MarinePacket packet,ReadOnlySpan<byte> d)
        {
            bool dc=d[4]==12;
            string origin=dc?"VE.Bus DC":"VE.Bus L"+Math.Max(1,9-d[4]);
            var output=new Output(packet,origin,"MK · 0x20");
            bool missing=false;
            void Value(int id,string metric,string title,string unit,int raw,int factor=1,VesselSystem system=Electrical)
            {
                if(!calibration.TryGetValue(id,out var cal) || factor==0)
                {
                    output.Add("vebus.raw."+metric,title+" · raw","counts",raw,system:system);
                    missing=true;
                    return;
                }
                double number=id==5?raw*cal.Scale:cal.Read(raw)*factor;
                if(id is 7 or 8)
                {
                    if(number<=0)return;
                    number=10/number;
                }
                output.Add(metric,title,unit,number,system:system,detail:$"RAM {id} · scale {cal.Scale:G6} · offset {cal.Offset}");
            }
            if(dc)
            {
                Value(4,"battery.voltage","Bank voltage","V",Le(d[5..]),system:Batteries);
                // Both DC currents are unsigned 24-bit values with the same offset.
                // Taking their difference cancels that offset.
                Value(5,"battery.current","Bank current","A",Le24(d[10..])-Le24(d[7..]),system:Batteries);
                Value(7,"electrical.frequency","Inverter frequency","Hz",d[13]);
            }
            else
            {
                if(d[3]<=9)output.Add("vebus.state","Inverter state","",d[3],system:Electrical);
                Value(0,"electrical.voltage","Mains voltage","V",Le(d[5..]));
                Value(1,"electrical.current","Mains current","A",Le(d[7..]),d[0]);
                Value(2,"inverter.voltage","Inverter voltage","V",Le(d[9..]));
                Value(3,"inverter.current","Inverter current","A",Le(d[11..]),d[1]);
                Value(8,"electrical.frequency","Mains frequency","Hz",d[13]);
            }
            return output.Packet(missing?origin+" · raw counts until scaling is observed":null);
        }
    }
}
