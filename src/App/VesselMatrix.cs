using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class VesselDashboard
{
    sealed class SignalGrid : DataGridView
    {
        internal SignalGrid() { DoubleBuffered=true; }
    }

    sealed record SignalRow(string Label,Dictionary<int,MarineValue> Signals,Finding? Issue=null);
    readonly SignalGrid matrix=new()
    {
        Name="vesselMatrix",AccessibleName="Source comparison",ReadOnly=true,VirtualMode=true,
        RowHeadersVisible=false,AllowUserToAddRows=false,AllowUserToDeleteRows=false,
        AllowUserToResizeRows=false,MultiSelect=false,BorderStyle=BorderStyle.None,
        CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal,
        ColumnHeadersBorderStyle=DataGridViewHeaderBorderStyle.Single,
        SelectionMode=DataGridViewSelectionMode.CellSelect,EnableHeadersVisualStyles=false,
        ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
        ClipboardCopyMode=DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText
    };
    List<SignalRow> rows=[];
    string[] titles=[];
    bool sizesChanged=true,refreshing;

    void ConfigureGrid()
    {
        matrix.BackgroundColor=style.Surface;
        matrix.GridColor=style.Line;
        matrix.DefaultCellStyle=new DataGridViewCellStyle
        {
            BackColor=style.Surface,ForeColor=style.Ink,SelectionBackColor=style.Tint,SelectionForeColor=style.Ink,
            Padding=new(7,0,4,0),WrapMode=DataGridViewTriState.False
        };
        matrix.AlternatingRowsDefaultCellStyle.BackColor=style.Background;
        matrix.ColumnHeadersDefaultCellStyle=new DataGridViewCellStyle
        {
            BackColor=style.Surface,ForeColor=style.Muted,Font=bold,Padding=new(6,0,4,0),
            SelectionBackColor=style.Surface,SelectionForeColor=style.Muted,WrapMode=DataGridViewTriState.True
        };
        matrix.CellValueNeeded+=(_,e)=>e.Value=Cell(e.RowIndex,e.ColumnIndex);
        matrix.CellToolTipTextNeeded+=(_,e)=>
        {
            if(e.RowIndex<0 && e.ColumnIndex>=0 && e.ColumnIndex<titles.Length)
                e.ToolTipText=titles[e.ColumnIndex];
            else if(Row(e.RowIndex) is SignalRow row)
            {
                if(row.Issue is Finding issue) e.ToolTipText=issue.Reason+"\n"+issue.NextCheck;
                else if(Reading(row,e.ColumnIndex) is MarineValue v)
                    e.ToolTipText=$"{v.Source} · {v.Label}\n{v.Display} · {State(v)} · {Age(v)}\n{Origin(v)}";
                else if(e.ColumnIndex==0) e.ToolTipText=row.Label;
            }
        };
        matrix.CellFormatting+=(_,e)=>
        {
            if(e.CellStyle==null || Row(e.RowIndex) is not SignalRow row) return;
            Color color=row.Issue is Finding issue ? style.Level(issue.Severity) :
                !viewingHealth && e.ColumnIndex==0 ? style.Ink :
                Reading(row,e.ColumnIndex) is MarineValue v ? SignalColor(v) : style.Muted;
            e.CellStyle.ForeColor=e.CellStyle.SelectionForeColor=color;
        };
        matrix.CurrentCellChanged+=(_,_)=>{ if(!refreshing) UpdateSelection(); };
        matrix.CellDoubleClick+=(_,e)=>{ if(e.RowIndex>=0 && e.ColumnIndex>=0) OpenSelection(); };
        matrix.KeyDown+=(_,e)=>
        {
            if(e.KeyData!=Keys.Enter) return;
            e.SuppressKeyPress=true;
            OpenSelection();
        };
    }

    SignalRow? Row(int index)=>index>=0 && index<rows.Count?rows[index]:null;
    SignalRow? SelectedRow=>Row(matrix.CurrentCell?.RowIndex??-1);
    MarineValue? Reading(SignalRow? row,int column)=>row==null?null:
        (column==0 || viewingHealth || GlobalSearch)?row.Signals.Values.FirstOrDefault():row.Signals.GetValueOrDefault(column);
    MarineValue? SelectedValue=>Reading(SelectedRow,matrix.CurrentCell?.ColumnIndex??-1);

    static string Origin(MarineValue value)
    {
        string pgn=value.Pgn is int pg?$"   ·   PGN {pg}":"";
        string spn=value.Spn is int id?$"   ·   SPN {id}":"";
        string field=value.Tentative?"   ·   Unverified":"";
        return $"{value.Protocol}{pgn}{spn}   ·   Frame #{value.Sequence}{field}";
    }

    (string Title,string Details) SelectionInfo()
    {
        if(SelectedRow?.Issue is Finding issue) return (issue.Reason,issue.NextCheck);
        if(SelectedValue is not MarineValue v)
            return (rows.Count==0?"":"No reading from this source","Choose a signal to inspect its history and frame evidence.");
        return ($"{v.Label}   ·   {v.Source}   ·   {v.Display}",$"{State(v)}   ·   {Age(v)}   ·   {Origin(v)}");
    }

    void UpdateSelection()
    {
        inspect.Enabled=SelectedValue!=null || SelectedRow?.Issue!=null;
        inspect.Text=SelectedRow?.Issue!=null?"Show finding":"Inspect signal";
        var (title,details)=SelectionInfo();
        inspect.AccessibleName=$"{inspect.Text}. {title}. {details}";
        Invalidate(new Rectangle(0,matrix.Bottom,Width,Foot));
    }

    void OpenSelection()
    {
        if(Home) return;
        if(SelectedRow?.Issue is Finding issue)
        {
            ShowFinding?.Invoke(issue.Id);
            DiagnosticsRequested?.Invoke();
        }
        else if(SelectedValue is MarineValue v) Inspect?.Invoke(v);
    }

    string Cell(int index,int column)
    {
        if(Row(index) is not SignalRow row) return "";
        if(column==0) return row.Label;
        if(row.Issue is Finding issue)
            return column switch
            {
                1=>issue.Stream is StreamKey key?$"Source {key.Source} · PGN {key.Pgn}":"Network",
                2=>issue.Severity.ToString(),3=>issue.Reason,_=>""
            };
        if(Reading(row,column) is not MarineValue v) return "—";
        if(GlobalSearch)
            return column switch {1=>v.Label,2=>v.Source,3=>Readout(v),_=>""};
        if(viewingHealth)
            return column switch {1=>v.Source,2=>State(v),3=>v.Display,_=>""};
        return $"{Readout(v)}    ·    {Age(v)}";
    }

    void ResizeColumns()
    {
        int count=matrix.Columns.Count;
        if(count==0) return;
        int available=Math.Max(0,matrix.ClientSize.Width-SystemInformation.VerticalScrollBarWidth-P(3));
        if(sizesChanged)
        {
            matrix.ColumnHeadersHeight=P(51);
            matrix.RowTemplate.Height=P(36);
            if(matrix.RowCount>0)
                foreach(DataGridViewRow row in matrix.Rows) row.Height=P(36);
            sizesChanged=false;
        }
        int first=Math.Clamp(available/3,P(173),P(310));
        int cell=Math.Max(P(174),(available-first)/Math.Max(1,count-1));
        for(int i=0;i<count;i++)
        {
            var c=matrix.Columns[i];
            int width=GlobalSearch ? i switch
            {
                0=>Math.Max(P(110),available*22/100),1=>Math.Max(P(116),available*25/100),
                2=>Math.Max(P(144),available*31/100),_=>Math.Max(P(103),available*22/100)
            }:viewingHealth ? i switch
            {
                0=>Math.Max(P(132),available*27/100),1=>Math.Max(P(118),available*23/100),
                2=>Math.Max(P(91),available*16/100),_=>Math.Max(P(146),available*34/100)
            }:i==0?first:cell;
            if(c.Width!=width) c.Width=width;
        }
    }

    void RenderGrid(bool reset=false)
    {
        string term=search.Text.Trim();
        bool Match(string? s)=>term=="" || (s?.Contains(term,StringComparison.OrdinalIgnoreCase)??false);
        bool Included(MarineValue v)=>Match(v.Label) || Match(v.Source) || Match(v.Protocol) ||
            Match(v.Metric) || Match(v.Display) || Match(v.Pgn?.ToString()) || Match(v.Spn?.ToString()) || Match(State(v)) ||
            Match(Origin(v)) || GlobalSearch && (Match(VesselDashboard.SystemName(v.System)) || Match(v.System.ToString()));
        List<SignalRow> next=[];
        string[] columns;
        if(GlobalSearch)
        {
            columns=["System","Measurement","Source","Reading"];
            var results=groups.Values.SelectMany(g=>g).Where(Included).OrderBy(v=>v.System).ThenBy(Rank)
                .ThenBy(v=>v.Label,natural).ThenBy(v=>v.Source,natural).ToArray();
            foreach(var value in results)
                next.Add(new(SystemName(value.System),new() { [1]=value }));
            summary=$"{CountText(next.Count,"matching signal")}    ·    {CountText(results.Select(v=>v.System).Distinct().Count(),"system")}    ·    Esc returns to the overview";
        }
        else if(viewingHealth)
        {
            columns=["Observation","Source","State","Reading or reason"];
            var findings=data.Findings.Where(f=>f.State==FindingState.Active)
                .OrderByDescending(f=>f.Severity).ThenByDescending(f=>f.Id).ToArray();
            foreach(var finding in findings)
                if(Match(finding.Code) || Match(finding.Reason) || Match(finding.Stream?.Pgn.ToString()) ||
                    Match(finding.Severity.ToString()) || Match(finding.Stream?.Source.ToString()))
                    next.Add(new(finding.Code,[],finding));
            var signals=groups.Values.SelectMany(g=>g).Where(v=>Alert(v)||v.Stale)
                .OrderByDescending(Alert).ThenBy(v=>v.Source,natural).ThenBy(v=>v.Label,natural).ToArray();
            foreach(var v in signals)
                if(Included(v)) next.Add(new(v.Label,new() { [1]=v }));
            summary=$"{CountText(findings.Length,"active finding")}    ·    {CountText(signals.Count(Alert),"signal alert")}    ·    "+
                    $"{signals.Count(v=>v.Stale):N0} stale";
        }
        else
        {
            var filtered=groups.GetValueOrDefault(current!.Value,[]).Where(Included).ToArray();
            // The label alone is not an identity. Keep devices and instances
            // distinct even if two user-assigned names happen to be identical.
            var peers=filtered.Select(v=>(v.Source,v.EquipmentId,v.Instance)).Distinct()
                .OrderBy(x=>x.Source,natural).ThenBy(x=>x.EquipmentId).ThenBy(x=>x.Instance).ToArray();
            var index=peers.Select((peer,i)=>(peer,i)).ToDictionary(x=>x.peer,x=>x.i+1);
            columns=["Measurement",..peers.Select(peer=>peer.Source)];
            // Cells, switches and AC lines share metrics. Align their actual
            // channel labels so an absent channel cannot shift the next one.
            foreach(var metric in filtered.GroupBy(v=>(v.Metric,v.Unit,v.Label))
                .OrderBy(g=>Rank(g.First())).ThenBy(g=>g.Key.Label,natural))
            {
                int Column(MarineValue v)=>index[(v.Source,v.EquipmentId,v.Instance)];
                bool repeats=metric.GroupBy(Column).Any(g=>g.Count()>1);
                foreach(var packet in metric.GroupBy(v=>repeats?v.Pgn:null).OrderBy(g=>g.Key))
                {
                    string label=metric.Key.Label+(packet.Key is int pg?$" · PGN {pg}":"");
                    List<SignalRow> matches=[];
                    foreach(var source in packet.GroupBy(Column))
                    {
                        int slot=0;
                        foreach(var v in source.OrderBy(v=>v.Id,StringComparer.Ordinal))
                        {
                            if(slot==matches.Count) matches.Add(new(label,[]));
                            matches[slot++].Signals.Add(source.Key,v);
                        }
                    }
                    next.AddRange(matches);
                }
            }
            summary=$"{CountText(peers.Length,"source")}    ·    {CountText(filtered.Length,"reading")}    ·    "+
                $"{filtered.Count(v=>v.Stale):N0} stale"+(filtered.Any(v=>v.Tentative)?"    ·    * Unverified":"");
        }

        bool changed=reset || !titles.SequenceEqual(columns);
        var selected=reset?null:SelectedValue?.Id;
        long? incident=reset?null:SelectedRow?.Issue?.Id;
        int top=reset?0:Math.Max(0,matrix.FirstDisplayedScrollingRowIndex);
        int left=reset?0:matrix.HorizontalScrollingOffset;
        refreshing=true;
        try
        {
            rows=next;
            if(changed)
            {
                matrix.RowCount=0;
                matrix.Columns.Clear();
                titles=columns;
                foreach(string header in columns)
                    matrix.Columns.Add(new DataGridViewTextBoxColumn
                    {
                        HeaderText=header,SortMode=DataGridViewColumnSortMode.NotSortable,ReadOnly=true,
                        FillWeight=1 // DataGridView limits the sum even with fixed-size columns.
                    });
                matrix.Columns[0].Frozen=true;
                sizesChanged=true;
                ResizeColumns();
            }
            if(matrix.RowCount!=rows.Count) matrix.RowCount=rows.Count;
            empty.Visible=rows.Count==0;
            matrix.Visible=rows.Count!=0;
            if(rows.Count==0)
            {
                empty.Text=term!="" ? "No matching readings. Clear the filter to see all results." :
                    data.TotalFrames==0?"Waiting for traffic.":viewingHealth?"No active findings, signal alerts or stale readings.":"No measurements in this system.";
                empty.BringToFront();
            }
            else if(changed || matrix.CurrentCell==null || (incident!=null && SelectedRow?.Issue?.Id!=incident) ||
                (selected!=null && selected!=SelectedValue?.Id))
            {
                int row=incident!=null ? rows.FindIndex(r=>r.Issue?.Id==incident) :
                    selected!=null ? rows.FindIndex(r=>r.Signals.Values.Any(v=>v.Id==selected)):-1;
                int col=0;
                if(row>=0 && selected!=null && !viewingHealth)
                    col=rows[row].Signals.First(x=>x.Value.Id==selected).Key;
                if(row<0)
                {
                    row=0;
                    if(!viewingHealth) col=rows[0].Signals.Keys.Min();
                }
                matrix.CurrentCell=matrix[col,row];
                if(top<rows.Count) matrix.FirstDisplayedScrollingRowIndex=top;
                if(left>0) matrix.HorizontalScrollingOffset=left;
            }
        }
        finally { refreshing=false; }
        UpdateSelection();
        matrix.Invalidate();
        Invalidate();
    }
}
