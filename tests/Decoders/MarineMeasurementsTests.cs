using System;
using System.Collections.Generic;
using System.Linq;
using static Nmea.Diagnostics.ProtocolTrace;

namespace Nmea.Diagnostics;

internal static class MarineMeasurementsTests
{
    internal static void Run()
    {
        Native();
        Sources();
        Victron();
        Ac();
        Warnings();
        Engine();
        Battery();
    }

    static void Check(MarineValue value,double expected,string unit)
    {
        Require(value.Validity==FieldValidity.Valid && value.Unit==unit &&
            Math.Abs((value.Value??double.NaN)-expected)<1e-6,$"{value.Metric} · {value.Display}, expected {expected} {unit}");
    }

    static uint Id(int pgn,int source=64) => 0x18000000u | ((uint)pgn<<8) | (uint)source;

    static void Native()
    {
        var trace=new ProtocolTrace(new(MissingAfterMs:new Dictionary<int,int> { [127488]=250 }));
        trace.Send(Id(127488),"01E8030000F6FFFF");
        trace.Send(Id(127488),"02D0070000F6FFFF");
        var packet=new byte[26];
        packet[0]=1;
        packet[1]=0xA0; packet[2]=0x0F; // 400 kPa
        packet[5]=0x30; packet[6]=0x75; // 300 K
        packet[11]=0x10; packet[12]=0x0E; // 3600 seconds
        packet[20]=4;
        foreach(var fragment in Packets(packet)) trace.Analysis.Accept(trace.Raw(Id(127489),fragment));
        trace.Send(Id(127508),"002E05E0FF307501");
        trace.Send(Id(127508),"002E05E0FF947501");
        foreach(var fragment in Packets([0,0,0,86,96,0x78,0,25,0,172,0]))
            trace.Analysis.Accept(trace.Raw(Id(127506),fragment));
        foreach(var fragment in Packets([0,1,1,80,95,0x78,0,25,0,172,0],1))
            trace.Analysis.Accept(trace.Raw(Id(127506),fragment));
        trace.Send(Id(127505),"21D43010270000FF");
        trace.Send(Id(127505),"31D43010270000FF");
        trace.Send(Id(129026),"01FC1027FA00FFFF");
        trace.Send(Id(129025),"816967FF80969800");
        trace.Send(Id(127250),"011027FF7FFF7FFC");
        trace.Send(Id(130306),"01FA00102702FFFF");
        trace.Send(Id(128267),"01D20400000CFEFF");
        trace.Send(Id(127493),"0100000000000000");
        trace.Send(Id(127501),"0101000000000000");
        var values=MarineMeasurements.Project(trace.Current,"nmea2000");
        MarineValue Get(string key) => values.Single(v=>v.Metric==key);
        Require(values.Select(v=>v.Id).Distinct().Count()==values.Count,"NMEA signal identity");
        Check(values.Single(v=>v.Metric=="engine.rpm" && v.Instance==1),250,"rpm");
        Check(values.Single(v=>v.Metric=="engine.rpm" && v.Instance==2),500,"rpm");
        var oil=Get("engine.oilPressure");
        Check(oil,400,"kPa");
        Require(oil is { System:VesselSystem.Propulsion,Address:64,Pgn:127489,Instance:1,Frames.Count:4 } &&
            oil.Definition.Contains("bit 8") && oil.RawHex.Length>=52 && oil.LimitId==oil.Id,"Fast-packet evidence");
        Check(Get("engine.coolantTemp"),26.85,"°C");
        Check(Get("engine.hours"),1,"h");
        Require(Get("engine.lowOilPressure").Alarm && !Get("engine.overTemperature").Alarm &&
            Get("engine.lowOilPressure").LimitId=="","Only explicit engine flags are alarms");
        var temp=Get("battery.temperature");
        Check(temp,27.85,"°C");
        Require(Math.Abs(temp.Minimum!.Value-26.85)<1e-6 && temp.Maximum==temp.Value,"Converted extrema");
        Check(Get("battery.current"),-3.2,"A");
        Check(Get("battery.soc"),86,"%");
        Require(values.Any(v=>v.Pgn==127506 && v.Instance==1 && v.System==VesselSystem.Electrical),
            "DC alternator status stays distinct from batteries");
        Require(values.Where(v=>v.Metric=="tank.level").Select(v=>v.Source).Distinct().Count()==2,"Tank types");
        Check(Get("navigation.sog"),2.5*3600/1852,"kn");
        Check(Get("navigation.cog"),180/Math.PI,"°");
        var heading=Get("navigation.heading");
        Check(heading,180/Math.PI,"°");
        Require(heading.Display==57.3.ToString("0.#")+" °" &&
            Get("navigation.latitude").Display==(-0.9999999).ToString("0.#######")+" °" &&
            Get("navigation.sog").Display==4.86.ToString("0.##")+" kn" &&
            temp.Format(0.00012)==0.00012.ToString("G3") && temp.Format(null)=="—","Display precision");
        Require(Get("wind.speed").Source.Contains("Apparent"),"Wind reference");
        Check(Get("depth.depth"),12.34,"m");
        Require(Get("transmission.gear") is { System:VesselSystem.Transmission,LimitId:"" },"CANboat gear");
        Require(values.Count(v=>v.Metric=="switch.state" && v.LimitId=="")==28,"Discrete channels");
        trace.Tick(300);
        Require(MarineMeasurements.Project(trace.Current,"nmea2000").Where(v=>v.Metric=="engine.rpm")
            .All(v=>v.Stale),"Per-PGN stale deadline");
        trace.Send(Id(127488),"01FFFF0000F6FFFF");
        var unavailable=MarineMeasurements.Project(trace.Current,"nmea2000")
            .Single(v=>v.Metric=="engine.rpm" && v.Instance==1);
        Require(unavailable is { Value:null,Minimum:250,Maximum:250,Validity:FieldValidity.Unavailable,Stale:false },
            "A missing reading must not reuse the previous value");
        trace.Analysis.Observe(new(Session,trace.UtcNow,trace.Ticks,Severity.Warning,"Gap","Lost input",IsGap:true));
        Require(MarineMeasurements.Project(trace.Current,"nmea2000").All(v=>v.Stale && !v.Alarm),"Capture gap");
    }

    static void Sources()
    {
        Require(MarineMeasurements.NmeaId(8,3,"0xFFFFFFFFFFFFFFFF")=="nmea2000:sa:8:3" &&
            MarineMeasurements.NmeaId(8,4,"0000000000000000")=="nmea2000:sa:8:4","Unconfirmed NAME");
        var trace=new ProtocolTrace();
        MarineValue Speed() => MarineMeasurements.Project(trace.Current,"nmea2000").Single(v=>v.Metric=="engine.rpm");
        trace.Send(0x18EEFF40,"01000000000000C0");
        byte[] product=new byte[134];
        "Port engine"u8.CopyTo(product.AsSpan(4));
        foreach(var fragment in Packets(product)) trace.Analysis.Accept(trace.Raw(Id(126996),fragment));
        trace.Send(Id(127488),"01E8030000F6FFFF");
        var before=Speed();
        Require(before.Source.StartsWith("Port engine · SA 0x40 · #1",StringComparison.Ordinal),"Reported model and address");
        trace.Send(0x18EEFF41,"01000000000000C0");
        trace.Send(Id(127488,65),"01E8030000F6FFFF");
        var after=Speed();
        Require(before.EquipmentId=="nmea2000:name:C000000000000001" && before.EquipmentId==after.EquipmentId &&
            before.Id!=after.Id && before.LimitId.Length>0 && before.LimitId==after.LimitId,"Follow a confirmed NAME");
        trace.Send(0x18EEFF41,"02000000000000C0");
        trace.Send(Id(127488,65),"01E8030000F6FFFF");
        Require(Speed().LimitId!=before.LimitId,"Do not inherit limits on address reuse");
    }

    static void Victron()
    {
        var trace=new ProtocolTrace();
        trace.Send(0x1CEFFF40,"6699810300014501");
        trace.Send(0x1CEFFF40,"669981030002FFFF");
        trace.Send(0x1CEF2040,"6699810300035501");
        trace.Send(0x1CEFFF40,"6699FF0F88130000");
        var values=MarineMeasurements.Project(trace.Current,"nmea2000");
        Check(values.Single(v=>v.Metric=="battery.soc"),50,"%");
        var cells=values.Where(v=>v.Metric=="battery.cellVoltage").ToArray();
        Require(cells.Length==2 && cells.Select(v=>v.Source).Distinct().Count()==2 &&
            cells.Count(v=>v.Validity==FieldValidity.Unavailable)==1,"Victron cell reports exclude writes");
        Check(cells.Single(v=>v.Value!=null),3250,"mV");
    }

    static void Ac()
    {
        var trace=new ProtocolTrace();
        var engine=new Capture("j1939");
        for(int pgn=65001;pgn<=65030;pgn++)
        {
            string payload=pgn==65030 ? "FFFFE60000190900" : "0000000000000000";
            trace.Send(Id(pgn,73),payload);
            engine.Feed(Id(pgn,73),payload);
        }
        foreach(var values in new[]{MarineMeasurements.Project(trace.Current,"nmea2000"),engine.Read()})
        {
            Require(values.Select(v=>v.Pgn).Distinct().Count()==30 &&
                values.All(v=>v.Pgn>=65018 ? v.System==VesselSystem.Generators && v.Metric.StartsWith("generator.")
                    : v.System==VesselSystem.Electrical && v.Metric.StartsWith("electrical.")),"AC series coverage");
            MarineValue Average(string key) => values.Single(v=>v.Pgn==65030 && v.Metric==key);
            Check(Average("generator.voltage"),230,"V");
            Check(Average("generator.frequency"),50,"Hz");
            Check(Average("generator.current"),9,"A");
            Require(Average("generator.lineVoltage").Validity==FieldValidity.Unavailable &&
                values.Where(v=>v.Metric=="generator.voltage").Select(v=>v.Source).Distinct().Count()==4,
                "Per-phase and averaged voltages");
        }
    }

    static void Warnings()
    {
        var trace=new ProtocolTrace();
        trace.Send(Id(127501,76),"0051401400000000");
        void Report(int instance,int mask,int sequence)
        {
            byte[] data=new byte[26];
            data[0]=(byte)instance;
            data[19]=255;
            data[20]=(byte)mask;
            foreach(var fragment in Packets(data,sequence))
                trace.Analysis.Accept(trace.Raw(Id(127489,70+instance),fragment));
        }
        Report(0,0,0);
        Report(1,0,0);
        MarineValue[] Alerts() => MarineMeasurements.Project(trace.Current,"nmea2000")
            .Where(v=>v.Alarm || v.Validity==FieldValidity.Error).ToArray();
        Require(Alerts().Length==0,"Normal switch indications should not alert");
        Report(0,6,1);
        var alerts=Alerts();
        Require(alerts.Length==2 && alerts.All(v=>v.Address==70 && v.Instance==0) &&
            alerts.Any(v=>v.Metric=="engine.overTemperature") && alerts.Any(v=>v.Metric=="engine.lowOilPressure"),
            "Port demo alert flags are counted once");
        Report(0,0,2);
        Require(Alerts().Length==0,"Port engine alerts clear on the next normal report");
        Report(1,64,3);
        Require(Alerts().Single() is { Address:71,Label:"Status 1" },"Low coolant level alarm");
        Report(1,0,4);
        trace.Send(Id(127493,71),"01FC0000000010FF");
        Require(Alerts().Length==0,"Sail drive is not an alarm");
        trace.Send(Id(127493,71),"01FC0000000014FF");
        Require(Alerts().Single() is { System:VesselSystem.Transmission,Address:71 },"Transmission oil warning");
    }

    sealed class Capture(string key)
    {
        readonly ProtocolTrace clock=new();
        readonly CanSettings options=new(new(250,true),key);
        IAnalysisSession? session;
        long sequence;
        internal void Feed(uint id,string hex)
        {
            session??=CanProfiles.Find(key).Create(clock,options);
            byte[] data=Convert.FromHexString(hex);
            clock.Ticks++;
            session.Accept(new(Session,++sequence,clock.UtcNow,clock.Ticks,new("SIM") { Can=options },
                id,id>0x7FF,false,data.Length,data));
        }
        internal AnalysisSnapshot Snapshot => session!.Snapshot();
        internal IReadOnlyList<MarineValue> Read() => MarineMeasurements.Project(Snapshot,key);
        internal void Expire() => clock.Ticks+=10000;
    }

    static void Engine()
    {
        var c=new Capture("j1939");
        c.Feed(0x18EEFF00,"01000000000000C0");
        c.Feed(0x18F00400,"000000803EFFFFFF");
        c.Feed(0x18F00401,"000000E02EFFFFFF");
        c.Feed(0x18FEEF00,"FFFFFF64007DFFFA");
        c.Feed(0x18FEEE00,"7CFF002EFFFFFFFF");
        c.Feed(0x18FEE500,"204E000002000000");
        c.Feed(0x18FEF700,"FFFFFFFF1801FFFF");
        c.Feed(0x18FECA00,"04FF64000102FFFF");
        c.Feed(0x18FECB00,"00FF64000382FFFF");
        var values=c.Read();
        MarineValue Get(string key) => values.Single(v=>v.Metric==key && v.Address==0);
        var speed=Get("engine.rpm");
        Check(speed,2000,"rpm");
        Require(speed is { Pgn:61444,Spn:190,EquipmentId:"j1939:name:C000000000000001",Sequence:2 } &&
            speed.LimitId==speed.Id && speed.RawHex=="000000803EFFFFFF","J1939 source and evidence");
        Check(values.Single(v=>v.Metric=="engine.rpm" && v.EquipmentId=="j1939:sa:1"),1500,"rpm");
        Check(Get("engine.oilPressure"),400,"kPa");
        Check(Get("engine.coolantTemp"),84,"°C");
        Check(Get("engine.hours"),1000,"h");
        Check(Get("electrical.voltage"),14,"V");
        Require(Get("engine.faults") is { Value:1,Alarm:true,Sequence:8,LimitId:"" } &&
            Get("engine.faults").Definition.Contains("SPN 100 FMI 1") &&
            Get("engine.previousFaults") is { Value:1,Alarm:false },"DM1 and DM2 status");
        c.Feed(0x18FECA00,"00FF00000000FFFF");
        Require(c.Read().Single(v=>v.Metric=="engine.faults") is { Value:0,Alarm:false },"DM1 clear");
        c.Feed(0x18F00400,"00000000FEFFFFFF");
        Require(c.Read().Single(v=>v.Metric=="engine.rpm" && v.Address==0) is
            { Value:null,Validity:FieldValidity.Error,Minimum:2000 },"J1939 reserved range");
        Require(MarineMeasurements.Project(c.Snapshot,"raw").Count==0 &&
            MarineMeasurements.Project(c.Snapshot,"jk-v21").Count==0,"No cross-protocol reinterpretation");
    }

    static void Battery()
    {
        var c=new Capture("jk-v21");
        c.Feed(0x2F4,"00028C0F4B000000");
        c.Feed(0x2F5,"FA01A00F40000000");
        c.Feed(0x7F4,"0100000000000000");
        var values=c.Read();
        MarineValue Get(string key) => values.Single(v=>v.Metric==key && v.EquipmentId=="jk-v21:JK · F4");
        Check(Get("battery.voltage"),51.2,"V");
        Check(Get("battery.current"),-2,"A");
        Check(Get("battery.soc"),75,"%");
        Require(Get("battery.soc").LimitId==Get("battery.soc").Id &&
            values.Count(v=>v.Metric=="battery.soc")==2,"Two JK devices");
        Require(values.Single(v=>v.Alarm) is
            { System:VesselSystem.Batteries,Metric:"battery.alarm",Address:null,Pgn:null,LimitId:"",Sequence:3 },
            "Reported BMS alarm");
        c.Expire();
        Require(c.Read().All(v=>v.Stale && !v.Alarm),"Expired BMS reports");
    }
}
