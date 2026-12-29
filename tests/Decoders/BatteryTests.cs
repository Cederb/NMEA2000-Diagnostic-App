using System;
using System.Linq;

namespace Nmea.Diagnostics;

internal static class BatteryTests
{
    sealed class Clock : IClock
    {
        public DateTime UtcNow => DateTime.UnixEpoch.AddMilliseconds(Ticks);
        public long Ticks { get; set; }
        public long Frequency => 1000;
    }

    static void Check(bool ok,string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    internal static void Run()
    {
        var clock = new Clock();
        var context = new AdapterContext("FIXTURE") { Can = new(new(250,true),"raw") };
        IAnalysisSession Session(string key,uint? id=null) =>
            CanProfiles.Find(key).Create(clock,new(new(250,true),key,id));
        var s = Session("raw");
        void Feed(uint id,string hex,bool? ext=null,bool remote=false)
        {
            var bytes=Convert.FromHexString(hex);
            var f=new Frame(Guid.Empty,++clock.Ticks,clock.UtcNow,clock.Ticks,context,
                id,ext ?? id>0x7FF,remote,remote ? 8 : bytes.Length,bytes);
            Check(f.Header==null,"CAN metadata became a PGN");
            s.Accept(f);
        }
        CanSnapshot Data() => s.Snapshot().Can!;
        CanReading Field(string name) => Data().Readings.Single(r=>r.Name==name);
        void Value(string name,double value) => Check(Math.Abs((Field(name).Value??double.PositiveInfinity)-value)<1e-5,
            name+" was "+Field(name).Display);
        const string jk="1301D71133006400";
        Feed(0x2F4,jk);
        Feed(0x2F4,jk);
        Check(Data().Matches.Count==2 && Data().Matches.All(m=>m.Identifiers==1) && Data().Readings.Count==0,
            "Raw must never guess between JK profiles");
        Feed(0x18E028F4,"AD0EAB0EA30EA60E");
        Check(Data().Matches.First().Profile=="jk-v21","Evidence ranking");
        s=Session("jk-legacy");
        Feed(0x2F4,"",remote:true);
        Feed(0x2F4,jk,true);
        Feed(0x2F4,"0000");
        Feed(0x2F5,jk);
        Feed(0x18E028F4,"AD0EAB0EA30EA60E");
        Check(Data().Readings.Count==0,"Remote, other address, wrong width or DLC");
        Feed(0x2F4,jk);
        Value("Voltage",27.5);
        Value("Current",56.7);
        Value("SOC",51);
        Value("Discharge time",100);
        Feed(0x7F4,"0000300000000000");
        Check(Field("Low SOC").Alarm==true,"Legacy alarm");
        s=Session("jk-v21");
        Feed(0x2F4,jk);
        Feed(0x4F4,"8C0A059209080000");
        Feed(0x5F4,"48062F013F000000");
        Feed(0x7F4,"C100000000000000");
        Feed(0x18F128F4,"2C019001E8036400");
        Feed(0x18F228F4,"07484750FFFF0000");
        Feed(0x18F328F4,"0200010000000000");
        Feed(0x18F428F4,"C8000000280A6400");
        Feed(0x18F528F4,"3D00000000000000");
        Feed(0x18E028F4,"AD0EAB0EA30EA60E");
        Feed(0x18E628F4,"AC0E000000000000");
        Feed(0x1806E5F4,"034800C800000000");
        Value("Highest cell index",5);
        Value("Lowest temperature",-3);
        Value("Cycles",100);
        Value("Remaining capacity",30);
        Value("Sensor 3 / MOS",30);
        Value("Heater current",2600);
        Value("Cell 01",3757);
        Value("Cell 25",3756);
        Value("Requested voltage",84);
        Check(Field("Balancing").Text=="On" && Field("Fault · Charge MOS").Alarm==true &&
            Field("Cell overvoltage").Alarm==true && Data().Readings.Count(r=>r.Cell!=null)==5 &&
            !Data().Readings.Any(r=>r.Name is "Pack undervoltage" or "Discharge time"),"JK flags and reserved fields");
        Feed(0x2F6,"1401D71133000000");
        Check(Data().Readings.Where(r=>r.Name=="Voltage").Select(r=>r.Device).Distinct().Count()==2,"JK pack isolation");
        clock.Ticks+=10000;
        Check(Data().Readings.All(r=>r.Stale),"Stale evidence");
        s.Reset(ResetReason.Gap);
        Check(Data().Readings.Count==0 && Data().Gaps==1 && s.Snapshot().TotalFrames>0,"Gap reset");
        s=Session("daly");
        Feed(0x18900140,"0000000000000000");
        Check(Data().Readings.Count==0,"Daly request");
        Feed(0x18904001,"0208020874CC0320");
        Value("Voltage",52);
        Value("Current",-10);
        Value("SOC",80);
        Feed(0x18954001,"010CE40CE20CE600");
        Value("Cell 04",3300);
        Feed(0x18984001,"0100000000000000");
        Check(Field("Cell overvoltage · level 1").Alarm==true,"Daly bits");
        s=Session("jbd");
        Feed(0x100,"1455FF380BB898B9");
        Value("Current",-2);
        Value("Voltage",52.05);
        Feed(0x104,"100573CC");
        Value("Cell count",16);
        Feed(0x107,"0CE40CE20CE62D57");
        Value("Cell 01",3300);
        Feed(0x100,"1455FF380BB898B8");
        Check(Data().Rejected==1 && s.Snapshot().CompletedMessages==3,"JBD integrity");
        foreach (var key in new[]{"pylon","sma","byd"})
        {
            s=Session(key);
            Feed(0x351,"3802E803E803C701");
            Feed(0x355,"33006400F113");
            Feed(0x356,"8E14F9FFB400");
            Feed(0x35A,"A6AAAAAAAAAAAAAA");
            Value("Charge voltage limit",56.8);
            Value("Voltage",52.62);
            Value("Current",-0.7);
            Value("SOC",51);
            Check(Field("Alarm · High voltage").Alarm==true,"Alarm pair");
            if (key=="sma") Value("High-resolution SOC",51.05);
            if (key=="pylon")
            {
                Feed(0x35C,"C8");
                Check(Field("Full charge request").Text=="On","Pylon requests");
            }
        }
        Feed(0x373,"EA0C010D1F012201");
        Value("Lowest cell",3306);
        Value("Highest temperature",17);
        s=Session("pytes");
        Feed(0x405,"8E14F9FFB4002000");
        Feed(0x409,"A086010050C30000");
        Value("Cell count",32);
        Value("Full capacity",100);
        Value("Remaining capacity",50);
        s=Session("rec-q");
        Feed(0x31,"64C81450FFCE0102");
        Value("SOC",50);
        Value("Current",-1);
        Value("Voltage",52);
        s=Session("vesc");
        Feed(0x2601,"4250000042600000");
        Feed(0x2901,"03050CE40CE2");
        Value("Voltage",52);
        Value("Cell 04",3300);
        Feed(0x2D01,"0CE20CE4FFFFFA05");
        Value("SOH",100);
        Value("Highest temperature",-6);
        Feed(0x2602,"4230000042600000");
        Check(Data().Readings.Count(r=>r.Name=="Voltage")==2,"VESC nodes");
        s=Session("orion-jr",0x312);
        Feed(0x313,"0180E88032808439");
        Feed(0x312,"0180E88032808438");
        Check(Data().Readings.Count==0 && Data().Rejected==1,"Orion user ID and checksum");
        Feed(0x312,"0180E88032808439");
        Value("Cell 02",3300);
        Value("Cell 02 resistance",0.5);
        for (int i=0;i<510;i++) Feed(0x500,"01");
        Check(s.Snapshot().RawFrames.Count==500,"Raw memory bound");
    }
}
