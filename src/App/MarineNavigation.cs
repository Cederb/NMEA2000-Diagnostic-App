using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    sealed record Visit(int Page,string Filter,string? Scope,string? Key,int Top,bool Changes,ResultGroup Group,DateTime? ReplayUtc,int Held);
    readonly List<Visit> history=[];
    string? scope;
    bool started;
    bool Filtered => scope!=null || search.TextLength>0;
    bool IdleSession => following && last?.Data.TotalFrames==0 || primary && !inLiveRun && replay==null && run.Inputs.Length==0;
    void LayoutCompact()
    {
        if(body.IsDisposed || body.RowCount!=6 || body.RowStyles.Count!=6)return;
        LayoutEvidence();
        SizeSummary();
        if(page==9 && !rendering)UpdateConnections();
        if(primary){UpdateShellLayout();return;}
        int space=rail.ClientSize.Height-rail.Padding.Vertical;
        bool headings=space>=P(590);
        foreach(var label in groups)label.Visible=headings;
        int gap=space<P(490)?0:P(3);
        int height=Math.Clamp((space-(headings?P(90):0))/pages.Length-gap,P(23),P(37));
        foreach(var b in navigation)
        {
            b.Margin=new(0,0,0,gap);b.MinimumSize=System.Drawing.Size.Empty;
            b.Width=Math.Min(P(166),Math.Max(P(140),rail.ClientSize.Width-rail.Padding.Left-P(5)));b.Height=height;
        }
    }
    void ClearFilter()
    {
        if(busy)return;
        if(Filtered&&page!=14)Remember();
        scope=null;
        if(search.TextLength>0)search.Clear();else Render();
    }
    void Remember(DateTime? replayUtc=null)
    {
        if(!started||busy)return;
        history.Add(new(page,page==0&&IdleSession?"":search.Text,scope,page==0&&IdleSession?null:Selected?.Id,Math.Max(0,table.FirstDisplayedScrollingRowIndex),showChanges,category,replayUtc,heldPackets==null?-1:snapshotNumber));
        if(history.Count>32)history.RemoveAt(0);
    }
    void GoBack()
    {
        if(busy || history.Count==0)return;
        var lastPage=history[^1];
        history.RemoveAt(history.Count-1);
        void Restore()
        {
            showChanges=lastPage.Changes;
            ShowPage(lastPage.Page,lastPage.Filter,lastPage.Scope,lastPage.Group);
            if(lastPage.Held==snapshotNumber && lastSnapshot!=null){heldPackets=lastSnapshot;Render();}
            if(lastPage.Key!=null && !FocusItem(lastPage.Key,lastPage.Top))
                Message("This selection has left the retained window. The filter has been restored.");
        }
        if(replay!=null && lastPage.ReplayUtc is {} utc)SeekTo(utc,Restore);
        else Restore();
    }
    bool FocusItem(string key,int? top=null)
    {
        int row=rows.FindIndex(x=>x.Id==key);
        if(row<0)return false;
        table.CurrentCell=table[FirstColumn(),row];
        table.FirstDisplayedScrollingRowIndex=top is int saved && saved<rows.Count && saved<=row?saved:row;
        if(!table.Rows[row].Displayed)table.FirstDisplayedScrollingRowIndex=row;
        return true;
    }
    void CompareFinding()
    {
        if(Selected?.Link is GatewayPair pair) AgentNavigate(3,pair.Translated);
    }
    void ToggleChanges()
    {
        Remember();
        showChanges=!showChanges;
        ShowPage(6,search.Text);
    }
    void ViewEvidence(string? key)
    {
        if(key==null || !run.Traffic.Any(w=>w.Packet.Network+"#"+w.Packet.Sequence==key))
        {Message("Outside the retained packet window. Inspect the captured evidence or replay the file.",true);return;}
        AgentNavigate(7,key);
    }
    string? PacketId(object? model)=>model switch
    {
        MarineValue v=>v.Network+"#"+v.Sequence,
        NetworkIssue i when i.Finding.LastSequence.HasValue=>i.Network+"#"+i.Finding.LastSequence,
        _=>null
    };
    void PairPacket(bool original)
    {
        if(Selected?.Model is GatewayPair pair)
            ViewEvidence(PacketId(run.Signals.FirstOrDefault(v=>v.Id==(original?pair.Original:pair.Translated))));
    }
    void UpdateActions()
    {
        foreach(Button b in actions.Controls)
            b.Enabled=b.Name switch
            {
                "fleetValues" or "fleetDevices" or "fleetRaw" or "fleetFaults" when page==0=>!IdleSession && Selected?.Model is FeedStatus,
                "fleetSource" or "fleetReading"=>Selected?.Model is MarineValue,
                "fleetAlias"=>Selected?.Model is MarineValue,
                "fleetOnset"=>replay!=null && Selected?.FirstUtc!=null,
                "fleetSourceReadings"=>Selected?.Model is MarineWire,
                "fleetPacketPgn"=>SelectedPgn()!=null,
                "fleetBytes"=>Selected?.Model is MarineWire {Packet.Gap:null},
                "fleetCheck"=>Selected?.Model is ServiceCheck,
                "fleetUnpair" or "fleetOriginal" or "fleetTranslated"=>Selected?.Model is GatewayPair,
                "fleetInspectPair"=>Selected?.Link!=null && run.Diagnostics.Links.Contains(Selected.Link),
                "fleetFind"=>PacketId(Selected?.Model)!=null,
                _=>true
            };
        UpdatePageActions();
        clearFilter.Enabled=!busy && Filtered;
        table.AccessibleName=pages[page];
    }
    protected override bool ProcessCmdKey(ref System.Windows.Forms.Message msg,Keys keyData)
    {
        if(keyData==(Keys.Control|Keys.R) && (msg.LParam.ToInt64()&(1L<<30))!=0)return true;
        if(!busy && !closing)
        {
            if(keyData==(Keys.Control|Keys.R)&&record.Visible&&record.Enabled){Record();return true;}
            if(landing.Visible && singleBus.Enabled && !singlePort.DroppedDown && !singleLink.DroppedDown && !singleProtocol.DroppedDown)
            {
                if(keyData==Keys.Enter&&singlePort.Focused){OpenSingle(false);return true;}
                if(keyData==(Keys.Control|Keys.R)){OpenSingle(true);return true;}
            }
            if(keyData==(Keys.Control|Keys.E)){ToggleDetails();return true;}
            if(keyData==(Keys.Control|Keys.K)){StartSearch();return true;}
            if(keyData==(Keys.Alt|Keys.Left)){GoBack();return true;}
            if(keyData==(Keys.Control|Keys.F)){search.Focus();search.SelectAll();return true;}
            if(keyData==Keys.Escape && Filtered){ClearFilter();return true;}
            if(keyData==Keys.Escape && page==14 && history.Count>0){GoBack();return true;}
            if(keyData==Keys.Enter && search.Focused && page==14)
            {
                if(rows.Count>0)try{OpenSelected();}catch(Exception e){Message(e.Message,true);}
                return true;
            }
            if((keyData==Keys.Enter || keyData==Keys.Down) && search.Focused)
            {
                if(tileBoard.Visible&&tileBoard.Controls.Count>0)tileBoard.Controls[0].Focus();
                else if(rows.Count>0)table.Focus();
                return true;
            }
            if(keyData==Keys.Enter && table.Focused)
            {
                try{OpenSelected();}catch(Exception e){Message(e.Message,true);}
                return true;
            }
        }
        return base.ProcessCmdKey(ref msg,keyData);
    }
}
