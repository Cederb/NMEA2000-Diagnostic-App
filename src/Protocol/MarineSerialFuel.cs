using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using static Nmea.Diagnostics.VesselSystem;

namespace Nmea.Diagnostics;

public static partial class MarineSerial
{
    // LLS and DFM COM share the 06 envelope. The operator must select its
    // meaning. A valid checksum cannot tell tank level from cumulative fuel.
    static int FuelSize(ReadOnlySpan<byte> b,bool idle,bool dfm)
    {
        if(b[0] is 10 or 13)return -2;
        if(b[0]==(dfm?'Q':'F'))
        {
            if(b.Length==1)return 0;
            if(b[1]!='=' || b.Length>100)return -1;
            int end=b.IndexOfAny((byte)13,(byte)10);
            return end>=0?end:0;
        }
        if(b[0] is not (0x31 or 0x3e))return -1;
        if(b.Length<3)return 0;
        if(b[2]!=6 && b[2]!=(dfm?0x23:7))return -1;
        if(b[0]==0x31)return b.Length>=4?4:0;
        int length=b[2]==0x23?52:9;
        if(b[2]==7 && b.Length>=5 && Maxim(b[..4])==b[4] &&
            (idle && b.Length==5 || b.Length>=9 && Maxim(b[..8])!=b[8] && b[5] is 0x31 or 0x3e))return 5;
        return b.Length>=length?length:0;
    }

    static DecodedPacket Fuel(MarinePacket p,bool dfm)
    {
        var b=p.Data;
        string protocol=dfm?"DFM COM":"Omnicomm LLS";
        bool ascii=b.Length>1 && b[0]==(dfm?'Q':'F');
        string source=ascii?protocol+" ASCII":b.Length>1?$"{protocol} {b[1]}":protocol;
        string basis=ascii?source:$"{source} · 0x{(b.Length>=3?b[2]:0):X2}";
        var values=new List<MarineValue>();
        void Add(VesselSystem system,string key,string title,string unit,double value,bool tentative=false)
        {
            var reading=MarineInput.Reading(p,system,source,key,title,unit,value,
                definition:basis+(tentative?" · assumed little endian · verify on meter":""));
            values.Add(tentative?reading with {Tentative=true}:reading);
        }

        double temp,total,rate;
        if(ascii)
        {
            if(b.Length>100 || Array.Exists(b,c=>c is <32 or >126))return DecodedPacket.Reject("Invalid fuel ASCII bytes");
            string[] fields=Encoding.ASCII.GetString(b).Split(' ',StringSplitOptions.RemoveEmptyEntries);
            static bool Number(string field,string prefix,out double value)
            {
                value=0;
                return field.StartsWith(prefix,StringComparison.Ordinal) &&
                    double.TryParse(field.AsSpan(prefix.Length),NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture,out value) && double.IsFinite(value);
            }
            static bool Hex(string field,string prefix,int digits,out double value)
            {
                value=0;
                if(field.Length!=prefix.Length+digits || !field.StartsWith(prefix,StringComparison.Ordinal) ||
                    !ushort.TryParse(field.AsSpan(prefix.Length),NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out var n))return false;
                value=n;
                return true;
            }
            if(dfm)
            {
                if(fields.Length!=3 || !Number(fields[0],"Q=",out total) || !Number(fields[1],"B=",out rate) ||
                    !Number(fields[2],"t=",out temp) || temp is <-128 or >127 || total<0 || rate<0)
                    return DecodedPacket.Reject("Expected DFM Q, B and t fields");
            }
            else
            {
                if(fields.Length!=3 || !Hex(fields[0],"F=",4,out rate) || rate>4095 || !Hex(fields[1],"t=",2,out temp) ||
                    !fields[2].EndsWith(".0",StringComparison.Ordinal) || !Hex(fields[2][..^2],"N=",4,out total))
                    return DecodedPacket.Reject("Expected LLS F, t and N fields");
                temp=(sbyte)(byte)temp;
            }
        }
        else
        {
            if(b.Length<4 || FuelSize(b,true,dfm)!=b.Length || Maxim(b.AsSpan(0,b.Length-1))!=b[^1])
                return DecodedPacket.Reject(protocol+" length, command or CRC mismatch");
            if(b[0]==0x31)return new(protocol,$"{source} · observed request 0x{b[2]:X2}",[]);
            if(b.Length==5)return new(protocol,$"{source} · periodic output acknowledgement {b[3]}",[]);
            temp=(sbyte)b[3];
            if(b[2]==0x23)
            {
                rate=Little(b,4)*.05;
                total=BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(7))*.001;
                Add(Propulsion,"dfm.mode","Flow operating mode","",b[6]);
                Add(Propulsion,"dfm.hours","Flow meter engine hours","h",
                    BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(27))/3600d,true);
            }
            else
            {
                total=Little(b,4);
                rate=Little(b,6)*(dfm?.1:1);
            }
        }
        if(dfm)
        {
            if(temp is >=120 and <=123 or >=-128 and <=-125)
            {
                string reason=((int)temp&3) switch {0=>"Meter error",1=>"Meter battery low",2=>"Interference",_=>"Tampering event"};
                return new(protocol,$"{source} · {reason}",[MarineInput.Reading(p,Propulsion,source,"dfm.fault","Fuel meter event",
                    "",null,reason,basis,alarm:true)]);
            }
            Add(Propulsion,"engine.fuelTemp","Fuel temperature","°C",temp);
            Add(Propulsion,"engine.fuelRate","Fuel rate","L/h",rate,!ascii);
            Add(Propulsion,"engine.fuelUsed","Cumulative fuel","L",total,!ascii);
            return new(protocol,$"{source} · {rate:0.##} L/h"+(ascii?"":" · verify byte order"),values);
        }
        Add(Tanks,"tank.temperature","Tank temperature","°C",temp);
        Add(Tanks,"lls.level","Uncalibrated level","counts",total);
        Add(Tanks,"lls.frequency","Sensor frequency","counts",rate);
        return new(protocol,$"{source} · level {total} counts · {temp} °C",values);
    }
}
