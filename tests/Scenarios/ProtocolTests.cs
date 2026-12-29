using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using static Nmea.Diagnostics.ProtocolTrace;

namespace Nmea.Diagnostics;

internal static class ProtocolTests
{
    internal static void Run()
    {
        var t = new ProtocolTrace(new(InactiveAfterMs: 1000));
        t.Send(0x18EEFF20, "0102030405060708", true);
        t.Send(0x18EEFF20, "0102");
        t.Send(0x18EEFFFE, "0102030405060708");
        Require(t.Current.RawFrames.Count == 3 && !t.Current.Devices.Any(), "Remote, short or null source invented a device");
        t.Send(0x18EEFF20, "0102030405060708");
        Require(t.Current.Devices.Single() is { Address:32, NameHex:"0x0807060504030201", ManufacturerCode:32 },
            "Q04 NAME mismatch");
        t.Send(0x18F1122A, "00FFAA55");
        Require(t.Current.RawFrames.First().Header is {Pgn:61714, Source:42, Destination:null}
            && t.Current.CompletedMessages == 1, "Q05 unknown traffic reclassified");
        t.Analysis.Reset(ResetReason.Clear);
        for (int i=0; i<100; i++) t.Send(0x09F1120F,"011027FF7FFF7FFC");
        t.Analysis.Reset(ResetReason.Disconnect);
        Require(t.Current.TotalFrames == 100 && t.Current.ActiveSources == 0, "Disconnect erased history or retained live state");
        t.Analysis.Reset(ResetReason.Connect);
        t.Tick(100);
        Require(t.Current is {TotalFrames:0, FramesPerSecond:0, BusLoadPercent:0, ActiveSources:0}, "Q06 old connection leaked");
        t.Tick(60000);
        t.Analysis.Reset(ResetReason.Clear);
        for (int i=1; i<=100; i++)
        {
            t.Ticks = 60000 + 10*i;
            t.Send(0x09F1120F,"011027FF7FFF7FFC");
        }
        t.Tick(61000);
        Require(t.Current.FramesPerSecond == 100 && Math.Abs(t.Current.BusLoadPercent-6.32) < 1e-8, "Q06 rate epoch");
        t.UtcShift = -90000;
        t.Tick(61100);
        t.Send(0x09F11223,"021027FF7FFF7FFC");
        t.Tick(62050);
        Require(t.Current.ActiveSources == 1 && t.Current.Sources.Count == 2 &&
            t.Current.Sources.Single(x=>x.Active) is {Source:35, AgeMs:950}, "Q07 UTC jump");
        var frozen = t.Current;
        for (int i=0; i<600; i++) t.Send(0x09F11223,"031027FF7FFF7FFC");
        Require(frozen.RawFrames.Count == 101 && t.Current.RawFrames.Count == 500 &&
            t.Current.TotalFrames == 701 && t.Current.RawFrames.First().Data[0] == 3, "Q08 detached ring");
        t.Tick(68000);
        Require(t.Current.FramesPerSecond == 0 && t.Current.Streams.All(x=>x.Hertz==0), "Rolling expiry");
        Require(PgnCatalog.Name(126996) == "Product Information" && PgnCatalog.Name(61714) == "", "Catalog labels");
        Require(PgnCatalog.Manufacturer(229) == "Garmin" && PgnCatalog.Manufacturer(999) == "Signal K" && PgnCatalog.Manufacturer(2047) == "2047", "Manufacturer fallback");
        Devices();
        Transport();
        IsoAccounting();
    }

    private static void Devices()
    {
        var t = new ProtocolTrace();
        const string name = "0102A31CA59178C1";
        t.Send(0x18EEFF20, name);
        t.Send(0x18EEFF20, name);
        var a = t.Current.Devices.Single();
        Require(a is { ClaimCount:2, ArbitraryAddressCapable:true, DeviceInstance:5, FunctionInstance:20,
            SystemInstance:1, Industry:4, Manufacturer:"Garmin", Function:"GNSS" }, "NAME fields");
        var product = new byte[134];
        Encoding.ASCII.GetBytes("Test GPS").CopyTo(product,4);
        Encoding.ASCII.GetBytes("v1.3").CopyTo(product,36);
        Encoding.ASCII.GetBytes("SN42").CopyTo(product,100);
        var frames = Packets(product).ToArray();
        foreach (var b in frames)
        {
            t.Analysis.Accept(t.Raw(0x19F01420,b));
            t.Analysis.Accept(t.Raw(0x19F01421,b));
        }
        Require(t.Current.Devices.Count == 2 && t.Current.Devices.All(x=>x.Model=="Test GPS" && x.Serial=="SN42"),
            "Interleaved product transfers");
        t.Send(0x18EEFF21, name);
        t.Send(0x18EEFF20, "0202030405060708");
        t.Send(0x19EEFF21, "00040012F101FFFF");
        t.Send(0x19EEFF21, "20040114F201FFFF");
        t.Send(0x19F01621, "00050501426F77FF");
        var moved = t.Current.Devices.Single(x=>x.Address == 33);
        Require(moved.Model=="Test GPS" && moved.Installation=="Bow" && moved.Firmware=="v1.3" &&
            moved.TransmittedPgns.Single()==127250 && moved.ReceivedPgns.Single()==127508 &&
            moved.AddressHistory.SequenceEqual([32,33]) && moved.Epoch != a.Epoch &&
            t.Current.Devices.Single(x=>x.Address==32).Model=="", "Q12 address reuse/metadata");
        t.Send(0x18EEFF20, "0302030405060708");
        Require(t.Current.Findings.Single(x=>x.Code=="PossibleConflict").LastSequence != null, "Conflict evidence");
        t.Send(0x18EA2021,"14F001");
        t.Send(0x18E82120,"00FFFFFFFF14F001");
        Require(t.Current.Events.Count(x=>x.Code == "ISO" && x.Reason.Contains("126996"))==2,"ISO request correlation");
        t.Send(0x19F01421,"00050102030405FF");
        Require(t.Current.Devices.Single(x=>x.Address==33).Model=="Test GPS", "Malformed product replaced valid data");
    }

    private static void IsoAccounting()
    {
        var t=new ProtocolTrace();
        t.Send(0x18ECFF20,"20090002FFFEFF01");
        t.Tick(1001);
        Require(t.Current.Findings.Single().Stream?.Pgn==131070,"Failed ISO transfer attributed to envelope");
        t.Send(0x18ECFF20,"20090002FFFEFF01");
        t.Send(0x18EBFF20,"0101020304050607");
        t.Tick(1050);
        t.Send(0x18EBFF20,"020809FFFFFFFFFF");
        t.Tick(2100);
        var target=t.Current.Pgns.Single(p=>p.Pgn==131070);
        Require(target is {Frames:0,Messages:1,LastSource:32,LastLength:9,AgeMs:1050} &&
            target.LastUtc==Start.AddMilliseconds(1050) && target.Sources.Single()==32 &&
            t.Current.Pgns.Sum(p=>p.Frames)==4,"ISO PGN metadata, timestamp or frame inflation");
        Require(t.Current.Findings.Single().State==FindingState.Resolved,"Successful ISO transfer did not resolve incident");
    }

    private static void Transport()
    {
        var t = new ProtocolTrace();
        var errors = new List<string>();
        var rx = new MessageAssembler(1000, (_, why) => errors.Add(why));
        Message? Fast(string hex, long epoch = 1) => rx.Fast(t.Raw(0x19F01420, Convert.FromHexString(hex)), epoch);
        Message? Iso(uint id, string hex) => rx.Iso(t.Raw(id, Convert.FromHexString(hex)),1);
        Fast("000A010203040506");
        Fast("000A010203040506");
        var result = Fast("010708090AFFFFFF")!;
        Require(Convert.ToHexString(result.Data.AsSpan()) == "0102030405060708090A" &&
            result.Sequences.SequenceEqual([1L,3L]) && errors.Count == 0, "Padding, duplicate or evidence");
        Fast("200A010203040506");
        Fast("220708090AFFFFFF");
        Fast("400A010203040506");
        Fast("410708090AFFFFFF",2);
        Fast("600A010203040506");
        rx.Expire(1000);
        Require(errors.Count == 3, "Missing fragment/epoch/timeout");
        Iso(0x18ECFF20,"20090002FF14F001");
        Iso(0x18EBFF20,"0101020304050607");
        var bam = Iso(0x18EBFF20,"020809FFFFFFFFFF");
        Require(bam?.Header.Pgn == 126996 && Convert.ToHexString(bam.Data.AsSpan()) == "010203040506070809","ISO broadcast");
        Iso(0x18EC2120,"100900020214F001");
        Iso(0x18EC2021,"110201FFFF14F001");
        Iso(0x18EB2120,"0101020304050607");
        Require(Iso(0x18EB2120,"020809FFFFFFFFFF")==null,"Directed message completed before acknowledgement");
        Require(Iso(0x18EC2021,"13090002FF14F001") is { Header.Source:32, Header.Destination:33, Data.Length:9 },
            "Directed completion");
        Iso(0x18EC2120,"100900020214F001");
        Iso(0x18EC2021,"FF03FFFFFF14F001");
        Iso(0x18EB2120,"0101020304050607");
        Require(errors.Count == 4, "Aborted transfer trailing data counted twice");
        Iso(0x18EB2122,"0101020304050607");
        Iso(0x18ECFF20,"20FFFF02FF14F001");
        Require(errors.Count == 6,"ISO abort/orphan/oversize");
    }
}
