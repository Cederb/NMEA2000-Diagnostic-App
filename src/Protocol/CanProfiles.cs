using System;
using System.Collections.Generic;
using System.Linq;

namespace Nmea.Diagnostics;

// The factory owns the entire analysis stack for one session. Transport-based
// profiles can provide a different IAnalysisSession with its own buffers/timers.
public sealed record CanProfile(string Key, string Name, CanBus Defaults, string Hint,
    Func<IClock, CanSettings, IAnalysisSession> Create, bool RequiresAddress = false)
{
    public override string ToString() => Name;
}

public static class CanProfiles
{
    static CanProfile Battery(string key, string name, int rate, bool extended, string hint, bool address = false) =>
        new(key,name,new(rate,extended),hint,(clock,options) => new CanAnalysis(clock,options),address);

    public static readonly CanProfile Raw = new("raw","Raw CAN",new(250,true),
        "Inspect traffic first. Matching identifiers are clues only. Choose a decoder to interpret values.",
        (clock,options) => new CanAnalysis(clock,options));

    public static readonly CanProfile Marine = new("j1939","J1939 · Marine engines",new(250,true),
        "29-bit CAN · Choose the engine ECU by source address. Make and NAME identify reported components. * Partial layout.",
        (clock,_)=>new J1939Analysis(clock));

    public static IReadOnlyList<CanProfile> All { get; } = Array.AsReadOnly<CanProfile>([
        Raw, Marine,
        Battery("jk-v21","JK BMS · V2.1",250,false,"Positive current means charging. Select 11-bit for totals or 29-bit for cells and status. Replay accepts both."),
        Battery("jk-legacy","JK BMS · Legacy",250,false,"Positive current means discharge. Legacy and V2.1 share identifiers. Confirm your firmware."),
        Battery("daly","Daly · CAN V1",250,true,"Replies only. Requires another controller polling on the bus. Cell groups start at zero per V1.0."),
        Battery("jbd","JBD · CANBUS",500,false,"CRC-checked replies only. Positive current means charging. Requires an existing poller."),
        Battery("pylon","Pylontech · LV",500,false,"Low-voltage inverter link. Several vendors share these identifiers. Verify the selected profile."),
        Battery("sma","SMA · Sunny Island",500,false,"Common battery messages and high-resolution SOC. Check the configured inverter protocol."),
        Battery("byd","BYD · Victron link",500,false,"Community layout. Confirm the battery's inverter protocol. Labels and optional messages vary."),
        Battery("pytes","Pytes · native",500,false,"Experimental community layout for cyclic messages from the base group."),
        Battery("rec-q","REC · Q series",250,false,"Native broadcast layout. Check the configured bitrate and identifiers on the BMS."),
        Battery("vesc","VESC · BMS",500,true,"Extended BMS packets grouped by node. CAN speed is configurable."),
        Battery("orion-jr","Orion Jr · cells",500,false,"Enter the configured 11-bit cell broadcast ID in hex. No automatic match. Check the configured speed.",true)
    ]);

    public static CanProfile Find(string key) => All.FirstOrDefault(p => p.Key == key) ?? Raw;
}
