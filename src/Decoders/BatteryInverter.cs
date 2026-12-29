namespace Nmea.Diagnostics;

internal sealed partial class BatteryFrame
{
    static readonly string[] Requests =
        ["Charge allowed","Discharge allowed","Force charge I","Force charge II","Full charge request"];
    static readonly string[] Conditions =
    [
        "", "High voltage","Low voltage","High temperature","Low temperature","High charge temperature",
        "Low charge temperature","Discharge overcurrent","Charge overcurrent","","","Internal failure","Cell imbalance"
    ];

    void Limits(bool bigEndian = false)
    {
        Number("Charge voltage limit",(bigEndian ? Be(0) : Le(0))/10d,"V");
        Number("Charge current limit",(bigEndian ? Be(2) : (short)Le(2))/10d,"A");
        Number("Discharge current limit",(bigEndian ? Be(4) : (short)Le(4))/10d,"A");
        if (Data.Length == 8) Number("Discharge voltage limit",(bigEndian ? Be(6) : Le(6))/10d,"V");
    }
    void Inverter(string key)
    {
        switch (Id)
        {
            case 0x351: Limits(); break;
            case 0x355:
                Number("SOC",Le(0),"%");
                Number("SOH",Le(2),"%");
                if (key == "sma" && Data.Length>=6) Number("High-resolution SOC",Le(4)/100d,"%");
                break;
            case 0x356:
                Totals((key=="sma" ? (short)Le(0) : Le(0))/100d,(short)Le(2)/10d);
                Number("Temperature",(short)Le(4)/10d,"°C");
                break;
            case 0x359:
                Label("Protection word",$"0x{Le(0):X4}");
                Label("Warning word",$"0x{Le(2):X4}");
                for (int i=1;i<=4;i++)
                {
                    Alarm("Protection · "+Conditions[i],(Data[0] & (1<<i))!=0);
                    Alarm("Warning · "+Conditions[i],(Data[2] & (1<<i))!=0);
                }
                Number("Modules",Data[4]);
                break;
            case 0x35A:
                for (int i=1;i<Conditions.Length;i++)
                {
                    if (Conditions[i]=="" || key == "pylon" && i is 5 or 6 or 12) continue;
                    for (int group=0;group<2;group++)
                    {
                        int state = (Data[4*group+i/4] >> (2*(i%4))) & 3;
                        Label((group == 0 ? "Alarm · " : "Warning · ")+Conditions[i],
                            state switch {1=>"Active",2=>"Clear",_=>"Unknown"},state==1 ? true : state==2 ? false : null);
                    }
                }
                break;
            case 0x35C:
                for (int i=0;i<Requests.Length;i++) State(Requests[i],(Data[0] & (128>>i))!=0);
                break;
            case 0x35E: Ascii("Manufacturer"); break;
            case 0x372:
                Number("Modules online",Le(0));
                if (key == "pylon")
                {
                    Number("Blocking charge",Le(2));
                    Number("Blocking discharge",Le(4));
                }
                Number("Modules offline",Le(6));
                break;
            case 0x373:
                Extremes(Le(2),Le(0));
                Number("Lowest temperature",Le(4)-273,"°C");
                Number("Highest temperature",Le(6)-273,"°C");
                break;
            case 0x374: Ascii("Lowest cell label"); break;
            case 0x375: Ascii("Highest cell label"); break;
            case 0x376: Ascii("Coldest sensor label"); break;
            case 0x377: Ascii("Hottest sensor label"); break;
            case 0x378:
                Number("Charged energy",LongLe(0)/10d,"kWh");
                Number("Discharged energy",LongLe(4)/10d,"kWh");
                break;
            case 0x379: Number("Installed capacity",Le(0),"Ah"); break;
        }
    }

    void Pytes()
    {
        switch (Id)
        {
            case 0x400: Limits(); break;
            case 0x401: case 0x402:
                if (Id==0x401) Extremes(Le(0),Le(2));
                else
                {
                    Number("Highest temperature",(short)Le(0)/10d,"°C");
                    Number("Lowest temperature",(short)Le(2)/10d,"°C");
                }
                string kind = Id==0x401 ? "cell" : "sensor";
                Label($"Highest {kind} label",$"{Data[5]+1}-{Data[4]+1}");
                Label($"Lowest {kind} label",$"{Data[7]+1}-{Data[6]+1}");
                break;
            case 0x403:
                Label("Protection / state",$"0x{LongLe(0):X8}");
                Label("Warning word",$"0x{LongLe(4):X8}");
                break;
            case 0x404:
                Number("SOC",Le(0),"%");
                Number("SOH",Le(2),"%");
                Number("Modules",Le(4));
                Number("Cycles",Le(6));
                break;
            case 0x405:
                Totals(Le(0)/100d,(short)Le(2)/10d);
                Number("Temperature",(short)Le(4)/10d,"°C");
                Number("Cell count",Le(6));
                break;
            case 0x406: Label("Failure word",$"0x{LongLe(0):X8}",LongLe(0)!=0); break;
            case 0x407:
                Label("Status A",$"0x{LongLe(0):X8}");
                Label("Status B",$"0x{LongLe(4):X8}");
                break;
            case 0x408:
                for (int i=0;i<Requests.Length;i++) State(Requests[i],Data[i]==1);
                Label("Charge block mask",$"0x{Data[5]:X2}");
                Label("Discharge block mask",$"0x{Data[6]:X2}");
                break;
            case 0x409:
                Number("Full capacity",LongLe(0)/1000d,"Ah");
                Number("Remaining capacity",LongLe(4)/1000d,"Ah");
                break;
            case 0x40A: Ascii("Manufacturer"); break;
        }
    }
}
