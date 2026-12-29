using System;
using System.Buffers.Binary;

namespace Nmea.Diagnostics;

internal sealed partial class BatteryFrame
{
    void Rec()
    {
        switch (Id)
        {
            case 0x31:
                Totals(Be(2)/100d,(short)Be(4)*0.02,Data[0]*0.5);
                Number("SOH",Data[1]*0.5,"%");
                Label("Error code",Data[6].ToString(),Data[6]!=0);
                Number("Error channel",Data[7]);
                break;
            case 0x32:
                for (int i=0;i<8;i++) Number($"Sensor {i+1}",(sbyte)Data[i],"°C");
                break;
            case 0x37: Limits(true); break;
            case 0x38:
                Number("Capacity",Be(0),"Ah");
                Number("BMS temperature",(sbyte)Data[2],"°C");
                Label("Outputs",$"0x{Data[3]:X2}");
                break;
            default:
                for (int i=0;i<4;i++) Cell(4*((int)Id-0x33)+i+1,Be(2*i));
                break;
        }
    }

    void Vesc()
    {
        device = $"VESC · {(byte)Id}";
        uint packet = Id >> 8;
        switch (packet)
        {
            case 38: case 39: case 40:
                float a = BinaryPrimitives.ReadSingleBigEndian(Data);
                float b = BinaryPrimitives.ReadSingleBigEndian(Data[4..]);
                if (!float.IsFinite(a) || !float.IsFinite(b)) { Error = "Invalid VESC sample"; return; }
                Number(packet switch { 38=>"Voltage",39=>"Current",_=>"Charge counter" },a,
                    packet switch {38=>"V",39=>"A",_=>"Ah"});
                Number(packet switch { 38=>"Charger voltage",39=>"IC current",_=>"Energy counter" },b,
                    packet switch {38=>"V",39=>"A",_=>"Wh"});
                break;
            case 41: case 43:
                int offset = Data[0], count = Data[1];
                if (offset >= count || offset+(Data.Length-2)/2 > count) { Error = "Invalid VESC group"; return; }
                Number(packet==41 ? "Cell count" : "Sensor count",count);
                for (int i=2;i<Data.Length;i+=2)
                {
                    if (packet==41) Cell(offset+i/2,(short)Be(i));
                    else Number($"Sensor {offset+i/2}",(short)Be(i)/100d,"°C");
                }
                break;
            case 42:
                for (int i=0;i<Math.Min(56,(int)Data[0]);i++)
                    State($"Cell {i+1:00} balancing",(Data[7-i/8] & (1<<(i%8)))!=0);
                break;
            case 45:
                Extremes((short)Be(2),(short)Be(0));
                Number("SOC",Data[4]*100d/255,"%");
                Number("SOH",Data[5]*100d/255,"%");
                Number("Highest temperature",(sbyte)Data[6],"°C");
                State("Charging",(Data[7]&1)!=0);
                State("Balancing",(Data[7]&2)!=0);
                State("Charge allowed",(Data[7]&4)!=0);
                break;
        }
    }

    void Orion()
    {
        uint sum = Id+8;
        foreach (byte value in Data[..7]) sum += value;
        if ((byte)sum != Data[7]) { Error = "Orion checksum mismatch"; return; }
        int index = Data[0]+1;
        Cell(index,Be(1)/10d);
        Number($"Cell {index:00} resistance",(Be(3)&0x7FFF)/100d,"mΩ");
        Number($"Cell {index:00} open voltage",Be(5)/10d,"mV");
        State($"Cell {index:00} shunt",(Be(3)&0x8000)!=0);
    }
}
