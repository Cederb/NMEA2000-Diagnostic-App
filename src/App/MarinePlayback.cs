using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    static readonly double[] playbackRates=[.25,.5,1,2,5];
    readonly ComboBox playbackRate=ViewUi.Choice("fleetRate",74,"0.25×","0.5×","1×","2×","5×");
    void PlaybackControls()
    {
        playbackRate.SelectedIndex=2;
        playbackRate.AccessibleName="Replay speed";
        playbackRate.SelectedIndexChanged+=(_,_)=>{
            if(playing){anchor=run.Now;pace.Restart();}
        };
        var earlier=ViewUi.Button("fleetEarlier","−5 s",()=>StepReplay(-5));
        var later=ViewUi.Button("fleetLater","+5 s",()=>StepReplay(5));
        var timeline=ViewUi.Button("fleetTimeline","Timeline…",OpenTimeline);
        tips.SetToolTip(timeline,"Compare signal changes, faults, packets and media on the same UTC timeline.");
        transport.Controls.AddRange([home,earlier,play,later,playbackRate,seek,position,timeline]);
        void Fit()
        {
            int room=transport.ClientSize.Width-transport.Padding.Horizontal-P(22);
            foreach(Control c in transport.Controls)
                if(c!=seek)room-=(c.AutoSize?c.GetPreferredSize(System.Drawing.Size.Empty).Width:c.Width)+c.Margin.Horizontal;
            seek.Width=Math.Clamp(room,P(95),P(650));
        }
        transport.Resize+=(_,_)=>Fit();
        position.SizeChanged+=(_,_)=>Fit();
        play.SizeChanged+=(_,_)=>Fit();
        tips.SetToolTip(earlier,"Pause and move back five seconds");
        tips.SetToolTip(later,"Pause and move forward five seconds");
        tips.SetToolTip(playbackRate,"Playback speed. Recorded timestamps stay unchanged.");
        tips.SetToolTip(seek,"Drag to seek. Release to rebuild the readings at that time.");
        ViewUi.StyleTools(transport,style);
    }
    void StepReplay(int seconds)
    {
        if(busy||replay==null)return;
        long ticks=Math.Clamp(run.Now.Ticks+seconds*TimeSpan.TicksPerSecond,replay.Start.Ticks,replay.End.Ticks);
        SeekTo(new DateTime(ticks,DateTimeKind.Utc));
    }
    void SeekTo(DateTime time,Action? after=null)
    {
        if(busy||replay==null)return;
        var cursor=replay;
        ForgetSnapshot();
        Execute(async()=>{
            Message("Rebuilding history…");
            await Task.Run(()=>cursor.Advance(run,time,reset:true,token:lifetime.Token));
            if(closing)return;
            Message("Replay paused.");
            after?.Invoke();
        });
    }
    void ReviewOnset()
    {
        if(replay==null || Selected?.FirstUtc is not DateTime start)return;
        string? network=Selected.Model switch {MarineValue v=>v.Network,NetworkIssue i=>i.Network,_=>null};
        var finding=Selected.Model;
        Remember(run.Now);
        SeekTo(start,()=>{
            ShowPage(7,"",network);
            string? key=finding switch
            {
                MarineValue sample=>PacketId(run.Signals.FirstOrDefault(v=>v.Id==sample.Id)),
                NetworkIssue issue when issue.Finding.FirstSequence is {} n=>issue.Network+"#"+n,
                _=>null
            };
            bool matched=key!=null&&FocusItem(key);
            Message((matched?"Related packet selected":"Traffic at first observation")+" · "+Stamp(start)+
                " UTC. Back returns to the finding and restores replay time.");
        });
    }

    // One retained snapshot is enough for a round trip through source readings.
    // Taking a new snapshot or seeking releases the old packet references.
    MarineWire[]? lastSnapshot;
    int snapshotNumber;
    void ForgetSnapshot(){heldPackets=lastSnapshot=null;ResetInspectionCursor();}
    void SourceReadings()
    {
        if(Selected?.Model is not MarineWire entry)return;
        var packet=entry.Packet;
        Remember();
        ShowPage(1,"",packet.Network);
        var reading=run.Signals.FirstOrDefault(v=>v.Network==packet.Network &&
            (v.Sequence==packet.Sequence||v.Frames.Contains(packet.Sequence)));
        if(reading!=null)FocusItem(reading.Id);
        else Message("Showing the latest readings from "+packet.Network+". The selected packet has no current reading.");
    }
    int? SelectedPgn()=>Selected?.Model is MarineWire {Packet:var p} &&
        p.Protocol is "nmea2000" or "ydraw" or "j1939" && p.CanId is uint id?Header.Decode(id,p.Extended)?.Pgn:null;
}
