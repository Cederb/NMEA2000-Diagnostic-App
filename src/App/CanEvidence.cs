using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class CanForm
{
    readonly Button showFrames,returnToSource,clearFilter;
    readonly Label emptyResults=new()
    {
        Name="canNoResults",Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleCenter,
        UseMnemonic=false,Padding=new(20),Visible=false
    };
    sealed record Evidence(int Section,string Filter,int Row,int Top,string Source,string[] Cells,int Expected,Frame[] Frames);
    Evidence? trace;
    IEnumerable<Frame> VisibleFrames=>trace?.Frames??data.RawFrames;

    void ConfigureEvidence()
    {
        style.StyleButton(returnToSource,true);
        help.SetToolTip(showFrames,"Inspect the exact frames behind this row. You can also double-click or press Enter.");
        help.SetToolTip(returnToSource,"Restore the previous view, controller and search (Alt+Left).");
        help.SetToolTip(clearFilter,"Clear the filter (Esc).");
        help.SetToolTip(filter,"Search the visible columns (Ctrl+F). Press Enter to move to the results.");
        help.SetToolTip(device,"Choose the source whose readings and alerts are shown.");
        table.CurrentCellChanged+=(_,_)=>RefreshEvidence();
        table.CellDoubleClick+=(_,e)=>{if(e.RowIndex>=0) OpenFrames();};
        emptyResults.BackColor=style.Surface;
        emptyResults.ForeColor=style.Muted;
        emptyResults.Font=new Font(Font.FontFamily,11);
    }

    // Only the protocol-generated frame reference column is parsed. Device names, hex and
    // decoded values must never act as frame numbers.
    static HashSet<long> EvidenceIds(string references)
    {
        var ids=new HashSet<long>();
        foreach(var reference in references.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries))
            if(reference.StartsWith('#') && long.TryParse(reference.AsSpan(1),out var n)) ids.Add(n);
        return ids;
    }

    void RefreshEvidence()
    {
        var row=table.CurrentCell?.RowIndex??-1;
        showFrames.Enabled=!busy && section is >=0 and <3 && row>=0 && row<rows.Count &&
            rows[row].References.StartsWith('#');
    }

    void OpenFrames()
    {
        if(busy || closing || !showFrames.Enabled || section is <0 or >=3 || table.CurrentCell==null)return;
        int index=table.CurrentCell.RowIndex;
        if(index<0 || index>=rows.Count)return;
        var ids=EvidenceIds(rows[index].References);
        if(ids.Count==0)return;
        playing=false;
        var frames=data.RawFrames.Where(f=>ids.Contains(f.Sequence)).OrderBy(f=>f.Sequence).ToArray();
        trace=new(section,filter.Text,index,table.FirstDisplayedScrollingRowIndex,DeviceKey,
            rows[index].Cells,ids.Count,frames);
        SetSection(3,true);
        UpdateControls();
        if(frames.Length>0)table.Focus();
        else returnToSource.Focus();
    }

    void BackToSource()
    {
        if(busy || trace is not {} saved)return;
        int index=Array.FindIndex(device.Items.Cast<DeviceChoice>().ToArray(),item=>item.Key==saved.Source);
        if(index>=0)device.SelectedIndex=index;
        SetSection(saved.Section);
        filter.Text=saved.Filter;
        int row=rows.FindIndex(r=>r.Cells.SequenceEqual(saved.Cells));
        if(row<0 && saved.Row<rows.Count && rows[saved.Row].Cells[0]==saved.Cells[0])row=saved.Row;
        if(row>=0)
        {
            table.CurrentCell=table[0,row];
            if(saved.Top>=0 && saved.Top<rows.Count)table.FirstDisplayedScrollingRowIndex=saved.Top;
        }
        UpdateControls();
        table.Focus();
    }

    void PresentResults(string search)
    {
        bool missing=rows.Count==0 && !AtHome;
        emptyResults.Visible=missing;
        table.Visible=!missing && !AtHome;
        clearFilter.Visible=filter.TextLength>0;
        filter.PlaceholderText=section switch
        {
            4=>"Search this reference",
            3=>Marine?"PGN, ID or data":"CAN ID or data",
            2=>Marine?"SPN, FMI or condition":"Alarm or status",
            1=>Marine?"PGN or identity":"Cell or voltage",
            _=>Marine?"Parameter or SPN":"Signal or value"
        };
        if(trace!=null)
        {
            matches.ForeColor=trace.Frames.Length==trace.Expected?style.Accent:style.Warn;
            matches.Text=$"Frame snapshot   ·   {trace.Source}   ·   {trace.Frames.Length} of {trace.Expected} retained   ·   Back returns to the selected row.";
        }
        else matches.ForeColor=style.Muted;
        if(search!="")matches.Text=$"{rows.Count:N0} matches    ·    "+matches.Text;
        if(missing)
            emptyResults.Text=search!=""?"No matching rows. Clear the filter or press Esc to show all results.":
                trace!=null?"These frames have left the 500-frame window. Return to the source and seek earlier in the recording.":
                section==3?"No frames received yet. Check the adapter and the selected CAN settings.":
                section==4?"No entries for this selection. Try another reference list.":
                section==2?"No alarm reports for this source yet. Check the profile and raw frames.":
                section==1 && !Marine?"No cell readings here. Check the battery profile, identifier width and raw frames.":
                "No decoded readings yet. Check the selected profile and inspect Raw frames.";
        RefreshEvidence();
    }

    protected override bool ProcessCmdKey(ref System.Windows.Forms.Message msg,Keys keyData)
    {
        if(!busy && !closing && !AtHome)
        {
            if(keyData==(Keys.Control|Keys.F)){filter.Focus();filter.SelectAll();return true;}
            if(keyData==Keys.Escape && filter.TextLength>0){filter.Clear();return true;}
            if(keyData==(Keys.Alt|Keys.Left) && trace!=null){BackToSource();return true;}
            if(keyData==Keys.Enter && filter.Focused){if(rows.Count>0)table.Focus();return true;}
            if(keyData==Keys.Enter && table.Focused && showFrames.Enabled){OpenFrames();return true;}
        }
        return base.ProcessCmdKey(ref msg,keyData);
    }
}
