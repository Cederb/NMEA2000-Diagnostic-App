using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    readonly Panel mediaStrip=new(){Name="fleetMediaStrip",Dock=DockStyle.Top,Margin=Padding.Empty,Visible=false};
    readonly Label mediaState=Line("fleetMediaState");
    Button mediaOpen=null!,mediaStop=null!,mediaDismiss=null!;
    MediaWindow? mediaWindow;
    MediaDelays? measuredMediaDelay;
    MediaFeed? feed;
    MediaWriter? mediaWriter;
    MediaArchive? recordingMedia;
    MediaAccess? grantMedia;
    Task mediaClosing=Task.CompletedTask;
    bool includeMedia,mediaAttached;
    string mediaNote="";
    bool mediaWarning;
    int playbackMask;
    int MediaMask=>feed?.Active??playbackMask;
    static string TrackNames(int mask)=>mask switch {1=>"Camera",2=>"Microphone",3=>"Camera + microphone",_=>"Media"};
    internal IMediaSource? MediaSource=>feed?.Preview as IMediaSource??recordingMedia;
    internal MediaAccess? SharedTracks()
    {
        if(grantMedia is not {} access || !access.Valid())return null;
        int mask=MediaMask;
        bool video=access.Video&&(mask&1)!=0,audio=access.Audio&&(mask&2)!=0;
        return video||audio?access with {Video=video,Audio=audio,Cursor=access.Live?null:run.Now}:null;
    }
    void RevokeMedia()
    {
        Volatile.Write(ref grantMedia,null);
        feed?.Revoke();
    }
    void GrantMedia(bool camera,bool microphone)
    {
        int mask=(camera?1:0)|(microphone?2:0);
        if(mask==0)return;
        if((MediaMask&mask)!=mask)throw new InvalidOperationException("The selected source has stopped.");
        DateTime from;
        IMediaSource source;
        if(feed!=null)source=feed.Grant(mask,out from);
        else if(recordingMedia!=null && replay!=null){source=recordingMedia;from=replay.Start;}
        else throw new InvalidOperationException("Open a recording or start preview first.");
        string id=Guid.NewGuid().ToString("N");
        Volatile.Write(ref grantMedia,new(id,source,feed!=null,from,camera,microphone,null,
            ()=>Volatile.Read(ref grantMedia)?.StreamId==id,feed?.VideoDelayMs??recordingMedia?.VideoDelayMs??0,feed?.AudioDelayMs??recordingMedia?.AudioDelayMs??0));
    }

    void ConfigureMedia()
    {
        mediaStrip.Height=P(39);mediaStrip.Padding=operationStrip.Padding;
        mediaStrip.Controls.Add(mediaState);
        mediaStrip.Controls.Add(mediaOpen=ViewUi.Button("fleetMedia","View media…",OpenMedia));
        mediaStrip.Controls.Add(mediaStop=ViewUi.Button("fleetMediaStop","Stop media",()=>_ = StopMediaAsync()));
        mediaStrip.Controls.Add(mediaDismiss=ViewUi.Button("fleetMediaDismiss","Dismiss",()=>{mediaNote="";mediaWarning=false;UpdateMedia();}));
        mediaOpen.Dock=mediaStop.Dock=mediaDismiss.Dock=DockStyle.Right;
        tips.SetToolTip(mediaStop,"Stop camera, microphone and media sharing. Bus recording continues.");
    }
    Button ModalMediaStop(string name)
    {
        var b=ViewUi.Button(name,"Stop media",()=>_ = StopMediaAsync());
        style.StyleButton(b);b.ForeColor=b.FlatAppearance.BorderColor=style.Error;
        b.Visible=feed!=null;
        b.Click+=(_,_)=>b.Visible=false;
        return b;
    }
    void StyleMedia()
    {
        foreach(var b in new[]{mediaOpen,mediaStop,mediaDismiss})style.StyleButton(b);
        mediaStrip.BackColor=style.Tint;
        mediaStop.ForeColor=mediaStop.FlatAppearance.BorderColor=style.Error;
    }
    void UpdateMedia()
    {
        if(mediaOpen==null||IsDisposed)return;
        bool live=feed!=null,ending=!mediaClosing.IsCompleted;
        int watched=WatchingMedia;
        mediaStrip.Visible=live||ending||recordingMedia!=null||mediaNote!="";
        if(!mediaStrip.Visible)return;
        mediaStop.Visible=live;
        mediaDismiss.Visible=!live&&!ending&&recordingMedia==null;
        mediaOpen.Visible=!mediaDismiss.Visible;
        var progress=mediaWriter?.Progress;
        var health=feed?.HealthWarning??"";
        bool failed=mediaWarning||health!=""||progress?.Dropped>0||progress?.Gaps>0||progress?.Fault!=null||feed?.Error.Length>0||recordingMedia?.Incomplete==true;
        string label=ending?"Stopping media…":live?(
            progress?.Fault!=null?(watched==0?"Media write failed · preview only":"Continuous media write failed"):
            progress!=null?$"REC · {TrackNames(MediaMask)} · {progress.Saved:N0} samples · {progress.Bytes/1048576d:N1} MiB"+
                (progress.Dropped>0?$" · {progress.Dropped:N0} dropped":"")+(progress.Gaps>0?$" · {progress.Gaps:N0} gaps":""):
            MediaMask==0?"Feeds stopped":$"LIVE · {TrackNames(MediaMask)}"+(includeMedia?" · include in next recording":watched==0?" · preview only":"")):
            recordingMedia!=null?"Replay · "+TrackNames(MediaMask)+(recordingMedia.Incomplete?" · incomplete":""):mediaNote;
        if(watched!=0)label="Flight recorder · "+TrackNames(watched).ToLowerInvariant()+"   ·   "+label;
        if(live&&feed!.Error!="")label+=" · Device stopped";
        else if(health!="")label+=" · "+health;
        if(mediaWarning&&(recordingMedia!=null||live))label+=" · "+mediaNote;
        if(SharedTracks() is {} access)label="AI access to "+TrackNames((access.Video?1:0)|(access.Audio?2:0)).ToLowerInvariant()+"   ·   "+label;
        mediaState.Text=mediaState.AccessibleName=label;
        mediaState.ForeColor=failed?style.Error:style.Ink;
        string detail=progress?.Fault??(live&&feed!.Error!=""?feed.Error:mediaNote);
        tips.SetToolTip(mediaState,detail!=""?detail:label);
    }

    internal void OpenMedia()
    {
        if(closing)return;
        if(mediaWindow==null||mediaWindow.IsDisposed)
        {
            mediaWindow=new(this);
            mediaWindow.Show(this);
        }
        else {mediaWindow.WindowState=FormWindowState.Normal;mediaWindow.Activate();}
    }
    internal void StartMedia(MediaDevice[] devices,bool include,int videoDelay,int audioDelay,
        Func<MediaDevice,MediaClock,Action<MediaSample>,CancellationToken,Task> runDevice)
    {
        if(closing||busy||finalizing||feed!=null||replay!=null||!mediaClosing.IsCompleted)
            throw new InvalidOperationException("Return to a live workspace and wait for previous sources to close.");
        if(writer!=null&&mediaAttached&&include)throw new InvalidOperationException("Start a new file to include another media session.");
        feed=new(devices,videoDelay,audioDelay,runDevice);
        includeMedia=include;mediaNote="";mediaWarning=false;
        Activity("Media","Start",TrackNames(MediaMask)+(include?" · include in recording":" · preview only"));
        if(writer!=null)AttachMedia(writer,recordingPath);
        UpdateMedia();
    }
    void AttachMedia(MarineWriter file,string path)
    {
        if(!includeMedia||feed==null||mediaAttached)return;
        try
        {
            int mask=MediaMask;
            if(mask==0)throw new IOException("No media devices are active.");
            file.ExpectMedia(mask);
            mediaAttached=true;
            mediaWriter=new(path,file.RunId,feed.VideoDelayMs,feed.AudioDelayMs);
            feed.Bind(mediaWriter);
            Activity("Media","Record",TrackNames(mask));
        }
        catch(Exception ex)
        {
            includeMedia=false;mediaWarning=true;
            mediaNote="Media unavailable · "+ex.GetBaseException().Message;
            Activity("Media","Write failed","Bus recording continues");
        }
    }
    internal Task StopMediaAsync()
    {
        if(feed==null)return mediaClosing;
        var source=feed;
        var sink=mediaWriter;
        RevokeMedia();
        feed=null;mediaWriter=null;includeMedia=false;
        var shutdown=source.StopAsync();
        mediaClosing=FinishMediaAsync(shutdown,sink);
        UpdateMedia();
        return mediaClosing;
    }
    async Task FinishMediaAsync(Task shutdown,MediaWriter? sink)
    {
        try
        {
            if(sink!=null)
            {
                await sink.FinishAsync();
                var p=sink.Progress;
                mediaWarning=p.Dropped>0||p.Gaps>0||p.Saved==0;
                mediaNote=$"Media saved · {p.Saved:N0} samples · {p.Gaps:N0} gaps · {p.Dropped:N0} dropped";
            }
            await shutdown;
        }
        catch(Exception e)
        {
            mediaWarning=true;
            mediaNote="Media incomplete · "+e.GetBaseException().Message;
            try {await shutdown;}catch(Exception){}
        }
        if(!IsDisposed&&!Disposing)Activity("Media",mediaWarning?"Check recording":"Stop",sink==null?"Devices closed":"Media file closed");
    }

    void ClearRecordedMedia()
    {
        RevokeMedia();
        mediaWindow?.ClearPreview();
        recordingMedia?.Dispose();recordingMedia=null;playbackMask=0;
        if(feed==null){mediaNote="";mediaWarning=false;}
    }
    async Task LoadRecordedMedia(MarineArchiveInfo info)
    {
        if(info.MediaMask==0||info.RunId==Guid.Empty)return;
        try
        {
            var archive=await Task.Run(()=>MediaArchive.Open(info.Path,info.RunId,lifetime.Token),lifetime.Token);
            if(closing){archive?.Dispose();return;}
            if(archive==null)throw new IOException("Keep the .marine.media file beside its original recording.");
            recordingMedia=archive;
            playbackMask=info.MediaMask&((archive.Track(MediaKind.Video)!=null?1:0)|(archive.Track(MediaKind.Audio)!=null?2:0));
            long lost=0,gaps=0;
            foreach(var kind in new[]{MediaKind.Audio,MediaKind.Video})
                if(archive.Track(kind) is {} track){lost+=track.Dropped;gaps+=track.Gaps;}
            if(lost!=0||gaps!=0){mediaWarning=true;mediaNote=$"{gaps:N0} gaps · {lost:N0} dropped";}
            if(playbackMask!=info.MediaMask){mediaWarning=true;mediaNote="One or more expected tracks are missing.";}
        }
        catch(OperationCanceledException){throw;}
        catch(Exception e){mediaWarning=true;mediaNote="Media unavailable · "+e.GetBaseException().Message;}
    }
}
