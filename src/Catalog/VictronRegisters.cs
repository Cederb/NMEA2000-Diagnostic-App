using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Nmea.Diagnostics;

// Victron VE.Can registers v24, plus 0xEEFF from the data communication whitepaper.
// Offsets in this file start immediately after the four-byte VREG envelope.
public static partial class VictronRegisters
{
    internal sealed record Part(string Name, int Width, string Unit="", double Scale=1, bool Signed=false,
        ulong? NA=null, Func<uint,string?>? Label=null, bool Key=false, double? Min=null, double? Max=null);

    internal sealed record Register(int Id, string Name, Part[] Parts, string Notes="", int TextLimit=0, bool Opaque=false)
    {
        internal int Bytes => (Parts.Sum(f=>f.Width)+7)/8;
        internal bool UsuallyFast => TextLimit>4 || Bytes>4;
        internal bool Command => Id is 0x0004 or 0x031F or 0x1029 or 0x102C or 0x1030 or 0xDF12;
        internal string Title => $"0x{Id:X4} · {Name}";
        internal CatalogEntry Describe()
        {
            int bit=32;
            string Format(Part p)
            {
                int start=bit;
                bit+=p.Width;
                if (p.Name.Length==0) return "";
                if (p.Width==1) return $"{p.Name} [{start}]";
                string scale=p.Scale==1 ? "" : " × "+p.Scale.ToString(CultureInfo.InvariantCulture);
                return $"{p.Name} [{start}–{bit-1}] {(p.Signed ? "signed" : "unsigned")}{scale} {p.Unit}".TrimEnd();
            }
            string description=Opaque ? "Unverified layout · raw bytes" :
                TextLimit>0 ? $"ASCII from byte 4 · up to {TextLimit} bytes" :
                Parts.Length==0 ? "Command without a value" : string.Join(", ",Parts.Select(Format).Where(f=>f.Length>0));
            return new(UsuallyFast?126720:61184,Title,UsuallyFast?"Fast":"Single",
                TextLimit>0 && UsuallyFast ? $"5–{TextLimit+4}" : UsuallyFast ? $"{Bytes+4}" :
                    Opaque ? "4–8" : Bytes==4 ? "8" : $"{4+Math.Max(Bytes,TextLimit)}–8",
                Opaque?"Raw layout":"Register",description,$"VREG 0x{Id:X4}",
                $"Victron Energy · 66 99 {Id&255:X2} {Id>>8:X2} · bit positions include the header",
                Notes,"Victron");
        }
    }

    private static readonly Dictionary<int,Register> registers=Build();
    internal static Register? Find(int id) => registers.GetValueOrDefault(id);
    public static IReadOnlyList<CatalogEntry> Entries { get; } =
        Array.AsReadOnly(registers.Values.OrderBy(r=>r.Id).Select(r=>r.Describe()).ToArray());

    private static Func<uint,string?> Names(params string?[] names) =>
        code=>code<names.Length ? names[code] : null;
    private static Part Flag(string name) => new(name,1,Label:Names("Off","On"));
    private static Part Channel() => new("Channel",8,Key:true);
    private static Part Identifier() => new("Identifier",8,Key:true);
    private static Part U16(string name,string unit="",double scale=1) => new(name,16,unit,scale,NA:65535);

    private static Dictionary<int,Register> Build()
    {
        var result=new Dictionary<int,Register>();
        void Add(int id,string name,params Part[] parts) => result.Add(id,new(id,name,parts));
        void Change(int id, Part part) => result[id]=result[id] with { Parts=[part] };
        void Note(int id,string note) => result[id]=result[id] with { Notes=note };
        void Label(int id,Func<uint,string?> label) => Change(id,result[id].Parts[0] with { Label=label, NA=null });
        void Flags(int id,params string?[] names)
        {
            int remaining=result[id].Parts[0].Width-names.Length;
            var parts=names.Select(n=>Flag(n ?? "")).ToList();
            if (remaining>0) parts.Add(new("",remaining));
            result[id]=result[id] with { Parts=parts.ToArray() };
        }

        // Preserve the shipped CANboat scalar set and its units, including extra inverter registers.
        // VE.Can has its own special codes. In particular 0xFE and 0xFF may be valid values.
        foreach (var (id,f) in Canboat.VregScalars)
        {
            Add(id,f.Name,new Part(f.Name,f.BitLength,f.Unit,f.Resolution,f.Signed,f.UnknownValue));
            if (id is 0x0105 or 0x0234 or 0x0239 or 0x023E or 0x2002 or 0x201C or 0x2214 or 0x2219 or 0x221E)
                Note(id,"Additional CANboat scalar. Verify against the product firmware.");
        }
        Note(0x0105,"Legacy CANboat register. Removed in version 21 of the Victron specification. See 0x0101.");
        Add(0x0001,"Register request (VREQ)",new("Requested register",16,Key:true),new("Request mask",16));
        Add(0x0002,"Acknowledgement (VACK)",new("Acknowledged register",16,Key:true),new("Acknowledgement code",16));
        Add(0x0003,"Ping (VPING)",new Part("Ping data",32));
        Add(0x0004,"Restore defaults");
        Add(0x0100,"Product ID",Identifier(),new("Product ID",16),Flag("Firmware update support"),new("",7));
        Add(0x0101,"Hardware revision",Identifier(),new("Hardware revision",16));
        Add(0x0102,"Firmware version",Identifier(),new("Firmware version",24,NA:0xFFFFFF,Label:VersionText));
        Add(0x0103,"Minimum firmware version",Identifier(),new("Minimum firmware version",24,NA:0xFFFFFF,Label:VersionText));
        Change(0x0104,new("Group ID",8,Label:v=>v switch { 254=>"Reserved",255=>"Not set",_=>null }));
        result.Add(0x010A,new(0x010A,"Serial number",[],TextLimit:32));
        result.Add(0x010B,new(0x010B,"Model name",[],TextLimit:32));
        result.Add(0x010C,new(0x010C,"Installation description 1",[],TextLimit:219));
        result.Add(0x010D,new(0x010D,"Installation description 2",[],TextLimit:219));
        foreach (int id in new[]{0x010E,0xED9F}) Label(id,Names("Normal","Identification"));
        Add(0x0110,"Update loader",new("Loader version",24,Label:VersionText),Flag("Loader active"),new("",7));
        Note(0xED9F,"Legacy identification register. Superseded by 0x010E.");
        Label(0x0200,Names(null,"Charger only","Inverter only","On","Off","Eco"));
        Change(0x0201,new("Device State",8,NA:255,Label:State));
        Flags(0x0202,"Remote AC input 1 limit","Remote on/off","Remote AC input 2 limit",
            null,null,null,null,null,"Send panel LEDs",null,null,null,null,null,null,null,"Send cell voltages");
        Change(0x0204,new("AC Active Input",8,NA:255,Label:v=>v switch { 0=>"AC-IN 1",1=>"AC-IN 2",240=>"Disconnected",_=>null }));
        foreach (int id in new[]{0x0214,0x0224}) Note(id,"0xFFFF indicates the internal limit. The active limit is reported separately.");
        Add(0x2015,"Charge current limit",U16("Charge current limit","A",.1));

        Flags(0x0370,"Charged","Almost charged","Discharged","Almost discharged","Charging","Discharging",
            "Balancing","Safety contactor",null,"High voltage alarm","High voltage warning","Low voltage alarm",
            "Low voltage warning","Charge overcurrent warning","Discharge overcurrent warning","Overtemperature alarm",
            "Overtemperature warning","Cold charge warning","Cold charge alarm","Cold discharge warning","Cold discharge alarm");
        Label(0x0371,v=>v switch { <=8=>"Initializing",9=>"Running",10=>"Error",11=>"Standby",12=>"Shutting down",_=>null });
        Flags(0x0372,null,"Battery initialization","No batteries","Unknown battery","Mixed battery types","Battery count",
            "Missing Lynx Shunt","Battery measurement","Internal calculation","Series count","Incorrect battery count",
            "Hardware","Watchdog","Overvoltage","Undervoltage","Overtemperature","Undertemperature",null,null,null,null,null,
            "ADC timeout","Slave error","Slave warning","Pre-charge","Contactor","External output overcurrent");
        Add(0x0380,"Battery configuration",new("Batteries",8),new("Cells per battery",8,NA:255),
            new("Parallel batteries",8,NA:255),new("Series batteries",8,NA:255));
        Add(0x0381,"Cell voltage",new("Battery",8,Key:true),new("Cell",8,Key:true),U16("Cell voltage","V",.01));
        Add(0x0384,"Cell voltage extremes",U16("Minimum cell voltage","V",.01),U16("Maximum cell voltage","V",.01));
        Add(0xEEFF,"Consumed Ah",new Part("Consumed Ah",32,"Ah",.1,true));
        Note(0xEEFF,"BMV and Lynx Shunt · signed tenths of an amp-hour. Broadcast destination 255 is part of the CAN header.");
        for (int i=0;i<16;i++)
        {
            var current=result[0x0300+i];
            result.Add(0xEE00+i,new(0xEE00+i,current.Name,current.Parts,$"Legacy BMV history H{i+1}. Superseded by 0x{0x0300+i:X4}."));
        }
        Add(0x031F,"Acknowledge alarm");
        Add(0x1029,"Zero current");
        Add(0x102C,"Synchronize battery monitor");
        Add(0x1030,"Clear history");
        Change(0x0FFF,new("State of Charge",16,"%",.01,NA:65535,Max:100));
        Change(0x1004,new("Charge Efficiency",16,"%",NA:65535,Max:100));
        Change(0x1005,new("Peukert Coefficient",16,Scale:.01,NA:65535,Min:1,Max:1.5));
        foreach (int id in new[]{0x0330,0x0360}) Label(id,Names("Disabled","Enabled"));
        Label(0x034D,Names("Normal","Inverted"));
        foreach (int id in new[]{0x034E,0xEDD8}) Label(id,Names("Open","Closed"));
        Label(0x034F,v=>v==254?"See 0xEDD9":RelayMode(v));
        AddCharger(result);
        AddSwitching(result);
        return result;
    }

    private static void AddCharger(Dictionary<int,Register> r)
    {
        void Scalar(int id,Part part) => r[id]=new(id,part.Name,[part]);
        void Set(int id, Func<uint,string?> label) => Scalar(id,r[id].Parts[0] with { Label=label,NA=null });
        foreach (int id in new[]{0xEDFF,0xEDFE,0xEDFD,0xEDEE,0xEDED,0xEDA8}) Set(id,Names("Off","On"));
        Scalar(0xEDF2,new("Battery Temperature Compensation",16,"mV/°C",.01,true));
        Set(0xEDF1,v=>v==255?"User defined":null);
        foreach (int id in new[]{0xEDEF,0xEDEA})
            Scalar(id,new(r[id].Name,8,"V",Label:v=>v==0?"Automatic":null));
        Set(0xEDE8,Names("Absent","Present"));
        Scalar(0xEDE7,U16("Battery tail current","A",.1));
        Scalar(0xEDE6,U16("Low temperature charge current","A",.1));
        Scalar(0xEDE5,new("Automatic equalisation stop",8,Label:Names("Time","Voltage")));
        Scalar(0xEDE4,new("Equalisation current",8,"%",Max:100));
        Scalar(0xEDE3,U16("Equalisation duration","s",36));
        Scalar(0xEDE2,U16("Legacy re-bulk voltage","V",.01));
        Scalar(0xEDE1,U16("Re-bulk current","A",.1));
        Scalar(0xEDE0,new("Low temperature threshold",16,"°C",.01,true));
        Scalar(0xED2E,new("Re-bulk voltage offset",16,"V",.01,true));
        Scalar(0xED2F,new("Battery chemistry",8,Label:Names("OPzS / OPzV","Gel / AGM","LiFePO4")));
        Scalar(0xEDDB,new("Charger Internal Temperature",16,"°C",.01,true));
        Set(0xEDDA,ChargerError);
        Set(0xEDD9,v=>v switch { 254=>"See 0x034F",255=>"Remote control",_=>ChargerRelay(v) });
        r[0xEDD4]=new(0xEDD4,r[0xEDD4].Name,[Flag("Safe mode"),Flag("Automatic equalisation"),
            Flag("Repeated absorption"),Flag("Low input dimming"),Flag("Temperature dimming"),
            Flag("Sense wire dimming"),Flag("Input current dimming"),Flag("Low power mode")]);
        Scalar(0xEDBE,U16("Input current limit","A",.1));
        Scalar(0xEDB8,U16("Maximum input voltage","V",.01));
        Scalar(0xEDB3,new("MPP mode",8,NA:255,Label:Names("Off","Limited","Tracking")));
        Scalar(0xEDAC,new("Load Output Offset Voltage",8,"V",.01));
        r[0xEDAB]=new(0xEDAB,r[0xEDAB].Name,[new("Load mode",4,Label:Names("Always off","Automatic","Alternative 1",
            "Alternative 2","Always on","User 1","User 2","Automatic energy selector")),new("",3),Flag("Solar timer")]);
        r.Add(0xED91,new(0xED91,"Load output off reason",[Flag("Low battery"),Flag("Overcurrent"),Flag("Timer"),
            Flag("Remote off"),Flag("Lumeter off"),Flag("PayGo off"),new("",1),Flag("Starting")]));
        Scalar(0xED90,U16("Energy selector timer","s",30));
    }
}
