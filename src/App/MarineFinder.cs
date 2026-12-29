using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    enum ResultGroup { All, Setup, Tools, Sources, Signals, Faults, Packets }
    static readonly string[] categoryNames=["All results","Input setup","Tools","Sources","Signals","Faults","Packets"];
    ResultGroup category;
    sealed record InputChoice(string Protocol,string? Link,string Title,string Interface,string Hint,string Tags);
    sealed record HardwareChoice(int Family,string Name,string Detail,string Tags);
    static readonly HardwareChoice[] hardwareChoices=[
        new(0,"USB CAN","Select your firmware and adapter driver.","ucan fysetc canable candlelight gsusb slcan seeed pcan peak kvaser waveshare usbcanb usbcanfdb"),
        new(1,"CAN over Ethernet","Select a CAN or CAN FD network gateway.","waveshare 2chcantoeth canfdtoeth canfdeth"),
        new(2,"RS485 over Ethernet","Choose the serial server, channel and compatible protocol.","waveshare rs485toeth 2ch 4ch 8ch"),
        new(5,"USB-RS485","Choose the COM port, framing and decoder. Modbus RTU starts in listen-only mode.","usb485 serial com"),
        new(7,"USB-RS422","Connect an instrument or AIS receiver.","usb422 serial com"),
        new(4,"TCP or UDP instrument","Connect to a server or listen to a network stream.","ethernet wifi"),
        new(3,"Serial instrument","Match the COM port, baud and decoder.","com baud")
    ];
    static string Compact(string value)=>new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    // These are starting points for the existing stopped editor. It still owns all
    // transport restrictions, validation, explicit port selection and polling.
    static IEnumerable<InputChoice> InputChoices()
    {
        yield return new("nmea2000",null,"NMEA 2000 / VE.Can","CAN or gateway","Select a CAN adapter and channel or a Yacht Devices RAW server. NMEA 2000 uses 250 kbit/s.","n2k backbone PGN Victron");
        foreach(var p in CanProfiles.All)
            yield return new(p.Key,null,p.Name,"CAN",p.Hint,p.Key+" "+(p.Key=="raw"?"frames unknown":p.Key=="j1939"?"diesel SAE engine ECU":"battery BMS inverter"));
        for(int i=0;i<InputOptions.YachtModels.Length;i++)
        {
            string model=InputOptions.YachtModels[i];
            yield return new("ydraw",model,"Yacht Devices · "+model.Split(' ')[0],i==2?"Ethernet":"Wi-Fi",
                "Use RAW for NMEA 2000 PGNs. Match the gateway server and port.","network gateway tcp udp ydraw n2k nmea 2000 marine can");
        }
        yield return new("nmea0183",InputOptions.Usb422,"NMEA 0183 and AIS","USB-RS422","Receive GPS, AIS and instrument sentences. Choose another interface for TCP or UDP.","navigation heading serial compass");
        yield return new("modbus",InputOptions.Usb485,"Modbus RTU","USB-RS485","Listen to existing reads or configure a register map. Polling is optional.","meter generator solar et112 dse epever renogy chiller mcs dfm serial");
        yield return new("modbus","TCP","Modbus TCP / RTU","TCP","Select gateway conversion or transparent RTU. TCP conversion requires polling.","meter register ethernet server");
        yield return new("vedirect","Serial","Victron VE.Direct TEXT","Serial","Use a compatible VE.Direct interface carrying text blocks.","solar battery mppt");
        foreach(var key in SerialProfiles.Keys)
        {
            var (link,hint,tags)=key switch
            {
                "pylon485" or "jkpb" or "jkserial"=>(InputOptions.Usb485,"Match the BMS port and capture both requests and replies.","bms battery cells"),
                "vedirecthex"=>("Serial","Observe HEX frames from a VE.Direct interface.","solar battery mppt"),
                "vebusmk3"=>("Serial","Observe the host side of an MK2 or MK3 interface.","inverter charger multiplus quattro"),
                "gill"=>(InputOptions.Usb422,"Match Gill ASCII output and the receiver. RS485 is also available.","wind anemometer rs485"),
                "fastnet"=>("Serial","Use a compatible Fastnet receiver with the correct polarity.","wind sailing instruments"),
                "j1587"=>("Serial","Connect through a J1708 receiver for standard engine messages.","diesel engine ecu pid sae"),
                "tqbus"=>("Serial","Use a compatible TQ Bus receiver for existing motor telemetry.","motor electric propulsion outboard"),
                "dfm" or "lls"=>(InputOptions.Usb485,"Verify the sensor model. LLS and DFM packets can look identical.","fuel sensor"),
                "dmx" or "rdm"=>(InputOptions.Usb485,"Check BREAK support or select a suitable UDP bridge.","lights lighting fixture"),
                _=>("Serial","Inspect unknown traffic as hex and text. Try decoders offline.","unknown bytes rs485 rs422 tcp udp")
            };
            yield return new(key,link,SerialProfiles.Label(key),link,hint,tags+" serial");
        }
    }
    static readonly InputChoice[] inputChoices=InputChoices().ToArray();
    IEnumerable<Item> SetupMatches(string term)
    {
        var words=term.Split(' ',StringSplitOptions.RemoveEmptyEntries).Select(Compact).Where(w=>w.Length>0).ToArray();
        if(term.Length>0 && words.Length==0)yield break;
        foreach(var choice in inputChoices)
        {
            var transports=MarineEditor.Interfaces(choice.Protocol);
            string aliases=transports.Contains(InputOptions.Usb485)?"usb rs485":"";
            if(InputOptions.SerialServers.Any(transports.Contains))aliases+=" rs485 ethernet";
            if(transports.Contains(InputOptions.Usb422))aliases+=" usb rs422";
            var index=Compact($"{choice.Title} {choice.Interface} {choice.Tags} {choice.Protocol} {aliases}");
            if(!words.All(w=>index.Contains(w,StringComparison.Ordinal)))continue;
            yield return new("setup/"+choice.Protocol+"/"+choice.Link,["Set up",choice.Interface,choice.Title,choice.Hint],
                $"{choice.Title}   ·   {choice.Interface}\r\n{choice.Hint}\r\nReview settings and choose Save stopped. You can change the interface before saving.",choice);
        }
    }
    IEnumerable<Item> HardwareMatches(string term)
    {
        if(term.Length==0)yield break;
        var words=term.Split(' ',StringSplitOptions.RemoveEmptyEntries).Select(Compact).Where(w=>w.Length>0).ToArray();
        if(words.Length==0)yield break;
        foreach(var family in hardwareChoices)
        {
            string target=Compact(family.Name+" "+family.Tags);
            if(words.All(w=>target.Contains(w,StringComparison.Ordinal)))
                yield return new("hardware/"+family.Family,["Hardware","—",family.Name,family.Detail],
                    family.Name+"\r\n"+family.Detail+" The input stays stopped until you start it.",family);
        }
    }
    // Identify candidates from data already received. Keep alternatives visible
    // and leave all profile changes to the operator.
    string? PassiveProfileHint(string? network)
    {
        if(network==null && run.Inputs.Length!=1)return null;
        var source=run.Inputs.FirstOrDefault(input=>network==null||network==input.Network);
        if(source==null || source.Count==0)return null;
        if(source.Protocol==SerialProfiles.Raw)
            return "Raw serial · "+source.Status+" · Inspect bytes to try a decoder offline";
        if(source.Protocol!="raw" || run.SnapshotFor(source.Network) is not {} sample)return null;
        return PassiveCanHint(sample);
    }
    internal static string PassiveCanHint(AnalysisSnapshot sample)
    {
        var candidates=new List<string>();
        // Limit this display-only check to the newest retained frames. Ignore
        // shared ISO management PGNs, proprietary ranges, remote and FD frames.
        var pgn=sample.RawFrames.Take(128).Where(f=>f.Extended&&!f.Remote&&!f.IsFd&&f.Dlc>0)
            .Select(f=>Header.Decode(f.CanId,true)!.Pgn)
            .FirstOrDefault(id=>id is >=126992 and <=130815 && PgnCatalog.Name(id)!="");
        if(pgn!=0)candidates.Add($"NMEA 2000 (PGN {pgn})");
        if(sample.Can is {} can)
            foreach(var match in can.Matches.Take(2))
                candidates.Add($"{match.Name} ({match.Identifiers} matching ID{(match.Identifiers==1?"":"s")})");
        return candidates.Count==0?"Raw CAN · No clear match · Inspect identifiers and confirm the bus rate":
            "Possible "+string.Join(" or ",candidates)+" · Verify the profile before decoding";
    }
    void GroupMenu()
    {
        var menu=new ContextMenuStrip();
        foreach(var value in Enum.GetValues<ResultGroup>())
        {
            var item=new ToolStripMenuItem(categoryNames[(int)value]){Checked=category==value};
            item.Click+=(_,_)=>{if(value!=category)StartSearch(search.Text,value);};
            menu.Items.Add(item);
        }
        menu.Closed+=(_,_)=>menu.Dispose();
        var button=actions.Controls["fleetCategory"]!;
        menu.Show(button,0,button.Height);
    }
    void FindInput()=>StartSearch("",ResultGroup.Setup);
    void SetupChoice(InputChoice choice)
    {
        if(connections.Count>=16){Message("All 16 inputs are in use. Remove an unused input before adding another.",true);return;}
        ConfigureInput(null,choice:choice);
    }
}
