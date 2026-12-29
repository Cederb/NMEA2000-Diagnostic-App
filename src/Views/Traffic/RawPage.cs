using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed record FrameFilter(int? Pgn = null, int? Source = null, string Destination = "",
    uint? Id = null, byte[]? Pattern = null, bool? Extended = null, bool? Remote = null, bool Exclude = false)
{
    internal static FrameFilter Parse(string pgn, string source, string destination, string id, string bytes,
        int type, int format, bool exclude)
    {
        static int? Number(string value, string name, int maximum)
        {
            if (value.Length == 0) return null;
            if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) &&
                n >= 0 && n <= maximum) return n;
            throw new FormatException($"Enter {name} between 0 and {maximum}.");
        }
        var dst = destination.Trim().ToLowerInvariant();
        if (dst != "global") dst = Number(dst,"destination or global",255)?.ToString() ?? "";
        id = id.Trim();
        if (id.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            id = id[2..];
            if (id.Length == 0) throw new FormatException("Enter hex digits after 0x.");
        }
        uint? canId = null;
        if (id.Length > 0)
        {
            if (!uint.TryParse(id, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var n) || n > 0x1FFFFFFF)
                throw new FormatException("Enter a hexadecimal CAN ID up to 1FFFFFFF.");
            canId = n;
        }
        var hex = bytes.Replace(" ","").Replace("-","");
        byte[] pattern;
        try { pattern = Convert.FromHexString(hex); }
        catch (FormatException) { throw new FormatException("Enter a byte pattern using hex pairs, e.g. AA 55."); }
        if (pattern.Length > 8) throw new FormatException("The payload pattern cannot exceed eight bytes.");
        return new(Number(pgn.Trim(),"PGN",262143),Number(source.Trim(),"source",255),dst,canId,pattern,
            type == 0 ? null : type == 1, format == 0 ? null : format == 2,exclude);
    }

    internal bool Accepts(Frame f) => Exclude !=
        ((Pgn == null || f.Header?.Pgn == Pgn) && (Source == null || f.Header?.Source == Source) &&
        (Destination == "" || string.Equals(ViewUi.Destination(f.Header),Destination,StringComparison.OrdinalIgnoreCase)) &&
        (Id == null || Id == f.CanId) && (Extended == null || Extended == f.Extended) &&
        (Remote == null || Remote == f.Remote) && (Pattern == null || f.Data.AsSpan().IndexOf(Pattern) >= 0));

    internal string Describe()
    {
        var terms = new List<string>();
        if (Source.HasValue) terms.Add($"Source {Source}");
        if (Pgn.HasValue) terms.Add($"PGN {Pgn}");
        if (Destination != "") terms.Add($"To {Destination}");
        if (Id is uint id) terms.Add($"ID 0x{id:X8}");
        if (Pattern is { Length: >0 }) terms.Add("Bytes " + Convert.ToHexString(Pattern));
        if (Extended.HasValue) terms.Add(Extended.Value ? "Extended" : "Standard");
        if (Remote.HasValue) terms.Add(Remote.Value ? "Remote" : "Data");
        return (Exclude ? "Exclude " : "") + (terms.Count == 0 ? "All frames" : string.Join(" · ",terms));
    }
}

internal sealed record FrameRow(Frame Frame, string Payload, string Changes)
{
    // Compare before filtering so an excluded frame can still be the prior observation.
    internal static FrameRow[] Project(IReadOnlyList<Frame> descending)
    {
        var result = new FrameRow[descending.Count];
        var prior = new Dictionary<(uint,bool,bool),Frame>();
        for (int i = descending.Count - 1; i >= 0; i--)
        {
            var f = descending[i];
            var stream = (f.CanId, f.Extended, f.Remote);
            string diff = "—";
            if (prior.TryGetValue(stream,out var old))
            {
                List<int>? changed = null;
                for (int j = 0; j < Math.Max(f.Data.Length,old.Data.Length); ++j)
                    if (j >= old.Data.Length || j >= f.Data.Length || old.Data[j] != f.Data[j])
                        (changed ??= []).Add(j+1);
                diff = changed == null ? "" : string.Join(", ",changed);
            }
            result[i] = new(f,BitConverter.ToString(f.Data.AsSpan().ToArray()).Replace('-',' '),diff);
            prior[stream] = f;
        }
        return result;
    }
}

internal sealed class RawPage : RecordPage<FrameRow>
{
    private readonly TextBox pgn = ViewUi.Entry("pgn","Any",82);
    private readonly TextBox source = ViewUi.Entry("source","Any",58);
    private readonly TextBox dest = ViewUi.Entry("destination","Global",76);
    private readonly TextBox id = ViewUi.Entry("canId","Hex",116);
    private readonly TextBox data = ViewUi.Entry("pattern","AA 55",126);
    private readonly ComboBox type = ViewUi.Choice("Frame type",113,"All IDs","Extended","Standard");
    private readonly ComboBox format = ViewUi.Choice("Frame format",103,"Any type","Data","Remote");
    private readonly CheckBox exclude = new() { Name="exclude", Text="Exclude", AutoSize=true, Margin=new Padding(1,6,8,2) };
    private readonly CheckBox follow = new() { Name="follow", Text="Follow", AutoSize=true, Checked=true, Margin=new Padding(1,6,8,2) };
    private readonly Button freeze, pin, copy, export, advanced, find;
    private readonly FlowLayoutPanel extra = ViewUi.Tools("advancedFilters");
    private readonly Font mono = new("Consolas",9.5f);
    private FrameFilter filter = new();
    private FrameRow[] cache = [];
    private FrameRow? pinned;
    private bool suspended, expandedFilters;
    private string evidence = "";
    internal bool Frozen => suspended;
    private long? expired;
    internal RawPage(DiagnosticViews host) : base(host,"traffic",r => r.Frame.Sequence,52)
    {
        pgn.AccessibleName = "PGN";
        source.AccessibleName = "Source address";
        dest.AccessibleName = "Destination address or global";
        id.AccessibleName = "CAN ID in hexadecimal";
        data.AccessibleName = "Bytes in hexadecimal";
        Tools.Controls.AddRange([ViewUi.Caption("PGN"),pgn,ViewUi.Caption("Source"),source]);
        advanced = Tool("advancedFilter","Filters ▾",() => ExpandFilters(!expandedFilters));
        extra.Controls.AddRange([ViewUi.Caption("To"),dest,ViewUi.Caption("CAN ID"),id,
            ViewUi.Caption("Bytes"),data,type,format,exclude]);
        extra.Visible = false;
        Controls.Add(extra);
        Controls.SetChildIndex(extra,Controls.GetChildIndex(Tools));
        Tool("applyFilter","Apply",ApplyFilter);
        Tool("resetFilter","Reset",() => Reveal(null,null,null));
        Tools.Controls.Add(follow);
        freeze = Tool("freeze","Freeze",TogglePause);
        pin = Tool("pin","Pin",() =>
        {
            pinned = pinned == null ? Selected : null;
            UpdateCommands();
            Render();
        });
        copy = Tool("copy","Copy frame",() =>
        {
            if (Selected == null) return;
            try { Clipboard.SetText(Details(Selected)); Notice = "Frame details copied."; }
            catch (Exception ex) { Notice = ex.Message; }
            Inspect();
        });
        export = Tool("exportVisible","Export visible CSV",() => Host.ExportFrames?.Invoke(
            Rows.Select(x => x.Frame).OrderBy(f => f.Sequence).ToArray()));
        find = Tool("findFrame","Find in CSV…",() =>
        {
            if (expired is long seq && Host.Replay) Host.FindFrame(seq);
        });
        Secondary(find,copy,export);
        ShowAction(find,false);
        UpdateCommands();
        foreach (var box in new[] {pgn,source,dest,id,data})
            box.KeyDown += (_,e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ApplyFilter(); } };
        Column("Frame",82,r => r.Frame.Sequence.ToString(),r => r.Frame.Sequence,numeric:true);
        Column("Local time",132,r => Host.Clock(r.Frame.Utc),r => r.Frame.Utc);
        Column("CAN ID",126,r => $"0x{r.Frame.CanId:X8}",r => r.Frame.CanId);
        Column("Type",80,r => (r.Frame.Extended ? "Ext" : "Std") + (r.Frame.Remote ? " RTR" : ""),hidden:true);
        Column("PGN",92,r => r.Frame.Header?.Pgn.ToString() ?? "—",r => r.Frame.Header?.Pgn,numeric:true);
        Column("Src",60,r => r.Frame.Header?.Source.ToString() ?? "—",r => r.Frame.Header?.Source,numeric:true);
        Column("Dst",74,r => ViewUi.Destination(r.Frame.Header),r => r.Frame.Header?.Destination);
        Column("Prio",63,r => r.Frame.Header?.Priority.ToString() ?? "—",r => r.Frame.Header?.Priority,hidden:true,numeric:true);
        Column("DLC",61,r => r.Frame.Dlc.ToString(),r => r.Frame.Dlc,hidden:true,numeric:true);
        Column("Payload (hex)",204,r => r.Payload,fill:true);
        Column("Δ bytes",104,r => r.Changes,hidden:true);
        Grid.Columns[2].DefaultCellStyle.Font = Grid.Columns[9].DefaultCellStyle.Font = mono;
        Grid.CellFormatting += (_,e) =>
        {
            if (e.ColumnIndex == 10 && e.Value is string text && text != "" && text != "—" && e.CellStyle != null)
                e.CellStyle.ForeColor = Style.Accent;
        };
    }

    protected override bool FollowTop => follow.Checked && !suspended;

    private void ExpandFilters(bool show)
    {
        expandedFilters = show;
        extra.Visible = show;
        advanced.Text = show ? "Filters ▴" : "Filters ▾";
        advanced.AccessibleName = show ? "Hide additional filters" : "Show additional filters";
    }

    private void UpdateCommands()
    {
        pin.Text = pinned == null ? "Pin" : "Unpin";
        pin.AccessibleName = pinned == null ? "Pin selected frame" : $"Unpin frame #{pinned.Frame.Sequence}";
        freeze.Text = suspended ? "Resume" : "Freeze";
        freeze.AccessibleName = freeze.Text + " display only";
    }

    protected override Action CaptureFilters()
    {
        var fields = base.CaptureFilters();
        var saved = (filter,suspended,pinned,expired,evidence,expandedFilters);
        // Frozen arrays are never mutated. A live table always reads the latest snapshot on return.
        FrameRow[]? frozen = suspended ? cache : null;
        return () =>
        {
            fields();
            (filter,suspended,pinned,expired,evidence,expandedFilters) = saved;
            if (frozen != null) cache = frozen;
            ExpandFilters(expandedFilters);
            UpdateCommands();
        };
    }

    private void ApplyFilter()
    {
        try
        {
            filter = FrameFilter.Parse(pgn.Text,source.Text,dest.Text,id.Text,data.Text,type.SelectedIndex,
                format.SelectedIndex,exclude.Checked);
            expired = null;
            evidence = "";
            HoldEmptySelection = false;
            Notice = "";
            Render();
        }
        catch (FormatException ex) { Notice = ex.Message + " Previous filter retained."; Inspect(); }
    }

    internal void Reveal(long? sequence,int? address,int? number)
    {
        var context = new List<string>();
        void DescribeJump()
        {
            evidence = context.Count == 0 ? "" : string.Join(" · ",context) + " · Back to restore";
            Inspect();
        }
        if (sequence is { } target)
        {
            // Evidence inspection must not follow arriving traffic. Keep a frozen
            // or pinned copy if that is the only one still available.
            if (follow.Checked) context.Add("Follow off for inspection");
            follow.Checked = false;
            Notice = "";
            expired = null;
            if (SelectWhere(row => row.Frame.Sequence == target, reveal:true)) { DescribeJump(); return; }
            if (suspended && !cache.Any(row => row.Frame.Sequence == target) &&
                Data.RawFrames.Any(frame => frame.Sequence == target))
            {
                context.Add("Display resumed for evidence");
                TogglePause();
            }
            if (pinned?.Frame.Sequence != target && !cache.Any(row => row.Frame.Sequence == target))
            {
                expired = target;
                evidence = "";
                ClearTarget();
                return;
            }
            context.Add("Filters cleared for evidence");
        }
        else if (address != null || number != null)
        {
            if (suspended) TogglePause();
            if (address != null) context.Add("Address only, verify NAME");
            else context.Add("Temporary filter");
        }
        id.Text = dest.Text = data.Text = "";
        type.SelectedIndex = format.SelectedIndex = 0;
        exclude.Checked = false;
        source.Text = address?.ToString() ?? "";
        pgn.Text = number?.ToString() ?? "";
        ApplyFilter();
        if (sequence == null && (address != null || number != null))
            SelectWhere(_ => true,true);
        if (sequence is { } seq && !SelectWhere(r => r.Frame.Sequence == seq, reveal:true))
        {
            expired = seq;
            ClearTarget();
        }
        DescribeJump();
    }

    private void TogglePause()
    {
        suspended = !suspended;
        UpdateCommands();
        Notice = "";
        Render();
    }

    internal override void NewSession()
    {
        pinned = null;
        expired = null;
        suspended = false;
        cache = [];
        evidence = "";
        follow.Checked = true;
        UpdateCommands();
        base.NewSession();
    }

    internal override void Render()
    {
        Grid.Columns[1].HeaderText = Host.TimeLabel + " time";
        if (!suspended)
        {
            if (cache.Length != Data.RawFrames.Count || cache.Length > 0 && !ReferenceEquals(cache[0].Frame,Data.RawFrames[0]))
                cache = FrameRow.Project(Data.RawFrames);
        }
        var rows = cache.Where(r => filter.Accepts(r.Frame));
        if (pinned != null && filter.Accepts(pinned.Frame))
            rows = rows.Where(r => r.Frame.Sequence != pinned.Frame.Sequence).Prepend(pinned);
        SetRows(rows);
    }

    protected override void LostSelection(object key)
    {
        if (key is long seq && pinned?.Frame.Sequence != seq && !cache.Any(r => r.Frame.Sequence == seq))
        {
            expired = seq;
            HoldEmptySelection = true;
            Notice = evidence = "";
        }
    }

    protected override string Summary =>
        (expired is long seq ? $"Frame #{seq} expired · {(Host.Replay ? "Find in CSV…" : "Reopen its recording")}   ·   " : "") +
        (suspended ? "Frozen · " : "") + (pinned == null ? "" : $"Pinned #{pinned.Frame.Sequence} · ") +
        filter.Describe() + (evidence.Length == 0 ? "" : " · " + evidence) +
        $"   ·   {Rows.Count:N0} visible · {cache.Length:N0} retained · {Data.TotalFrames:N0} captured";

    protected override void SelectionChanged() { expired = null; evidence = ""; }

    protected override void Inspect()
    {
        base.Inspect();
        ShowAction(find,expired.HasValue && Host.Replay);
        if (expired.HasValue && Selected == null)
            Inspector.Text = $"Frame #{expired} is outside the retained history. " +
                (Host.Replay ? "Use Find in CSV… to locate this row." : "Select a different frame or reopen the recording.");
        pin.Enabled = pinned != null || Selected != null;
        copy.Enabled = Selected != null;
        export.Enabled = Rows.Count > 0 && Host.ExportFrames != null;
    }

    protected override string Details(FrameRow r)
    {
        Frame f = r.Frame;
        string name = f.Header is { } h ? $"PGN {h.Pgn}   {Host.Description(h.Pgn)}    Source {h.Source} → {ViewUi.Destination(h)}" : "Standard ID";
        if (f.Header is {} header && Data.Pgns.FirstOrDefault(x=>x.Pgn==header.Pgn)?.Support=="Unverified")
            name+="   ·   Unverified wire layout";
        return $"#{f.Sequence}    {Host.Stamp(f.Utc)}    0x{f.CanId:X8}    {name}\r\n" +
            $"{(f.Remote ? "Remote request" : "Data")}   DLC {f.Dlc}    {r.Payload}      {f.Context.Port}    {f.Context.Mode} requested\r\n" +
            $"Priority {f.Header?.Priority.ToString() ?? "—"}    Changed bytes (from 1)    {ViewUi.TextOr(r.Changes,"None")}";
    }

    internal override void Restyle()
    {
        base.Restyle();
        ViewUi.StyleTools(extra,Style);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) mono.Dispose();
        base.Dispose(disposing);
    }
}
