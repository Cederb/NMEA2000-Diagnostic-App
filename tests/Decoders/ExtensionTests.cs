using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using static Nmea.Diagnostics.ProtocolTrace;

namespace Nmea.Diagnostics;

internal static class ExtensionTests
{
    internal static void Run()
    {
        var entries=Canboat.Entries.Where(x=>x.Source=="Community").ToArray();
        Require(entries.Count(x=>x.Id.StartsWith("garmin"))==42 &&
            entries.Count(x=>x.Id.StartsWith("mercury"))==9 &&
            entries.Count(x=>x.Id.StartsWith("fusion"))==9 &&
            entries.Single(x=>x.Id.StartsWith("navico")).Id=="navicoAlert","Reviewed variant set");
        foreach (var e in entries)
        {
            var variants=Canboat.Variants(e.Pgn);
            var d=variants.Single(x=>x.Id==e.Id);
            Require(e.Status=="Experimental" && !variants.Any(x=>x!=d && CustomDatabase.Overlaps(d,x)),
                "Overlapping variant "+e.Id);
            var body=new byte[d.Length ?? d.MinLength!.Value + d.Fields.Count(f=>f.FieldType=="STRING_LZ")*2];
            foreach (var m in d.Matches)
            for (int i=0;i<m.BitLength;i++)
                if ((m.Match!.Value & (1UL<<i))!=0) body[(m.BitOffset+i)/8]|=(byte)(1<<((m.BitOffset+i)%8));
            var trace=new ProtocolTrace();
            CanboatTests.Send(trace,d.PGN,body);
            var result=trace.Current;
            Require(result.CompletedMessages==1 && result.Measurements.Count>0 &&
                result.Streams.Single().Key.Reference.StartsWith("Experimental · "+d.Description) &&
                result.Measurements.All(m=>m.RawHex==Convert.ToHexString(body)), "Dispatch failed "+e.Id);
        }
        var opaque=CanboatTests.Read(126720,"E5986C07020219000102030405060708090A0B0C0D");
        Require(opaque.Opaque && opaque.Partial &&
            opaque.Fields.Single().Meaning=="0102030405060708090A0B0C0D","Garmin opaque evidence");
        static FieldValue Get(int pgn,string hex,string key) =>
            CanboatTests.Read(pgn,hex).Fields.Single(f=>f.Key==key);
        Require(Get(61184,"E598101704041403","Slot").Value==3,"Garmin keepalive");
        Require(Get(126720,"E5981017040400A7FF00004841","Motor Voltage") is { Value:12.5,Unit:"V" },"Garmin voltage");
        Require(Get(130820,"A39909400306C4","State").Meaning=="Connected" &&
            Get(130820,"A39909400306C4","RSSI").Value==-60,"Fusion status");
        Require(Get(130820,"A3993E80014100014200014300","Part Number").Meaning=="C","Fusion strings");
        Require(Get(130830,"9098FA","Single Lever Mode").Meaning=="Docking Mode","Mercury status");
        Require(Get(130822,"139900021880000034120000000000000000000000000000","Alert ID").Value==4660,"Navico alert");
        Require(Get(130816,"90984000000000070000000000000000000000","[1] Fault Number").Value==7,"Alarm records");
        try { CanboatTests.Read(130816,"90984000000000"); throw new Exception("Missing fault body"); }
        catch (FormatException) { }

        var raw=new ProtocolTrace();
        CanboatTests.Send(raw,128793,new byte[8]);
        Require(raw.Current.Pgns.Single() is { Support:"Unverified", Messages:0 } &&
            raw.Current.RawFrames.Count==1 && !raw.Current.Measurements.Any(),"Unverified layout fabricated readings");
        Custom();
    }

    private const string Example = """
        {"Version":1,"PGNs":[
          {"PGN":130999,"Id":"sample","Description":"Synthetic","Type":"Single","Length":8,
            "Fields":[
              {"Name":"Brand","BitOffset":0,"BitLength":16,"Match":39679},
              {"Name":"Zone","BitOffset":16,"BitLength":8,"Key":true},
              {"Name":"Reading","BitOffset":24,"BitLength":16,"Signed":true,"Resolution":0.1,"Offset":2,"UnknownValue":32767},
              {"Name":"Switch","BitOffset":40,"BitLength":2,"Labels":{"0":"Off","1":"On"}}]},
          {"PGN":130998,"Id":"long","Description":"Long synthetic","Type":"Fast","Length":12,
            "Fields":[{"Name":"Tag","BitOffset":0,"BitLength":64,"Kind":"Text"},
                      {"Name":"Signal","BitOffset":64,"BitLength":32,"Kind":"Float"}]}
        ]}
        """;

    private static void Custom()
    {
        string path=Path.Combine(Runner.OutputDirectory,"custom","test.json");
        var before=new ProtocolTrace();
        var db=CustomDatabase.Parse(Example);
        Require(Canboat.Custom==null && db.Entries.Count==2,"Parsing changed the session");
        try
        {
            CustomDatabase.Install(db,path);
            Require(PgnCatalog.Coverage(130999)=="Custom" && Canboat.PgnCount==349,"Custom catalog not active");
            var t=new ProtocolTrace();
            var data=Convert.FromHexString("FF9A02E2FF01FFFF");
            CanboatTests.Send(before,130999,data);
            CanboatTests.Send(t,130999,data);
            Require(!before.Current.Measurements.Any() && before.Current.Pgns.Single().Description=="" &&
                t.Current.Measurements.Single(m=>m.Field.Key=="Reading") is { Field.Value:-1, Key.Reference:"Custom · sample · Zone 2" } &&
                t.Current.Measurements.Any(m=>m.Field.Meaning=="On"),"Custom selector, scale, name or session isolation");
            CanboatTests.Send(t,130998,Convert.FromHexString("424F41540000000000004841"));
            Require(t.Current.Measurements.Any(m=>m.Field.Meaning=="BOAT") &&
                t.Current.Measurements.Any(m=>m.Field.Value==12.5 && m.FrameSequences.Count==2),"Custom fast packet");
            Require(CanboatTests.Read(130999,"FFFF02E2FF01FFFF").Fields.Length==0,"Selector ignored");
            Require(CanboatTests.Read(130999,"FF9A02FF7F01FFFF").Fields.Single(f=>f.Key=="Reading").Validity==
                FieldValidity.Unavailable,"Explicit sentinel");
            void Reject(string text)
            {
                try { CustomDatabase.Parse(text); }
                catch(Exception e) when (e is InvalidDataException or JsonException) { return; }
                throw new Exception("Invalid custom database accepted · "+text[..Math.Min(text.Length,140)]);
            }
            Reject(Example.Replace("130999","127250"));
            Reject(Example.Replace("130999","129038"));
            Reject(Example.Replace("130999","126270"));
            Reject(Example.Replace("130999","130998"));
            Reject(Example.Replace("130998","130999").Replace("Fast","Single").Replace("12,","8,")
                .Replace("64,\"Kind\":\"Text\"","32,\"Kind\":\"Text\"").Replace("BitOffset\":64","BitOffset\":32"));
            Reject(Example.Replace("130999","127257").Replace("39679","0"));
            Reject(Example.Replace("130999","65280").Replace("39679","40767"));
            Reject(Example.Replace("130999","61184").Replace("39679","39141"));
            Reject(Example.Replace("130999","130316"));
            Reject(Example.Replace("130999","127493"));
            Reject(Example.Replace("130999","60416"));
            Reject(Example.Replace("sample","sample|field"));
            Reject(Example.Replace("long","sample"));
            Reject(Example.Replace("39679","70000"));
            Reject(Example.Replace("BitOffset\":24","BitOffset\":22"));
            Reject(Example.Replace("BitOffset\":24","BitOffset\":2147483647"));
            Reject(Example.Replace("Resolution","Resoultion"));
            Reject(Example.Replace("0.1","1e500"));
            Reject(Example.Replace("Version\":1","Version\":1,\"Version\":1"));
            Reject(Example.Replace("Version\":1","Version\":2"));
            Reject(Example.Replace("0.1","0"));
            Reject(Example.Replace("On","On\\nOff"));
            Reject(Example.Replace("39679","null").Replace("130999","127257"));
            Reject(Example.Replace("Brand","Zone"));
            Reject(Example.Replace("\"1\":\"On\"","\"8\":\"On\""));
            Reject(new string(' ',1024*1024+1));
            File.WriteAllText(path,"{}");
            try { CustomDatabase.LoadInstalled(path); throw new Exception("Corrupt file accepted"); }
            catch(Exception e) when (e is InvalidDataException or JsonException) { }
            Require(Canboat.Custom==db,"Failed import changed the catalog");
            db.Export(path);
            CustomDatabase.LoadInstalled(path);
            Require(Canboat.Custom?.Revision==db.Revision,"Installed file not reproducible");
            var supplied=CustomDatabase.Parse(Example.Replace("130999","128793"));
            CustomDatabase.Install(supplied,path);
            Require(PgnCatalog.IsSingle(128793) && PgnCatalog.Coverage(128793)=="Custom",
                "Reference could not be supplied by a user");
            Require(t.Current.CatalogVersion!.Contains(db.Revision),"Session version changed after activation");
        }
        finally { CustomDatabase.Install(null,path); }
        Require(Canboat.Custom==null && !File.Exists(path) && PgnCatalog.Coverage(130999)=="Unknown"
            && PgnCatalog.Coverage(128793)=="Unverified","Restore did not remove custom layer");
    }
}
