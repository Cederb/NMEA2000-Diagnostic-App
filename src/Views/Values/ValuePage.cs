using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal readonly record struct DisplayUnit(string Symbol, double Scale = 1, double Offset = 0)
{
    internal static DisplayUnit For(string unit, bool nautical) =>
        nautical ? unit switch
        {
            "rad" => new("°", 180 / Math.PI),
            "rad/s" => new("°/s", 180 / Math.PI),
            "m/s" => new("kn", 3600d / 1852),
            "K" => new("°C",1,-273.15),
            "Pa" => new("hPa",.01),
            _ => new(unit)
        } : new(unit);
    internal double Transform(double number) => number * Scale + Offset;
    internal string Format(double? value) => Show(value,"#,##0.######");
    internal string Precise(double? value) => Show(value,"R");

    private string Show(double? value, string format) => value.HasValue
        ? Transform(value.Value).ToString(format) + (Symbol is "°" or "°C" or "%" or "" ? Symbol : " " + Symbol)
        : "—";

    internal string Compact(string field,double? value) => Show(value,Symbol switch
    {
        "°" when field.EndsWith("Latitude") || field.EndsWith("Longitude") => "0.00000",
        "%" when field is "Minimum output" or "Maximum output" => "0.0##",
        "°C" when field is "Charger Internal Temperature" or "Low temperature threshold" => "0.00",
        "°" or "°C" or "K" or "%" or "L" or "L/h" or "A" => "0.0",
        "rad" => "0.####",
        "rad/s" => "0.#########",
        "°/s" => "0.000",
        "kn" or "m/s" or "V" or "m" => "0.00",
        "rpm" => "#,##0",
        "hPa" or "Pa" => "#,##0.#",
        _ => "#,##0.##"
    });
}

internal sealed class ValuePage : NetworkPage<Measurement>
{
    private readonly ComboBox units = ViewUi.Choice("Value units",144,"Marine units","Native units");
    private readonly CheckBox watched = new()
    {
        Name = "watchOnly", Text = "Watchlist", AccessibleName = "Show only pinned signals",
        AutoSize = true, Margin = new Padding(2,6,6,0)
    };
    private readonly HashSet<(StreamKey Key,string Field)> sessionPins = [];
    private readonly Button pin,recorded,manage,plot;
    private readonly ContextMenuStrip removePins = new();
    private readonly Dictionary<(int Source,long Epoch),string> names = [];
    private IReadOnlyList<DeviceSnapshot>? bindings;
    private bool syncing;
    private long? gapBoundary;
    private bool gap;
    internal ValuePage(DiagnosticViews host)
        : base(host,"values",m => (m.Key,m.Field.Key),"Measurement, PGN or source",110)
    {
        Tools.Controls.Add(watched);
        watched.CheckedChanged += (_,_) => { HoldEmptySelection = false; Notice = ""; Render(); };
        Tools.Controls.Find("valuesReset",false).First().Click += (_,_) => watched.Checked = false;
        pin = Tool("pinSignal","Pin",TogglePin);
        plot = Tool("plotField","Plot",() => { if (Selected is { Field.IsText:false } m) Host.Plot(PlotPage.FieldId(m)); });
        Tool("fieldEvidence","Frame",() =>
        {
            if (Selected != null) Host.Evidence(Selected.FrameSequences.FirstOrDefault(Selected.Sequence));
        });
        Tools.Controls.Add(units);
        units.SelectedIndexChanged += (_,_) =>
        {
            if (syncing) return;
            Host.PlotNautical = units.SelectedIndex == 0;
            Grid.Invalidate();
            Render();
        };
        recorded = Tool("fieldInterval","Recorded detail…",() =>
        {
            if (Selected != null) Host.InspectInterval(Selected);
        });
        var device = Tool("fieldDevice","Device",() => { if (Selected != null) Host.Locate("devices",Selected.Key); });
        manage = Tool("editPins","Remove pin…",ShowPins);
        Secondary(recorded,device,manage);
        Column("Measurement",148,LabelFor,fill:true);
        Column("Value",137,m => Validity(m) == "Valid" ? m.Field.Meaning ?? Compact(m,m.Field.Value) : "—",m => m.Field.Value,numeric:true);
        Column("Validity",104,Validity);
        Column("Age",85,m => ViewUi.Age(m.AgeMs),m => m.AgeMs,numeric:true);
        Column("Source",75,m => m.Key.Source.ToString(),m => m.Key.Source,numeric:true);
        Column("PGN",84,m => m.Key.Pgn.ToString(),m => m.Key.Pgn,numeric:true);
        Column("Last good",115,m => Compact(m,m.LastValidValue),m => m.LastValidValue,numeric:true);
        Column("Trend",115,Host.Sparkline);
        Grid.CellPainting += PaintTrend;
        Column("Instance",95,m => m.Key.Instance?.ToString() ?? "—",m => m.Key.Instance,hidden:true,numeric:true);
        Column("Reference",113,m => m.Key.Reference,hidden:true);
        Column("Minimum",121,m => Compact(m,m.Minimum),m => m.Minimum,hidden:true,numeric:true);
        Column("Maximum",121,m => Compact(m,m.Maximum),m => m.Maximum,hidden:true,numeric:true);
        Grid.CellFormatting += (_,e) =>
        {
            if (e.ColumnIndex == 2 && e.Value is string text && e.CellStyle != null)
                e.CellStyle.ForeColor = text == "Valid" ? Style.Accent : Style.Warn;
        };
    }

    private void PaintTrend(object? sender,DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0 || Grid.Columns[e.ColumnIndex].Name != "Trend" ||
            e.FormattedValue is not string bars || bars.Length == 0 || bars == "—" || e.Graphics == null) return;
        // Draw the same samples exposed as cell text, fitting all eight bars
        // even at high DPI. A blank always retains space between runs.
        e.Paint(e.ClipBounds,e.PaintParts & ~DataGridViewPaintParts.ContentForeground);
        var r = Rectangle.Inflate(e.CellBounds,-6,-5);
        using var paint = new SolidBrush(Style.Accent);
        float width = r.Width / (float)Math.Max(8,bars.Length);
        for (int i = 0; i < bars.Length; i++)
        {
            if (bars[i] == ' ') continue;
            float height = (bars[i]-'▁'+1)*r.Height/8f;
            e.Graphics.FillRectangle(paint,r.Left + width*i,r.Bottom-height,Math.Max(1,width-1),height);
        }
        e.Handled = true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) removePins.Dispose();
        base.Dispose(disposing);
    }

    // Only confirmed NAME claims can cross sessions and address changes.
    private string? Signal(Measurement m)
    {
        var key = m.Key;
        if (!ReferenceEquals(bindings,Data.Devices))
        {
            bindings = Data.Devices;
            names.Clear();
            foreach (var d in bindings)
                if (d.Address is int source && d.NameHex.Length > 0) names[(source,d.Epoch)] = d.NameHex;
        }
        if (!names.TryGetValue((key.Source,key.Epoch),out var name)) return null;
        var signal = FormattableString.Invariant($"{name}|{key.Pgn}|{key.Instance}|{key.Reference}|{key.Destination}|{m.Field.Key}");
        return signal.Length <= 240 ? signal : null;
    }

    internal bool Pinned(Measurement m) => sessionPins.Contains((m.Key,m.Field.Key)) ||
        Host.Watchlist.Count != 0 && Signal(m) is string id && Host.Watchlist.Contains(id);

    private int PinCount => sessionPins.Count + Host.Watchlist.Count;
    private void TogglePin()
    {
        if (Selected is not Measurement m) return;
        var id = Signal(m);
        if (Pinned(m))
        {
            sessionPins.Remove((m.Key,m.Field.Key));
            if (id != null) Host.Watchlist.Remove(id);
        }
        else if (PinCount >= 24)
        {
            Notice = "Watchlist full. Remove one of the 24 pins first.";
            Inspect();
            return;
        }
        else if (id != null) Host.Watchlist.Add(id);
        else sessionPins.Add((m.Key,m.Field.Key));
        RefreshPins();
    }

    private void ShowPins()
    {
        removePins.Items.Clear();
        foreach (var id in Host.Watchlist.Order(StringComparer.Ordinal))
        {
            var fields = id.Split('|');
            string label = fields.Length == 6 ? string.Join(" · ",fields.Reverse().Where(s => s.Length > 0)) : id;
            removePins.Items.Add("Remove " + label,null,(_,_) => { Host.Watchlist.Remove(id); RefreshPins(); });
        }
        foreach (var p in sessionPins)
            removePins.Items.Add($"Remove {p.Field} · {p.Key.Pgn} · #{p.Key.Source} · this session",null,
                (_,_) => { sessionPins.Remove(p); RefreshPins(); });
        if (removePins.Items.Count > 0)
            removePins.Show(Tools, new Point(Math.Max(0,Tools.Width-removePins.PreferredSize.Width),Tools.Height));
    }

    private void RefreshPins()
    {
        Notice = "";
        Render();
        Grid.Invalidate();
    }

    public override void Locate(StreamKey key)
    {
        watched.Checked = false;
        base.Locate(key);
    }

    internal override void NewSession()
    {
        sessionPins.Clear();
        base.NewSession();
    }

    internal override void Render()
    {
        gap = Data.Findings.Any(f => f.Code == "CaptureGap" && f.State == FindingState.Active);
        gapBoundary = Data.Events.FirstOrDefault(e => e.IsGap)?.Sequence;
        base.Render();
    }

    private string LabelFor(Measurement m) =>
        (Pinned(m) ? "★ " : "") + m.Field.Key + (m.Field.DisplayContext is string shortLabel
            ? $" · {shortLabel}" : FullContext(m));

    private static string FullContext(Measurement m) =>
        (m.Key.Instance is int n ? $" · {n}" : "") +
        (m.Key.Reference.Length > 0 ? $" · {m.Key.Reference}" : "");

    protected override IReadOnlyList<Measurement> Input => watched.Checked
        ? Data.Measurements.Where(Pinned).ToArray() : Data.Measurements;
    protected override bool Matches(Measurement row, StreamKey key) => row.Key == key;
    protected override string Keywords(Measurement m) =>
        $"{m.Field.Key} {m.Field.Meaning} {m.Key.Source} {m.Key.Pgn} {m.Key.Reference} {Host.Description(m.Key.Pgn)}";

    private string Validity(Measurement m)
    {
        if (m.Field.Validity != FieldValidity.Valid) return m.Field.Validity.ToString();
        if (m.Sequence <= gapBoundary || gap && !gapBoundary.HasValue) return "Gap";
        double timeout = Data.Streams.FirstOrDefault(s => s.Key == m.Key)?.MissingAfterMs ?? Data.InactiveAfterMs;
        return m.AgeMs >= timeout ? "Stale" : "Valid";
    }

    protected override void Inspect()
    {
        base.Inspect();
        plot.Enabled = Selected is { Field.IsText:false };
        pin.Enabled = Selected != null;
        pin.Text = Selected != null && Pinned(Selected) ? "Unpin" : "Pin";
        pin.AccessibleName = pin.Text + " selected signal";
        manage.Enabled = PinCount != 0;
        ShowAction(recorded,Host.Replay);
        recorded.Enabled = Selected != null && Host.Replay;
    }

    protected override string Summary => (watched.Checked ?
        $"{Rows.Count} matching · {PinCount} pinned" : $"{Rows.Count} value{(Rows.Count == 1 ? "" : "s")} · {PinCount} pinned") +
        (sessionPins.Count > 0 ? $" · {sessionPins.Count} session only" : "") +
        (watched.Checked && PinCount == 0 ? " · Clear Watchlist and pin a signal." :
         watched.Checked && Rows.Count == 0 ? " · Check search and NAME claims." : " · Trends show the last 8 display samples.");

    private DisplayUnit Unit(Measurement m) => DisplayUnit.For(m.Field.Unit,units.SelectedIndex == 0);
    private string Compact(Measurement m,double? number) => Unit(m).Compact(m.Field.Key,number);
    protected override string Details(Measurement m)
    {
        var f = m.Field;
        string ids = string.Join(", ", m.FrameSequences);
        int start = f.BitOffset / 8;
        int end = (f.BitOffset + f.BitLength - 1) / 8;
        var raw = string.Concat(m.RawHex.Where(Uri.IsHexDigit));
        string part = start >= 0 && end >= start && raw.Length >= (end + 1) * 2
            ? raw.Substring(start * 2,(end - start + 1) * 2) : "unavailable";
        string rawField = f.IsText ? "Text" : $"{(f.Signed ? "Signed" : "Unsigned")}    Raw 0x{f.Raw:X}";
        string reading = f.IsText ? f.Meaning ?? "—" :
            $"Last good {Unit(m).Precise(m.LastValidValue)}  ·  Age {ViewUi.Age(m.LastValidAgeMs)}  ·  Native {DisplayUnit.For(f.Unit,false).Precise(f.Value)}" +
            (f.Meaning is null ? "" : $"  ·  {f.Meaning}");
        return $"{m.Field.Key}{FullContext(m)}  ·  Source {m.Key.Source}  ·  PGN {m.Key.Pgn}  ·  {Validity(m)}  ·  Received {Host.Stamp(m.Utc)}\r\n" +
            $"{reading}\r\n" +
            $"Bits {f.BitOffset}–{f.BitOffset + f.BitLength - 1} from 0    {rawField}    Bytes {start+1}–{end+1}  {part}\r\n" +
            $"Frames {ids}    Message bytes {m.RawHex}";
    }

    internal override void Restyle()
    {
        base.Restyle();
        syncing = true;
        units.SelectedIndex = Host.Nautical ? 0 : 1;
        syncing = false;
    }
}
