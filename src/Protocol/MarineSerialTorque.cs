using System;
using System.Collections.Generic;
using static Nmea.Diagnostics.VesselSystem;

namespace Nmea.Diagnostics;

public static partial class MarineSerial
{
    static int TorqueSize(ReadOnlySpan<byte> b,bool idle)
    {
        if(b[0]!=0xac || b.Length>130 || b[1..].Contains((byte)0xac))return -1;
        int end=b.IndexOf((byte)0xad);
        return end<0?0:end+1;
    }

    sealed class Torque:IMarineDecoder
    {
        // Motor replies have no request identifier. Only match the immediately
        // preceding validated telemetry request from this same uninterrupted lane.
        MarinePacket? request;
        byte pending;
        public DecodedPacket Decode(MarinePacket p)
        {
            var previous=request;
            request=null;
            var raw=p.Data;
            if(raw.Length is <5 or >130 || TorqueSize(raw,false)!=raw.Length)
                return DecodedPacket.Reject("Invalid TQ Bus envelope");
            byte[] data=new byte[64];
            int count=0;
            for(int i=1;i<raw.Length-1;i++)
            {
                if(count>=data.Length)return DecodedPacket.Reject("TQ Bus frame too large");
                byte octet=raw[i];
                if(octet==0xae)
                {
                    if(++i>=raw.Length-1 || raw[i] is <0x2c or >0x2e)return DecodedPacket.Reject("Invalid TQ Bus escape");
                    octet=(byte)(raw[i]^0x80);
                }
                data[count++]=octet;
            }
            if(count<3 || Maxim(data.AsSpan(0,count-1))!=data[count-1])return DecodedPacket.Reject("TQ Bus CRC mismatch");
            const string kind="Torqeedo TQ Bus";
            string source="TQ display";
            string definition=$"TQ Bus · address {data[0]:X2} · message {data[1]:X2}";
            List<MarineValue> values=[];
            void Add(VesselSystem system,string metric,string title,string unit,double value,bool alarm=false)
            {
                var reading=MarineInput.Reading(p,system,source,metric,title,unit,value,definition:definition,alarm:alarm);
                if(previous!=null && data[0]==0)reading=reading with {Frames=[previous.Sequence,p.Sequence]};
                values.Add(reading);
            }
            void Flag(string key,string name,bool on,bool alarm=false)=>
                Add(Propulsion,key,name,"",on?1:0,on && alarm);
            void Motor(int rpm,int watts,double voltage,double current,double pcb,double stator)
            {
                Add(Propulsion,"engine.rpm","Motor speed","rpm",rpm);
                Add(Propulsion,"motor.power","Motor power","W",watts);
                Add(Propulsion,"motor.voltage","Motor voltage","V",voltage);
                Add(Propulsion,"motor.current","Motor current","A",current);
                Add(Propulsion,"motor.pcbTemp","Inverter board","°C",pcb);
                Add(Propulsion,"motor.statorTemp","Stator","°C",stator);
            }
            switch(data[0],data[1])
            {
                case (0x20,0x41):
                    if(count!=30)return DecodedPacket.Reject("Invalid TQ display state length");
                    int flags=Big(data,2);
                    bool Set(int bit)=>(flags&(1<<bit))!=0;
                    if(Set(9) && data[16]>100)return DecodedPacket.Reject("Invalid TQ battery state of charge");
                    Add(Propulsion,"motor.error","System error","",data[5],data[5]!=0);
                    Flag("motor.tempWarning","Temperature warning",Set(8),true);
                    Flag("motor.batteryLow","Battery nearly empty",Set(10),true);
                    Flag("motor.charging","Battery charging",Set(11));
                    Motor((short)Big(data,12),Big(data,10),Big(data,6)*.01,Big(data,8)*.1,data[14],data[15]);
                    if(Set(9))Add(Batteries,"battery.soc","State of charge","%",data[16]);
                    Add(Batteries,"battery.voltage","Battery voltage","V",Big(data,17)*.01);
                    Add(Batteries,"battery.current","Battery current","A",Big(data,19)*.1);
                    if(Set(13))Add(Navigation,"navigation.sog","GPS speed","kn",Big(data,21)*.01);
                    if(Set(14))Add(Propulsion,"motor.range","Remaining range","NM",Big(data,23)*.1);
                    if(Set(15))Add(Batteries,"battery.timeRemaining","Remaining runtime","h",Big(data,25)/60d);
                    return new(kind,$"Display · {(short)Big(data,12)} rpm · {Big(data,10)} W",values);
                case (0x20,0x42):
                    if(count!=13)return DecodedPacket.Reject("Invalid TQ display setup length");
                    Add(Propulsion,"motor.model","Motor type code","",data[3]);
                    Add(Propulsion,"motor.firmware","Motor firmware code","",Big(data,4));
                    if((data[2]&1)!=0)Add(Batteries,"battery.capacity","Battery capacity","Ah",Big(data,6));
                    return new(kind,"Display · equipment settings",values);
                case (0x30,1 or 3) when count==3:
                    request=p;
                    pending=data[1];
                    return new(kind,pending==1?"Observed motor status request":"Observed motor measurement request",[]);
                case (0,0) when previous!=null && previous.Sequence+1==p.Sequence && previous.Network==p.Network &&
                    p.Utc>=previous.Utc && (p.Utc-previous.Utc).TotalMilliseconds<=100:
                    source="TQ motor";
                    definition=$"TQ Bus · observed motor response to {pending:X2} · frame {previous.Sequence}";
                    if(pending==3 && count==15)
                    {
                        Motor((short)Big(data,2),Big(data,4),Big(data,6)*.01,Big(data,8)*.1,
                            (short)Big(data,10)*.1,(short)Big(data,12)*.1);
                        return new(kind,$"Motor · {(short)Big(data,2)} rpm · {Big(data,4)} W",values);
                    }
                    if(pending==1 && count==6)
                    {
                        int errors=Big(data,3);
                        Add(Propulsion,"motor.errors","Motor error flags","",errors,errors!=0);
                        Flag("motor.emergencyStop","Emergency stop",(data[2]&4)!=0,true);
                        Flag("motor.running","Motor running",(data[2]&8)!=0);
                        Flag("motor.limited","Power limited",(data[2]&0x33)!=0);
                        Flag("motor.overCurrent","Overcurrent",(errors&1)!=0,true);
                        Flag("motor.stalled","Blocked motor",(errors&2)!=0,true);
                        Flag("motor.overTemp","Thermal shutdown",(errors&0xc0)!=0,true);
                        Flag("motor.timeout","Bus timeout",(errors&0x100)!=0,true);
                        return new(kind,$"Motor status · errors 0x{errors:X4}",values);
                    }
                    return DecodedPacket.Reject("Unexpected TQ motor response length");
                default:
                    return new(kind,$"Address {data[0]:X2} · message {data[1]:X2} · raw",[]);
            }
        }
    }
}
