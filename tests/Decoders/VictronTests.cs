using System;
using System.Buffers.Binary;
using System.Linq;
using System.Text;
using static Nmea.Diagnostics.ProtocolTrace;

namespace Nmea.Diagnostics;

internal static class VictronTests
{
    internal static void Run()
    {
        Catalog();
        Examples();
        Devices();
        Switching();
        Malformed();
    }

    private static void Catalog()
    {
        // Independent checklist from the v24 tables, the whitepaper and CANboat's extra scalars.
        (int First,int Last)[] ranges=[
            (0x0001,0x0004),(0x0100,0x0105),(0x010A,0x010E),(0x0110,0x0110),(0x0120,0x0120),(0x0130,0x0133),
            (0x0200,0x0204),(0x0210,0x0214),(0x0220,0x0224),(0x0234,0x0234),(0x0239,0x0239),(0x023E,0x023E),
            (0x0300,0x0311),(0x031F,0x0332),(0x034D,0x0362),(0x0370,0x0372),(0x0380,0x0384),(0x0FFE,0x100B),
            (0x1029,0x1029),(0x102C,0x102C),(0x1030,0x1030),(0x1034,0x1034),(0x2002,0x2002),(0x2015,0x2015),
            (0x201C,0x201C),(0x2214,0x2214),(0x2219,0x2219),(0x221E,0x221E),(0xDF00,0xDF09),(0xDF0D,0xDF13),
            (0xE3E2,0xE3E2),(0xED2E,0xED2F),(0xED6D,0xED6F),(0xED7D,0xED7F),(0xED8D,0xED91),(0xED9F,0xED9F),
            (0xEDA8,0xEDAF),(0xEDB3,0xEDB3),(0xEDB8,0xEDBF),(0xEDD0,0xEE0F),(0xEEFF,0xEEFF)
        ];
        Require(VictronRegisters.Entries.Count==245 && VictronRegisters.Entries.Count(e=>e.Status=="Register")==244 &&
            Canboat.VregScalars.Count()==174,"Register count");
        var t=new ProtocolTrace();
        foreach (int id in ranges.SelectMany(x=>Enumerable.Range(x.First,x.Last-x.First+1)))
        {
            var r=VictronRegisters.Find(id) ?? throw new Exception($"Missing register {id:X4}");
            byte[] data=new byte[r.UsuallyFast ? r.TextLimit>0 ? 9 : r.Bytes+4 : 8];
            data[0]=0x66;
            data[1]=0x99;
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2),(ushort)id);
            if (r.TextLimit>0) Encoding.ASCII.GetBytes("en").CopyTo(data,4);
            var result=SensorDecoder.Decode(r.UsuallyFast ? 126720 : 61184,data);
            Require(result.VictronRegister==id && result.Reference.Contains($"0x{id:X4}") &&
                result.Opaque==(id==0xDF04) && result.Fields.Select(f=>f.Key).Distinct().Count()==result.Fields.Length &&
                result.Fields.All(f=>f.BitLength>0 && f.BitOffset+f.BitLength<=data.Length*8),
                "Register dispatch and evidence "+r.Title);
            if (r.UsuallyFast) Fast(t,data);
            else t.Analysis.Accept(t.Raw(0x1CEFFF40,data));
        }
        Require(t.Current.CompletedMessages==245 && t.Current.Streams.Count==245 && t.Current.FailedTransfers==0,
            "Register stream collision or transport failure");
    }

    private static FieldValue Field(string hex,string key,int pgn=61184) =>
        CanboatTests.Read(pgn,hex).Fields.Single(f=>f.Key==key);

    private static void Examples()
    {
        // VE.Can v24, product and device-control examples.
        var t=new ProtocolTrace();
        t.Send(0x1CEF4020,"669901000201FFFF");
        t.Send(0x1CEFFF40,"6699020100010203");
        t.Send(0x1CEF2040,"6699020002010080");
        t.Send(0x1CEF2040,"6699140264000000");
        t.Send(0x1CEFFF20,"6699140264000000");
        var s=t.Current;
        Require(s.Streams.Any(m=>m.Key is {Pgn:61184, Destination:64} && m.Key.Reference.Contains("Request")) &&
            s.Measurements.Any(m=>m.Field is { Key:"Request mask", Raw:65535, Validity:FieldValidity.Valid }) &&
            s.Devices.Single(d=>d.Address==64).Firmware=="v3.02-beta-01" &&
            s.Events.Any(e=>e.Code=="VictronNack" && e.Reason.Contains("0x8000")) &&
            s.Streams.Any(m=>m.Key.Reference.Contains("Directed write")) &&
            s.Streams.Any(m=>m.Key.Reference.Contains("Report") && m.Key.Destination==255),"Request/write/NACK roles");
        Require(Field("669902010001C200","Firmware version").Meaning=="vC2.01" &&
            Field("6699020100FF0203","Firmware version").Meaning=="v3.02" &&
            Field("6699020100FFFFFF","Firmware version").Validity==FieldValidity.Unavailable &&
            Field("6699100278000000","AC Input 1 Current Limit") is { Value:12,Unit:"A" } &&
            Field("669901020A000000","Device State").Meaning=="Assisting" &&
            Field("6699020201010000","Send panel LEDs").Value==1 &&
            Field("6699E2E373760000","Venus OS language").Meaning=="sv","Documented examples");
        Require(Field("6699FFEE85FFFFFF","Consumed Ah") is { Value:-12.3,Unit:"Ah",Signed:true } &&
            Field("6699DBED2EFB0000","Charger Internal Temperature") is { Value:-12.34,Unit:"°C" } &&
            Field("6699051078000000","Peukert Coefficient").Value==1.2 &&
            Field("6699DAED43000000","Charger Error Code").Meaning!.Contains("BMS connection lost") &&
            Field("6699D9EDFF000000","Charger Relay Mode").Meaning=="Remote control" &&
            Field("6699F1EDFF000000","Battery Type").Meaning=="User defined" &&
            Field("6699D3EDFFFFFFFF","Charger Yield Today").Validity==FieldValidity.Unavailable &&
            Field("669903ED00000000","Register Id").Meaning!.Contains("Unknown"),"Scale, signed, code and sentinel handling");
        Require(Field("6699700300020000","High voltage alarm").BitOffset==41 &&
            Field("6699720300000004","Contactor").Value==1 &&
            Field("66998303FFFF0000","Mid-point Voltage Deviation").Value==-.1,"BMS flags and signed deviation");
    }

    internal static void Fast(ProtocolTrace t,byte[] body,uint id=0x1DEFFF40)
    {
        foreach (var packet in Packets(body)) t.Analysis.Accept(t.Raw(id,packet));
    }

    internal static void Product(ProtocolTrace t,string model,int manufacturer=358)
    {
        ulong name=0xC000000000000001UL | (ulong)manufacturer<<21;
        t.Analysis.Accept(t.Raw(0x18EEFF40,BitConverter.GetBytes(name)));
        var bytes=new byte[134];
        Encoding.ASCII.GetBytes(model).CopyTo(bytes,4);
        Fast(t,bytes,0x19F01440);
    }

    static void Devices()
    {
        foreach (var (model,key) in new[]{("Lynx Shunt VE.Can","Indicator6 · Fuse blown"),
            ("BlueSolar MPPT 150/70","Indicator5 · Solar activity"),("Skylla-i 24/80","Indicator2 · Alarm")})
        {
            var t=new ProtocolTrace();
            Product(t,model);
            t.Send(0x19F20D40,"005555FFFFFFFFFF");
            Require(t.Current.Measurements.Any(m=>m.Field.Key==key && m.Field.Meaning=="On"),model);
            Product(t,model,229);
            t.Send(0x19F20D40,"005555FFFFFFFFFF");
            Require(!t.Current.Measurements.Any(m=>m.Field.Key==key) &&
                t.Current.Measurements.Any(m=>m.Field.Key=="Indicator6"),"Stale identity labels");
        }
        var bus=new ProtocolTrace();
        Product(bus,"VE.Bus to NMEA 2000");
        bus.Send(0x19F20D40,"00FF55FFFFFFFFFF");
        bus.Send(0x19F20D40,"0155555555FFFFFF");
        Require(bus.Current.Measurements.Any(m=>m.Field.Key=="Indicator5 · Low battery warning") &&
            bus.Current.Measurements.Any(m=>m.Field.Key=="Indicator1 · Mains LED on"),"VE.Bus default banks");
    }

    static void Switching()
    {
        var t=new ProtocolTrace();
        t.Send(0x1CEFFF40,"6699810300014501");
        t.Send(0x1CEFFF40,"669981030002FFFF");
        t.Send(0x1CEFFF40,"6699810301014601");
        var cells=t.Current.Measurements.Where(m=>m.Field.Key=="Cell voltage").ToArray();
        Require(cells.Length==3 && cells.Count(m=>m.Field.Validity==FieldValidity.Unavailable)==1 &&
            cells.Any(m=>m.Field.Value==3.25 && m.Field.BitOffset==48),"Separate batteries and cells");
        Fast(t,Convert.FromHexString("669910DF05FE2EFBFFFF"));
        Fast(t,Convert.FromHexString("669910DF06FE2EFBFFFF"));
        Require(t.Current.Measurements.Count(m=>m.Field is { Key:"Channel measurement", Value:-12.34, Signed:true }
            && m.FrameSequences.Count==2)==2,"Signed exponent and channel identity");
        Require(Field("669913DF029001E1","Minimum output").Value==10 &&
            Field("669913DF029001E1","Maximum output") is { Value:90,BitOffset:52,BitLength:12 } &&
            Field("669913DF02FFFFFF","Maximum output").Validity==FieldValidity.Unavailable &&
            Field("669911DF0532007FFF32100E","Color temperature",126720).Value==3600,"Packed limits and RGB");
        t.Send(0x1CEFFF40,"669906DF0180FF00");
        t.Send(0x1CEF5040,"669906DF01010000");
        t.Send(0x1CEFFF40,"669907DF01010000");
        Require(t.Current.Measurements.Any(m=>m.Field.Key=="Input fault" && m.Field.Meaning=="On"),"Read mode only from reports");
        t.Analysis.Reset(ResetReason.Gap);
        t.Send(0x1CEFFF40,"669907DF01010000");
        Require(!t.Current.Measurements.Any(m=>m.Field.Key=="Input fault"),"Mode retained across capture gap");
    }

    static void Malformed()
    {
        var t=new ProtocolTrace();
        t.Send(0x1CEFFF40,"6699FECA11223344");
        Require(t.Current.Pgns.Single().LimitedMessages.Single()==1 && t.Current.Pgns.Single().DecodedMessages.Single()==0 &&
            t.Current.Measurements.Any(m=>m.Field.Meaning=="11223344"),"Opaque payload");
        t.Send(0x1CEFFF40,"669901");
        t.Send(0x1CEFFF40,"6699810301");
        Fast(t,Convert.FromHexString("669910DF01FF0300"));
        Fast(t,Convert.FromHexString("66990A0141004243"));
        Require(t.Current.CompletedMessages==1 && t.Current.Events.Count(e=>e.Code=="InvalidPayload")==4,
            "Truncated data or embedded text garbage");
        Require(CanboatTests.Read(61184,"6619FFEE85FFFFFF").VictronRegister==null &&
            CanboatTests.Read(126720,"679910DF05FE2EFBFFFF").VictronRegister==null,"Wrong manufacturer or industry");
    }
}
