using System.Linq;
using static Nmea.Diagnostics.ProtocolTrace;

namespace Nmea.Diagnostics;

internal static class CoverageTests
{
    internal static void Run()
    {
        var t=new ProtocolTrace();
        t.Send(0x19F1130F,"0102030405060708");
        t.Send(0x19F11323,"0102030405060708");
        var first=t.Current.Pgns.Single();
        t.Send(0x19F1130F,"0102030405060708");
        var last=t.Current.Pgns.Single();
        Require(first.SourceFrames.SequenceEqual(new long[]{1,1}) && last.SourceFrames.SequenceEqual(new long[]{2,1})
            && last.Frames==3 && last.Sources.SequenceEqual(new[]{15,35}),"Address count ordering or snapshot isolation");
        Require(PgnCatalog.Coverage(127250)=="Sensor" && PgnCatalog.Coverage(60928)=="Management"
            && PgnCatalog.Coverage(60416)=="Transport" && PgnCatalog.Coverage(129038)=="CANboat"
            && PgnCatalog.Coverage(130999)=="Unknown","Unexpected coverage tier");
    }
}
