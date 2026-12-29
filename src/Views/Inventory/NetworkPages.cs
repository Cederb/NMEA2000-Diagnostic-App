using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal abstract class NetworkPage<T> : RecordPage<T>, ILocateStream where T : class
{
    private readonly TextBox search;
    protected NetworkPage(DiagnosticViews host, string id, Func<T,object> key, string hint, int details = 75)
        : base(host,id,key,details)
    {
        search = ViewUi.Entry(id + "Search", hint, id == "values" ? 150 : 228);
        Tools.Controls.AddRange([ViewUi.Caption("Search"),search]);
        search.TextChanged += (_,_) => { HoldEmptySelection = false; Notice = ""; Render(); };
        Tool(id + "Reset","Reset",() => { search.Clear(); HoldEmptySelection = false; Notice = ""; Render(); });
    }

    protected abstract IReadOnlyList<T> Input { get; }
    protected abstract string Keywords(T item);
    protected abstract bool Matches(T row, StreamKey key);

    internal override void Render()
    {
        if (Grid.Columns["Local time"] is { } time) time.HeaderText = Host.TimeLabel + " time";
        string term = search.Text.Trim();
        SetRows(term.Length == 0 ? Input : Input.Where(row => ViewUi.Match(Keywords(row),term)));
    }

    public virtual void Locate(StreamKey key)
    {
        string scope = key.Epoch == 0 ? $"Address-level evidence. Inspect the current binding of source {key.Source} and verify the NAME history." : "";
        Notice = scope;
        Render();
        if (SelectWhere(row => Matches(row,key),true)) return;
        bool cleared = search.TextLength != 0;
        search.Clear();
        Notice = scope + (cleared ? " Search cleared to find evidence. Back to restore." : "");
        if (!SelectWhere(row => Matches(row,key),true))
        {
            Notice = $"No record retained for source {key.Source} and PGN {key.Pgn}.";
            ClearTarget();
        }
    }

    protected static string List(IReadOnlyList<int> values) => values.Count == 0 ? "Unknown" : string.Join(", ",values);
    protected override string Summary => $"{Rows.Count:N0} of {Input.Count:N0} records" +
        (search.TextLength == 0 ? "" : $"   ·   Search “{search.Text.Trim()}”");
}

internal sealed class InventoryPage : NetworkPage<DeviceSnapshot>
{
    internal InventoryPage(DiagnosticViews host)
        : base(host, "devices", d => d.NameHex.Length > 0 ? d.NameHex : $"unclaimed-{d.Address}-{d.Epoch}",
            "Device, address, model or NAME",110)
    {
        Tool("deviceTraffic","Show frames",() =>
        {
            if (Selected?.Address is int a) Host.Evidence(null,a);
            else { Notice = "No current source address."; Inspect(); }
        });
        Tool("deviceFindings","Show findings",() =>
        {
            if (Selected is { Address:int a } d) Host.Findings(a,d.Epoch);
            else { Notice = "No current source address."; Inspect(); }
        });
        Tool("deviceSources","View source",() =>
        {
            if (Selected is { Address:int a } d) Host.Locate("sources",new(a,d.Epoch,0,null,null,""));
            else { Notice = "No current source address."; Inspect(); }
        });
        Tool("deviceStreams","Streams",() =>
        {
            if (Selected is { Address:int a } d) Host.Locate("streams",new(a,d.Epoch,0,null,null,""));
            else { Notice = "No current source address."; Inspect(); }
        });
        Column("Addr",68,x => x.Address?.ToString() ?? "—",x => x.Address,numeric:true);
        Column("Activity",110,x => x.Active ? "Active" : "Inactive",x => x.Active);
        Column("Device",175,Title,fill:true);
        Column("Identity",125,Identity);
        Column("Manufacturer",156,x => ViewUi.TextOr(x.Manufacturer,x.ManufacturerCode?.ToString() ?? "Unknown"));
        Column("Last traffic",112,x => ViewUi.Age(x.AgeMs),x => x.AgeMs,numeric:true);
        Column("Last claim",107,x => ViewUi.Age(x.ClaimAgeMs),x => x.ClaimAgeMs,hidden:true,numeric:true);
        Column("NAME",184,x => ViewUi.TextOr(x.NameHex,"Provisional"),hidden:true);
        Column("Firmware",122,x => ViewUi.TextOr(x.Firmware),hidden:true);
        Column("Serial number",135,x => ViewUi.TextOr(x.Serial),hidden:true);
    }

    private string Title(DeviceSnapshot d) => ViewUi.TextOr(Host.LabelFor(d.NameHex),
        ViewUi.TextOr(d.Model, ViewUi.TextOr(d.Installation, ViewUi.TextOr(d.Function,"Unidentified"))));
    private string Identity(DeviceSnapshot d)
    {
        if (d.Address == null) return "Historical";
        if (d.NameHex.Length == 0) return "Provisional";
        if (Data.Findings.Any(f => f.Code == "PossibleConflict" && f.State == FindingState.Active && f.Stream?.Source == d.Address) ||
            d.Active && Input.Any(x => x.Active && x.Address == d.Address && x.NameHex.Length > 0 && x.NameHex != d.NameHex))
            return "Contested";
        return "Claimed";
    }
    protected override IReadOnlyList<DeviceSnapshot> Input => Data.Devices;
    protected override bool Matches(DeviceSnapshot row, StreamKey key) =>
        row.Address == key.Source && (key.Epoch == 0 || row.Epoch == key.Epoch);
    protected override string Keywords(DeviceSnapshot d) =>
        $"{Title(d)} {d.Model} {d.Installation} {d.Address} {d.Manufacturer} {d.NameHex} {d.Serial} {d.Function}";

    protected override string Details(DeviceSnapshot d)
    {
        var incidents = Data.Findings.Where(f => f.Stream is StreamKey key && Matches(d,key) && f.State != FindingState.Resolved);
        return $"{Title(d)}    Model {ViewUi.TextOr(d.Model)}    Firmware {ViewUi.TextOr(d.Firmware)}    Serial {ViewUi.TextOr(d.Serial)}    Installation {ViewUi.TextOr(d.Installation)}\r\n" +
            $"Class {ViewUi.TextOr(d.DeviceClass)}    Function {ViewUi.TextOr(d.Function)}    Device / function / system instance {d.DeviceInstance?.ToString() ?? "—"} / {d.FunctionInstance?.ToString() ?? "—"} / {d.SystemInstance?.ToString() ?? "—"}    Manufacturer code {d.ManufacturerCode?.ToString() ?? "—"}\r\n" +
            $"First {Host.Stamp(d.FirstUtc)}    Last {Host.Stamp(d.LastUtc)}    Address history {List(d.AddressHistory)}    Claims {d.ClaimCount:N0}    Findings {string.Join(", ",incidents.Select(f => f.Code).DefaultIfEmpty("None"))}\r\n" +
            $"Observed PGNs    {List(d.ObservedPgns)}\r\nAdvertised TX    {List(d.TransmittedPgns)}    Advertised RX    {List(d.ReceivedPgns)}\r\n" +
            $"NAME {ViewUi.TextOr(d.NameHex,"No address claim in the observed interval")}    Last claim {ViewUi.Age(d.ClaimAgeMs)}    Unique no. {d.UniqueNumber?.ToString() ?? "—"}    Industry {d.Industry?.ToString() ?? "—"}    Address capable {d.ArbitraryAddressCapable?.ToString() ?? "—"}";
    }
}

internal sealed class SourcePage : NetworkPage<SourceSnapshot>
{
    internal SourcePage(DiagnosticViews host)
        : base(host,"sources",x => (x.Source,x.Epoch),"Address, PGN or NAME",50)
    {
        Tool("fromSource","Show frames",() => { if (Selected is { } s) Host.Evidence(null,s.Source); });
        Tool("sourceDevice","Inspect device",() =>
        {
            if (Selected is { } s) Host.Locate("devices",new(s.Source,s.Epoch,s.LastPgn,null,null,""));
        });
        var plot = Tool("availability","Plot availability",() => { if (Selected is { } s) Host.Plot(PlotPage.SourceId(s)); });
        Tool("sourceFindings","Show findings",() => { if (Selected is { } s) Host.Findings(s.Source,s.Epoch); });
        Secondary(plot);
        Column("Source",85,s => s.Source.ToString(),s => s.Source,numeric:true);
        Column("Activity",100,s => s.Active ? "Active" : "Inactive",s => s.Active);
        Column("Frames",100,s => s.Frames.ToString("N0"),s => s.Frames,numeric:true);
        Column("Last PGN",100,s => s.LastPgn.ToString(),s => s.LastPgn,numeric:true);
        Column("Description",160,s => Host.Description(s.LastPgn),fill:true);
        Column("Last traffic",110,s => ViewUi.Age(s.AgeMs),s => s.AgeMs,numeric:true);
        Column("Local time",120,s => Host.Clock(s.LastUtc),s => s.LastUtc);
        Column("Claimed NAME",183,s => ViewUi.TextOr(s.NameHex,"Provisional"),hidden:true);
    }

    protected override IReadOnlyList<SourceSnapshot> Input => Data.Sources;
    protected override string Keywords(SourceSnapshot s) => $"{s.Source} {s.LastPgn} {s.NameHex} {Host.Description(s.LastPgn)}";
    protected override bool Matches(SourceSnapshot row, StreamKey key) => row.Source == key.Source && row.Epoch == key.Epoch;
    protected override string Details(SourceSnapshot s) =>
        $"Source {s.Source}    {ViewUi.TextOr(s.NameHex,"No address claim observed")}    Last seen {Host.Stamp(s.LastUtc)}\r\n" +
        $"Current inactivity threshold {ViewUi.Age(Data.InactiveAfterMs)}    Address binding {s.Epoch}";
}

internal sealed class PgnPage : NetworkPage<PgnSnapshot>
{
    internal PgnPage(DiagnosticViews host) : base(host,"pgns",x => x.Pgn,"PGN or description",50)
    {
        Tool("pgnTraffic","Show frames",() => { if (Selected is { } p) Host.Evidence(null,null,p.Pgn); });
        Tool("pgnStreams","Show streams",() =>
        {
            if (Selected is { } p) Host.Locate("streams",new(p.LastSource, -1, p.Pgn,null,null,""));
        });
        Column("PGN",90,x => x.Pgn.ToString(),x => x.Pgn,numeric:true);
        Column("Hex",90,x => $"0x{x.Pgn:X5}",x => x.Pgn,hidden:true);
        Column("Description",176,x => ViewUi.TextOr(x.Description),fill:true);
        Column("Frames",100,x => x.Frames.ToString("N0"),x => x.Frames,numeric:true);
        Column("Messages",106,x => x.Messages.ToString("N0"),x => x.Messages,numeric:true);
        Column("Last traffic",110,x => ViewUi.Age(x.AgeMs),x => x.AgeMs,numeric:true);
        Column("Last source",110,x => x.LastSource.ToString(),x => x.LastSource,numeric:true);
        Column("Sources",120,x => List(x.Sources));
        Column("DLC",70,x => x.LastLength.ToString(),x => x.LastLength,hidden:true,numeric:true);
    }

    protected override IReadOnlyList<PgnSnapshot> Input => Data.Pgns;
    protected override string Keywords(PgnSnapshot row) => $"{row.Pgn} 0x{row.Pgn:X5} {row.Description} {row.Support}";
    protected override bool Matches(PgnSnapshot row, StreamKey key) => row.Pgn == key.Pgn;
    protected override string Details(PgnSnapshot p) => $"PGN {p.Pgn}    {ViewUi.TextOr(p.Description)}    Last received {Host.Stamp(p.LastUtc)}\r\n" +
        $"Sources {List(p.Sources)}    {p.Support}    " +
        (p.Support=="Unverified" ? "Field offsets and transport unverified. See Tools → PGN catalog and Raw traffic." :
            "Use Streams for timing by sender, instance and reference.");
}

internal sealed class StreamPage : NetworkPage<StreamSnapshot>
{
    internal StreamPage(DiagnosticViews host)
        : base(host,"streams",x => x.Key,"Source, PGN or reference",53)
    {
        Tool("streamTraffic","Inspect frame",() => { if (Selected is { } s) Host.Evidence(s.LastSequence); });
        Tool("streamValue","Inspect value",() => { if (Selected != null) Host.Locate("values",Selected.Key); });
        Tool("streamRate","Plot frequency",() => { if (Selected != null) Host.Plot(PlotPage.StreamId(Selected.Key)); });
        Column("Source",84,x => x.Key.Source.ToString(),x => x.Key.Source,numeric:true);
        Column("PGN",88,x => x.Key.Pgn.ToString(),x => x.Key.Pgn,numeric:true);
        Column("Instance",91,x => x.Key.Instance?.ToString() ?? "—",x => x.Key.Instance,numeric:true);
        Column("Reference",114,x => x.Key.Reference,fill:true);
        Column("Messages",104,x => x.Count.ToString("N0"),x => x.Count,numeric:true);
        Column("Hz",75,x => x.Hertz.ToString("N2"),x => x.Hertz,numeric:true);
        Column("Latest",94,x => ViewUi.Age(x.AgeMs),x => x.AgeMs,numeric:true);
        Column("Mean",95,x => ViewUi.Age(x.MeanIntervalMs),x => x.MeanIntervalMs,numeric:true);
        Column("Max gap",99,x => ViewUi.Age(x.MaxIntervalMs),x => x.MaxIntervalMs,numeric:true);
        Column("Jitter",87,x => ViewUi.Age(x.JitterMs),x => x.JitterMs,hidden:true,numeric:true);
        Column("Load est.",98,x => $"{x.BusLoadPercent:N2}%",x => x.BusLoadPercent,hidden:true,numeric:true);
    }
    protected override IReadOnlyList<StreamSnapshot> Input => Data.Streams;
    protected override bool Matches(StreamSnapshot row, StreamKey key) =>
        key.Epoch < 0 ? row.Key.Pgn == key.Pgn && row.Key.Source == key.Source :
        key.Pgn == 0 ? row.Key.Source == key.Source && row.Key.Epoch == key.Epoch : row.Key == key;
    protected override string Keywords(StreamSnapshot x) =>
        $"{x.Key.Source} {x.Key.Pgn} {Host.Description(x.Key.Pgn)} {x.Key.Reference}";
    protected override string Details(StreamSnapshot s) =>
        $"{Host.Description(s.Key.Pgn)}    Source {s.Key.Source} → {s.Key.Destination?.ToString() ?? "Global"}    Last frame #{s.LastSequence}\r\n" +
        $"Timeout {ViewUi.Age(s.MissingAfterMs)}    {s.DeadlineSource}    {s.IntervalCount} intervals    PC receipt times";
}
