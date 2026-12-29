using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using static Nmea.Diagnostics.ProtocolTrace;

namespace Nmea.Diagnostics;

internal static class EquipmentRegisterTests
{
    const string Name="0xC00123456789ABCD";
    internal const string Id="nmea2000:name:C00123456789ABCD";

    internal static AnalysisSnapshot Sample()
    {
        DeviceSnapshot depth=new(17,1,Name,"Airmar",135,"Instrument","Depth sounder",0,0,0,4,true,123,
            "DST810","AB-123","1.6","Under keel",1,Start,Start.AddMinutes(2),Start,0,0,true,
            [5,17],[60928,128267],[128267],[59904]);
        return AnalysisSnapshot.Empty with
        {
            Devices=[depth,depth with {Address=8,NameHex="",AddressHistory=[8],Model="Unclaimed",Serial="",
                Manufacturer="",Firmware="",Function="",ObservedPgns=[127250],TransmittedPgns=[],ReceivedPgns=[]}],
            Streams=[new(new(17,1,128267,null,0,""),10,2,10,500,504,2,1,1200,12)]
        };
    }

    internal static MarineValue Depth()=>new("id",VesselSystem.DepthSpeed,"depth","Water depth",
        Id,"SA 17","nmea2000","m",8,null,null,null,0,false,FieldValidity.Valid,false,Start,12)
        {Pgn=128267,Instance=0};

    static void Run()
    {
        string path=Path.Combine(Runner.OutputDirectory,"register","inventory.json");
        Require(EquipmentRegister.DefaultPath("Windy")==EquipmentRegister.DefaultPath(" windy ") &&
            EquipmentRegister.DefaultPath("Windy")!=EquipmentRegister.DefaultPath("Rain") &&
            Path.GetDirectoryName(EquipmentRegister.DefaultPath("Windy"))==
            Path.GetDirectoryName(EquipmentRegister.DefaultPath(@"..\..\*")),"Vessel names must map to distinct safe paths");
        var register=EquipmentRegister.Load(path);
        var data=Sample();
        register.Observe(data,"nmea2000",[Depth()]);
        Require(register.Count==2 && !File.Exists(path),"Observe does not write an inventory");
        var depth=register.Items.Single(i=>i.Confirmed);
        Require(depth.Id==Id && depth.NameHex==Name && depth.Active && depth.Seen &&
            depth.Sensors.Single().Contains("Water depth") && depth.Streams.Single().Key.Pgn==128267 &&
            depth.ReceivedPgns.SequenceEqual([59904]) && depth.TransmittedPgns.SequenceEqual([128267]),
            "Measurement links and claimed receive and transmit group lists");
        register.ResetSession();
        Require(register.Count==0,"A replay can be discarded without leaving any discoveries");
        register.Observe(data,"nmea2000",[Depth()]);
        register.Apply(register.Items.Select(i=>i with { Nickname="Bow depth",Location="Bow",
            Notes="Installed 2025",Service="2026-01-01\r\nCleaned" }),path);
        string json=File.ReadAllText(path);
        Require(!json.Contains("Unclaimed") && !json.Contains("Active") && !json.Contains("Streams"),
            "Temporary equipment and session evidence must stay out of the vessel file");
        register=EquipmentRegister.Load(path);
        depth=register.Items.Single();
        Require(!depth.Active && !depth.Seen && depth.Address==null && depth.AddressHistory.SequenceEqual([5,17]) &&
            depth.Sensors.Count==1 && depth.Location=="Bow" && depth.Notes=="Installed 2025" && depth.Service.EndsWith("Cleaned") &&
            register.Alias(Id)=="Bow depth","Saved metadata and offline identity");
        var moved=data.Devices[0] with { Address=30,Epoch=3,AddressHistory=[30],NameHex=Name.ToLowerInvariant(),
            FirstUtc=Start.AddDays(1),LastUtc=Start.AddDays(1),Model="",Firmware="2.1",ObservedPgns=[126996] };
        register.Observe(data with {Devices=[moved,data.Devices[1] with {Address=17,Epoch=3}]},"nmea2000",[]);
        depth=register.Items.Single(i=>i.Confirmed);
        Require(depth.Address==30 && depth.Nickname=="Bow depth" && depth.Model=="DST810" &&
            depth.AddressHistory.SequenceEqual([5,17,30]) && register.Alias("nmea2000:sa:17:3")==null,
            "A reassigned source address never inherits identity notes");
        register.Observe(data,"nmea2000",[Depth()]);
        depth=register.Items.Single(i=>i.Confirmed);
        Require(depth.FirstUtc==Start && depth.LastUtc==moved.LastUtc && depth.Firmware=="2.1" &&
            depth.ObservedPgns.SequenceEqual([60928,126996,128267]) && depth.Sensors.Count==1,
            "Merging older captures cannot downgrade newer firmware or duplicate sensors");
        register.ResetSession();
        Require(register.Items.Single().Firmware=="1.6","Unsaved observations expire on session reset");

        var frame=new ProtocolTrace().Raw(0x18F00411,new byte[8]);
        EngineSource engine=new(17,"SA 0x11",Name,174,"AB Volvo Penta","Volvo Penta","D12","001","Port",
            "1.5","Volvo Penta",[new(61444,"Engine speed",3,1,frame.Sequence,8,"#1")],null,null);
        var can=new CanSnapshot([],[],0,null,0){ Engines=[engine] };
        var expired=Depth() with {Protocol="j1939",EquipmentId=MarineMeasurements.J1939Id(engine),
            Metric="engine.faults",Utc=default};
        register.Observe(AnalysisSnapshot.Empty with {RawFrames=[frame],Can=can},"j1939",[expired]);
        var engineItem=register.Items.Single(i=>i.Protocol=="j1939");
        Require(register.Count==2 && engineItem.Confirmed && engineItem.Active && engineItem.Nickname=="" &&
            engineItem.Model=="D12" && engineItem.Serial=="001" && engineItem.FirstUtc==frame.Utc &&
            engineItem.ObservedPgns.SequenceEqual([61444]),"Identical NAME on two protocols remains separate");
        var battery=new CanReading("JK · F4","Voltage","V",24,null,null,null,frame);
        register.Observe(AnalysisSnapshot.Empty with {Can=new([battery],[],0,null,0)},"jk-v21",[]);
        Require(register.Count==3 && register.Items.Single(i=>i.Active) is {Confirmed:false,Role:"JK · F4"},
            "BMS labels are temporary identifiers");
        register.Save(path);
        register.ResetSession();
        Require(register.Count==2 && EquipmentRegister.Load(path).Count==2,"Temporary devices clear at reset and never persist");

        string saved=File.ReadAllText(path);
        try
        {
            register.Apply(register.Items.Select(i=>i with {Notes=new string('x',4097)}),path);
            throw new InvalidOperationException("Accepted excessive equipment notes");
        }
        catch(InvalidDataException) {}
        Require(File.ReadAllText(path)==saved && register.Items.All(i=>i.Notes.Length<4097),
            "Failed edits preserve both stored and applied notes");
        foreach(var broken in new[]{saved.Replace("\"Version\": 1","\"Version\": 2"),
            saved.Replace(Id,"nmea2000:sa:17:4"),saved.Replace(Id,"nmea2000:name:0000000000000000"),
            saved.Replace("\"Devices\": [","\"Devices\": [null,"),"{\"Version\":1,\"Devices\":null}"})
        {
            File.WriteAllText(path,broken);
            try
            {
                EquipmentRegister.Load(path);
                throw new InvalidOperationException("Accepted invalid equipment file");
            }
            catch(Exception e) when (e is InvalidDataException or JsonException) {}
        }
        File.WriteAllText(path,saved);
    }
}
