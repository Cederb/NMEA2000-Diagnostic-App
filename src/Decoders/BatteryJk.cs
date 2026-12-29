namespace Nmea.Diagnostics;

internal sealed partial class BatteryFrame
{
    static readonly string[] JkAlarms =
    [
        "Cell overvoltage","Cell undervoltage","Pack overvoltage","Pack undervoltage",
        "Cell voltage spread","Discharge overcurrent","Charge overcurrent","High temperature",
        "Low temperature","Temperature spread","Low SOC","Insulation","High voltage interlock",
        "External communication","Internal communication"
    ];
    static readonly string[] JkFaults =
    [
        "Wire resistance","MOS overtemperature","Cell count","Current sensor","Cell overvoltage",
        "Pack overvoltage","Charge overcurrent","Charge short circuit","Charge overtemperature",
        "Charge undertemperature","Internal communication","Cell undervoltage","Pack undervoltage",
        "Discharge overcurrent","Discharge short circuit","Discharge overtemperature","Charge MOS","Discharge MOS"
    ];
    static readonly string[] Switches = ["Charge MOS","Discharge MOS","Balancing","Heater","Charger connected","ACC"];

    void Jk(bool v21)
    {
        if (Id == 0x18F0F428)
        {
            device = "Control to F4";
            for (int i=0;i<3;i++)
                Label(Switches[i]+" request",(Data[0] & (1<<i)) == 0 ? "No request" :
                    Data[1+i] switch { 0 => "Off", 1 => "On", _ => "Reserved" });
            return;
        }
        device = $"JK · {(byte)Id:X2}";
        uint baseId = (Id & 0xFFFFFF00) | 0xF4;
        switch (baseId)
        {
            case 0x02F4:
                Totals(Le(0)/10d,(Le(2)-4000)/10d,Data[4]);
                if (!v21 && Le(6) != 65535) Number("Discharge time",Le(6),"h");
                break;
            case 0x04F4:
                Extremes(Le(0),Le(3));
                Number("Highest cell index",Data[2]);
                Number("Lowest cell index",Data[5]);
                break;
            case 0x05F4:
                Temps(50);
                Number("Average temperature",Data[4]-50,"°C");
                break;
            case 0x07F4:
                for (int i=0;i<JkAlarms.Length;i++)
                {
                    if (v21 && i is 2 or 3 or 9 or 11 or 12 or 13) continue;
                    int level = (Data[i/4] >> (2*(i%4))) & 3;
                    Label(JkAlarms[i],level switch { 0=>"Clear", 1=>"Serious · 1", 2=>"Important · 2", _=>"General · 3" },level != 0);
                }
                break;
            case 0x18F128F4:
                Number("Remaining capacity",Le(0)/10d,"Ah");
                Number("Full capacity",Le(2)/10d,"Ah");
                Number("Cycle capacity",Le(4)/10d,"Ah");
                Number("Cycles",Le(6));
                break;
            case 0x18F228F4:
                for (int i=0;i<5;i++)
                {
                    string sensor = i == 2 ? "Sensor 3 / MOS" : $"Sensor {i+1}";
                    if ((Data[0] & (1<<i)) != 0 && Data[1+i] != 255) Number(sensor,Data[1+i]-50,"°C");
                    else Label(sensor,"Unavailable");
                }
                break;
            case 0x18F328F4:
                for (int i=0;i<JkFaults.Length;i++) Alarm("Fault · "+JkFaults[i],(LongLe(0) & (1u<<i)) != 0);
                break;
            case 0x18F428F4:
                Number("Run time",LongLe(0),"s");
                Number("Heater current",Le(4),"mA");
                Number("SOH",Data[6],"%");
                break;
            case 0x18F528F4:
                for (int i=0;i<Switches.Length;i++) State(Switches[i],(Data[0] & (1<<i)) != 0);
                break;
            case 0x1806E5F4:
                Number("Requested voltage",Be(0)/10d,"V");
                Number("Requested current",Be(2)/10d,"A");
                State("Charger requested",Data[4]==0);
                State("Heating requested",Data[5]==1);
                break;
            default:
                int first = 1+4*((int)(baseId>>16)-0x18E0);
                for (int i=0;i<4 && first+i<=25;i++) Cell(first+i,Le(2*i));
                break;
        }
    }
}
