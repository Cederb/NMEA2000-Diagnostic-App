namespace Nmea.Diagnostics;

public static partial class VictronRegisters
{
    private static string VersionText(uint value)
    {
        // The product table distinguishes two-byte, beta and release versions.
        if (value<=0xFFFF) return $"v{value>>8:X}.{value&255:X2}";
        string version=$"v{value>>16:X}.{value>>8&255:X2}";
        return (value&255)==255 ? version : $"{version}-beta-{value&255:X2}";
    }

    private static string? State(uint value) => value switch {
        0=>"Off",1=>"Low power",2=>"Fault",3=>"Bulk",4=>"Absorption",5=>"Float",6=>"Storage",
        7=>"Equalize",8=>"Pass-through",9=>"Inverting",10=>"Assisting",11=>"Power supply",
        245=>"Wake-up",246=>"Repeated absorption",247=>"Automatic equalization",248=>"BatterySafe",
        249=>"Load detection",250=>"Blocked",251=>"Test",252=>"External control",_=>"Reserved"
    };

    private static string? RelayMode(uint value) => value switch {
        0=>"Alarm",1=>"Charger",2=>"Remote",3=>"Always open",4=>"Inverter normal",
        5=>"Low battery",6=>"Fan active",7=>"Indicator",_=>null
    };

    private static string? ChargerRelay(uint value) => value switch {
        0=>"Unused",1=>"High input voltage",2=>"Overtemperature",3=>"Low battery",
        4=>"Equalising",5=>"Charger fault",6=>"Defrost",7=>"High battery",
        8=>"Float or storage",9=>"Day / night",10=>"Load output",_=>null
    };

    private static string? ChargerError(uint value)
    {
        string? reason=value switch {
            0=>"No error",1 or 14=>"Battery overtemperature",2=>"Battery overvoltage",
            3=>"Temperature wiring (+)",4=>"Temperature wiring (−)",5=>"Temperature probe missing",
            6=>"Voltage sense wiring (+)",7=>"Voltage sense wiring (−)",8=>"Voltage sense missing",
            9=>"Battery cable loss",10=>"Battery undervoltage",11=>"Battery ripple",12=>"Low charge",
            13=>"Battery midpoint",17=>"Charger overtemperature",18=>"Charger overcurrent",
            19=>"Reverse charger current",20=>"Bulk timeout",21=>"Charger current sensor",
            22=>"Charger temperature wiring",23=>"Charger temperature probe missing",24=>"Fan missing",
            25=>"Fan overcurrent",26=>"Hot charger terminal",27=>"Charger short circuit",
            28=>"Charger power stage",29=>"Overcharge protection",31=>"Input voltage range",
            32=>"Input undervoltage",33=>"Input overvoltage",34=>"Input overcurrent",35=>"Input overpower",
            36=>"Input reversed",37=>"No input voltage",38=>"Input shutdown (permanent)",
            39=>"Input shutdown (retry)",40=>"MPPT internal fault",41=>"Panel isolation",
            42=>"Ground current",43=>"Line to earth voltage",50=>"Inverter overload",
            51=>"Inverter overtemperature",52=>"Inverter peak current",53=>"Inverter DC level",
            54=>"Inverter AC output",55 or 56 or 58=>"Inverter power stage",57=>"Inverter connected to AC",
            59=>"AC input 1 relay test",60=>"AC input 2 relay test",65=>"Missing linked device",
            66=>"Linked settings incompatible",67=>"BMS connection lost",68=>"Link configuration",
            113=>"Storage write failure",114=>"CPU overtemperature",116=>"Factory calibration lost",
            117=>"Firmware incompatible",118=>"Hardware incompatible",119=>"User settings lost",
            120=>"Reference voltage failure",121=>"Tester failure",122=>"Invalid history",
            >=200 and <=254=>"Internal error",_=>null
        };
        return reason==null ? null : $"{value} · {reason}";
    }
}
