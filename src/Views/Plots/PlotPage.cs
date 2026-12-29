using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed class PlotPage : DiagnosticPage
{
    internal sealed class Trace(string id, string label, string unit, string quantity = "")
    {
        internal readonly string Id = id, Label = label, Unit = unit;
        internal readonly string Quantity = quantity;
        internal bool CanCompare(Trace peer) => Id != peer.Id && Quantity.Length != 0 &&
            Quantity == peer.Quantity && Unit == peer.Unit;
        internal readonly SampleHistory Samples = new(4096);
        internal bool Seen;
        private long sequence = -1;
        private double? previousArrival;
        private bool broken;
        public override string ToString() => Label;

        internal void Break(double now)
        {
            if (!broken) Samples.Append(new(now,double.NaN,true));
            broken = true;
        }

        internal void Track(double now, double value, bool gap, double timeoutMs,
            long? nextSequence, double ageMs)
        {
            Seen = true;
            bool repeated = sequence == nextSequence;
            if (nextSequence.HasValue) sequence = nextSequence.Value;
            // A capture gap can leave an earlier measurement in the snapshot.
            // Never timestamp that retained value as a fresh observation.
            if (!double.IsFinite(value) || ageMs >= timeoutMs || gap && repeated)
            {
                Break(now);
                return;
            }
            if (repeated || !nextSequence.HasValue && !gap && Samples.Count > 0 &&
                Samples[Samples.Count-1].Time == now) return;
            double arrival = now - ageMs/1000d;
            bool late = previousArrival is double last && (arrival-last)*1000 >= timeoutMs;
            Samples.Append(new(now,value,broken || gap || late));
            previousArrival = arrival;
            broken = false;
        }
    }

    private const int MaxTraces = 128;
    private readonly Dictionary<string,Trace> traces = new();
    private readonly FlowLayoutPanel tools = ViewUi.Tools("plotTools");
    private readonly ComboBox primary = ViewUi.Choice("Plot field",205,"Frame rate");
    private readonly ComboBox comparison = ViewUi.Choice("Compare field",210,"No comparison");
    private readonly ComboBox window = ViewUi.Choice("Time span",94,"30 s","2 min","10 min","All");
    private readonly Button recorded;
    private readonly Label caption = new() { Dock = DockStyle.Bottom, Height = 30, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
    private double origin;
    private readonly Dictionary<long,double> markers = new();
    private double now, offset;
    private Rectangle chart;
    private Point cursor = new(-1,-1);
    private string? requested;
    private bool syncing;
    private int replacements;
    private int listed;
    private long? lastGap;

    internal static string SourceId(SourceSnapshot s) => $"active-{s.Source}-{s.Epoch}";
    internal static string StreamId(StreamKey key) => $"frequency-{key}";
    internal static string FieldId(Measurement m) => $"{m.Key}-{m.Field.Key}";
    internal PlotPage(DiagnosticViews host) : base(host,"plots")
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        primary.DropDownWidth = comparison.DropDownWidth = this.Px(370);
        recorded = ViewUi.Button("plotInterval","Recorded detail…",() =>
        {
            if (CurrentMeasurement() is Measurement m) Host.InspectInterval(m);
        });
        recorded.AccessibleDescription = "Inspect the original messages around the replay cursor, independently of display samples.";
        tools.Controls.AddRange([primary,comparison,window,
            recorded,
            ViewUi.Button("left","Earlier",() => Shift(1)), ViewUi.Button("right","Later",() => Shift(-1)),
            ViewUi.Button("toLatest","Latest",() => { offset=0; Invalidate(); })]);
        Controls.AddRange([tools,caption]);
        primary.SelectedIndexChanged += (_,_) => { if (!syncing) SyncChoices(); };
        comparison.SelectedIndexChanged += (_,_) => { if (!syncing) Invalidate(); };
        window.SelectedIndexChanged += (_,_) => { offset=0; Invalidate(); };
        MouseMove += (_,e) => { cursor = e.Location; Invalidate(); };
        MouseLeave += (_,_) => { cursor = new(-1,-1); Invalidate(); };
    }

    internal string Sparkline(Measurement m) =>
        traces.TryGetValue(FieldId(m),out var trace) ? trace.Samples.Sparkline() : "—";

    private Measurement? CurrentMeasurement() => primary.SelectedItem is Trace trace ?
        Data.Measurements.FirstOrDefault(m => FieldId(m) == trace.Id) : null;

    private void UpdateRecorded()
    {
        recorded.Visible = Host.Replay;
        recorded.Enabled = Host.Replay && CurrentMeasurement() != null;
    }

    internal override Action CaptureNavigationState()
    {
        var first = (primary.SelectedItem as Trace)?.Id;
        var other = (comparison.SelectedItem as Trace)?.Id;
        int span = window.SelectedIndex;
        double pan = offset;
        return () =>
        {
            window.SelectedIndex = span;
            offset = pan;
            requested = first;
            SyncChoices();
            comparison.SelectedIndex = other != null && traces.TryGetValue(other,out var peer)
                ? Math.Max(0,comparison.Items.IndexOf(peer)) : 0;
        };
    }

    private static string Context(StreamKey key) =>
        (key.Instance is int n ? $" · Instance {n}" : "") +
        (key.Reference.Length > 0 ? $" · {key.Reference}" : "") +
        (key.Destination is int d ? $" → {d}" : "");

    // Same physical unit alone is insufficient. A second sender or instrument
    // instance can be compared only within one quantity and reference.
    private static string Quantity(StreamKey key, string field) =>
        key.Reference is "Error" or "Unavailable" || key.Reference.StartsWith("Wind ",StringComparison.Ordinal)
            ? "" : $"{key.Pgn}|{field}|{key.Reference}|{key.Destination}";

    private double Span => window.SelectedIndex switch { 0 => 30, 1 => 120, 2 => 600, _ => Math.Max(1,now) };
    private void Shift(int direction)
    {
        offset = Math.Clamp(offset+direction*Span/2,0,Math.Max(0,now-Span));
        Invalidate();
    }

    // Sample the immutable display snapshots. The graph deliberately describes
    // presentation history and does not claim capture-rate retention.
    internal void Observe()
    {
        double clock = Host.Seconds ?? (Host.Utc-DateTime.UnixEpoch).TotalSeconds;
        if (traces.Count == 0) origin = Host.Replay && Host.Seconds.HasValue ? 0 : clock;
        now = Math.Max(now,clock-origin);
        // Map each new UTC finding once. A later PC clock correction must not shift history.
        var ids = Data.Findings.Take(100).Select(f => f.Id).ToHashSet();
        foreach (long id in markers.Keys) if (!ids.Contains(id)) markers.Remove(id);
        foreach (var f in Data.Findings.Take(100))
            markers.TryAdd(f.Id, Math.Clamp(now + (f.FirstUtc-Host.Utc).TotalSeconds,0,now));
        var latestGap = Data.Events.FirstOrDefault(x => x.IsGap);
        bool gap = latestGap != null && latestGap.Ticks != lastGap;
        if (latestGap != null) lastGap = latestGap.Ticks;
        var watched = Data.Measurements.Count + traces.Count >= MaxTraces
            ? Data.Measurements.Where(Host.Watched).Select(FieldId).ToHashSet() : null;
        foreach (var t in traces.Values) t.Seen = false;
        void Add(string id,string name,string unit,double value,Measurement? sample = null,double? timeout = null,
            string quantity = "")
        {
            if (!traces.TryGetValue(id,out var t))
            {
                if (traces.Count >= MaxTraces)
                {
                    if (id != requested && watched?.Contains(id) != true) return;
                    // Keep the bus metrics and both visible series. Prefer replacing
                    // inactive traces so a requested plot can always be displayed.
                    var obsolete = traces.Values
                        .Where(x => x.Id != "fps" && x.Id != "bus" && x.Id != requested &&
                            watched?.Contains(x.Id) != true && x != primary.SelectedItem && x != comparison.SelectedItem)
                        .MinBy(x => x.Samples.Count == 0 ? -1 : x.Samples[x.Samples.Count-1].Time)!;
                    traces.Remove(obsolete.Id);
                    replacements++;
                    listed = -1;
                }
                traces[id] = t = new(id,name,unit,quantity);
            }
            t.Track(now,value,gap,timeout ?? Data.InactiveAfterMs,sample?.Sequence,sample?.AgeMs ?? 0);
        }
        Add("fps","Frame rate","frames/s", Data.FramesPerSecond);
        Add("bus","Estimated bus load","%",Data.BusLoadPercent);
        var deadlines = Data.Streams.ToDictionary(s => s.Key,s => s.MissingAfterMs);
        foreach (var m in Data.Measurements)
        {
            if (m.Field.IsText) continue;
            string label = $"#{m.Key.Source}  {m.Field.Key}{Context(m.Key)} · {m.Key.Pgn}";
            bool preGap = latestGap?.Sequence is long boundary && m.Sequence <= boundary;
            Add(FieldId(m),label,m.Field.Unit,!preGap && m.Field.Validity == FieldValidity.Valid ? m.Field.Value ?? double.NaN : double.NaN,
                m,deadlines.GetValueOrDefault(m.Key),Quantity(m.Key,m.Field.Key));
        }
        foreach (var s in Data.Sources) Add(SourceId(s),$"#{s.Source}  Availability","active",s.Active ? 1 : 0,
            quantity:"availability");
        foreach (var s in Data.Streams)
            Add(StreamId(s.Key),$"#{s.Key.Source}  {s.Key.Pgn}{Context(s.Key)}","Hz",s.Hertz,
                quantity:Quantity(s.Key,"rate"));
        foreach (var t in traces.Values) if (!t.Seen) t.Break(now);
    }

    internal void Choose(string id)
    {
        requested = id;
        if (!traces.ContainsKey(id)) Observe();
        offset = 0;
    }

    private void SyncChoices()
    {
        syncing = true;
        string? active = requested ?? (primary.SelectedItem as Trace)?.Id;
        string? compare = (comparison.SelectedItem as Trace)?.Id;
        requested = null;
        if (listed != traces.Count)
        {
            primary.Items.Clear();
            primary.Items.AddRange(traces.Values.Cast<object>().ToArray());
            listed = traces.Count;
        }
        if (active != null && traces.TryGetValue(active, out var item)) primary.SelectedItem = item;
        else if (active != null)
        {
            primary.SelectedIndex = -1;
            caption.Text = "The selected stream is unavailable in this snapshot.";
        }
        else if (primary.Items.Count > 0) primary.SelectedIndex = 0;
        comparison.Items.Clear();
        comparison.Items.Add("No comparison");
        if (primary.SelectedItem is Trace selected)
            foreach (var trace in traces.Values)
                if (selected.CanCompare(trace)) comparison.Items.Add(trace);
        comparison.SelectedIndex = 0;
        if (compare != null && traces.TryGetValue(compare,out var other) && comparison.Items.Contains(other)) comparison.SelectedItem = other;
        syncing = false;
        UpdateRecorded();
        Invalidate();
    }

    internal override void NewSession()
    {
        traces.Clear();
        markers.Clear();
        replacements = 0;
        syncing = true;
        primary.Items.Clear();
        comparison.Items.Clear();
        syncing = false;
        listed = 0;
        lastGap = null;
        offset = now = 0;
        requested = null;
        caption.Text = "";
    }

    internal override void Render()
    {
        if (requested != null || listed != traces.Count) SyncChoices();
        else UpdateRecorded();
        Invalidate();
    }

    internal override void Restyle()
    {
        base.Restyle();
        ViewUi.StyleTools(tools,Style);
        caption.ForeColor = Style.Muted;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        int P(int n) => this.Px(n);
        chart = Rectangle.FromLTRB(P(108),tools.Bottom+P(48),Width-P(50),caption.Top-P(43));
        if (chart.Width < 60 || chart.Height < 40 || primary.SelectedItem is not Trace a) return;
        var b = comparison.SelectedItem as Trace;
        double end = Math.Max(Span,now-offset), start = Math.Max(0,end-Span);
        var unit = DisplayUnit.For(a.Unit,Host.PlotNautical);
        var first = a.Samples.Reduce(start,end,chart.Width);
        var second = b?.Samples.Reduce(start,end,chart.Width) ?? [];
        var numbers = first.Concat(second).Select(p => unit.Transform(p.Value)).ToArray();
        var low = numbers.Length == 0 ? 0 : numbers.Min();
        var high = numbers.Length == 0 ? 1 : numbers.Max();
        if (a.Unit == "active") (low,high) = (0,1);
        else if (low == high) { high += 1; low -= 1; }
        double range = high-low;
        int X(double time) => chart.Left + (int)((time-start)/(end-start)*chart.Width);
        int Y(double value) => chart.Bottom - (int)((unit.Transform(value)-low)/range*chart.Height);
        var g = e.Graphics;
        using var fill = new SolidBrush(Style.Surface);
        using var line = new Pen(Style.Line);
        g.FillRectangle(fill,chart);
        void LabelAt(int x,int y,int width,string label,Color c) => TextRenderer.DrawText(g,label,Font,
            new Rectangle(x,y,width,P(23)), c, TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        for (int i = 0; i <= 4; ++i)
        {
            int y = chart.Bottom-i*chart.Height/4;
            int x = chart.Left+i*chart.Width/4;
            g.DrawLine(line,chart.Left,y,chart.Right,y);
            g.DrawLine(line,x,chart.Top,x,chart.Bottom);
            LabelAt(P(16),y-P(11),P(90),(low+range*i/4).ToString("G6"),Style.Muted);
            var stamp = TimeSpan.FromSeconds(start+(end-start)*i/4);
            LabelAt(x-P(34),chart.Bottom+P(3),P(86),
                $"{(int)stamp.TotalHours:00}:{stamp.Minutes:00}:{stamp.Seconds:00}",Style.Muted);
        }
        using var marker = new Pen(Style.Warn) { DashStyle = DashStyle.Dot };
        foreach (var t in markers.Values)
            if (t >= start && t <= end) g.DrawLine(marker,X(t),chart.Top,X(t),chart.Bottom);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        void Series(IReadOnlyList<Sample> samples,Color color)
        {
            using var pen = new Pen(color, P(2));
            Point? previous = null;
            foreach (var sample in samples)
            {
                var next = new Point(X(sample.Time),Y(sample.Value));
                if (previous is Point prev && !sample.Gap) g.DrawLine(pen,prev,next);
                else g.DrawEllipse(pen,next.X-1,next.Y-1,2,2);
                previous = next;
            }
        }
        Series(first,Style.Accent);
        Series(second,Style.Warn);
        bool read = chart.Contains(cursor);
        if (read) g.DrawLine(marker,cursor.X,chart.Top,cursor.X,chart.Bottom);
        double time = read ? start+(cursor.X-chart.Left)/(double)chart.Width*(end-start) : now;
        string Legend(Trace tr)
        {
            var p = read ? tr.Samples.Nearest(time) : offset > 0 ? tr.Samples.Nearest(end) :
                tr.Samples.Count > 0 ? tr.Samples[tr.Samples.Count-1] : (Sample?)null;
            return $"{(p.HasValue && double.IsFinite(p.Value.Value) ? unit.Format(p.Value.Value) : "—")}    {tr.Label}";
        }
        LabelAt(chart.Left,chart.Top-P(34),b == null ? chart.Width : chart.Width/2,Legend(a),Style.Accent);
        if (b != null) LabelAt(chart.Left+chart.Width/2,chart.Top-P(34),chart.Width/2,Legend(b),Style.Warn);
        caption.Text = $"Display snapshots   ·   Elapsed time   ·   {unit.Symbol}   ·   {a.Samples.Count:N0} / 4,096 samples   ·   {a.Samples.Evicted:N0} evicted" +
            (traces.Count >= MaxTraces ? $"   ·   128 series limit, {replacements} replaced" : "") +
            "   ·   Dotted marks indicate findings";
    }
}
