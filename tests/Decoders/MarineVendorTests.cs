using System;
using System.Collections.Generic;
using System.Linq;
using static Nmea.Diagnostics.ProtocolTrace;

namespace Nmea.Diagnostics;

internal static class MarineVendorTests
{
    static uint Id(int pgn,int source=47)=>0x18000000u|((uint)pgn<<8)|(uint)source;
    static IReadOnlyList<MarineValue> Read(ProtocolTrace trace)=>MarineMeasurements.Project(trace.Current,"nmea2000");
    static void Fast(ProtocolTrace trace,int pgn,byte[] payload,int sequence=0)
    {
        uint id=Id(pgn)|(pgn==126720?0xff00u:0);
        foreach(var f in Packets(payload,sequence)) trace.Analysis.Accept(trace.Raw(id,f));
    }
    static void Run()
    {
        CatalogCoverage();
        Banks();
        CzAndMaretron();
        Controllers();
        Victron();
        Exclusions();
    }

    // Exercise every selected layout through the transport and snapshot pipeline.
    // The independent wire fixtures below verify the actual selectors, values and units.
    static void CatalogCoverage()
    {
        var variants=Canboat.Defaults.ByPgn.Values.SelectMany(v=>v)
            .Where(d=>d.Source=="CANboat" && MarineVendor.Uses(d.Description)).ToArray();
        Require(variants.Length==39 && variants.Select(d=>d.Description).Distinct().Count()==39,
            "Missing or ambiguous marine vendor descriptions");
        foreach(var d in variants)
        {
            var trace=new ProtocolTrace();
            var data=new byte[d.Length??(d.MinLength!.Value+1)];
            foreach(var field in d.Matches)
            for(int i=0;i<field.BitLength;i++)
                if(((field.Match!.Value>>i)&1)!=0)
                {
                    int bit=field.BitOffset+i;
                    data[bit/8]|=(byte)(1<<(bit%8));
                }
            if(d.PGN==130826) data[3]=1; // One repeated indicator
            CanboatTests.Send(trace,d.PGN,data);
            var rows=Read(trace);
            Require(rows.Count>0 && rows.All(v=>v.Tentative==!d.Complete && v.Source.Contains(d.Description)),
                "Missing or misclassified marine report "+d.Description);
        }
    }

    static void Banks()
    {
        var trace=new ProtocolTrace();
        var monitor=new CircuitMonitor();
        void Observe(string hex)
        {
            trace.Send(Id(127501),hex);
            monitor.Observe(Read(trace));
        }
        Observe("0101000000000000");
        var first=Read(trace);
        Observe("0200000000000000");
        Observe("0100000000000000");
        monitor.Observe(first);
        monitor.Observe(Read(trace));
        var change=monitor.Changes.Single();
        Require(change.Before.Text=="On" && change.After.Text=="Off" && change.After.Label=="Channel 1" &&
            change.Before.Instance==1 && change.After.Instance==1 && change.After.Sequence==3,
            "Switch transitions preserve the original bank and evidence");
        Observe("0103000000000000"); // Unavailable
        Observe("0101000000000000");
        Observe("0102000000000000"); // Error
        Observe("0100000000000000");
        Require(monitor.Changes.Count()==1,"An unknown state does not establish a transition");
        trace.Tick(12000);
        monitor.Observe(Read(trace));
        Observe("0101000000000000");
        Require(monitor.Changes.Count()==1,"No transitions across stale intervals");
        monitor.Interrupt("");
        Observe("0100000000000000");
        Require(monitor.Changes.Count()==1,"No transitions across loss");
        monitor.Clear();
        Observe("0101000000000000");
        Require(!monitor.Changes.Any(),"Reset clears circuit history");
        trace.Send(Id(127500),"000101FF00000000");
        trace.Send(Id(127500),"000202FF00000000");
        var states=Read(trace).Where(v=>v.Pgn==127500).ToArray();
        Require(states.Count(v=>v.Label=="State")==2 && states.All(v=>v.Label is "Status" or "State"),
            "Connection selectors isolate controller states and exclude control bits");
    }

    static void CzAndMaretron()
    {
        var trace=new ProtocolTrace();
        trace.Send(Id(65283),"2799030010000000");
        trace.Send(Id(65283),"2799040020000000");
        trace.Send(Id(65284),"2799030201000000");
        trace.Send(Id(65284),"2799030302000000");
        trace.Send(Id(65284),"899802013200FFFF");
        trace.Send(Id(65284),"899802024600FFFF");
        trace.Send(Id(65295),"279903010C001100");
        trace.Send(Id(65295),"279903020C001100");
        var values=Read(trace);
        Require(values.All(v=>v.Tentative && v.System==VesselSystem.Switching),"Unverified vendor table tracking");
        Require(values.Count(v=>v.Pgn==65283)==24 && values.Where(v=>v.Label=="Channel 0 Value").Select(v=>v.Value)
            .Order().SequenceEqual(new double?[]{1,2}),"CZone DIP switch selectors");
        Require(values.Count(v=>v.Label=="Bitmap")==2,"Two CZone types on one module");
        var currents=values.Where(v=>v.Label=="Breaker Current").ToArray();
        Require(currents.Length==2 && currents.All(v=>v.Instance==2 && v.Source.Contains("Indicator Number")) &&
            currents.Select(v=>v.Id).Distinct().Count()==2 && currents.Any(v=>v.Display=="5 A"),"Maretron breaker channels");
        Require(values.Count(v=>v.Label=="Alarm Type" && v.Text=="Over Current" && !v.Alarm)==2,
            "Alarm type and source do not imply an active fault");

        var payload=new byte[28];payload[0]=0x27;payload[1]=0x99;payload[2]=6;payload[3]=0;payload[4]=50;payload[5]=125;
        Fast(trace,130822,payload);
        payload[3]=1;Fast(trace,130822,payload,1);
        payload[2]=7;Fast(trace,130822,payload,2);
        payload[2]=1;payload[3]=6;Fast(trace,130817,payload,3);
        values=Read(trace);
        var outputs=values.Where(v=>v.Pgn==130822).ToArray();
        Require(outputs.Length==48 && outputs.Select(v=>v.Source).Distinct().Count()==3 &&
            outputs.Where(v=>v.Label=="Output 0 Current").All(v=>v.Value==5 && v.Unit=="A" && v.Frames.Count==5),
            "CZone module and page isolation");
        Require(values.Single(v=>v.Pgn==130817 && v.Label=="Output 0 Current").Value==10 &&
            values.Single(v=>v.Pgn==130817 && v.Label=="Output 0 Level").Value==12.5,"AC scaling differs from DC");

        byte[] status=new byte[23];
        status[0]=0x89;status[1]=0x98;status[2]=4;status[3]=1;status[22]=1;
        Fast(trace,130836,status);
        status[3]=2;Fast(trace,130836,status,1);
        Fast(trace,130837,status);
        var reports=Read(trace).Where(v=>v.Metric=="switch.state").ToArray();
        Require(reports.Length==3 && reports.All(v=>v.Text=="On" && !v.Tentative &&
            v.Source.Contains("Indicator Number") && v.Label=="Switch Status"),"Maretron counter and timer states");
        Fast(trace,130826,[0x89,0x98,3,2,4,0]);
        Require(Read(trace).Count(v=>v.Pgn==130826 && v.Label.EndsWith("Indicator Status"))==2,"Repeated indicators");
    }

    static void Controllers()
    {
        var trace=new ProtocolTrace();
        trace.Send(Id(65359),"3B9F001027204E00");
        trace.Send(Id(65314),"C698000000020000");
        trace.Send(Id(65410),"8798003075E80300");
        trace.Send(Id(65280),"3F9FE8030000FFFF");
        trace.Send(Id(65313),"1399012300000000");
        trace.Send(Id(65313),"1399024500000000");
        trace.Send(Id(65305),"419F010A01000000");
        Fast(trace,126720,Convert.FromHexString("E5981017040405F0FF3A07"));
        Fast(trace,126720,Convert.FromHexString("E5981017040405EFFF0807"),1);
        Fast(trace,130822,Convert.FromHexString("909800010101000002"));
        Fast(trace,130822,Convert.FromHexString("909801010101000002"),1);
        Fast(trace,130817,Convert.FromHexString("329919000100000000B00400007B002000"));
        var values=Read(trace);
        Require(values.All(v=>v.Tentative),"Partial variants must carry their confidence flag");
        Require(Math.Abs((values.Single(v=>v.Metric=="navigation.heading").Value??0)-180/Math.PI)<1e-6,
            "SeaTalk true pilot heading conversion");
        Require(values.Single(v=>v.Pgn==65314) is {System:VesselSystem.Transmission,Value:1},"Yamaha neutral");
        Require(values.Single(v=>v.Label=="Supply Voltage").Value==10,"Airmar supply voltage");
        Require(values.Single(v=>v.Label=="Heave").Value==1,"Furuno heave");
        Require(values.Count(v=>v.Label=="Depth Quality")==2,"Navico depth instances");
        Require(values.Single(v=>v.Pgn==65305).Source.Contains("Simnet: Pilot Mode"),"Simnet report selector");
        var rpm=values.Where(v=>v.Metric=="engine.rpm").ToArray();
        Require(rpm.Length==2 && rpm.Any(v=>v.Value==1850 && v.Source.Contains("RPM A")) &&
            rpm.Any(v=>v.Value==1800 && v.Source.Contains("RPM B")),"Garmin RPM variant selection");
        Require(values.Count(v=>v.Label=="Engine State")==2,"Mercury engine instances");
        Require(values.Single(v=>v.Label=="Motor Voltage").Value==12,"Sleipner motor voltage");
    }

    static void Victron()
    {
        var trace=new ProtocolTrace();
        var monitor=new CircuitMonitor();
        trace.Send(0x1CEFFF40,"669907DF03010000");
        var unknown=Read(trace);
        Require(unknown.Count>0 && unknown.All(v=>v.Tentative && v.Metric!="switch.state"),
            "Victron DF07 remains ambiguous until DF06 identifies the channel");
        trace.Send(0x1CEFFF40,"669906DF0180FF00"); // Input
        trace.Send(0x1CEFFF40,"669906DF02010000"); // Output
        trace.Send(0x1CEFFF40,"669907DF01010000");
        trace.Send(0x1CEFFF40,"669907DF02010000");
        var rows=Read(trace);
        Require(rows.Single(v=>v.Metric=="switch.state") is {Instance:2,Tentative:false,Value:1} &&
            rows.Any(v=>v.Label=="Input fault" && v.Instance==1) && !rows.Any(v=>v.Label.Contains("Unused input bit")),
            "Only confirmed output reports are switch states");
        monitor.Observe(rows);
        trace.Send(0x1CEF2040,"669907DF02000000"); // Directed write
        trace.Send(0x1CEFFF40,"669907DF01000000"); // Input recovers
        monitor.Observe(Read(trace));
        Require(!monitor.Changes.Any(),"Input fault changes and directed writes are not output changes");
        trace.Send(0x1CEFFF40,"669907DF02000000");
        monitor.Observe(Read(trace));
        Require(monitor.Changes.Single().After is {Instance:2,Value:0},"Victron output transition");
    }

    static void Exclusions()
    {
        var trace=new ProtocolTrace();
        trace.Send(Id(127502),"0101000000000000");
        trace.Send(Id(65280),"2799010100001000"); // CZone control
        trace.Send(Id(65280),"3299010000000000"); // Sleipner command
        trace.Send(Id(65283),"2779010000000000"); // wrong industry
        trace.Send(Id(65283),"2899010000000000"); // wrong manufacturer
        trace.Send(Id(65441),"1399000000000000"); // Naviop control
        trace.Send(0x1CEFFF40,"669908DF00111100"); // Victron channel control
        trace.Send(0x1CEF2040,"669907DF00010000"); // directed write to a status register
        Fast(trace,126720,Convert.FromHexString("E598101704040274FF3A07")); // Garmin turn angle order
        Fast(trace,126720,Convert.FromHexString("E5981017050405F0FF3A07"),1); // wrong wrapper
        Require(!Read(trace).Any(),"Commands, unmatched layouts and ambiguous packets must not become status. Unexpected "+string.Join(", ",Read(trace).Select(v=>v.Definition)));
    }
}
