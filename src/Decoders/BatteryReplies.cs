namespace Nmea.Diagnostics;

internal sealed partial class BatteryFrame
{
    static readonly string[] Protection =
    [
        "Cell overvoltage","Cell undervoltage","Pack overvoltage","Pack undervoltage",
        "High charge temperature","Low charge temperature","High discharge temperature","Low discharge temperature",
        "Charge overcurrent","Discharge overcurrent","Short circuit","Front end","MOS lock"
    ];
    static readonly string[] DalyLimits = ["High SOC","Low SOC","Voltage spread","Temperature spread"];
    static readonly string[] DalyFaults =
    [
        "Hot charge MOS","Hot discharge MOS","Charge MOS sensor","Discharge MOS sensor",
        "Charge MOS stuck","Discharge MOS stuck","Charge MOS open","Discharge MOS open",
        "Front end","Cell voltage input","Cell temperature sensor","EEPROM","Clock","Precharge",
        "Vehicle communication","Internal communication","Current module","Pack voltage sensing",
        "Short circuit","Low voltage charging lockout"
    ];

    void Daly()
    {
        device = $"Daly · {(byte)Id:X2}";
        switch ((byte)(Id>>16))
        {
            case 0x90:
                Totals(Be(0)/10d,(Be(4)-30000)/10d,Be(6)/10d);
                Number("Measured voltage",Be(2)/10d,"V");
                break;
            case 0x91:
                Extremes(Be(0),Be(3));
                Number("Highest cell index",Data[2]);
                Number("Lowest cell index",Data[5]);
                break;
            case 0x92: Temps(40); break;
            case 0x93:
                Label("Operating state",Data[0] switch {0=>"Idle",1=>"Charging",2=>"Discharging",_=>"Unknown"});
                State("Charge MOS",Data[1]==1);
                State("Discharge MOS",Data[2]==1);
                Number("Life counter",Data[3]);
                Number("Remaining capacity",LongBe(4)/1000d,"Ah");
                break;
            case 0x94:
                Number("Cell count",Data[0]);
                Number("Sensor count",Data[1]);
                State("Charger connected",Data[2]==1);
                State("Load connected",Data[3]==1);
                Label("I/O",$"0x{Data[4]:X2}");
                break;
            case 0x95:
                if (Data[0]>=16) { Error = "Invalid cell group"; return; }
                for (int i=0;i<3;i++) Cell(3*Data[0]+i+1,Be(1+2*i));
                break;
            case 0x96:
                if (Data[0]>=3) { Error = "Invalid temperature group"; return; }
                for (int i=1;i<=7;i++)
                    if (Data[i]!=255) Number($"Sensor {7*Data[0]+i}",Data[i]-40,"°C");
                break;
            case 0x97:
                for (int i=0;i<48;i++) State($"Cell {i+1:00} balancing",(Data[i/8] & (1<<(i%8)))!=0);
                break;
            case 0x98:
                for (int i=0;i<28;i++)
                {
                    var name = i < 20 ? Protection[i/2] : DalyLimits[i/2-10];
                    Alarm($"{name} · level {i%2+1}",(Data[i/8] & (1<<(i%8)))!=0);
                }
                for (int i=0;i<DalyFaults.Length;i++) Alarm(DalyFaults[i],(Data[4+i/8] & (1<<(i%8)))!=0);
                Number("Fault code",Data[7]);
                break;
        }
    }

    void Jbd()
    {
        int crc = 0xFFFF;
        foreach (byte value in Data[..^2])
        {
            crc ^= value;
            for (int i=0;i<8;i++) crc = (crc>>1) ^ ((crc & 1)!=0 ? 0xA001 : 0);
        }
        if (crc != Be(Data.Length-2)) { Error = "JBD CRC mismatch"; return; }
        switch (Id)
        {
            case 0x100:
                Totals(Be(0)/100d,(short)Be(2)/100d);
                Number("Remaining capacity",Be(4)/100d,"Ah");
                break;
            case 0x101:
                Number("Full capacity",Be(0)/100d,"Ah");
                Number("Cycles",Be(2));
                Number("SOC",Be(4),"%");
                break;
            case 0x102:
                for (int i=0;i<32;i++) State($"Cell {i+1:00} balancing",(Be(2*(i/16)) & (1<<(i%16)))!=0);
                for (int i=0;i<Protection.Length;i++) Alarm(Protection[i],(Be(4) & (1<<i))!=0);
                break;
            case 0x103:
                State("Charge MOS",(Be(0)&1)!=0);
                State("Discharge MOS",(Be(0)&2)!=0);
                Label("Software",$"0x{Be(4):X4}");
                break;
            case 0x104:
                Number("Cell count",Data[0]);
                Number("Sensor count",Data[1]);
                break;
            case 0x105: case 0x106:
                for (int i=0;i<3;i++)
                    if (Be(2*i) is not (0 or 65535)) Number($"Sensor {3*(Id-0x105)+i+1}",(Be(2*i)-2731)/10d,"°C");
                break;
            default:
                for (int i=0;i<3;i++) Cell(3*((int)Id-0x107)+i+1,Be(2*i));
                break;
        }
    }
}
