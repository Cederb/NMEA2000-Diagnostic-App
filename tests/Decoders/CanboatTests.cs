using System;
using System.Buffers.Binary;
using System.Linq;
using System.Text;
using static Nmea.Diagnostics.ProtocolTrace;

namespace Nmea.Diagnostics;

internal static class CanboatTests
{
    internal static SensorReading Read(int pgn,string hex) => SensorDecoder.Decode(pgn,Convert.FromHexString(hex));
    static FieldValue Field(int pgn,string hex,string key) => Read(pgn,hex).Fields.Single(f=>f.Key==key);
    static void Invalid(int pgn,string hex)
    {
        try { Read(pgn,hex); }
        catch (FormatException) { return; }
        throw new Exception($"Accepted invalid PGN {pgn}");
    }
    internal static void Send(ProtocolTrace t,int pgn,byte[] payload)
    {
        uint id=(uint)(0x18000023 | pgn<<8);
        if (PgnCatalog.IsFast(pgn))
            foreach (var frame in Packets(payload)) t.Analysis.Accept(t.Raw(id,frame));
        else t.Analysis.Accept(t.Raw(id,payload));
    }

    internal static void Run()
    {
        Require(Canboat.Version=="10.1.0" && Canboat.Entries.Count==717 && Canboat.PgnCount==347 && Canboat.RawLayoutCount==37 &&
            Canboat.Entries.Count(d=>d.Status=="Range")==8 && Canboat.Notice.Contains("TERMS AND CONDITIONS"),
            "Missing CANboat catalog or license");
        Require(PgnCatalog.Name(61440)=="" && PgnCatalog.Name(126976)=="" &&
            !PgnCatalog.IsSingle(60160) && !PgnCatalog.IsSingle(60416), "Fallback or ISO envelope dispatch");
        foreach (var d in Canboat.Entries.Where(d=>d.Status!="Range"))
        {
            Require(PgnCatalog.Name(d.Pgn)!="" && Canboat.Variants(d.Pgn).Any(v=>v.Id==d.Id),d.Id);
            if (d.Pgn is 60160 or 60416) continue;
            Require(PgnCatalog.IsSingle(d.Pgn)==(d.Transport=="Single") &&
                PgnCatalog.IsFast(d.Pgn)==(d.Transport=="Fast"),"Incorrect transport for "+d.Id);
        }
        Require(Field(127257,"01F0D8E80318FCFF","Yaw") is { Value:-1, BitOffset:8, Signed:true }, "Yaw");
        Require(Field(127251,"01000000FEFFFFFF","Rate") is { Unit:"rad/s", Value:-1.048576 }, "Signed ROT");
        Require(Field(127251,"01FFFFFF7FFFFFFF","Rate").Validity==FieldValidity.Unavailable, "Signed ROT sentinel");
        Require(Field(127245,"02FA1027F0D8FFFF","Position").Value==-1, "Rudder position");
        Require(Field(127258,"01F800001027","Variation").Value==1, "Variation without padding");
        Require(Field(127493,"01FE0000000000FF","Transmission Gear") is { Value:2,Meaning:"Reverse" }, "Gear code");
        const string bank="03E4FFFFFFFFFF7F";
        Require(Field(127501,bank,"Indicator2").Meaning=="On" &&
            Field(127501,bank,"Indicator3").Validity==FieldValidity.Error &&
            Field(127501,bank,"Indicator4").Validity==FieldValidity.Unavailable &&
            Field(127501,bank,"Indicator28") is { BitOffset:62,Meaning:"On" }, "Packed switches");
        Require(Field(130316,"010100E09304B80B","Temperature") is { Value:300,Unit:"K",BitLength:24 }, "24-bit temperature");
        Require(Field(130313,"010100D430FF7FFF","Actual Humidity").Value==50, "Humidity");
        Require(Field(129033,"010010270000C4FF","Local Offset").Value==-3600, "Signed local offset");
        Require(Field(129033,"010010270000C4FF","Date").Meaning=="1970-01-02", "Epoch");
        Require(Field(129283,"01C09CFFFFFFFFFF","XTE").Value==-1, "Signed XTE");
        Require(Field(127513,"00D2116400FF6490","Peukert Exponent").Value==1.2, "Offset after scaling");
        Require(Field(127507,"010211F10300","Operating State").Meaning=="Bulk", "Charger lookup");
        Require(Field(127506,"010200605A0A0019006400","Time Remaining").Value==600, "DC duration");
        Invalid(127506,"010200605A0A00190064");
        Invalid(129540,"01FC01");
        Invalid(129540,"01FC00010203");
        Invalid(127257,"010203");
        var gnss=new byte[47];
        gnss[42]=1;
        gnss[43]=0x20;
        gnss[45]=150;
        Require(SensorDecoder.Decode(129029,gnss).Fields.Any(f=>f.Key=="[1] Age of DGNSS Corrections" &&
            f.BitOffset==360 && f.Value==1.5),"GNSS station extension");
        var iso=new ProtocolTrace();
        iso.Send(0x18ECFF20,"20090002FFD8FE00");
        iso.Send(0x18EBFF20,"010102A31CA59178");
        iso.Send(0x18EBFF20,"02C123FFFFFFFFFF");
        Require(iso.Current.Measurements.Any(m=>m.Key.Pgn==65240 && m.Field.Key=="Device Function" &&
            m.Field.Meaning=="Ownship Position (GNSS)"), "ISO commanded address indirect lookup");
        Proprietary();
        Transport();
        ExerciseDefinitions();
    }

    static void Proprietary()
    {
        Require(Field(65280,"3F9F18FCFFFFFFFF","Heave").Value==-1, "Furuno match");
        Require(Read(65280,"3F1F18FCFFFFFFFF").Fields.Length==0 &&
            Read(65280,"FF9F18FCFFFFFFFF").Fields.Length==0, "Wrong industry or unknown manufacturer");
        Require(Field(130824,"7D990B201027","[1] Rudder Angle").Value==1, "B&G dynamic lookup");
        Invalid(130824,"7D990B2010");
        const string nested="13990006000B00000000000000000100040000C03F";
        Require(Field(130822,nested,"[1] [1] Value").Value==1.5, "Nested repeat and IEEE float");
        Require(Field(126208,"0019F10100000000000001021027","[1] Yaw").Value==1,
            "Group function field reference");
        var navigation=new byte[34];
        BinaryPrimitives.WriteInt32LittleEndian(navigation.AsSpan(24),-600000000);
        BinaryPrimitives.WriteInt32LittleEndian(navigation.AsSpan(28),120000000);
        Require(SensorDecoder.Decode(129284,navigation).Fields.Any(f=>f.Key=="Destination Latitude" &&
            f.Value==-60 && f.Unit=="°"), "Destination coordinates");
        var raw=new ProtocolTrace();
        Send(raw,65280,Convert.FromHexString("0199000000000000"));
        Require(raw.Current.Pgns.Single().LimitedMessages.Single()==1 && !raw.Current.Measurements.Any(),
            "Raw-only vendor layout counted as interpreted");
    }

    static void Transport()
    {
        var t=new ProtocolTrace();
        void Packet(int pgn,string hex) => Send(t,pgn,Convert.FromHexString(hex));
        Packet(127509,"01020310");
        Packet(127507,"010211F10300");
        Require(t.Current.CompletedMessages==2 && t.Current.TotalFrames==2,"Single-fragment fast packets");
        Packet(127506,"010200605A0A0019006400");
        var m=t.Current.Measurements.Single(x=>x.Field.Key=="Remaining capacity");
        Require(m.Field.Value==100 && m.FrameSequences.Count==2 && m.Key.Instance==2, "Assembled DC evidence");
        Packet(127506,"010200605A0A001900");
        Require(t.Current.Measurements.All(x=>x.Field.Key!="Remaining capacity"),"Stale optional field");
        const string gps="031027204EAC0D6079FEFF02", galileo="03F0D8204EAC0D6079FEFF22";
        Packet(129540,"01FC02"+gps+galileo);
        Require(t.Current.Measurements.Single(x=>x.Field.Key=="GPS 3 · Elevation").Field.Value==1 &&
            t.Current.Measurements.Single(x=>x.Field.Key=="Galileo 3 · Elevation").Field.Value==-1,
            "Same PRN on different constellations");
        Packet(129540,"01FC01"+galileo);
        Require(t.Current.Measurements.All(x=>!x.Field.Key.StartsWith("GPS 3")) &&
            t.Current.Measurements.Single(x=>x.Field.Key=="Galileo 3 · Elevation").Field.BitOffset==32, "Satellite list shrink");
        var ais=new byte[25];
        BinaryPrimitives.WriteUInt32LittleEndian(ais.AsSpan(1),123456789);
        Encoding.ASCII.GetBytes("TEST SHIP").CopyTo(ais,5);
        Send(t,129809,ais);
        BinaryPrimitives.WriteUInt32LittleEndian(ais.AsSpan(1),234567890);
        Send(t,129809,ais);
        Require(t.Current.Measurements.Count(m=>m.Field.Meaning=="TEST SHIP")==2 &&
            t.Current.Streams.Count(s=>s.Key.Pgn==129809)==2, "AIS target identity and fixed strings");
        Packet(129285,"000001000000000000030141FF0100040042008096980000000000");
        Require(t.Current.Measurements.Any(x=>x.Field.Key=="[1] WP Name" && x.Field.Meaning=="B") &&
            t.Current.Measurements.Any(x=>x.Field.Key=="[1] WP Latitude" && x.Field.Value==1), "LAU and repeat offsets");
    }

    // Probe each declared layout and discriminator, including truncated and adversarial counts.
    // These are structural checks. Only the independent byte fixtures above assert semantics.
    static void ExerciseDefinitions()
    {
        foreach (var pgn in Canboat.Entries.Select(x=>x.Pgn).Distinct())
        foreach (var d in Canboat.Variants(pgn))
        foreach (var fill in new byte[]{0,255,170})
        {
            if (d.Source=="Reference") continue;
            byte[] data=new byte[d.Length ?? (fill==0?d.MinLength!.Value:223)];
            Array.Fill(data,fill);
            foreach (var f in d.Matches)
            for (int i=0;i<f.BitLength && f.BitOffset+i<data.Length*8;i++)
            {
                int bit=f.BitOffset+i;
                int mask=1<<(bit%8);
                data[bit/8]=(byte)((data[bit/8]&~mask) | (((f.Match!.Value>>i)&1)!=0 ? mask : 0));
            }
            foreach (int length in new[]{data.Length,Math.Max(data.Length-1,0),0})
            {
                try
                {
                    var reading=CanboatDecoder.Decode(pgn,data.AsSpan(0,length));
                    var fields=reading.Fields;
                    if(fill==0 && length==d.Length)
                        Require(reading.Reference is not ("Ambiguous layout" or "Unmatched layout"), "Unresolved fixed layout "+d.Id);
                    Require(fields.All(f=>f.BitOffset>=0 && f.BitLength>0 && f.BitOffset+f.BitLength<=length*8 &&
                        (!f.Value.HasValue || double.IsFinite(f.Value.Value))) &&
                        fields.Select(f=>f.Key).Distinct().Count()==fields.Length,"Invalid evidence for "+d.Id);
                }
                catch (FormatException) when (fill!=0 || length!=d.Length) { }
            }
        }
    }
}
