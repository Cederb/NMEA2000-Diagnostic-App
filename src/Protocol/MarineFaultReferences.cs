using System;
using System.Collections.Generic;
using System.Linq;

namespace Nmea.Diagnostics;

public sealed record MarineFaultReference(string Family,int Spn,int Fmi,string Parameter,string Reference);

// Manual index only. Never infer a model from the source address or NAME supplier.
// See docs/J1939.md for the model restrictions, editions and excluded entries.
public static class MarineFaultReferences
{
    const string Oxe="OXE 200 HP", Onan="Cummins Onan MDDC";
    public static IReadOnlyList<MarineFaultReference> All { get; }=Build();

    static IReadOnlyList<MarineFaultReference> Build()
    {
        List<MarineFaultReference> rows=[];
        (int Spn,int Fmi,int Code)[] nira=[
            (157,3,0),(157,4,1),(102,3,4),(102,4,5),(100,3,8),(100,4,9),(171,3,24),(171,4,25),
            (105,3,92),(105,4,93),(110,3,94),(110,4,95),(108,3,106),(108,4,107),
            (3509,3,112),(3509,4,113),(3510,3,114),(3510,4,115),(158,3,116),(158,4,117),
            (157,0,137),(157,14,138),(102,0,139),(102,14,140),(641,14,142),(100,1,150),
            (651,5,151),(652,5,152),(653,5,153),(654,5,154),(97,31,179),(110,0,188),
            (1136,0,189),(175,0,190),(2899,12,191),(5324,31,192)];
        foreach(var (spn,fmi,code) in nira) rows.Add(new(Oxe,spn,fmi,Label(spn),$"NIRA {code}"));

        // The last component of each section number indexes a single pair.
        void OnanSections(string section,(int Spn,int Fmi)[] pairs)
        {
            for(int i=0;i<pairs.Length;i++)
            {
                var (spn,fmi)=pairs[i];
                rows.Add(new(Onan,spn,fmi,Label(spn),$"Sec. {section}.{i+1}"));
            }
        }
        OnanSections("6.5",[(1,0),(97,0),(100,1),(110,0),(190,0),(629,13),(970,31),(1076,3),
            (1076,5),(1076,6),(1076,10),(1076,13),(1109,31),(1110,31),(1569,31),(2000,6)]);
        OnanSections("6.6",[(97,16),(100,3),(100,4),(100,18),(105,3),(105,16),(110,3),(110,4),
            (110,15),(110,16),(158,17),(174,3),(174,4),(174,16),(190,16),(620,3),(620,4),
            (637,2),(637,10),(971,31),(1076,0),(1076,1),(1076,7)]);
        // Cummins fault matrix, QSM11 column. Restricted to pairs corroborated
        // by the independent J1939/Cummins cross-reference in the Doosan manual.
        foreach(var (spn,fmi,code) in new[]{(110,0,151),(105,3,153),(105,4,154),(105,0,155)})
            rows.Add(new("Cummins QSM11",spn,fmi,Label(spn),$"Cummins {code}"));
        return rows.AsReadOnly();
    }

    static string Label(int spn)=>spn switch
    {
        1=>"Engine fault",97=>"Water in fuel",100=>"Oil pressure",102=>"Manifold pressure",
        105=>"Intake temperature",108=>"Atmospheric pressure",110=>"Coolant temperature",
        157=>"Fuel rail pressure",158=>"Battery voltage",171=>"Ambient temperature",174=>"Fuel temperature",
        175=>"Oil temperature",190=>"Engine speed",620=>"5 V supply",629=>"Controller 1",
        637=>"Crankshaft timing",641=>"Turbo actuator",>=651 and <=654=>$"Injector {spn-650}",
        970=>"Auxiliary shutdown switch",971=>"Derate switch",1076=>"Injection pump valve",
        1109=>"Shutdown pending",1110=>"Engine shutdown",1136=>"ECU temperature",1569=>"Torque derate",
        2000=>"ECU",2899 or 5324=>"Glow plug controller",3509 or 3510=>$"Sensor supply {spn-3508}",
        _=>throw new ArgumentOutOfRangeException(nameof(spn))
    };

    public static MarineFaultReference? Match(EngineSource ecu,EngineFault fault)
    {
        if(fault.Spn==null || ecu.Model==null) return null;
        string model=ecu.Model.ToUpperInvariant();
        string? family=null;
        if(ecu.EngineFamily=="OXE Marine" && model is "200" or "OXE 200" or "200 HP" or "OXE 200 HP")
            family=Oxe;
        if(ecu.EngineFamily=="Cummins" && model=="QSM11") family="Cummins QSM11";
        if((ecu.EngineFamily=="Cummins" || ecu.Make?.ToUpperInvariant() is "ONAN" or "CUMMINS ONAN") &&
            model.Length==5 && model.StartsWith("MDDC",StringComparison.Ordinal) && "ABCDEFGHJKLMNPR".Contains(model[4]))
            family=Onan;
        return family==null ? null : All.FirstOrDefault(r=>r.Family==family && r.Spn==fault.Spn && r.Fmi==fault.Fmi);
    }
}
