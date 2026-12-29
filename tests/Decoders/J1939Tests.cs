using System;
using System.Buffers.Binary;
using System.Linq;
using System.Text;

namespace Nmea.Diagnostics;

internal static class J1939Tests
{
    sealed class Clock : IClock
    {
        public DateTime UtcNow=>DateTime.UnixEpoch.AddMilliseconds(Ticks);
        public long Ticks { get; set; }
        public long Frequency=>1000;
    }
    static void Check(bool ok,string reason)
    {
        if(!ok) throw new Exception(reason);
    }
    internal static void Run()
    {
        var clock=new Clock();
        var context=new AdapterContext("TEST") { Can=new(new(250,true),"j1939") };
        var session=CanProfiles.Marine.Create(clock,context.Can);
        long seq=0;
        Frame Feed(uint id,byte[] bytes,bool ext=true,bool remote=false)
        {
            clock.Ticks++;
            var frame=new Frame(Guid.Empty,++seq,clock.UtcNow,clock.Ticks,context,id,ext,remote,bytes.Length,bytes);
            session.Accept(frame);
            return frame;
        }
        void Send(uint id,string hex)=>Feed(id,Convert.FromHexString(hex));
        CanSnapshot Data()=>session.Snapshot().Can!;
        EngineSource Source(int sa=0)=>Data().Engines.Single(e=>e.Address==sa);
        CanReading Field(int spn,int sa=0)=>Data().Readings.Single(r=>r.Device==Source(sa).Device&&r.Spn==spn);
        void Value(int spn,double expected,int sa=0)=>Check(Math.Abs((Field(spn,sa).Value??double.NaN)-expected)<1e-6,
            $"SPN {spn} was {Field(spn,sa).Display}, expected {expected}");
        byte[] Claim(int code,int instance=1)
        {
            var bytes=new byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(bytes,0xC000000000000000UL|((ulong)code<<21)|(uint)instance);
            return bytes;
        }
        void Bam(int pgn,byte[] payload,int sa=0)
        {
            var count=(payload.Length+6)/7;
            Feed(0x18ECFF00u+(uint)sa,[32,(byte)payload.Length,(byte)(payload.Length>>8),(byte)count,255,
                (byte)pgn,(byte)(pgn>>8),0]);
            for(int i=0;i<count;i++)
            {
                var chunk=Enumerable.Repeat((byte)255,8).ToArray();
                chunk[0]=(byte)(i+1);
                Array.Copy(payload,i*7,chunk,1,Math.Min(7,payload.Length-i*7));
                Feed(0x18EBFF00u+(uint)sa,chunk);
            }
        }
        Check(J1939Catalog.Version=="10.1.0" && J1939Catalog.Manufacturers.Count==1652 &&
            J1939Catalog.Layouts.Count==68 && J1939Catalog.Layouts.Values.Sum(l=>l.Fields.Length)==283,"Catalog changed");
        Check(J1939Catalog.Makes.Count==28 && J1939Catalog.Makes.All(m=>m.Codes.All(J1939Catalog.Manufacturers.ContainsKey)
            && J1939Catalog.Identify(m.Make)==m),"Engine references");
        foreach(var layout in J1939Catalog.Layouts.Values)
        {
            Feed(0x18000000u+((uint)layout.PGN<<8),new byte[8]);
            Check(Data().Readings.Count(r=>r.Pgn==layout.PGN && r.Definition==null)==layout.Fields.Length,"Layout "+layout.PGN);
        }
        session.Reset(ResetReason.Clear);
        Feed(0x356,new byte[8],false);
        Feed(0x18F00400,new byte[8],remote:true);
        Send(0x19F00400,"000000803E000000");
        Check(Data().Readings.Count==0,"Width, remote or data page");
        Feed(0x18EEFF00,Claim(174));
        Feed(0x18EEFF01,Claim(10));
        var rpm=Feed(0x0CF00400,[0,130,165,0x80,0x3E,255,255,255]);
        Send(0x18F00401,"000000E02EFFFFFF");
        Value(190,2000);
        Value(190,1500,1);
        Value(513,40);
        Check(rpm.Header==null && session.Snapshot().Pgns.Count==0 && Source().Manufacturer=="AB Volvo Penta" &&
            Source(1).ManufacturerCode==10,"Separate ECU identities and raw headers");
        Send(0x18F00300,"FF7D4BFFFFFFFFFF");
        Value(92,75); Value(91,50);
        Send(0x18FEEE00,"7CFF002EFFFFFFFF");
        Value(110,84); Value(175,95);
        Send(0x18FEEF00,"FFFFFF64007DFFFA");
        Value(100,400); Value(101,0); Value(111,100);
        Send(0x18FEF200,"F401FFFFFFFFFFFF");
        Value(183,25);
        Send(0x18FEE500,"204E000002000000");
        Value(247,1000); Value(249,2000);
        Send(0x18FEF700,"FFFFFFFF1801FFFF");
        Value(168,14);
        Send(0x18FD0900,"FFFFFFFF40420F00");
        Value(5054,1000);
        Send(0x18F00200,"FF401FFFFF803EFF");
        Value(191,1000); Value(161,2000);
        Send(0x18F00400,"00000000FEFFFFFF");
        Check(Field(190).Text=="Error" && Field(190).Maximum==2000,"FE range");
        Send(0x18F00400,"00000000FFFFFFFF");
        Check(Field(190).Value==null && Field(190).Text=="Unavailable","FF range");
        Send(0x18F00400,"00000000FBFFFFFF");
        Check(Field(190).Text=="Parameter specific","FB range");
        Bam(65259,Encoding.ASCII.GetBytes("Volvo Penta*D12*TEST1*PORT*"));
        Bam(65242,[1,..Encoding.ASCII.GetBytes("DEMO-1.0*")]);
        Check(Source().EngineFamily=="Volvo Penta" && Source().Model=="D12" && Source().Serial=="TEST1" &&
            Source().Software=="DEMO-1.0" && Source().Unit=="PORT","Component / software");
        Send(0x18FECA00,"04FF64000102FFFF");
        Check(Source().Active!.Faults.Single().Spn==100 && Source().Active!.Lamps.Contains("Amber"),"DM1 status");
        var refs=MarineFaultReferences.All;
        Check(refs.Count==79 && refs.DistinctBy(r=>(r.Family,r.Spn,r.Fmi)).Count()==refs.Count &&
            refs.All(r=>r.Fmi is >=0 and <=31),"OEM reference index");
        var oil=Source().Active!.Faults.Single();
        string? Reference(string component)
        {
            Bam(65259,Encoding.ASCII.GetBytes(component+"**TEST*"),2);
            return MarineFaultReferences.Match(Source(2),oil)?.Reference;
        }
        Check(Reference("OXE*200 HP")=="NIRA 150" && Reference("OXE*300")==null &&
            Reference("CUMMINS ONAN*MDDCR")=="Sec. 6.5.3" && Reference("CMMNS*MDDCA")=="Sec. 6.5.3" &&
            Reference("CUMMINS*MDDCI")==null && Reference("CUMMINS*QSM11")==null &&
            Reference("*MDDCA")==null && MarineFaultReferences.Match(Source(1),oil)==null,"Model-specific index");
        Bam(65259,Encoding.ASCII.GetBytes("Cummins*QSM11**TEST*"),2);
        var hot=oil with { Spn=110,Fmi=0 };
        Check(MarineFaultReferences.Match(Source(2),hot)?.Reference=="Cummins 151" &&
            MarineFaultReferences.Match(Source(2) with { Model="QSK19" },hot)==null,"Cummins QSM11 mapping");
        Bam(65226,[16,255,110,0,0,4,0x45,0x23,0x63,0x7F]);
        var report=Source().Active!;
        Check(report.Faults.Count==2 && report.Faults[1].Spn==0x32345 && report.Faults[1].Fmi==3 &&
            report.Faults[1].Occurrences==null && report.Frames.Split(',').Length==3,"19-bit SPN / TP evidence");
        Send(0x18FECB00,"00FF64000382FFFF");
        Check(Source().Previous!.Faults.Single().Spn==null && Source().Active!.Faults.Count==2,"Legacy CM, separate DM2");
        Send(0x18FECA00,"00FF00000000FFFF");
        Check(Source().Active!.Faults.Count==0 && Source().Previous!.Historical,"Explicit DM1 clear");
        Send(0x18FECA00,"00000100");
        Send(0x18F00400,"FF00");
        Check(Data().Rejected==2 && Source().Active!.Faults.Count==0,"Short packets");
        Feed(0x18EEFF00,Claim(8));
        Check(Source().Make==null && Source().Active==null && !Data().Readings.Any(r=>r.Device==Source().Device),
            "Reused SA retained old data");
        Feed(0x18EEFF05,Claim(8));
        Check(!Data().Engines.Any(e=>e.Address==0) && Source(5).ManufacturerCode==8,"NAME migration");
        session.Reset(ResetReason.Seek);
        Send(0x18ECFF00,"200A0002FFCAFE00");
        Send(0x18EBFF00,"0200000000000000");
        Check(Data().Rejected==1 && Data().Engines.Count==0,"Out of sequence BAM");
        Send(0x18ECFF00,"200A0002FFCAFE00");
        clock.Ticks+=1100;
        session.Tick(clock.Ticks);
        Check(Data().Rejected==2,"Timeout");
        Send(0x18ECFF00,"200A0002FFCAFE00");
        session.EndOfInput();
        Check(Data().Rejected==3,"Unfinished BAM");
        session.Reset(ResetReason.Gap);
        Send(0x18EC0100,"100A000202CAFE00");
        Send(0x18EC0001,"110201FFFFCAFE00");
        Send(0x18EB0100,"0104FF640001026E");
        Send(0x18EB0100,"02000003FFFFFFFF");
        Check(Data().Engines.Count==0,"Directed transfer before ACK");
        Send(0x18EC0001,"130A0002FFCAFE00");
        Check(Source().Active!.Faults.Count==2 && Data().Gaps==1,"RTS/CTS source attribution");
        session.Reset(ResetReason.Gap);
        Check(Data().Engines.Count==0 && Data().Readings.Count==0,"Gap");
        var raw=new CanAnalysis(clock,new(new(250,true),"raw"));
        raw.Accept(rpm);
        Check(raw.Snapshot().Can!.Matches.Any(m=>m.Profile=="j1939") && raw.Snapshot().Can!.Readings.Count==0,
            "Raw suggestion must be passive");
    }
}
