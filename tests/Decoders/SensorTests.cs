using System;
using System.Linq;
using static Nmea.Diagnostics.ProtocolTrace;

namespace Nmea.Diagnostics;

internal static class SensorTests
{
    internal static void Run()
    {
        static SensorReading Read(int pgn, string bytes) => SensorDecoder.Decode(pgn, Convert.FromHexString(bytes));
        static void Value(int pgn, string bytes, string key, double? expected, string unit)
        {
            FieldValue field = Read(pgn,bytes).Fields.Single(x => x.Key == key);
            Require(field.Unit == unit && (expected == null ? field.Value == null :
                field.Value is double n && Math.Abs(n - expected.Value) <= 1e-8), $"{pgn} {key} {field.Value} {field.Unit}");
        }

        Value(127250,"011027FF7FFF7FFC","Heading",1,"rad");
        Value(127250,"01FFFFFF7FFF7FFC","Heading",null,"rad");
        Require(Read(127250,"011027FF7FFF7FFD").Reference == "Magnetic", "Heading reference");
        Value(128259,"010000FFFF02FFFF","Speed through water",0,"m/s");
        Value(128259,"010000FFFF02FFFF","Speed over ground",null,"m/s");
        Value(128267,"01D20400000CFEFF","Offset",-.5,"m");
        Value(128267,"01FFFFFFFF0CFEFF","Depth",null,"m");
        Value(129025,"806967FF80969800","Latitude",-1,"°");
        Value(129025,"FFFFFF7F80969800","Latitude",null,"°");
        Value(129026,"01FC1027FA00FFFF","Speed over ground",2.5,"m/s");
        Value(129026,"01FCFFFFFFFFFFFF","Course over ground",null,"rad");
        var gnss = new byte[43];
        gnss[31]=0x21;
        gnss[33]=13;
        Require(SensorDecoder.Decode(129029,gnss).Fields.Single(x=>x.Key == "Fix method").Value==2, "Fix method");
        gnss[42]=2;
        Invalid(129029,gnss);
        Value(127488,"01E8030000F6FFFF","Engine speed",250,"rpm");
        Value(127488,"02FFFF0000F6FFFF","Engine speed",null,"rpm");
        Require(Read(127488,"02FFFF0000F6FFFF").Instance==2, "Engine instance");
        byte[] engine = new byte[26];
        engine[5]=0x30;
        engine[6]=0x75;
        Require(SensorDecoder.Decode(127489,engine).Fields.Single(x=>x.Key=="Coolant temperature").Value == 300, "Coolant");
        Invalid(127489, engine[..25]);
        Value(127505,"21D43010270000FF","Level",50,"%");
        Value(127505,"31FF7F10270000FF","Level",null,"%");
        Require(Read(127505,"21D43010270000FF").Reference != Read(127505,"31D43010270000FF").Reference,"Tank type");
        Value(127508,"002E05E0FF307501","Current",-3.2,"A");
        Value(127508,"012E052000307501","Current",3.2,"A");
        Value(127508,"01FF7F2000307501","Voltage",null,"V");
        Value(130306,"010000102702FFFF","Wind speed",0,"m/s");
        Value(130306,"01FFFF102702FFFF","Wind speed",null,"m/s");
        Require(Read(130306,"010000102702FFFF").Reference == "Apparent", "Wind reference");
        Value(130312,"0102003075FFFFFF","Temperature",300,"K");
        Value(130312,"0102013075FFFFFF","Set point",null,"K");
        Value(130314,"01020040420F00FF","Pressure",100000,"Pa");
        Value(130314,"010200FFFFFF7FFF","Pressure",null,"Pa");
        Require(SensorDecoder.Read([0xA0,0x1B],"bits",5,6,1,"").Raw == 29, "Unaligned read");
        Require(SensorDecoder.Read([0x01],"bits",5,6,1,"").Validity == FieldValidity.Truncated, "Truncated read");
        Require(SensorDecoder.Read([0xFE,0x7F],"bits",0,16,1,"",true).Validity == FieldValidity.Error, "Signed error");
        Require(SensorDecoder.Read([0xFD],"bits",0,8,1,"").Validity == FieldValidity.Reserved, "Reserved");
        Require(SensorDecoder.Read([0xFF],"bits",0,8,1,"",true).Value == -1, "Negative signed value");
    }

    private static void Invalid(int pgn, byte[] packet)
    {
        try { SensorDecoder.Decode(pgn,packet); }
        catch (FormatException) { return; }
        throw new InvalidOperationException($"Malformed PGN {pgn} accepted.");
    }
}
