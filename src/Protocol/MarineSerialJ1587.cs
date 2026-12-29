using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using static Nmea.Diagnostics.VesselSystem;

namespace Nmea.Diagnostics;

public static partial class MarineSerial
{
    // At 9600 baud a USB driver can batch several complete messages. A serial
    // read boundary is not a J1708 delimiter. Allow 21 bytes or an idle period
    // before considering only candidates with a valid checksum and PID layout.
    static int J1587Size(ReadOnlySpan<byte> b,bool idle)
    {
        if(b[0] is <128 or >250)return -1;
        if(!idle && b.Length<21)return 0;
        for(int n=Math.Min(21,b.Length);n>=4;n--)
        {
            if(n<b.Length && b[n] is <128 or >250)continue;
            if((Sum(b[..n])&255)==0 && J1587Fields(b[..n],null,null,null))return n;
        }
        return -1;
    }

    static DecodedPacket J1587(MarinePacket p)
    {
        var b=p.Data;
        if(b.Length is <4 or >21 || b[0] is <128 or >250 || (Sum(b)&255)!=0)
            return DecodedPacket.Reject("Invalid J1587 MID, length or J1708 checksum");
        List<MarineValue> values=[];
        List<int> pids=[];
        if(!J1587Fields(b,p,values,pids))return DecodedPacket.Reject("Malformed J1587 PID or diagnostic data");
        return new("J1587",$"MID {b[0]} · PID {string.Join(", ",pids)} · {values.Count} readings",values);
    }

    static bool J1587Fields(ReadOnlySpan<byte> b,MarinePacket? packet,List<MarineValue>? readings,List<int>? ids)
    {
        int end=b.Length-1;
        bool page2=b[1]==255;
        int i=page2?2:1;
        if(i>=end)return false;
        int mid=b[0];
        while(i<end)
        {
            int code=b[i++];
            if(code==255 || code>=192 && i>=end)return false;
            int width=code<128?1:code<192?2:b[i++];
            if(width>end-i)return false;
            int pid=code+(page2?256:0);
            ids?.Add(pid);
            var data=b.Slice(i,width);
            i+=width;
            if(pid==247 && width!=4)return false;
            if(pid==194)
            {
                if(!J1587Faults(data,packet,readings,mid))return false;
                continue;
            }
            if(packet==null || readings==null || page2 || width==0)continue;
            var raw=width==2?Little(data,0):(int)data[0];
            static double C(double fahrenheit)=>(fahrenheit-32)*5/9;
            (VesselSystem system,string metric,string label,string unit,double value) field=pid switch
            {
                91=>(Propulsion,"engine.throttle","Accelerator position","%",raw*.4),
                92=>(Propulsion,"engine.load","Engine load","%",raw*.5),
                94=>(Propulsion,"engine.fuelPressure","Fuel pressure","kPa",raw*3.45),
                96=>(Tanks,"tank.level","Fuel level","%",raw*.5),
                100=>(Propulsion,"engine.oilPressure","Oil pressure","kPa",raw*3.45),
                101=>(Propulsion,"engine.crankcasePressure","Crankcase pressure","kPa",(sbyte)raw*.862),
                102=>(Propulsion,"engine.boost","Boost pressure","kPa",raw*.862),
                109=>(Propulsion,"engine.coolantPressure","Coolant pressure","kPa",raw*.862),
                110=>(Propulsion,"engine.coolantTemp","Coolant temperature","°C",C(raw)),
                111=>(Propulsion,"engine.coolantLevel","Coolant level","%",raw*.5),
                158=>(Batteries,"battery.voltage","Switched voltage","V",raw*.05),
                167=>(Propulsion,"engine.alternatorVoltage","Alternator voltage","V",raw*.05),
                168=>(Batteries,"battery.voltage","Battery voltage","V",raw*.05),
                173=>(Propulsion,"engine.exhaustTemp","Exhaust temperature","°C",C((short)raw*.25)),
                174=>(Propulsion,"engine.fuelTemp","Fuel temperature","°C",C((short)raw*.25)),
                175=>(Propulsion,"engine.oilTemp","Oil temperature","°C",C((short)raw*.25)),
                176=>(Propulsion,"engine.turboOilTemp","Turbo oil temperature","°C",C((short)raw*.25)),
                177=>(Transmission,"transmission.oilTemp","Transmission oil temperature","°C",C((short)raw*.25)),
                183=>(Propulsion,"engine.fuelRate","Fuel rate","L/h",raw*3.785411784/64),
                190=>(Propulsion,"engine.rpm","Engine speed","rpm",raw*.25),
                247=>(Propulsion,"engine.hours","Engine hours","h",BinaryPrimitives.ReadUInt32LittleEndian(data)*.05),
                _=>(Other,"","","",0)
            };
            if(field.system!=Other)readings.Add(MarineInput.Reading(packet,field.system,$"MID {mid}",field.metric,
                field.label,field.unit,field.value,definition:$"J1587 · MID {mid} · PID {pid}"));
        }
        return true;
    }

    static bool J1587Faults(ReadOnlySpan<byte> data,MarinePacket? p,List<MarineValue>? readings,int mid)
    {
        bool active=false;
        List<string>? faults=p==null?null:[];
        for(int i=0;i<data.Length;)
        {
            if(data.Length-i<2)return false;
            int code=data[i++],flags=data[i++];
            bool occurrence=(flags&128)!=0;
            if(occurrence && i==data.Length)return false;
            bool current=(flags&64)==0;
            active|=current;
            if((flags&32)==0)code+=256;
            string type=(flags&48)==48?"SID":"PID";
            faults?.Add($"{(current?"Active":"Inactive")} {type} {code} · FMI {flags&15}"+
                (occurrence?$" · count {data[i]}":""));
            if(occurrence)i++;
        }
        if(p!=null)readings!.Add(MarineInput.Reading(p,Propulsion,$"MID {mid}","engine.dtc","Diagnostic report","",null,
            data.IsEmpty?"No active faults":string.Join(", ",faults!),"J1587 · PID 194 · latest report",alarm:active));
        return true;
    }
}
