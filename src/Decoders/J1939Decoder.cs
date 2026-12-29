using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace Nmea.Diagnostics;

internal static class J1939Decoder
{
    internal static CanReading Signal(EngineLayout layout, EngineField field, string device, Frame frame, ulong bits)
    {
        ulong mask=(1UL<<field.BitLength)-1;
        ulong raw=(bits>>field.BitOffset)&mask;
        string? text=null;
        double? value=null;
        string unit=field.Unit??"";
        if(field.FieldType=="STRING_FIX")
        {
            var bytes=frame.Data.AsSpan().Slice(field.BitOffset/8,field.BitLength/8);
            text=bytes.ContainsAnyExceptInRange((byte)32,(byte)126) ? "Unavailable" : Encoding.ASCII.GetString(bytes);
        }
        else if(field.BitLength>=8 && (raw>>(field.BitLength-8)) is >=251 and var indicator)
        {
            // J1939 reserves entire high-byte ranges, including FE00 and FF00.
            text=indicator switch { 255=>"Unavailable",254=>"Error",251=>"Parameter specific",_=>"Reserved" };
        }
        else if(field.BitLength<8 && raw==mask) text="Unavailable";
        else if(field.LookupEnumeration!=null) text=J1939Catalog.EnumText(field.LookupEnumeration,(int)raw)??"Reserved";
        else if(field.BitLength==2 && raw==2) text="Error / reserved";
        else
        {
            value=raw*field.Resolution+field.Offset;
            switch(unit)
            {
                case "K": value-=273.15; unit="°C"; break;
                case "Pa": value/=1000; unit="kPa"; break;
                case "s" when field.SPN is 235 or 247 or 1033: value/=3600; unit="h"; break;
                case "W" when field.SPN==166: value/=1000; unit="kW"; break;
            }
        }
        return new CanReading(device,field.Name,unit,value,text,null,null,frame)
            { Pgn=layout.PGN, Spn=field.SPN, Tentative=!layout.Complete };
    }

    static readonly string[] Lamps=["Protect","Amber","Stop","MIL"];
    static readonly string[] Modes=[
        "Above normal · severe","Below normal · severe","Erratic data","Voltage high","Voltage low",
        "Current low / open","Current high / short","Mechanical response","Abnormal frequency",
        "Abnormal update rate","Abnormal change","Cause unknown","Device failure","Calibration",
        "Special instructions","Above normal · low","Above normal · moderate","Below normal · low",
        "Below normal · moderate","Network data error","Drift high","Drift low"
    ];

    internal static EngineDiagnostics? Faults(int pgn,ReadOnlySpan<byte> data,string frames,EngineDatabase? database=null)
    {
        // Single-frame DM1/DM2 has two pad bytes. TP length excludes CAN padding.
        if(data.Length==8) data=data[..6];
        if(data.Length<6 || (data.Length-2)%4!=0 || data.IndexOfAnyExcept((byte)255)<0) return null;
        var lamps=new List<string>();
        for(int i=0;i<4;i++)
        {
            int state=(data[0]>>(2*i))&3, flash=(data[1]>>(2*i))&3;
            if(state==1) lamps.Add(Lamps[i]+(flash switch {0=>" slow",1=>" fast",_=>" on"}));
            if(state>=2) lamps.Add(Lamps[i]+" —");
        }
        List<EngineFault> faults=[];
        for(int i=2;i<data.Length;i+=4)
        {
            var b=data.Slice(i,4);
            uint word=BinaryPrimitives.ReadUInt32LittleEndian(b);
            if(word==0)
            {
                if(data.Length!=6) return null;
                break;
            }
            if(word==uint.MaxValue) return null;
            int? spn=(b[3]&128)!=0 ? null : b[0] | b[1]<<8 | (b[2]&0xE0)<<11;
            int fmi=b[2]&31, count=b[3]&127;
            string name=spn==null ? "Legacy CM=1 · raw" :
                J1939Catalog.Parameters.GetValueOrDefault(spn.Value)??database?.Parameter(spn.Value)??"Unlisted SPN";
            string meaning=fmi<Modes.Length ? Modes[fmi] : fmi==31 ? "Condition present" : "Unlisted FMI";
            faults.Add(new(spn,name,fmi,meaning,count==127?null:count,Convert.ToHexString(b)));
        }
        return new(pgn==65227,lamps.Count==0 ? "Lamps off" : string.Join(", ",lamps),faults.ToArray(),0,frames);
    }
}
