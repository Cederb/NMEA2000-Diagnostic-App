using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed record Incident(object Id,string Code,string Category,Severity Severity,string Title,string Reason,
    DateTime Start,DateTime End,long Count,long? Sequence,StreamKey? Stream,string Help,Finding? Finding = null)
{
    internal static IEnumerable<Incident> List(DiagnosticViews host)
    {
        foreach (Finding f in host.Data.Findings)
            yield return new(f.Id,f.Code,f.State.ToString(),f.Severity,FindingPresentation.Title(host,f),f.Reason,
                f.FirstUtc,f.LastUtc,f.Count,f.LastSequence ?? f.FirstSequence,f.Stream,f.NextCheck,f);
        foreach (Observation o in host.Data.Events)
        {
            var id = (o.Ticks,o.Code,o.Sequence,o.Reason);
            yield return new(id,o.Code,"Event",o.Severity,o.Code + " · " + o.Reason,o.Reason,
                o.Utc,o.Utc,o.Count ?? 1,o.Sequence,null,
                o.IsGap ? "Input gap. Check the adapter and recording before drawing conclusions about individual sources." :
                o.NativeError.HasValue ? $"Windows error {o.NativeError}. Check the selected adapter and driver." : "Session event.");
        }
    }
}

internal sealed class HealthPage : RecordPage<Incident>
{
    private readonly ComboBox state = ViewUi.Choice("Incident state",118,"All states","Active","Resolved","Indeterminate","Event");
    private readonly ComboBox level = ViewUi.Choice("Severity",112,"All levels","Error","Warning","Info");
    private readonly ComboBox period = ViewUi.Choice("Time range",110,"All time","Last minute","Last hour");
    private readonly TextBox search = ViewUi.Entry("healthSearch","Find issue or source",145);
    private readonly Button device,stream,value,frame,jump,save,newest;
    private (int Source, long Epoch)? scope;
    private FindingPresentation.Evidence evidence;
    private bool syncing;

    internal HealthPage(DiagnosticViews owner) : base(owner,"health",x => x.Id,148)
    {
        Tools.Controls.AddRange([ViewUi.Caption("Search"),search]);
        newest = Tool("newestFinding","Newest",OpenNewest);
        newest.AccessibleDescription = "Open the newest active issue across filters.";
        frame = Tool("goFrame","Frame",() => Host.Evidence(Selected?.Sequence));
        value = Tool("goValue","Value",() => Locate("values"));
        Tool("resetIncidents","Reset",ResetFilters);
        Tools.Controls.AddRange([state,level,period]);
        device = Tool("goDevice","Device",() => Locate("devices"));
        stream = Tool("goStream","Stream",() => Locate("streams"));
        jump = Tool("goReplay","Jump to time",() =>
        {
            if (Selected is not Incident item) return;
            if (item.Finding is Finding f) Host.Jump(item.Start,f.Id);
            else Host.Jump(item.Start);
        });
        save = Tool("saveIncident","Save traffic…",() => { if (Selected != null) Host.SaveIncident(Selected.Start); });
        Secondary(device,stream,jump,save);
        Column("State",112,i => i.Category);
        Column("Finding or event",225,i => i.Title,fill:true);
        Column("Level",86,i => i.Severity.ToString(),i => i.Severity);
        Column("PGN",81,i => i.Stream?.Pgn.ToString() ?? "—",i => i.Stream?.Pgn,numeric:true);
        Column("Last seen",118,i => Host.Clock(i.End),i => i.End);
        Column("Frame",80,i => i.Sequence?.ToString() ?? "—",i => i.Sequence,numeric:true);
        Column("Source",77,i => i.Stream?.Source.ToString() ?? "—",i => i.Stream?.Source,hidden:true,numeric:true);
        Column("Count",78,i => i.Count.ToString("N0"),i => i.Count,hidden:true,numeric:true);
        Grid.CellFormatting += (_,e) =>
        {
            if (e.ColumnIndex == 2 && e.RowIndex >= 0 && e.RowIndex < Rows.Count && e.CellStyle != null)
                e.CellStyle.ForeColor = Style.Level(Rows[e.RowIndex].Severity);
        };
        search.TextChanged += (_,_) => Changed();
        foreach (var list in new[] {state,level,period}) list.SelectedIndexChanged += (_,_) => Changed();
    }

    private void Changed()
    {
        if (syncing) return;
        Notice = "";
        HoldEmptySelection = false;
        Render();
    }

    private void Locate(string id)
    {
        if (Selected?.Stream is { } key) Host.Locate(id,key);
    }

    protected override Action CaptureFilters()
    {
        var prior = base.CaptureFilters();
        var savedScope = scope;
        return () =>
        {
            syncing = true;
            try { prior(); scope = savedScope; }
            finally { syncing = false; }
        };
    }

    private void ResetFilters()
    {
        syncing = true;
        try
        {
            scope = null;
            state.SelectedIndex = level.SelectedIndex = period.SelectedIndex = 0;
            search.Clear();
        }
        finally { syncing = false; }
        Changed();
    }

    internal void ShowSource(int source,long epoch)
    {
        ResetFilters();
        scope = (source,epoch);
        Render();
    }

    private void OpenNewest()
    {
        var next = Data.Findings.Where(f => f.State == FindingState.Active).MaxBy(f => f.Id);
        if (next != null) SelectFinding(next.Id);
    }

    internal void SelectFinding(long id)
    {
        ResetFilters();
        if (!SelectWhere(i => i.Finding?.Id == id,true))
        {
            Notice = "This finding is no longer retained.";
            ClearTarget();
        }
        else
        {
            Inspect();
            ShowDetails();
        }
        Grid.Focus();
    }

    internal override void NewSession()
    {
        scope = null;
        base.NewSession();
    }

    internal override void Render()
    {
        string term = search.Text.Trim();
        int seconds = period.SelectedIndex == 1 ? 60 : 3600;
        var rows = Incident.List(Host).Where(i =>
            (scope == null || i.Stream is StreamKey key && key.Source == scope.Value.Source &&
                (key.Epoch == 0 || key.Epoch == scope.Value.Epoch)) &&
            (state.SelectedIndex == 0 || state.Text == i.Category) &&
            (level.SelectedIndex == 0 || level.Text == i.Severity.ToString()) &&
            (period.SelectedIndex == 0 || (Host.Utc-i.End).TotalSeconds <= seconds) &&
            (term.Length == 0 || ViewUi.Match($"{i.Code} {i.Title} {i.Reason} {i.Stream?.Source} {i.Stream?.Pgn}",term)));
        SetRows(rows.OrderBy(i => i.Finding?.State switch
        {
            FindingState.Active => 0, FindingState.Indeterminate => 1, FindingState.Resolved => 2, _ => 3
        }).ThenByDescending(i => i.Severity).ThenByDescending(i => i.Start));
    }

    protected override void Inspect()
    {
        evidence = Selected?.Finding is Finding f ? FindingPresentation.Explain(Host,f) : default;
        base.Inspect();
        newest.Enabled = Data.Findings.Any(f => f.State == FindingState.Active);
        device.Enabled = stream.Enabled = value.Enabled = Selected?.Stream != null;
        frame.Enabled = Selected?.Sequence != null;
        ShowAction(jump,Host.Replay);
        save.Enabled = jump.Enabled = Selected != null;
    }

    protected override string Summary
    {
        get
        {
            string? warning = FindingPresentation.Integrity(Data);
            string prefix = (warning == null ? "" : warning + "  ·  ") +
                (scope == null ? "" : $"Source {scope.Value.Source}  ·  ");
            return prefix + (Selected?.Finding != null ? evidence.Summary + "  ·  " : "") +
                $"{Rows.Count:N0} matching  ·  {Host.TimeLabel}" +
                (Host.Replay ? "  ·  Rebuilt from CSV. Prior events may be missing." : "");
        }
    }

    protected override string Details(Incident row)
    {
        bool expired = row.Sequence.HasValue && !Data.RawFrames.Any(f => f.Sequence == row.Sequence);
        string frameText = row.Sequence.HasValue ? $"Frame #{row.Sequence}" : "No frame reference";
        if (expired) frameText += " (expired from history)";
        if (row.Finding is not Finding f)
            return $"{row.Code}  ·  {Host.Stamp(row.Start)}  ·  {frameText}\r\n{row.Reason}\r\n{row.Help}";
        string span = ViewUi.Age(Math.Max(0,(row.End-row.Start).TotalMilliseconds));
        string pgn = row.Stream is StreamKey key ? $"  ·  PGN {key.Pgn}" : "";
        var lines = new[]
        {
            $"{row.Title}  ·  {row.Category}{pgn}  ·  {frameText}",
            evidence.Summary,
            evidence.Peer,
            "Next check  " + row.Help,
            evidence.Extra,
            $"{row.Code}  ·  Duration {span}  ·  {Host.Stamp(row.Start)} – {Host.Stamp(row.End)}",
            f.Observed.HasValue ? row.Reason : ""
        };
        return string.Join("\r\n",lines.Where(line => !string.IsNullOrEmpty(line)));
    }
}
