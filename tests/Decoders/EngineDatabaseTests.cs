using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Nmea.Diagnostics;

internal static class EngineDatabaseTests
{
    static void Check(bool success,string detail)
    {
        if(!success) throw new Exception(detail);
    }

    internal static string Fixture(string file)
    {
        string path=Path.Combine(Runner.OutputDirectory,file);
        using var stream=typeof(EngineDatabaseTests).Assembly.GetManifestResourceStream(file)!;
        using var output=File.Create(path);
        stream.CopyTo(output);
        return path;
    }

    static void Invalid(Action action)
    {
        try { action(); }
        catch(Exception e) when(e is InvalidDataException or JsonException or System.Xml.XmlException) { return; }
        throw new Exception("Invalid database accepted.");
    }

    static string Workbook(bool unsafeXml=false)
    {
        string path=Path.Combine(Runner.OutputDirectory,unsafeXml?"bad.xlsx":"annex.xlsx");
        using var file=File.Create(path);
        using var zip=new ZipArchive(file,ZipArchiveMode.Create);
        void Write(string name,string xml)
        {
            using var writer=new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(xml);
        }
        Write("xl/sharedStrings.xml",(unsafeXml?"<!DOCTYPE sst>":"")+
            "<sst><si><t>PGN</t></si><si><r><t>Aux </t></r><r><t>speed</t></r></si></sst>");
        Write("xl/worksheets/sheet1.xml","<worksheet><sheetData><row><c><v>2026</v></c></row></sheetData></worksheet>");
        Write("xl/worksheets/sheet2.xml","""
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>
            <row><c r="A2" t="s"><v>0</v></c><c r="B2" t="inlineStr"><is><t>SPN</t></is></c>
            <c r="D2"><v>SPN Name</v></c><c r="E2"><v>SPN Position in PGN</v></c>
            <c r="F2"><v>SPN Length</v></c><c r="G2"><v>Resolution</v></c><c r="H2"><v>Offset</v></c></row>
            <row><c r="A3"><v>64898</v></c><c r="B3"><v>523456</v></c>
            <c r="D3" t="s"><v>1</v></c><c r="E3"><v>4,5</v></c><c r="F3"><v>16 bits</v></c>
            <c r="G3"><v>0.125 rpm per bit</v></c><c r="H3"><v>0</v></c></row>
            <row><c r="A4"><v>64900</v></c><c r="B4"><v>523458</v></c>
            <c r="D4" t="s"><v>1</v></c><c r="E4"><v>1</v></c><c r="F4"><v>8 bits</v></c>
            <c r="G4"><f>1+2</f><v>3</v></c><c r="H4"><v>0</v></c></row>
            </sheetData></worksheet>
            """);
        return path;
    }

    internal static void Run()
    {
        var baseline=EngineDatabase.Default;
        string dbc=Fixture("test-lab.dbc"),csv=Fixture("test-annex.csv"),json=Fixture("test-lab.json");
        var first=baseline.Import(dbc,"AB Volvo Penta");
        Check(first.Added==4 && first.Skipped==0 && baseline.LocalCount==0,"DBC staging");
        Invalid(()=>baseline.Import(dbc));
        Invalid(()=>first.Database.Import(dbc,"Volvo Penta"));
        var second=first.Database.Import(csv);
        Check(second.Added==3 && second.Skipped==0,"Digital Annex CSV");
        var third=second.Database.Import(Workbook());
        Check(third.Added==1 && third.Skipped==1,"Digital Annex XLSX");
        Invalid(()=>baseline.Import(Workbook(true)));
        var db=third.Database.Import(json).Database;
        Check(db.LocalCount==10,"Combined database");
        string path=Path.Combine(Runner.OutputDirectory,"persisted.json");
        db.Save(path);
        db=EngineDatabase.Load(path);
        string raw=File.ReadAllText(json);
        Invalid(()=>EngineDatabase.Parse(raw.Replace("\"Bits\": 16","\"Bits\": 20")));
        Invalid(()=>EngineDatabase.Parse(raw.Replace("65315","65226")));
        Invalid(()=>EngineDatabase.Parse(raw.Replace("\"Version\": 1","\"Version\": 1, \"Version\": 1")));
        Invalid(()=>EngineDatabase.Parse(raw.Replace("\"Start\": 16","\"Start\": 63")));
        Invalid(()=>EngineDatabase.Parse(raw.Replace("65315","61444")));
        Invalid(()=>EngineDatabase.Parse(raw.Replace("Volvo Penta"," ")));
        string broken=Path.Combine(Runner.OutputDirectory,"invalid.dbc");
        foreach(string variant in new[]{File.ReadAllText(dbc).Replace("Page M","Page"),
            File.ReadAllText(dbc)+"\nSIG_VALTYPE_ 2566857216 LabTemp : 1;",
            File.ReadAllText(dbc).Replace("15|16","63|16"),"BO_ 890 Test: 8 TEST\n SG_ R : 0|8@1+ (1,0) [0|1] \"V\" TEST"})
        {
            File.WriteAllText(broken,variant);
            Invalid(()=>baseline.Import(broken,"Volvo Penta"));
        }
        var context=new AdapterContext("TEST") { Can=new(new(250,true),"j1939") };
        var clock=SystemClock.Instance;
        long sequence=0;
        var session=new J1939Analysis(clock,db);
        void Send(int pgn,string hex,int sa=0)
        {
            var bytes=Convert.FromHexString(hex);
            session.Accept(new(Guid.Empty,++sequence,clock.UtcNow,clock.Ticks,context,
                0x18000000u|((uint)pgn<<8)|(uint)sa,true,false,bytes.Length,bytes));
        }
        void Component(string text,int sa=0)
        {
            byte[] data=Encoding.ASCII.GetBytes(text);
            int count=(data.Length+6)/7;
            Send(60416,$"20{data.Length:X2}00{count:X2}FFEBFE00",sa|(255<<8));
            for(int i=0;i<count;i++)
                Send(60160,$"{i+1:X2}"+Convert.ToHexString(data.Skip(i*7).Take(7).ToArray()).PadRight(14,'F'),sa|(255<<8));
        }
        CanReading[] Readings()=>session.Snapshot().Can!.Readings.ToArray();
        CanReading Signal(string name)=>Readings().Single(r=>r.Name==name);
        void Number(int spn,double expected)=>Check(Readings().Single(r=>r.Spn==spn).Value==expected,$"SPN {spn}");
        Send(65314,"01F8FF01FFFFFFFF");
        Check(Readings().Length==0,"Unidentified ECU leaked OEM signals");
        Component("Volvo Penta*D12*SN*Test*");
        Send(65314,"01F8FF01FFFFFFFF");
        Number(520004,-4);
        Check(!Readings().Any(r=>r.Name=="LabTemp") && Signal("Pump").Text=="Running","Multiplexer / enum");
        Send(65314,"02010400FFFFFFFF");
        Check(Signal("LabTemp").Value==90 && Signal("Pump").Text=="Idle","Motorola");
        Send(65315,"7B00010000000000");
        Check(Signal("Test valve").Text=="Open" && Math.Abs(Signal("Test oil flow").Value!.Value-12.3)<1e-8,"Scoped JSON");
        Send(65351,"F7FF7FFFFFFFFFF7");
        Check(Signal("VP71 · Engine").Text=="Running","VP71");
        Send(65373,"0000000000000000");
        Check(session.Snapshot().Can!.Engines[0].Groups.Single(g=>g.Pgn==65373).Description.Contains("trim") &&
            !Readings().Any(r=>r.Pgn==65373),"Volvo trim must remain reference-only");
        Send(64896,"002864FFFFFFFFFF");
        Number(520001,47); Number(520002,200);
        Send(64897,"000AFFFFFFFFFFFF");
        Number(520003,4);
        Send(64898,"000000803EFFFFFF");
        Number(523456,2000);
        Send(64898,"00000000FEFFFFFF");
        Check(Signal("Aux speed").Text=="Error" && Signal("Aux speed").Maximum==2000,"Status indicator");
        Component("Cummins*QSM11***");
        Send(65314,"01F8FF01FFFFFFFF");
        Check(Readings().Length==0,"Address reuse");
        Send(65279,"01FFFFFFFFFFFFFF");
        Check(Signal("Water in fuel").Text=="Yes","SPN 97");
        Component("Scania*S8***");
        Send(0xFF81,"00FF100100000000");
        Check(Readings().Length==0,"Unknown DLN version");
        Send(0xFF81,"A1FF100100000000");
        Check(Signal("DLN2 · Low oil pressure").Text=="On","DLN2");
        Send(0xFF87,"7D00000000000000");
        Send(0xFF88,"007D000000000000");
        Check(Signal("DLN7 · Reductant").Value==50 && Signal("DLN8 · Fan speed").Value==2000,"DLN7/8");
        Component("CAT*C18***");
        Send(64870,"6465000000000066");
        Number(4076,60); Number(4193,61); Number(6209,62);
        Send(65187,"0028002800280028");
        Check(!Readings().Any(r=>r.Spn==1137),"Exhaust controller scope");
        Component("CAT*C18***",241);
        Send(65187,"0028002800280028",241);
        Number(1137,47); Number(1140,47);
        Component("MTU*MDEC***");
        Send(65284,"3400000000000000");
        Check(!Readings().Any(r=>r.Spn==1218),"MTU MDEC confused with Smart Connect");
        Component("MTU*ECU9***");
        Send(65284,"3401000000000000");
        Number(1218,308);
        Component("Cummins*MDDCA***",234);
        Send(65280,"040350FFFFFFFFFF",234);
        Check(Signal("Genset status").Text=="Running" && Signal("Genset load").Value==80,"Onan type 3");
        Send(65280,"04037AFFFFFFFFFF",234);
        Check(Signal("Genset load").Text=="Out of range","Onan load limit");
        Send(65280,"040150FFFFFFFFFF",234);
        Check(!Readings().Any(r=>r.Name=="Genset load"),"Load leaked into type 1");
        Component("Cummins*QSM11***",234);
        Send(65280,"040350FFFFFFFFFF",234);
        Check(!Readings().Any(r=>r.Name=="Genset status"),"Onan layout leaked to QSM11");
        Check(baseline.Definitions.Sum(d=>d.Signals.Length)==44 && baseline.Definitions.Count()==16,"Supplement counts");
        session=new J1939Analysis(clock,db,new Dictionary<int,string>{{3,"Volvo Penta"}});
        Send(65314,"01F8FF01FFFFFFFF",3);
        Number(520004,-4);
        session.Reset(ResetReason.Gap);
        Send(65314,"01F8FF01FFFFFFFF",3);
        Check(Readings().Length==0,"Manual assignment after loss");
        session.Reset(ResetReason.Seek);
        Component("Cummins*QSM11***",3);
        Send(65314,"01F8FF01FFFFFFFF",3);
        Check(Readings().Length==0,"Manual assignment conflicted with actual make");
        Check(MarineExtensions.Coverage.Select(c=>c.Make).Distinct().Count()==6 &&
            MarineExtensions.Faults.Count==31,"Controller coverage");
    }
}
