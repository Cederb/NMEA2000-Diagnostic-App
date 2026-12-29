using System;
using System.Collections.Generic;
using System.Linq;

namespace Nmea.Diagnostics;

public sealed record EngineCoverage(string Make,string Controller,string Reference,int[] Spns);

// Documented subsets only. The DEIF lists are controller display capabilities,
// not a promise that an attached engine transmits every measurement.
public static class MarineExtensions
{
    public static IReadOnlyList<EngineCoverage> Coverage { get; }=Array.AsReadOnly<EngineCoverage>([
        new("Volvo Penta","EMS2","DEIF p.209",[190,92,100,175,109,110,102,247,173,94,183,250,168]),
        new("Caterpillar","ADEM3 / 4","DEIF p.59",[190,92,100,110,102,247,94,174,183,250,168,158]),
        new("Cummins","CM generic","DEIF p.79",[190,92,100,175,109,110,102,108,247,172,173,94,174,97,183,250,158]),
        new("MAN","EDC17","DEIF p.143",[190,92,100,175,109,110,102,108,247,172,173,94,174,97,183,250,168,158]),
        new("MAN","EMC 2.0 / 2.5","DEIF pp.144–145",[190,92,100,175,110,102,108,247,173,174,183,250,158]),
        new("Scania","EMS S8","DEIF p.192",[190,92,100,110,102,247,183,250,168]),
        new("MTU","Smart Connect","DEIF p.150",[190,100,109,110,247,183,250,168])
    ]);

    // These are pointers to the controller's SPN/FMI cross-reference tables.
    // They never determine alarm severity or replace the engine's own DM1.
    public static IReadOnlyList<MarineFaultReference> Faults { get; }=BuildFaults();

    static IReadOnlyList<MarineFaultReference> BuildFaults()
    {
        List<MarineFaultReference> result=[];
        void Add(string family,int page,params (int Spn,int Fmi)[] pairs)
        {
            foreach(var (spn,fmi) in pairs)
                result.Add(new(family,spn,fmi,J1939Catalog.Parameters.GetValueOrDefault(spn)??$"SPN {spn}",$"DEIF p.{page}"));
        }
        Add("Caterpillar",62,(100,17),(100,1),(102,15),(110,15),(110,1),(172,15),(174,15),(190,15),(190,0));
        Add("Cummins",83,(100,18),(100,1),(110,16),(110,0),(175,16),(175,0),(105,16),(105,0),
            (174,16),(174,0),(111,18),(111,1),(190,16),(101,0),(109,1));
        Add("Volvo Penta",213,(100,5),(110,5),(172,5),(94,5),(98,5),(190,0),(111,1));
        return result.AsReadOnly();
    }

    // YDEG-04 Appendix C provides group names but no field positions.
    public static readonly IReadOnlyDictionary<int,string> VolvoGroups=new Dictionary<int,string>
    {
        [65373]="Volvo Penta · tilt / trim", [65417]="Volvo Penta · MDI warnings"
    };

    internal static readonly EngineDefinition[] Messages=Build();

    // D-3315, sections 2 and 3. Use the interface address only as a constraint.
    internal static bool IsOnan(string? make,string? model)
    {
        if(make?.ToUpperInvariant() is "CUMMINS ONAN" or "ONAN") return true;
        if(make!="Cummins" || model==null || model.Length!=5) return false;
        string id=model.ToUpperInvariant();
        return id[..4] switch
        {
            "MDDC"=>"ABCDEFGHJKLMNPRSTUWY".Contains(id[4]),
            "MDKB"=>"HJKLMNPRSTUVW".Contains(id[4]),
            "MDKD"=>"KLMNPRSTUV".Contains(id[4]),
            "MGKB"=>"CD".Contains(id[4]),
            _=>false
        };
    }

    static EngineDefinition[] Build()
    {
        static EngineSignal State(string name,int bit,string off="Off",string on="On",string error="Error",int? spn=null)=>
            new(name,bit,2,Spn:spn,Labels:new(){[0]=off,[1]=on,[2]=error,[3]="Unavailable"});
        static EngineSignal Number(string name,int bit,int width,double scale,double offset,string unit,int? spn=null)=>
            new(name,bit,width,scale,offset,unit,spn,Indicators:true);
        static EngineSignal Temp(string name,int bit,int spn)=>Number(name,bit,16,1.0/32,-273,"°C",spn);

        const string cat="Caterpillar",scania="Scania";
        List<EngineDefinition> list=[
            new(65271,"Keyswitch voltage",[Number("Keyswitch battery potential",48,16,0.05,0,"V",158)],"DEIF p.40"),
            new(65279,"Fuel system",[State("Water in fuel",0,"No","Yes",spn:97)],"DEIF p.40"),
            new(65252,"Engine protection",[State("Wait to start",24,spn:1081),
                State("Shutdown approaching",34,"No","Yes",spn:1109)],"DEIF p.39"),
            new(65351,"Volvo Penta VP71",[
                State("VP71 · Engine",2,"Stopped","Running","Reserved"),
                State("VP71 · Restored operation",22,"Inactive","Active"),
                State("VP71 · Power down permitted",58,"No","Yes")],"Volvo Penta 47706587 p.27","Volvo Penta",Source:0),
            new(64870,"Cat cooling",[
                Number("Coolant 2",0,8,1,-40,"°C",4076),Number("Coolant pump outlet",8,8,1,-40,"°C",4193),
                Number("Coolant 3",56,8,1,-40,"°C",6209)],"DEIF p.63",cat,Source:0),
            new(64735,"Cat filtered fuel",[Number("Filtered fuel pressure",8,8,4,0,"kPa",5579)],"DEIF p.63",cat,Source:0),
            new(65176,"Cat turbo inlet",[Temp("Turbo 1 inlet",0,1180),Temp("Turbo 2 inlet",16,1181)],"DEIF p.63",cat,Source:0),
            new(0xFF81,"Scania DLN2",[
                State("DLN2 · Low oil pressure",20),State("DLN2 · Coolant overtemperature",24),
                State("DLN2 · Thermal derate",26),State("DLN2 · Stop limit exceeded",28),
                State("DLN2 · Alternator",32,"Not charging","Charging","Reserved"),
                State("DLN2 · Test engine lamp",40),
                State("DLN2 · Diagnostics",42,"Idle","Flash code","Button pressed")],
                "Scania 03:05 issue 11 pp.48–51",scania,Source:0),
            new(0xFF87,"Scania DLN7",[
                Number("DLN7 · Reductant",0,8,0.4,0,"%"),
                State("DLN7 · Incorrect shutdown",11,"No","Yes","Reserved"),
                State("DLN7 · Air filter blocked",22,"No","Yes","Reserved")],
                "Scania 03:05 issue 11 pp.53–55",scania,Source:0),
            new(0xFF88,"Scania DLN8",[Number("DLN8 · Fan speed",8,8,16,0,"rpm")],
                "Scania 03:05 issue 11 p.58",scania,Source:0),
            new(65280,"Onan marine genset",[
                new("Genset status",0,8,Indicators:true,Labels:new(){
                    [1]="Stopped",[2]="Starting",[3]="Starting",[4]="Running",[5]="Priming",[6]="Fault",
                    [7]="Engine only",[8]="Testing",[9]="Voltage adjustment",[19]="Override"}),
                new("Genset type",8,8,Selector:true),
                new("Genset load",16,8,Unit:"%",Indicators:true,Case:3,MaximumRaw:120)],
                "Onan D-3315 issue 3 pp.6–7","Cummins Onan"),
            new(65284,"MTU Smart Connect",[Number("Smart Connect · EIC fault value",0,16,1,0,"",1218)],
                "DEIF p.170","MTU")
        ];
        for(int bank=0;bank<4;bank++)
        {
            var signals=Enumerable.Range(bank*4,4).Select(i=>Temp($"Exhaust port {i+1}",16*(i%4),1137+i)).ToArray();
            list.Add(new(65187-bank,$"Cat exhaust ports {bank*4+1}–{bank*4+4}",signals,"DEIF pp.63–64",cat,Source:241));
        }
        return list.ToArray();
    }
}
