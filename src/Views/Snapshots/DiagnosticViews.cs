using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

/// <summary>Call Apply on the UI timer with the latest snapshot. Hidden pages render on activation.</summary>
public sealed class DiagnosticViews : UserControl
{
    private readonly Dictionary<string,(DiagnosticPage Page, Button Button)> pages = new();
    private readonly FlowLayoutPanel strip;
    private readonly Button back, overflow;
    private readonly ContextMenuStrip otherViews=new();
    private readonly List<(string Source, Action RestoreSource, Action RestoreTarget, Control? Focus)> history = [];
    private readonly ValuePage values;
    private readonly PlotPage plots;
    private readonly RawPage raw;
    private readonly HealthPage health;
    private readonly Queue<Guid> retired = new();
    private string current = "";
    private long generation = -1;
    private Guid session;
    private IReadOnlyDictionary<string,string> labels = new Dictionary<string,string>();

    internal AnalysisSnapshot Data { get; private set; } = AnalysisSnapshot.Empty;
    internal ViewStyle Palette { get; private set; } = ViewStyle.For(false);
    internal bool Nautical { get; private set; } = true;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool PlotNautical { get; set; } = true;
    internal double? Seconds { get; private set; }
    internal DateTime Utc { get; private set; }
    internal bool Replay { get; private set; }
    internal string Status { get; private set; } = "";
    internal string LabelFor(string name) =>
        name.Length > 0 && labels.TryGetValue(name, out string? alias) ? alias : "";
    private readonly Dictionary<int,string> sessionNames = [];
    internal string Description(int pgn) => sessionNames.GetValueOrDefault(pgn) ?? PgnName?.Invoke(pgn) ?? "";

    internal bool UseUtc { get; private set; } = true;
    internal bool OverviewIdle => !Replay && Data.TotalFrames==0 && session==Guid.Empty;
    internal bool Frozen => raw.Frozen;
    internal string TimeLabel => UseUtc ? "UTC" : "Local";
    private DateTime DisplayTime(DateTime utc) => UseUtc ? utc : utc.ToLocalTime();
    internal string Clock(DateTime utc) => DisplayTime(utc).ToString("HH:mm:ss.fff");
    internal string Stamp(DateTime utc) => $"{DisplayTime(utc):yyyy-MM-dd HH:mm:ss.fff} {TimeLabel}";
    internal HashSet<string> Watchlist { get; } = new(StringComparer.Ordinal);
    internal event Action<string>? StartRequested;
    internal event Action<DateTime>? ExportIncident;
    internal event Action<Measurement>? IntervalRequested;
    internal event Action<long>? FrameRequested;
    internal void FindFrame(long sequence)
    {
        if (Replay) FrameRequested?.Invoke(sequence);
    }
    internal bool Watched(Measurement m) => values.Pinned(m);
    internal string Sparkline(Measurement m) => plots.Sparkline(m);
    internal void RequestStart(string command) => StartRequested?.Invoke(command);
    internal void SaveIncident(DateTime utc) => ExportIncident?.Invoke(utc);
    internal void InspectInterval(Measurement m)
    {
        if (Replay) IntervalRequested?.Invoke(m);
    }

    public event Action<DateTime>? JumpToTime;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Action<IReadOnlyList<Frame>>? ExportFrames { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<int,string>? PgnName { get; set; }
    [Browsable(false)] public string ActiveView => current;

    public DiagnosticViews()
    {
        Name = "diagnosticViews";
        Dock = DockStyle.Fill;
        Font = new Font("Segoe UI", 9.5f);
        AutoScaleMode = AutoScaleMode.Inherit;
        strip = ViewUi.Tools("diagnosticNavigation");
        Margin = Padding.Empty;
        strip.Padding = new Padding(8, 3, 5, 3);
        strip.WrapContents = false;
        back = ViewUi.Button("back","← Back",GoBack);
        back.Visible = false;
        back.AccessibleName = "Back to previous investigation (Alt+Left)";
        strip.Controls.Add(back);
        strip.TabIndex = 0;
        Controls.Add(strip);
        Add("Overview", new OverviewPage(this));
        Add("Health", health = new HealthPage(this));
        Add("Devices", new InventoryPage(this));
        Add("Sources", new SourcePage(this));
        Add("PGNs", new PgnPage(this));
        Add("Streams", new StreamPage(this));
        Add("Live data", values = new ValuePage(this));
        Add("Raw traffic", raw = new RawPage(this));
        Add("Graphs", plots = new PlotPage(this));
        overflow = ViewUi.Button("moreViews","Views ▾",ShowOtherViews);
        strip.Controls.Add(overflow);
        strip.ClientSizeChanged += (_,_) => FitNavigation();
        DpiChangedAfterParent += (_,_) => FitNavigation();
        SetPreferences(false,true);
        Navigate("overview");
    }

    private void Add(string title, DiagnosticPage page)
    {
        var b = ViewUi.Button("nav" + page.Name, title, () => Navigate(page.Name));
        b.FlatAppearance.BorderSize = 0;
        b.AccessibleDescription = $"Ctrl+{pages.Count + 1}";
        b.Margin = new Padding(0,0,4,0);
        strip.Controls.Add(b);
        pages.Add(page.Name,(page,b));
        page.Visible = false;
        page.TabIndex = 1;
        Controls.Add(page);
        page.BringToFront();
    }

    internal void SetTimeBasis(bool useUtc) => UseUtc = useUtc;

    private void ShowOtherViews()
    {
        otherViews.Items.Clear();
        int n = 0;
        foreach (var (id, tab) in pages)
        {
            n++;
            if (!tab.Button.Visible)
                otherViews.Items.Add(new ToolStripMenuItem(tab.Button.Text,null,(_,_) => {
                    Navigate(id);
                    tab.Button.Focus();
                }) { ShortcutKeyDisplayString="Ctrl+" + n });
        }
        otherViews.Show(overflow,new Point(0,overflow.Height));
    }

    private bool arranging;
    private void FitNavigation()
    {
        if (arranging || strip.ClientSize.Width<=0 || IsDisposed) return;
        arranging = true;
        strip.SuspendLayout();
        try
        {
            int Cost(Button b) => b.GetPreferredSize(Size.Empty).Width+b.Margin.Horizontal;
            int width = strip.ClientSize.Width - strip.Padding.Horizontal - this.Px(4);
            back.Visible = history.Count > 0;
            if (history.Count > 0) width -= Cost(back);
            var all = pages.Values.Select(p=>p.Button).ToArray();
            bool needsMenu=all.Sum(Cost)>width;
            overflow.Visible = needsMenu;
            if (needsMenu) width -= Cost(overflow);
            // Keep the selected page and live Health count reachable at every size.
            foreach (var (page, button) in pages.Values.OrderByDescending(x=>x.Page.Name==current || x.Page==health))
            {
                bool show = page.Name==current || page==health || width >= Cost(button);
                button.Visible = show;
                if(show) width -= Cost(button);
            }
        }
        finally { strip.ResumeLayout(true); arranging = false; }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) otherViews.Dispose();
        base.Dispose(disposing);
    }

    public void SetPreferences(bool dark, bool nautical, IReadOnlyDictionary<string,string>? labels = null)
    {
        Palette = ViewStyle.For(dark);
        Nautical = nautical;
        PlotNautical = nautical;
        this.labels = labels ?? new Dictionary<string,string>();
        BackColor = Palette.Background;
        strip.BackColor = Palette.Surface;
        Palette.StyleButton(overflow);
        Palette.StyleButton(back);
        foreach (var (page, button) in pages.Values)
        {
            page.Restyle();
            Palette.StyleButton(button, page.Name == current);
        }
        if (current.Length > 0) pages[current].Page.Render();
    }

    // A deliberate tab change starts a fresh route. Evidence jumps have a bounded
    // stack and undo the temporary view changes in both directions.
    public void Navigate(string id)
    {
        if (id!=current) history.Clear();
        ActivatePage(id);
    }

    private void Visit(string id)
    {
        var source = pages[current].Page;
        var target = pages[id].Page;
        Control? focus=source;
        while(focus is { ContainsFocus:true, Focused:false })
            focus=focus.Controls.Cast<Control>().FirstOrDefault(c=>c.ContainsFocus);
        if(focus==source) focus=null;
        if (history.Count==8) history.RemoveAt(0);
        history.Add((current,source.CaptureNavigationState(),
            source==target ? () => {} : target.CaptureNavigationState(),focus));
        ActivatePage(id);
    }

    internal void GoBack()
    {
        if (history.Count==0) return;
        var entry=history[^1];
        history.RemoveAt(history.Count-1);
        entry.RestoreTarget();
        ActivatePage(entry.Source);
        entry.RestoreSource();
        if (entry.Focus is { CanFocus:true } focus) focus.Focus();
        else pages[current].Button.Focus();
    }

    internal void ShowFinding(long id)
    {
        Visit("health");
        health.SelectFinding(id);
    }

    private void ActivatePage(string id)
    {
        if (!pages.TryGetValue(id, out var next))
            throw new ArgumentException("Unknown diagnostic view " + id, nameof(id));
        if (id != current)
        {
            SuspendLayout();
            if (pages.TryGetValue(current,out var prior))
            {
                prior.Page.Visible = false;
                Palette.StyleButton(prior.Button);
            }
            current = id;
            Palette.StyleButton(next.Button,true);
            next.Page.Visible = true;
            ResumeLayout();
        }
        FitNavigation();
        next.Page.Render();
    }

    // Store logical pixels, so profiles remain usable when transferred to another display.
    public Dictionary<string,int> ColumnWidths()
    {
        var widths = new Dictionary<string,int>();
        foreach (var (page,_) in pages.Values)
        foreach (var table in page.Controls.OfType<DataGridView>())
        foreach (DataGridViewColumn column in table.Columns)
            if (column.AutoSizeMode == DataGridViewAutoSizeColumnMode.None && (table.IsHandleCreated || column.Tag is int))
                widths[page.Name + "/" + column.Name] = (int)Math.Round(column.Width * 96d / table.DeviceDpi);
        return widths;
    }

    public void RestoreColumnWidths(IReadOnlyDictionary<string,int>? widths)
    {
        if (widths == null) return;
        foreach (var (page,_) in pages.Values)
        foreach (var table in page.Controls.OfType<DataGridView>())
        foreach (DataGridViewColumn column in table.Columns)
            if (column.AutoSizeMode == DataGridViewAutoSizeColumnMode.None &&
                widths.TryGetValue(page.Name + "/" + column.Name,out int px) && px is >=24 and <= 1200)
            {
                column.Tag = px;
                column.Width = Math.Max(column.MinimumWidth,table.Px(px));
            }
    }

    public Dictionary<string,bool> ColumnVisibility()
    {
        var result = new Dictionary<string,bool>();
        foreach (var (page,_) in pages.Values)
        foreach (var table in page.Controls.OfType<FastTable>())
        foreach (DataGridViewColumn column in table.Columns)
            result[page.Name + "/" + column.Name] = column.Visible;
        return result;
    }

    public void RestoreColumnVisibility(IReadOnlyDictionary<string,bool>? visibility)
    {
        foreach (var (page,_) in pages.Values)
        foreach (var table in page.Controls.OfType<FastTable>())
            table.SetVisibleColumns(column => visibility != null &&
                visibility.TryGetValue(page.Name + "/" + column.Name,out bool shown) ? shown : table.DefaultVisible(column));
    }

    internal bool TryNavigate(Keys keyData)
    {
        if (keyData==(Keys.Alt | Keys.Left) && history.Count>0) { GoBack(); return true; }
        int index = (int)(keyData & Keys.KeyCode) - (int)Keys.D1;
        if ((keyData & Keys.Modifiers) == Keys.Control && index >= 0 && index < pages.Count)
        {
            var tab = pages.ElementAt(index);
            Navigate(tab.Key);
            tab.Value.Button.Focus();
            return true;
        }
        return false;
    }

    protected override bool ProcessCmdKey(ref System.Windows.Forms.Message msg, Keys keyData) =>
        TryNavigate(keyData) || base.ProcessCmdKey(ref msg,keyData);

    public void Apply(AnalysisSnapshot data, Guid sessionId, long generation, DateTime utc,
        bool replay = false, string status = "", double? seconds = null)
    {
        if (InvokeRequired) throw new InvalidOperationException("Apply snapshots on the UI thread.");
        if (sessionId == session && generation < this.generation || retired.Contains(sessionId)) return;
        bool reset = sessionId != session || generation != this.generation || replay != Replay;
        if (sessionId != session && session != Guid.Empty)
        {
            retired.Enqueue(session);
            if (retired.Count > 64) retired.Dequeue();
        }
        session = sessionId;
        this.generation = generation;
        Data = data;
        sessionNames.Clear();
        foreach (var p in data.Pgns) sessionNames[p.Pgn]=p.Description;
        Utc = utc;
        Seconds = seconds;
        Replay = replay;
        Status = status;
        if (reset)
        {
            history.Clear();
            foreach (var pair in pages.Values) pair.Page.NewSession();
        }
        int count = data.Findings.Count(f=>f.State==FindingState.Active);
        string label = count==0 ? "Health" : $"Health ({count})";
        var tab = pages["health"].Button;
        if(reset || tab.Text != label)
        {
            tab.Text = tab.AccessibleName = label;
            FitNavigation();
        }
        plots.Observe();
        pages[current].Page.Render();
    }

    internal void Evidence(long? seq, int? source = null, int? pgn = null)
    {
        Visit("traffic");
        raw.Reveal(seq,source,pgn);
    }
    internal void Locate(string id, StreamKey key)
    {
        Visit(id);
        if (pages[id].Page is ILocateStream page) page.Locate(key);
    }
    internal event Action<DateTime,long>? JumpToFinding;
    internal void Jump(DateTime utc,long id)
    {
        if (Replay && JumpToFinding!=null) JumpToFinding(utc,id);
        else Jump(utc);
    }
    internal void Jump(DateTime utc) { if (Replay) JumpToTime?.Invoke(utc); }
    internal void Findings(int source, long epoch)
    {
        Visit("health");
        health.ShowSource(source,epoch);
    }
    internal void Plot(string id)
    {
        Visit("plots");
        plots.Choose(id);
        plots.Render();
    }
}

internal interface ILocateStream { void Locate(StreamKey key); }
