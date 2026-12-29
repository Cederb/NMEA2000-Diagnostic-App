using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed class FastTable : DataGridView
{
    private readonly Dictionary<DataGridViewColumn,(int Width, bool Visible)> defaults = new();
    internal bool DefaultVisible(DataGridViewColumn column) =>
        !defaults.TryGetValue(column, out var initial) || initial.Visible;
    internal void RememberDefaults(DataGridViewColumn column) =>
        defaults[column] = (column.Width, column.Visible);
    internal void EnsureMinimum(DataGridViewColumn column,int minimum) =>
        defaults[column] = (Math.Max(defaults[column].Width,minimum),DefaultVisible(column));

    internal void ResetColumns()
    {
        SetVisibleColumns(DefaultVisible);
        foreach (var (column,initial) in defaults)
        {
            column.Tag = null;
            if (column.AutoSizeMode != DataGridViewAutoSizeColumnMode.Fill)
                column.Width = Math.Max(column.MinimumWidth,initial.Width);
        }
    }
    private readonly ContextMenuStrip selector = new() { ShowCheckMargin = true, ShowImageMargin = false };

    internal FastTable()
    {
        DoubleBuffered = true;
        AccessibleDescription = "Right-click a column heading or press Shift+F10 to choose columns.";
    }

    internal int FocusColumn => CurrentCell is { Visible:true } cell
        ? cell.ColumnIndex : Columns.GetFirstColumn(DataGridViewElementStates.Visible)!.Index;

    // DisplayedRowCount may still reflect the previous layout while a grid is docking.
    internal bool CanReveal => IsHandleCreated && Visible && RowCount > 0 &&
        ClientSize.Width > (VerticalScrollBar.Visible ? VerticalScrollBar.Width : 0) &&
        ClientSize.Height >= ColumnHeadersHeight + RowTemplate.Height +
            (HorizontalScrollBar.Visible ? HorizontalScrollBar.Height : 0) && DisplayedRowCount(false) > 0;

    internal void SetVisibleColumns(Func<DataGridViewColumn,bool> show)
    {
        var columns = Columns.Cast<DataGridViewColumn>().ToArray();
        if (columns.Length == 0) return;
        var visible = columns.Where(show).ToHashSet();
        if (visible.Count == 0) visible.Add(columns[0]);
        int selected = CurrentCell?.RowIndex ?? -1;
        foreach (var column in visible) column.Visible = true;
        foreach (var column in columns)
            if (!visible.Contains(column)) column.Visible = false;
        if (selected >= 0 && selected < RowCount && CurrentCell?.RowIndex != selected)
            CurrentCell = this[FocusColumn, selected];
    }

    private void ChooseColumns(Point point)
    {
        if (selector.Items.Count == 0)
        {
            foreach (DataGridViewColumn column in Columns)
            {
                var item = new ToolStripMenuItem(column.HeaderText) { Tag = column };
                item.Click += (_,_) => SetVisibleColumns(c => c == column ? !c.Visible : c.Visible);
                selector.Items.Add(item);
            }
            selector.Items.Add(new ToolStripSeparator());
            selector.Items.Add("Show all columns", null, (_,_) => SetVisibleColumns(_ => true));
            selector.Items.Add("Reset widths and columns",null,(_,_) => ResetColumns());
        }
        bool multiple = Columns.GetColumnCount(DataGridViewElementStates.Visible) > 1;
        foreach (var item in selector.Items.OfType<ToolStripMenuItem>())
        {
            if (item.Tag is not DataGridViewColumn column) continue;
            item.Text = column.HeaderText;
            item.Checked = column.Visible;
            item.Enabled = multiple || !column.Visible;
        }
        selector.Show(this,point);
    }

    protected override void OnColumnHeaderMouseClick(DataGridViewCellMouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right) ChooseColumns(PointToClient(Cursor.Position));
        else base.OnColumnHeaderMouseClick(e);
    }

    protected override bool ProcessCmdKey(ref System.Windows.Forms.Message msg, Keys keyData)
    {
        if (keyData == (Keys.Shift | Keys.F10) || keyData == Keys.Apps)
        {
            ChooseColumns(new Point(8,ColumnHeadersHeight));
            return true;
        }
        return base.ProcessCmdKey(ref msg,keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) selector.Dispose();
        base.Dispose(disposing);
    }
}

// The grid requests visible cells only. Retain the selected record, never a row index.
internal abstract class RecordPage<T> : DiagnosticPage where T : class
{
    protected readonly FlowLayoutPanel Tools;
    protected readonly FastTable Grid;
    protected readonly TextBox Inspector;
    protected readonly Label Note;
    private readonly Panel status;
    private readonly Splitter divider = new()
    {
        Dock=DockStyle.Right, Visible=false, TabStop=false, AccessibleName="Resize details"
    };
    private readonly Button details;
    private readonly ContextMenuStrip more = new() { ShowImageMargin = false };
    private readonly Dictionary<Button,Action> commands = new();
    private readonly Dictionary<Button,bool> secondary = new();
    private Button? overflow;
    private bool arranging, actionsQueued;
    private bool? expanded;
    private readonly int detailsHeight;
    private readonly Func<T, object> identity;
    private readonly List<Func<T, string>> display = [];
    private readonly List<Func<T, IComparable?>> sortKeys = [];
    private int sorted = -1;
    private bool ascending, updating, restoring, layoutQueued;
    private sealed record Position(object? SelectedKey, object? TopKey, int Top, int Column, int Horizontal);
    private Position? pending;
    protected IReadOnlyList<T> Rows { get; private set; } = [];
    protected T? Selected
    {
        get
        {
            if (restoring) return null;
            int i = pending is null ? Grid.CurrentCell?.RowIndex ?? -1 :
                pending.SelectedKey is object key ? Find(key) : -1;
            return (uint)i < (uint)Rows.Count ? Rows[i] : null;
        }
    }
    protected string Notice = "";
    protected bool HoldEmptySelection;
    protected virtual bool FollowTop => false;

    protected RecordPage(DiagnosticViews owner, string id, Func<T,object> key, int detailsHeight = 78)
        : base(owner, id)
    {
        identity = key;
        this.detailsHeight = detailsHeight;
        Padding = new Padding(10,4,10,3);
        Tools = ViewUi.Tools(id + "Tools");
        Tools.Padding = new Padding(0,0,0,4);
        Tools.VisibleChanged += (_,_) => ScheduleActions();
        Tools.ClientSizeChanged += (_,_) => ScheduleActions();
        Grid = new FastTable
        {
            Name = id + "Table", AccessibleName = id + " records", Dock = DockStyle.Fill,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            RowHeadersVisible = false, ReadOnly = true, MultiSelect = false, VirtualMode = true,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            BorderStyle = BorderStyle.None, ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
            ColumnHeadersHeight = 34, EnableHeadersVisualStyles = false, TabIndex = 1,
            ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText
        };
        Grid.RowTemplate.Height = 30;
        Grid.DefaultCellStyle.Padding = new Padding(6,0,4,0);
        Grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(6,0,0,0);
        Grid.CellValueNeeded += (_, e) =>
        {
            if ((uint)e.RowIndex < (uint)Rows.Count && (uint)e.ColumnIndex < (uint)display.Count)
                e.Value = display[e.ColumnIndex](Rows[e.RowIndex]);
        };
        Grid.ColumnHeaderMouseClick += (_, e) =>
        {
            SetSort(e.ColumnIndex,e.ColumnIndex != sorted || !ascending);
            Render();
        };
        Grid.CurrentCellChanged += (_, _) =>
        {
            if (updating || restoring || pending != null) return;
            if (Selected != null)
            {
                if (HoldEmptySelection) Notice = "";
                HoldEmptySelection = false;
                SelectionChanged();
            }
            Inspect();
        };
        Grid.SizeChanged += (_,_) => RetryLayout();
        Grid.VisibleChanged += (_,_) => RetryLayout();
        Grid.HandleCreated += (_,_) => RetryLayout();
        Note = new Label
        {
            Name = id + "Summary", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
            Height = 30, AutoEllipsis = true, UseMnemonic = false
        };
        Inspector = new TextBox
        {
            Name = id + "Details", AccessibleName = id + " details", ReadOnly = true,
            Multiline = true, BorderStyle = BorderStyle.None, Dock = DockStyle.Bottom,
            Height = detailsHeight, ScrollBars = ScrollBars.Vertical, TabIndex = 3,
            Visible = detailsHeight > 0
        };
        status = new Panel { Dock = DockStyle.Bottom, Height = 34, TabIndex = 2 };
        details = ViewUi.Button(id + "ToggleDetails","Details",() =>
        {
            expanded = !Inspector.Visible;
            PerformLayout();
        });
        details.AutoSize = false;
        details.Dock = DockStyle.Right;
        details.Visible = detailsHeight > 0;
        details.Padding = Padding.Empty;
        status.Controls.AddRange([Note,details]);
        Tools.TabIndex = 0;
        divider.Name=id+"DetailsDivider";
        Controls.AddRange([Grid, divider, Inspector, status, Tools]);
    }

    protected void ShowDetails()
    {
        expanded = true;
        PerformLayout();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (Inspector != null && status != null && details != null && Visible && detailsHeight > 0)
        {
            // Respect the operator's override. Otherwise reserve room for full rows,
            // including the possible horizontal scrollbar.
            int height = ClientSize.Height - Padding.Vertical - status.Height;
            foreach (Control c in Controls)
                if (c.Dock == DockStyle.Top && c.Visible) height -= c.Height;
            int row = Grid.RowTemplate.Height;
            int spare = height - Grid.ColumnHeadersHeight - SystemInformation.HorizontalScrollBarHeight;
            int preferred = Math.Max(detailsHeight,Font.Height*3);
            int targetRows = Math.Clamp(Rows.Count,2,8);
            int available = spare - (expanded == true ? 1 : targetRows) * row;
            bool side = ClientSize.Width >= this.Px(1180) && spare >= row*4;
            bool show = expanded != false && (side || available >= Math.Min(preferred,Font.Height*2));
            if (side)
            {
                divider.MinSize=this.Px(250);
                divider.MinExtra=this.Px(680);
                divider.Width=this.Px(6);
                if (Inspector.Dock!=DockStyle.Right)
                {
                    Inspector.Dock=DockStyle.Right;
                    Inspector.Width=this.Px(340);
                }
                if (Inspector.Width>ClientSize.Width-divider.MinExtra)
                    Inspector.Width=ClientSize.Width-divider.MinExtra;
            }
            else
            {
                Inspector.Dock=DockStyle.Bottom;
                if (show) Inspector.Height = Math.Min(available,preferred);
            }
            Inspector.Visible = show;
            divider.Visible=show && side;
            // Delayed HWND creation can change the Z-order of newly shown docked controls.
            // Keep the splitter immediately inside the right-hand inspector.
            if (side && show)
            {
                Controls.SetChildIndex(Grid,0);
                Controls.SetChildIndex(divider,1);
                Controls.SetChildIndex(Inspector,2);
            }
            details.Text = show ? "Hide details" : "Details";
            details.AccessibleName = show ? "Hide row details" : "Show row details";
        }
        base.OnLayout(e);
    }

    protected void Column(string title, int width, Func<T,string> text,
        Func<T,IComparable?>? key = null, bool fill = false, bool hidden = false, bool numeric = false)
    {
        Grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = title, HeaderText = title, Width = width, MinimumWidth = fill ? width : 36,
            AutoSizeMode = fill ? DataGridViewAutoSizeColumnMode.Fill : DataGridViewAutoSizeColumnMode.None,
            SortMode = DataGridViewColumnSortMode.Programmatic
        });
        var column = Grid.Columns[Grid.Columns.Count-1];
        column.Visible = !hidden;
        if (numeric) column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        Grid.RememberDefaults(column);
        display.Add(text);
        sortKeys.Add(key ?? (x => text(x)));
    }

    protected Button Tool(string name, string title, Action click)
    {
        var b = ViewUi.Button(name,title,click);
        b.Padding = new Padding(3,0,3,0);
        b.Margin = new Padding(0,1,5,1);
        commands.Add(b,click);
        b.TextChanged += (_,_) => ScheduleActions();
        Tools.Controls.Add(b);
        return b;
    }

    protected void Secondary(params Button[] actions)
    {
        foreach (var b in actions) secondary[b] = true;
        overflow ??= Tool(Name + "Actions","More ▾",() =>
        {
            more.Items.Clear();
            foreach (var (action,available) in secondary)
            {
                if (!available) continue;
                var button = new ToolStripMenuItem(action.Text) { Enabled = action.Enabled };
                button.Click += (_,_) => commands[action]();
                more.Items.Add(button);
            }
            if (more.Items.Count != 0) more.Show(overflow!,new Point(0,overflow!.Height));
        });
        overflow.AccessibleName = "More actions";
        ArrangeActions();
    }

    protected void ShowAction(Button button,bool available)
    {
        if (!secondary.TryGetValue(button,out bool prior)) { button.Visible = available; return; }
        if (prior == available) return;
        secondary[button] = available;
        ArrangeActions();
    }

    // Measure after the controls have inherited their final font and DPI. Changing
    // visibility during a FlowLayoutPanel sizing pass can leave the next row clipped.
    private void ScheduleActions()
    {
        if (actionsQueued || overflow == null || !IsHandleCreated || !Visible || IsDisposed) return;
        actionsQueued = true;
        BeginInvoke((Action)(() =>
        {
            actionsQueued = false;
            if (IsDisposed || !Visible) return;
            ArrangeActions();
            PerformLayout();
        }));
    }

    private void ArrangeActions()
    {
        if (arranging || overflow == null || !Tools.Visible || !IsHandleCreated || IsDisposed) return;
        arranging = true;
        Tools.SuspendLayout();
        try
        {
            int total = 0;
            bool narrow = Tools.ClientSize.Width < 980;
            foreach (var b in commands.Keys)
            {
                b.Padding = narrow ? Padding.Empty : new Padding(3,0,3,0);
                b.Margin = new Padding(0,1,narrow ? 3 : 5,1);
            }
            foreach (Control c in Tools.Controls)
            {
                if (c == overflow) continue;
                if (c is Button b && secondary.TryGetValue(b,out bool allowed) ? !allowed : !c.Visible) continue;
                // TextBox.AutoSize only controls its height. An empty field's preferred
                // width would make an entire extra command appear to fit on this line.
                int width = c is TextBox or ComboBox || !c.AutoSize ? c.Width : c.GetPreferredSize(Size.Empty).Width;
                total += width + c.Margin.Horizontal;
            }
            bool compact = total > Tools.ClientSize.Width - Tools.Padding.Horizontal - 8;
            foreach (var (b,available) in secondary) b.Visible = !compact && available;
            overflow.Visible = compact && secondary.ContainsValue(true);
        }
        finally { Tools.ResumeLayout(true); arranging = false; }
    }

    private void SetSort(int index, bool direction)
    {
        if (sorted >= 0) Grid.Columns[sorted].HeaderCell.SortGlyphDirection = SortOrder.None;
        sorted = index;
        ascending = direction;
        if (sorted >= 0)
            Grid.Columns[sorted].HeaderCell.SortGlyphDirection = ascending ? SortOrder.Ascending : SortOrder.Descending;
    }

    private Position ReadPosition()
    {
        if (pending != null) return pending;
        int first = Grid.FirstDisplayedScrollingRowIndex;
        return new(Selected is T row ? identity(row) : null,
            (uint)first < (uint)Rows.Count ? identity(Rows[first]) : null, Math.Max(0, first),
            Grid.CurrentCell?.ColumnIndex ?? -1, Grid.HorizontalScrollingOffset);
    }

    // Never assign a scrolling index while WinForms is measuring an empty viewport.
    // Keep record identities so a delayed render cannot select a different row at that index.
    private void RetryLayout()
    {
        if (layoutQueued || pending == null || !IsHandleCreated || !Visible) return;
        layoutQueued = true;
        BeginInvoke((Action)(() =>
        {
            layoutQueued = false;
            if (IsDisposed || pending == null || !Grid.CanReveal) return;
            updating = true;
            try { ApplyPosition(); }
            finally { updating = false; }
            Inspect();
        }));
    }

    private void ApplyPosition()
    {
        if (pending is not { } target || !Grid.CanReveal) return;
        int index = target.SelectedKey is object key ? Find(key) : -1;
        if (index >= 0)
        {
            int col = target.Column >= 0 && Grid.Columns[target.Column].Visible ? target.Column : Grid.FocusColumn;
            if (Grid.CurrentCell?.RowIndex != index || Grid.CurrentCell.ColumnIndex != col)
                Grid.CurrentCell = Grid[col,index];
        }
        else if (Grid.CurrentCell != null) Grid.CurrentCell = null;
        int top = target.TopKey is object first ? Find(first) : -1;
        if (top < 0) top = Math.Clamp(target.Top,0,Rows.Count-1);
        if (Grid.FirstDisplayedScrollingRowIndex != top) Grid.FirstDisplayedScrollingRowIndex = top;
        if (Grid.HorizontalScrollingOffset != target.Horizontal) Grid.HorizontalScrollingOffset = target.Horizontal;
        pending = null;
    }

    protected void SetRows(IEnumerable<T> source)
    {
        if (restoring) return;
        if (sorted >= 0)
            source = ascending ? source.OrderBy(sortKeys[sorted]) : source.OrderByDescending(sortKeys[sorted]);
        var old = Rows;
        var position = ReadPosition();
        if (FollowTop && pending == null) position = position with { TopKey = null, Top = 0 };
        var next = source as IReadOnlyList<T> ?? source.ToArray();
        updating = true;
        try
        {
            Rows = next;
            if (Grid.RowCount != next.Count) Grid.RowCount = next.Count;
            if (position.SelectedKey is object key && Find(key) < 0)
            {
                if (pending != null)
                {
                    Notice = "The selected record is no longer available.";
                    HoldEmptySelection = true;
                }
                LostSelection(key);
                position = position with { SelectedKey = null };
            }
            if (!HoldEmptySelection && position.SelectedKey == null && next.Count > 0)
                position = position with { SelectedKey = identity(next[0]) };
            pending = next.Count == 0 ? null : position;
            ApplyPosition();
            if (Grid.CanReveal)
            {
                int start = Math.Max(Grid.FirstDisplayedScrollingRowIndex, 0);
                int end = Math.Min(start + Grid.DisplayedRowCount(true) + 1, next.Count);
                for (int i = start; i < end; i++)
                    if (i >= old.Count || !Equals(old[i],next[i])) Grid.InvalidateRow(i);
            }
        }
        finally { updating = false; }
        if (Math.Min(old.Count,8) != Math.Min(next.Count,8)) PerformLayout();
        Inspect();
    }

    private int Find(object key)
    {
        for (int i = 0; i < Rows.Count; ++i) if (identity(Rows[i]).Equals(key)) return i;
        return -1;
    }

    protected bool SelectWhere(Func<T,bool> match, bool reveal = false)
    {
        for (int i = 0; i < Rows.Count; ++i)
        {
            if (!match(Rows[i])) continue;
            int first = reveal ? Math.Max(0,i-2) : i;
            pending = new(identity(Rows[i]),identity(Rows[first]),first,Grid.FocusColumn,0);
            HoldEmptySelection = false;
            updating = true;
            try { ApplyPosition(); }
            finally { updating = false; }
            SelectionChanged();
            Inspect();
            return true;
        }
        return false;
    }

    protected virtual void SelectionChanged() {}
    protected virtual void LostSelection(object key) {}
    protected void ClearTarget()
    {
        HoldEmptySelection = true;
        pending = null;
        Grid.CurrentCell = null;
        Grid.ClearSelection();
        Inspect();
    }

    protected abstract string Details(T row);
    protected virtual string Summary => $"{Rows.Count:N0} rows";
    protected virtual void Inspect()
    {
        Note.Text = Notice.Length > 0 ? Notice : Summary;
        string next = Selected is { } item ? Details(item) : Rows.Count == 0 ? "No matching records." : "Select a row to inspect.";
        if (next != Inspector.Text) Inspector.Text = next;
    }

    protected virtual Action CaptureFilters()
    {
        var actions = new List<Action>();
        foreach (var row in Controls.OfType<FlowLayoutPanel>())
        foreach (Control child in row.Controls)
        {
            if (child is TextBox entry)
            {
                string text = entry.Text;
                actions.Add(() => entry.Text = text);
            }
            else if (child is CheckBox option)
            {
                bool enabled = option.Checked;
                actions.Add(() => option.Checked = enabled);
            }
            else if (child is ComboBox choice)
            {
                int index = choice.SelectedIndex;
                actions.Add(() => choice.SelectedIndex = index);
            }
        }
        return () => actions.ForEach(apply => apply());
    }

    internal override Action CaptureNavigationState()
    {
        var position = ReadPosition();
        var filters = CaptureFilters();
        var state = (sorted,ascending,HoldEmptySelection,Notice,expanded);
        return () =>
        {
            restoring = true;
            try
            {
                filters();
                SetSort(state.sorted,state.ascending);
                HoldEmptySelection = state.HoldEmptySelection;
                Notice = state.Notice;
                expanded = state.expanded;
                pending = position;
            }
            finally { restoring = false; }
            PerformLayout();
            Render();
        };
    }

    internal override void NewSession()
    {
        pending = null;
        Rows = [];
        Notice = "";
        HoldEmptySelection = false;
        SetRows(Array.Empty<T>());
    }

    internal override void Restyle()
    {
        base.Restyle();
        Grid.BackgroundColor = Style.Surface;
        Grid.GridColor = Style.Line;
        Grid.DefaultCellStyle.BackColor = Style.Surface;
        Grid.DefaultCellStyle.ForeColor = Style.Ink;
        Grid.DefaultCellStyle.SelectionBackColor = Style.Tint;
        Grid.DefaultCellStyle.SelectionForeColor = Style.Ink;
        Grid.ColumnHeadersDefaultCellStyle.BackColor = Style.Line;
        Grid.ColumnHeadersDefaultCellStyle.ForeColor = Style.Ink;
        Grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Style.Line;
        Grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = Style.Ink;
        Grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
        Note.ForeColor = Style.Muted;
        status.BackColor = Style.Background;
        divider.BackColor = Style.Line;
        Style.StyleButton(details);
        Inspector.BackColor = Style.Background;
        Inspector.ForeColor = Style.Ink;
        ViewUi.StyleTools(Tools, Style);
        Grid.Invalidate();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Grid.RowTemplate.Height = Math.Max(26,Grid.Font.Height+5);
        Grid.ColumnHeadersHeight = Math.Max(29,Grid.Font.Height+8);
        status.Height = Math.Max(34,Font.Height+12);
        details.Width = TextRenderer.MeasureText("Hide details",Font).Width + 18;
        Inspector.Height = Math.Max(detailsHeight,Font.Height*3);
        foreach (DataGridViewColumn column in Grid.Columns)
        {
            string sample = column.Name switch
            {
                "Local time" or "Last seen" => "00:00:00.000",
                "PGN" => "127250",
                "NAME" or "Claimed NAME" => "0xAAAAAAAAAAAAAAAA",
                "CAN ID" => "0xAAAAAAAA",
                "Payload (hex)" => "AA AA AA AA AA AA AA AA",
                "Level" => "Warning",
                "State" => "Indeterminate",
                "Validity" => "Unavailable",
                "Dst" => "Global",
                _ => column.HeaderText
            };
            int minimum = TextRenderer.MeasureText(sample,column.DefaultCellStyle.Font ?? Grid.Font).Width + 20;
            if (column.AutoSizeMode == DataGridViewAutoSizeColumnMode.Fill)
                column.MinimumWidth = Math.Max(column.MinimumWidth, minimum);
            Grid.EnsureMinimum(column,minimum);
            if (column.Tag is int saved) column.Width = Math.Max(column.MinimumWidth,Grid.Px(saved));
            else if (column.Width < minimum) column.Width = minimum;
        }
        ArrangeActions();
        ScheduleActions();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) more.Dispose();
        base.Dispose(disposing);
    }
}
