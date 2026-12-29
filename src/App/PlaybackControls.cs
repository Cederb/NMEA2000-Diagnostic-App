using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MainForm
{
    ReplayTimeline? timeline;
    Playback? playback;
    IReadOnlyList<string>? differences;
    ReplayIndex? replayIndex;
    ArchiveContext? replayArchive;
    ReplayMarker? queuedTarget;
    int currentMarker=-1,queuedMarker=-1;
    bool playing, advancing, seeking;
    double rate=1;
    long anchor;
    readonly Stopwatch pacing=new();
    CancellationTokenSource? operation, move, indexing;
    long? queuedSeek;

    void CancelOperation()
    {
        playing=false;
        queuedSeek=null;
        queuedTarget=null;
        queuedMarker=-1;
        operation?.Cancel();
        move?.Cancel();
        if (closing) indexing?.Cancel();
    }

    async Task Work(string label,Func<CancellationToken,Task> job)
    {
        playing=false;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        operation=cts;
        Message(label+" · Esc to cancel");
        try { await job(cts.Token); }
        finally { operation=null; }
    }

    void InitReplay()
    {
        InitComparison();
        views.ExportIncident+=utc=>Run(()=>ExportIncident(utc));
        views.JumpToTime+=time=>{ if (timeline!=null) SeekTo((time-timeline.Info.StartUtc).Ticks); };
        views.JumpToFinding+=SeekFinding;
        replay.Seek+=seconds=>SeekTo((long)Math.Round(seconds*TimeSpan.TicksPerSecond));
        replay.Speed+=speed=>{ rate=speed; AnchorTime(); };
        replay.Command+=command=>
        {
            if (timeline==null || busy) return;
            switch(command)
            {
                case "play":
                    if (playback?.AtEnd==true) SeekTo(0);
                    playing=true;
                    AnchorTime();
                    break;
                case "pause": playing=false; PresentReplay(); break;
                case "step": if(!advancing) Advance(0,false,true); break;
                case "previous": JumpFinding(false); break;
                case "next": JumpFinding(true); break;
                case "gap": JumpFinding(true,true); break;
                case "close": Run(CloseReplay); break;
            }
        };
    }

    void AnchorTime()
    {
        anchor=playback?.Ticks??0;
        pacing.Restart();
    }

    void JumpFinding(bool forward,bool gapsOnly=false)
    {
        if(replayIndex==null || playback==null) return;
        int i=replayIndex.Find(playback,currentMarker,forward,gapsOnly);
        if (i>=0) SeekTo(replayIndex.Markers[i].Ticks,i);
    }

    void SeekFinding(DateTime time,long id)
    {
        if (timeline is not {} current || playback==null || busy || closing) return;
        var target=playback.Analysis.Findings.FirstOrDefault(f=>f.Id==id && f.FirstUtc==time);
        if (target==null) { Message("The requested finding is no longer available.",true); return; }
        long ticks=(time-current.Info.StartUtc).Ticks;
        if (replayIndex!=null)
        {
            for(int i=0;i<replayIndex.Markers.Count;i++)
            {
                var m=replayIndex.Markers[i];
                if (m.Id==id && m.Ticks==ticks && m.Code==target.Code && m.Stream==target.Stream &&
                    m.Sequence==target.FirstSequence) { SeekTo(ticks,i); return; }
            }
        }
        Run(()=>Work("Locating finding",async token=>
        {
            var options=(sessionProfile??profile).Options();
            var marker=await Task.Run(()=>ReplayIndex.Resolve(current.Info,options,target,token));
            token.ThrowIfCancellationRequested();
            if (closing || current!=timeline) return;
            queuedSeek=ticks;
            queuedMarker=-1;
            queuedTarget=marker;
            move?.Cancel();
        }));
    }

    void SeekTo(long ticks,int marker=-1)
    {
        if(timeline==null || busy || closing) return;
        playing=false;
        queuedSeek=Math.Clamp(ticks,0,timeline.Info.Duration);
        queuedMarker=marker;
        queuedTarget=marker<0?null:replayIndex?.Markers[marker];
        move?.Cancel();
        PlayTick();
    }

    async void Advance(long ticks,bool seek,bool step=false,int marker=-1,ReplayMarker? target=null)
    {
        if(timeline is not {} current || advancing || closing) return;
        advancing=true;
        seeking=seek;
        using var cts=new CancellationTokenSource();
        move=cts;
        try
        {
            var next=await Task.Run(()=>current.Advance(ticks,seek,step,cts.Token,target?.Rows));
            if(cts.IsCancellationRequested || closing || current!=timeline) return;
            playback=next;
            currentMarker=-1;
            if(seek || step) AnchorTime();
            if (next.AtEnd) playing=false;
            PresentReplay();
            if (target!=null)
            {
                if (target.Matches(next))
                {
                    currentMarker=marker;
                    views.ShowFinding(target.Id);
                    string position=marker<0?"":$" {marker+1:N0} of {replayIndex!.Total:N0}";
                    Message($"{(target.Gap?"Capture gap":"Finding")}{position} · {views.Stamp(next.Utc)}");
                }
                else Message("The original finding could not be verified at this position. Reopen the recording to refresh its index.",true);
            }
        }
        catch(OperationCanceledException) { }
        catch(Exception ex) { playing=false; Message(ex.GetBaseException().Message,true); }
        finally
        {
            advancing=false;
            seeking=false;
            move=null;
            if (seek && !playing && !closing && current==timeline && !queuedSeek.HasValue) UpdateUi();
        }
    }

    void PresentReplay()
    {
        if (playback is not {} p || timeline is not {} current) return;
        views.Apply(p.Analysis,p.SessionId,p.Generation,p.Utc,true,$"{views.Stamp(p.Utc)}   ·   {(p.AtEnd?"End of recording":playing?"Playing":"Paused")}",p.Seconds);
    }

    void PlayTick()
    {
        if (timeline==null) return;
        if(!advancing && !busy)
        {
            if(queuedSeek is long seek)
            {
                queuedSeek=null;
                Advance(seek,true,marker:queuedMarker,target:queuedTarget);
                queuedMarker=-1;
                queuedTarget=null;
            }
            else if(playing) Advance(anchor+(long)(pacing.Elapsed.Ticks*rate),false);
        }
        replay.Apply(playback?.Seconds??0,timeline.Info.Seconds,playing,rate,timeline.Info.Path,seeking || queuedSeek.HasValue);
    }

    async Task CloseReplay()
    {
        CancelOperation();
        indexing?.Cancel();
        indexing=null;
        while(advancing) await Task.Delay(10);
        timeline?.Dispose();
        timeline=null;
        playback=null;
        differences=null;
        replayIndex=null;
        replayArchive=null;
        currentMarker=-1;
        sessionProfile=null;
        replay.Visible=false;
        AdjustChrome();
        Message("Recording closed. No adapter connected.");
    }

    async Task OpenRecording()
    {
        using var openLog=new OpenFileDialog{Title="Open recording for playback",Filter="Traffic log|*.csv"};
        if(openLog.ShowDialog(this)!=DialogResult.OK || IsOpen || IsRecording) return;
        await OpenPath(openLog.FileName);
    }

    internal async Task OpenPath(string path)
    {
        if (IsOpen || IsRecording) throw new InvalidOperationException("Disconnect before opening a recording.");
        if (timeline!=null) await CloseReplay();
        if (capture!=null) { await StopArchive(); await capture.DisposeAsync(); capture=null; }
        lastArchive=null;
        archiveFailure=null;
        demoInput=false;
        await Work("Reading recording",async token=>
        {
            bool strict=strictImport.Checked;
            var info=await Task.Run(()=>TrafficLog.Inspect(path,token,strict));
            if(info.RecordedCan!=null)
            {
                token.ThrowIfCancellationRequested();
                OpenCan(info);
                Message("CAN workspace closed.");
                return;
            }
            var context=await Task.Run(()=>ArchiveContext.Read(info,token));
            token.ThrowIfCancellationRequested();
            var options=profile.Options();
            var next=new ReplayTimeline(info,c=>new NetworkAnalysis(c,options));
            try { playback=await Task.Run(()=>next.Advance(0,step:true,token:token)); }
            catch { next.Dispose(); throw; }
            sessionProfile=profile;
            timeline=next;
            replayArchive=context;
            _=IndexRecording(next,options);
            AdjustChrome();
            replay.Visible=true;
            PresentReplay();
            PlayTick();
            Message(context.Blocked?context.Note:info.WarningCount>0?string.Join("  ",info.Warnings):
                info.Count==0?"Empty recording.":$"Ready · {info.Count:N0} frames · Use Play or Step. Tools includes comparison and range export.",context.Blocked||info.WarningCount>0);
        });
    }

    async Task IndexRecording(ReplayTimeline current,AnalysisOptions options)
    {
        using var cts=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        indexing=cts;
        replay.SetMarkers([],0,0,true);
        try
        {
            var info=current.Info;
            var index=await Task.Run(()=>ReplayIndex.Build(info,options,cts.Token));
            if (closing || cts.IsCancellationRequested || timeline!=current) return;
            replayIndex=index;
            replay.SetMarkers(index.Markers.Select(m=>(m.Ticks/(double)Math.Max(1L,info.Duration),m.Gap)).ToArray(),index.Total,index.Gaps);
            if (index.Markers.Count<index.Total)
                Message($"Only the first {index.Markers.Count:N0} finding markers are shown.",true);
        }
        catch(OperationCanceledException) { }
        catch(Exception ex)
        {
            if (closing || timeline!=current) return;
            replay.SetMarkers([],0,0);
            Message("Finding index unavailable. "+ex.Message,true);
        }
        finally { if (indexing==cts) indexing=null; }
    }

    async Task ExportVisible(IReadOnlyList<Frame> frames)
    {
        using var save=new SaveFileDialog { Filter="Traffic log|*.csv",FileName="frames.csv",
            Title="Save raw traffic · may include locations and identities" };
        if(save.ShowDialog(this)!=DialogResult.OK) return;
        var input=timeline?.Info.Path??capture?.Latest.Recording.Path??"";
        var path=save.FileName;
        ProtectBaseline(path);
        long frequency=timeline!=null ? TimeSpan.TicksPerSecond : SystemClock.Instance.Frequency;
        await Task.Run(()=>LogTools.ExportSelection(path,frames,input,frequency));
        Message($"Exported {frames.Count:N0} frames · elapsed time rebased to selection");
    }
}
