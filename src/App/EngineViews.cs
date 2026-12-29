using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace Nmea.Diagnostics;

internal sealed partial class CanForm
{
    static readonly string[] EngineLabels=["Engine speed","Engine load","Coolant","Oil pressure","Fuel rate"];
    static readonly string[] BatteryLabels=["Pack voltage","Current","State of charge","State of health","Cell spread"];
    EngineSource? Controller=>data.Can?.Engines.FirstOrDefault(e=>e.Device==DeviceKey);

    (string Name,int Weight)[] EngineColumns(int tab)=>tab switch
    {
        0=>[("Parameter",29),("SPN",8),("Value",12),("Unit",7),("Min",9),("Max",9),("Age",9),("PGN",10),("Frame",9)],
        1=>[("Identity / PGN",23),("Reported value or message",39),("Count",9),("Bytes",8),("Age",10),("Frames",20)],
        2=>[("Report",12),("SPN",7),("Parameter",22),("FMI",6),("Condition",20),("Count",8),("Age",10),("OEM ref.",13),("DTC hex",12),("Frames",14)],
        3=>[("Frame",9),("UTC time",13),("CAN ID",12),("Source",9),("Dest.",8),("PGN",10),("Group",22),("Data · hex",23)],
        _=>library.SelectedIndex switch
        {
            0=>[("Engine make",20),("Example family or controller",36),("Evidence",23),("Related NAME codes",21)],
            1=>[("NAME code",14),("Registered manufacturer",65),("Reference",24)],
            3 or 6=>[("Engine family",25),("SPN",10),("FMI",9),("Parameter",34),("Manual reference",22)],
            4=>[("Scope",17),("PGN",9),("SPN",8),("Signal",25),("Bits",9),("Scale",12),("Reference",24)],
            5=>[("Controller",22),("SPN",8),("Signal",30),("Value",14),("Observation",16),("Guide",14)],
            _=>[("PGN",10),("Group",27),("SPN",9),("Parameter",33),("Source unit",12),("Layout",11)]
        }
    };

    static string EngineAge(double age)=>age<10 ? $"{age:0.0} s" : $"Stale · {age:0}s";

    void PresentEngine(CanReading[] signals)
    {
        int[] spns=[190,92,110,100,183];
        for(int i=0;i<spns.Length;i++)
        {
            var reading=signals.FirstOrDefault(r=>r.Spn==spns[i] && r.Definition==null);
            metrics[i].Text=reading?.Value is double v ? $"{v:0.##} {reading.Unit}" : "—";
        }
        var active=Controller?.Active;
        bool current=active?.AgeSeconds<10;
        int count=current ? active!.Faults.Count : 0;
        sections[2].Text=count>0?$"Faults ({count})":"Faults";
        sections[2].ForeColor=count>0 ? style.Error : section==2 ? style.Accent : style.Ink;
    }

    void RenderEngine(Action<string[],Color> add)
    {
        if(section==4)
        {
            ShowReference(add);
            return;
        }
        var ecu=Controller;
        if(section==3)
        {
            matches.Text="All sources   ·   Filter by CAN ID, source, PGN, group or hex data. Standard frames stay raw.";
            foreach(var f in VisibleFrames)
            {
                var h=Header.Decode(f.CanId,f.Extended);
                add([f.Sequence.ToString(),f.Utc.ToString("HH:mm:ss.fff"),$"0x{f.CanId:X}",
                    h==null?"—":$"0x{h.Source:X2}",h?.Destination is int dest ? $"0x{dest:X2}" : "—",
                    h?.Pgn.ToString()??"—",f.Remote ? "Remote" : h?.Pgn switch
                    {
                        null=>"11-bit",60160=>"TP data",60416=>"TP control",int p=>J1939Catalog.Description(p)
                    },Convert.ToHexString(f.Data.AsSpan())],style.Ink);
            }
            return;
        }
        if(ecu==null)
        {
            matches.Text="Waiting for extended data frames. Check the adapter, bitrate and engine ECU source.";
            return;
        }

        string label=string.Join(" ",new[]{ecu.EngineFamily??ecu.Make,ecu.Model,ecu.Unit}.Where(s=>!string.IsNullOrEmpty(s)));
        if(ecu.AssignedMake!=null) label+=$"  [manual · {ecu.AssignedMake}]";
        string status=ecu.Active==null ? "DM1 not seen" : ecu.Active.AgeSeconds>=10 ?
            "DM1 stale" : $"DM1 · {ecu.Active.Faults.Count} active · {ecu.Active.Lamps}";
        matches.Text=$"{(label==""?"Component unidentified":label)}    /    {status}    /    "+
            $"NAME  {ecu.Manufacturer??ecu.ManufacturerCode?.ToString()??"not seen"}";
        if(section==0)
        {
            foreach(var r in (data.Can?.Readings??[]).Where(r=>r.Device==ecu.Device)
                .OrderBy(r=>r.Value==null).ThenBy(r=>r.Pgn))
                add([r.Name+(r.Tentative?" *":""),r.Spn?.ToString()??"—",r.Display,r.Unit,
                    r.Minimum?.ToString(r.Definition==null?"0.###":"G9")??"—",r.Maximum?.ToString(r.Definition==null?"0.###":"G9")??"—",
                    EngineAge(r.AgeSeconds),r.Pgn.ToString()!,"#"+r.Evidence.Sequence],
                    r.Stale || r.Value==null ? style.Muted : style.Ink);
        }
        else if(section==1)
        {
            void Identity(string name,string? value,int pgn)
            {
                var g=ecu.Groups.FirstOrDefault(g=>g.Pgn==pgn);
                add([name,value??"—","","","",g?.Frames??""],value==null ? style.Muted : style.Accent);
            }
            Identity("NAME (hex)",ecu.NameHex,60928);
            Identity("NAME registrant",ecu.ManufacturerCode is int code ? $"{code} · {ecu.Manufacturer??"Unknown"}" : null,60928);
            Identity("Component make",ecu.Make,65259);
            Identity("Model",ecu.Model,65259);
            Identity("Serial number",ecu.Serial,65259);
            Identity("Unit",ecu.Unit,65259);
            Identity("Software",ecu.Software,65242);
            if(ecu.AssignedMake!=null)
                add(["Manual profile",ecu.AssignedMake,"","","",""],style.Warn);
            foreach(var g in ecu.Groups)
                add([g.Pgn.ToString(),g.Description,g.Count.ToString(),g.Length.ToString(),g.Pgn is 60928 or 65227 or 65242 or 65259 ? $"{g.AgeSeconds:0.#} s" : EngineAge(g.AgeSeconds),g.Frames],style.Ink);
        }
        else
        {
            void Report(string mode,EngineDiagnostics? report)
            {
                if(report==null)
                {
                    add([mode,"","No report observed","","","","","","",""],style.Muted);
                    return;
                }
                var color=report.Historical || report.AgeSeconds>=10 ? style.Muted : style.Ink;
                string age=report.Historical ? $"{report.AgeSeconds:0.0} s" : EngineAge(report.AgeSeconds);
                add([mode,"",report.Lamps,"",report.Faults.Count==0?"No DTCs reported":"Reported codes",
                    report.Faults.Count.ToString(),age,"","",report.Frames],color);
                foreach(var fault in report.Faults)
                {
                    var link=MarineFaultReferences.Match(ecu,fault);
                    if(link==null && ecu.Model?.StartsWith("MDDC",StringComparison.OrdinalIgnoreCase)!=true)
                        link=MarineExtensions.Faults.FirstOrDefault(r=>r.Family==(ecu.EngineFamily??ecu.AssignedMake) &&
                            r.Spn==fault.Spn && r.Fmi==fault.Fmi);
                    add([mode,fault.Spn?.ToString()??"—",link?.Parameter??fault.Parameter,fault.Fmi.ToString(),fault.Meaning,
                        fault.Occurrences?.ToString()??"—",age,link?.Reference??"—",fault.Raw,report.Frames],
                        !report.Historical && report.AgeSeconds<10 ? style.Error : style.Muted);
                }
            }
            Report("DM1 · active",ecu.Active);
            Report("DM2 · past",ecu.Previous);
        }
    }

    void ShowReference(Action<string[],Color> add)
    {
        var makes=J1939Catalog.Makes;
        switch(library.SelectedIndex)
        {
            case 0:
                matches.Text=$"{makes.Count} makes   ·   Examples only. Verify J1939 on your engine variant. A NAME code identifies the registered supplier.";
                foreach(var m in makes)
                    add([m.Make,m.Examples,m.Evidence,m.Codes.Length==0?"—":string.Join(", ",m.Codes)],style.Ink);
                break;
            case 1:
                matches.Text=$"{J1939Catalog.Manufacturers.Count:N0} NAME entries across all industries · CANboat J1939 v{J1939Catalog.Version}";
                foreach(var pair in J1939Catalog.Manufacturers)
                    add([pair.Key.ToString(),pair.Value,makes.FirstOrDefault(m=>m.Codes.Contains(pair.Key))?.Make??""],style.Ink);
                break;
            case 3:
                var index=MarineFaultReferences.All;
                matches.Text=$"{index.Count} references   ·   OXE 200 HP and Cummins QSM11 codes, Onan MDDC manual sections. Verify model and edition.";
                foreach(var entry in index)
                    add([entry.Family,entry.Spn.ToString(),entry.Fmi.ToString(),entry.Parameter,entry.Reference],style.Ink);
                break;
            case 4:
                matches.Text=$"Supplemental fields · {engineDb.LocalCount:N0} local · bit positions start at 0 · M = Motorola · * verify against a capture";
                foreach(var (pgn,group) in MarineExtensions.VolvoGroups)
                    add(["Volvo Penta",pgn.ToString(),"—",group,"—","Raw only","YDEG-04 p.45"],style.Muted);
                foreach(var m in engineDb.Definitions.OrderBy(m=>m.Make).ThenBy(m=>m.Pgn))
                {
                    string scope=(m.Make??"All")+(m.Model==null?"":" "+m.Model)+(m.Source is int sa?$" · 0x{sa:X2}":"");
                    foreach(var f in m.Signals)
                        add([scope,m.Pgn.ToString(),f.Spn?.ToString()??"—",f.Name+(f.Case is uint v?$" · mux {v}":""),
                            $"{f.Start} / {f.Bits}"+(f.Motorola?" M":""),$"{f.Factor:G6} {f.Unit}",m.Reference],style.Ink);
                }
                break;
            case 5:
                var source=Controller;
                string? make=source?.EngineFamily??source?.Make??source?.AssignedMake;
                matches.Text=make==null?"Controller examples · identify a make or assign a profile in Database to compare received signals.":
                    $"{make}   ·   Documented controller capabilities. A missing signal may be optional or unavailable on this installation.";
                var groups=MarineExtensions.Coverage.Where(c=>make==null || c.Make==make).ToArray();
                if(groups.Length==0) matches.Text=$"No controller checklist for {make}. Measurements and raw traffic are still available.";
                foreach(var group in groups)
                    foreach(int spn in group.Spns)
                    {
                        var reading=make==null ? null : data.Can?.Readings.FirstOrDefault(r=>r.Device==source?.Device && r.Spn==spn);
                        string name=J1939Catalog.Parameters.GetValueOrDefault(spn)??engineDb.Parameter(spn)??"—";
                        add([$"{group.Make} {group.Controller}",spn.ToString(),name,
                            reading==null?"—":$"{reading.Display} {reading.Unit}",
                            make==null?"Reference":reading==null?"Not seen":EngineAge(reading.AgeSeconds),group.Reference],
                            reading==null || reading.Stale?style.Muted:style.Ink);
                    }
                break;
            case 6:
                matches.Text="DEIF references and MAN MMDS display examples. MAN display numbers have no confirmed DM1 mapping.";
                add(["MAN D2676 LE4xx","3100","—","MMDS · EDC collective error","MAN 51.99493-8607 p.80"],style.Muted);
                add(["MAN D2676 LE4xx","4022","—","MMDS · SFFR collective error","MAN 51.99493-8607 p.80"],style.Muted);
                foreach(var entry in MarineExtensions.Faults)
                    add([entry.Family,entry.Spn.ToString(),entry.Fmi.ToString(),entry.Parameter,entry.Reference],style.Ink);
                break;
            default:
                var layouts=J1939Catalog.Layouts;
                matches.Text=$"{layouts.Count} telemetry PGNs    ·    {layouts.Values.Sum(l=>l.Fields.Length)} fields    ·    CANboat J1939 v{J1939Catalog.Version} with local corrections";
                foreach(var l in layouts.Values)
                    foreach(var f in l.Fields)
                        add([l.PGN.ToString(),l.Description,f.SPN?.ToString()??"—",f.Name,f.Unit??"—",
                            l.Complete?"Standard":"Partial *"],l.Complete?style.Ink:style.Warn);
                break;
        }
    }
}
