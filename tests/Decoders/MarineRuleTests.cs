using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using static Nmea.Diagnostics.ProtocolTrace;

namespace Nmea.Diagnostics;

internal static class MarineRuleTests
{
    internal static void Run()
    {
        Faults();
        SensorRules();
        Gateway();
        Battery();
        WireFormats();
    }

    static MarineValue Value(string id,double value,int second=0,string metric="engine.rpm",string unit="rpm") =>
        new(id,VesselSystem.Propulsion,metric,metric,id,id,"j1939",unit,value,null,null,null,0,false,
            FieldValidity.Valid,false,Start.AddSeconds(second),second+1) {Network="Bus",Frames=[second+1]};

    static void Faults()
    {
        var d=new MarineDiagnostics();
        var alarm=Value("Port",1600) with {Alarm=true};
        d.Update(Start,[alarm]);
        d.Update(Start.AddSeconds(1),[alarm]);
        Require(d.History.Single() is {State:"Active",Confidence:"Observed",Severity:Severity.Error} active &&
            active.Started==Start && active.Evidence[0].Frames[0]==1,"Reported alarm evidence");
        d.Update(Start.AddSeconds(2),[Value("Port",1620,2)]);
        Require(d.History.Single() is {State:"Recovered"} prior && prior.Duration.TotalSeconds==2,"Fresh alarm recovery");
        d.Update(Start.AddSeconds(3),[Value("Port",1650,3) with {Alarm=true}]);
        d.Update(Start.AddSeconds(4),[Value("Port",1600,4) with {Validity=FieldValidity.Unavailable,Value=null}]);
        Require(d.History.First().State=="Interrupted","Unavailable data cannot clear a fault");
        d.Update(Start.AddSeconds(5),[Value("Port",1650,5) with {Alarm=true}]);
        d.Update(Start.AddSeconds(15),[Value("Port",1650,5) with {AgeSeconds=10}]);
        Require(d.History.First() is {State:"Active",Check:"Update overdue"} &&
            d.History.Skip(1).First().State=="Interrupted","Expired sample produces uncertainty");
        d.Interrupt("Bus",Start.AddSeconds(16));
        Require(d.History.All(i=>i.State!="Active"),"Loss must terminate input history");
        d.Reset();
        Require(!d.History.Any(),"History reset");
        d.Update(Start.AddSeconds(12),[Value("History",2,0,"engine.previousFaults","") with {AgeSeconds=12},
            Value("Vessel",123456789,0,"ais.mmsi","") with {AgeSeconds=12}]);
        Require(!d.History.Any(),"Historical faults and identity are not cyclic measurements");
        var bad=false;
        try {d.Rules=new(BankMinimum:15,BankMaximum:13);} catch(ArgumentException) {bad=true;}
        Require(bad,"Inverted voltage limits");
    }

    static void SensorRules()
    {
        var d=new MarineDiagnostics();
        MarineValue Heading(string id,double n,int sec=0)=>Value(id,n,sec,"navigation.heading","°");
        d.Update(Start,[Heading("A",359),Heading("B",1)]);
        Require(!d.History.Any(),"359 to 1 is a two degree delta");
        d.Update(Start.AddSeconds(1),[Heading("A",359,1),Heading("B",65,1)]);
        Require(d.History.Single() is {Confidence:"Suspected",Check:"Source difference"},"Heading disagreement");
        d.Reset();
        d.Update(Start,[Heading("A",359) with {Pgn=127250,Definition="PGN 127250 · True"},
            Heading("B",65) with {Pgn=127250,Definition="PGN 127250 · Magnetic"}]);
        Require(!d.History.Any(),"Magnetic and true reference separation");
        var mag=Heading("A",358) with {Pgn=127250,Definition="PGN 127250 · Magnetic"};
        var hdm=Heading("B",1) with {Metric="navigation.magneticHeading",Protocol="nmea0183"};
        Require(MarineDiagnostics.Compatible(mag,hdm) && MarineDiagnostics.Difference(mag,hdm)==3 &&
            !MarineDiagnostics.Compatible(Heading("C",1),hdm),"Magnetic heading across 0183 and NMEA 2000");
        var cog=mag with {Metric="navigation.cog",Pgn=129026};
        Require(!MarineDiagnostics.Compatible(cog,cog with {Id="B",Definition="PGN 129026 · True"}),"Magnetic course");
        var mwv=Value("W",4,0,"wind.speed","kn") with {Protocol="nmea0183",Source="II · apparent"};
        var wind=mwv with {Id="Other",Protocol="nmea2000",Pgn=130306,Definition="PGN 130306 · Apparent"};
        Require(MarineDiagnostics.Compatible(mwv,wind) &&
            !MarineDiagnostics.Compatible(mwv,wind with {Definition="PGN 130306 · True north"}),"Wind reference");
        d.Update(Start,[Value("A",86399,0,"time.utc","s"),Value("B",1,0,"time.utc","s")]);
        Require(!d.History.Any(),"Midnight rollover");
        d.Update(Start,[Value("A",2,0,"depth.depth","m"),Value("B",7,0,"depth.depth","m") with {Network="Other"}]);
        Require(!d.History.Any(),"Network separation");
        d.Reset();
        var tank=Value("Tank",10,0,"tank.level","%");
        d.Update(Start,[tank]);
        var jump=Value("Tank",90,1,"tank.level","%");
        d.Update(Start.AddSeconds(1),[jump]);
        d.Update(Start.AddSeconds(2),[jump]);
        Require(d.History.Single() is {Check:"Level jump",State:"Active"} level &&
            level.Duration.TotalSeconds==1,"Duplicate snapshot fabricated recovery");
        d.Interrupt("Bus",Start.AddSeconds(3));
        d.Update(Start.AddSeconds(4),[Value("Tank",12,4,"tank.level","%")]);
        Require(d.History.Single().State=="Interrupted","Tank trace crossed a loss boundary");
        d.Reset();
        for(int i=0;i<8;i++) d.Update(Start.AddSeconds(i),[Heading("A",i%2*45,i)]);
        Require(d.History.Single().Check=="Unstable sensor","Reversing sensor");
        d.Reset();
        for(int i=0;i<=20;i++) d.Update(Start.AddSeconds(i),[Heading("A",55,i)]);
        Require(d.History.Single() is {Check:"Unchanging sensor",Confidence:"Insufficient evidence"},"Frozen sensor");
    }

    static void Gateway()
    {
        var pair=new GatewayPair("A","B",10,.5);
        var d=new MarineDiagnostics();
        d.Link(pair);
        Dictionary<string,MarineValue> values=[];
        Comparison Send(int i,int delta=0,double skew=.2)
        {
            values["A"]=Value("A",100+i,i);
            values["B"]=Value("B",100+i+delta,i) with {Network="Other",Utc=Start.AddSeconds(i+skew)};
            d.Update(Start.AddSeconds(i+skew),values.Values.ToArray());
            return d.Compare(pair,values);
        }
        Send(0);Send(1);Send(2);
        Require(Send(2) is {State:"Matched",Pairs:3,Correlation:>0.99999,SkewSeconds:.2},"Repeated snapshots duplicated gateway pairs");
        Require(Send(3,-120) is {State:"Disagreement",Difference:-120},"Gateway difference");
        Require(Send(4,0,.7) is {State:"Time offset",SkewSeconds:.7},"Delayed gateway");
        Require(d.History.Last().State=="Interrupted","Changed failure mode incorrectly cleared a mismatch");
        values.Remove("B");
        d.Update(Start.AddSeconds(5),values.Values.ToArray());
        Require(d.Compare(pair,values).State=="Missing" && d.History.First().Check=="Gateway · Missing","Missing gateway");
        Send(6);
        Require(d.History.First().State=="Recovered","Fresh pair recovery");
        values["B"]=values["B"] with {Unit="kn"};
        Require(d.Compare(pair,values).State=="Incompatible","Unit guard");
        values["B"]=values["B"] with {Unit="rpm",Tentative=true};
        Require(d.Compare(pair,values).State=="Insufficient","Tentative gateway comparison");
        Send(7,150);
        d.Unlink("B");
        d.Update(Start.AddSeconds(8),values.Values.ToArray());
        Require(d.History.First().State=="Interrupted","Unlink falsely confirmed recovery");
        d.Reset();
        Require(!d.Links.Any() && !d.History.Any(),"Gateway reset");
        d.Link(pair);
        d.Link(pair with {Translated="C"});
        d.Update(Start,[Value("A",100)]);
        Require(d.History.Count()==2,"Two silent destinations must have separate incident identities");
        d.Unlink("C");
        d.Update(Start.AddSeconds(1),[Value("A",100,1),Value("B",100,1)]);
        Require(d.History.Count(i=>i.State=="Recovered")==1 && d.History.Count(i=>i.State=="Interrupted")==1,
            "An unrelated gateway recovery cleared a removed link");
    }

    static void Battery()
    {
        var d=new MarineDiagnostics {Rules=new(BankMinimum:12,CellSpread:50)};
        var c1=Value("1",3210,0,"battery.cellVoltage","mV");
        var c2=Value("2",3300,0,"battery.cellVoltage","mV");
        d.Update(Start,[c1,c2]);Require(!d.History.Any(),"Cell voltages crossed bank identity");
        d.Update(Start,[c1,c2 with {EquipmentId=c1.EquipmentId},Value("v",11.99,0,"battery.voltage","V")]);
        Require(d.History.Any(i=>i.Check=="Cell spread") && d.History.Any(i=>i.Check=="Bank voltage"),"Bank anomalies");
        var trace=new ProtocolTrace();
        trace.Send(0x19F21440,"002E05E0FF307501");
        foreach(var frame in Packets([0,0,0,80,95,0x78,0,25,0,172,0]))
            trace.Analysis.Accept(trace.Raw(0x19F21240,frame));
        var projected=MarineMeasurements.Project(trace.Current,"nmea2000");
        var energy=new EnergyLedger();
        Require(energy.Update(projected,100,0).Single().Watts==null,"Unknown polarity must require configuration");
        var bank=energy.Update(projected,100,1).Single();
        Require(bank.Hours is double h && Math.Abs(h-25)<1e-8 && bank.Watts<0,
            "Runtime must combine same-instance NMEA SOC and current.");
        energy.Clear();
        MarineValue Power(int sec,int watts)=>Value("bank",watts,sec,"battery.power","W") with
            {System=VesselSystem.Batteries,Protocol="jk-legacy"};
        EnergyFlow Step(int sec,int watts)=>energy.Update([Power(sec,watts)],null,0).Single();
        Step(0,360);
        var discharging=Step(1,360);
        Require(discharging.Watts==-360 && Math.Abs(discharging.OutWh-.1)<1e-8,"Legacy discharge sign");
        Step(1,360);
        var mixed=Step(3,-360);
        Require(Math.Abs(mixed.InWh-.05)<1e-8 && Math.Abs(mixed.OutWh-.15)<1e-8 && energy.History.Count()==3,
            "Charge reversal should split the two triangles");
        energy.Break();
        var interrupted=Step(4,-360);
        Require(interrupted.InWh==mixed.InWh && Step(12,-360).InWh==mixed.InWh,"No integration across gaps");
        Require(!energy.Update([Power(13,-360) with {Stale=true}],null,0).Any(),"Expired power must be absent");
        Require(energy.Update([Power(14,360)],null,1).Single() is {Watts:360,InWh:0,OutWh:0},"Polarity change cannot reuse totals");
    }

    static void WireFormats()
    {
        var ve=new VeDirectDecoder();
        static MarinePacket Block(string body)
        {
            var bytes=Encoding.ASCII.GetBytes("\r\n"+body+"\r\nChecksum\t");
            return new("DC","vedirect",1,Start,[..bytes,unchecked((byte)-bytes.Sum(b=>(int)b))]);
        }
        var packet=Block("V\t24650\r\nI\t-2500\r\nSOC\t780\r\nPPV\t130\r\nTTG\t180\r\nAlarm\tON");
        var readings=ve.Decode(packet).Signals;
        Require(readings.Count==6 && Math.Abs(readings.Single(x=>x.Metric=="battery.voltage").Value!.Value-24.65)<1e-8 &&
            readings.Single(x=>x.Metric=="battery.soc").Value==78 && readings.Count(v=>v.Alarm)==1,"VE.Direct scaling");
        var flow=new EnergyLedger().Update(readings,null,0).Single(x=>x.Role=="battery");
        Require(flow.Hours==3 && Math.Abs(flow.Watts!.Value+61.625)<1e-8,"VE.Direct signed current and reported runtime");
        packet.Data[^1]++;
        Require(ve.Decode(packet).Rejected && ve.Decode(Block("I\t10\r\nI\t20")).Rejected &&
            ve.Decode(Block("SOC\t1234")).Rejected,"VE.Direct invalid checksum, duplicates, SOC");
        var meter=new MeterRegister(1,300,"battery.current",.1,true);
        var request=ModbusMeter.Request(17,meter);
        Require(request.SequenceEqual(new byte[]{0,17,0,0,0,6,1,3,1,44,0,1}),"Single-register request");
        var reply=new MarinePacket("Meter","modbus",1,Start,[..request,0,17,0,0,0,5,1,3,2,255,231]) {Register=meter};
        var modbus=new ModbusMeter();
        Require(modbus.Decode(reply).Signals.Single() is {Value:-2.5,Unit:"A"},"Modbus signed scaling");
        foreach(var index in new[]{1,7,9,13,14,17,18,19,20})
        {
            var bad=reply.Data.ToArray();bad[index]++;
            Require(modbus.Decode(reply with {Data=bad}).Rejected,"Invalid Modbus envelope at "+index);
        }
        Require(modbus.Decode(reply with {Data=reply.Data[..^1]}).Rejected,"Truncated Modbus register");
    }
}
