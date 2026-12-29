using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class MediaIntegrationTests
{
    internal static void Run()
    {
        var ring=new MediaRing();
        DateTime time=DateTime.UtcNow;
        for(int i=1;i<=110;i++)
            ring.Push(new(MediaKind.Audio,i,time.AddMilliseconds(i*100),100,new byte[3200],i==15));
        Check(ring.Next(MediaKind.Audio,0)?.Sequence==11&&ring.Track(MediaKind.Audio)?.Count==100,"Retention");
        Check(MediaReview.Clip(ring,time.AddMilliseconds(1350)).Length==44+4800,"Clip crosses a gap or starts too early");
        Check(MediaReview.Current(ring,MediaKind.Audio,time.AddSeconds(12),false)==null,"Stale playback audio");
        var level=MediaAudio.Level([0,128,255,127,0,0]);
        Check(level.Peak==1&&level.Rms>0.8&&level.Clipped==2,"PCM clipping");
        using var form=MarineCentre.Desktop(false);
        form.ShowInTaskbar=false;form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-27000,-27000);
        Exception? error=null;
        form.Shown+=(_,_)=>form.BeginInvoke(new Action(async()=>{
            try {await Exercise(form);}
            catch(Exception e){error=e;}
            finally {form.Close();}
        }));
        Application.Run(form);
        if(error!=null)throw new Exception("Synchronized camera and microphone",error);
    }

    static async Task Exercise(MarineCentre form)
    {
        form.Size=form.MinimumSize;
        T Find<T>(Control parent,string name) where T:Control=>(T)parent.Controls.Find(name,true).Single();
        async Task Until(Func<bool> done,string reason)
        {
            var watch=Stopwatch.StartNew();
            while(!done()&&watch.Elapsed.TotalSeconds<12)await Task.Delay(35);
            Check(done(),reason+" · "+Find<Label>(form,"fleetMediaState").Text+" · "+Find<Label>(form,"fleetStatus").Text);
        }
        form.OpenMedia();
        var view=form.OwnedForms.Single(f=>f.Name=="mediaWindow");
        view.Location=new(-26000,-26000);
        await Task.Delay(150);
        Check(!Find<Button>(view,"mediaStart").Enabled&&form.MediaSource==null,"Opened unselected device");
        Check(Find<Button>(view,"mediaList").Enabled&&Find<Button>(view,"mediaLicense").Visible,"Bundled device workflow");
        VesselWorkspaceTests.Render(view,"preview54-setup");
        string path=FFmpegBundle.Prepare(Runner.OutputDirectory);
        Task Generate(MediaDevice device,MediaClock clock,Action<MediaSample> emit,CancellationToken cancel)=>
            MediaCapture.SimulateAsync(path,device.Kind,clock,emit,cancel);
        MediaDevice camera=new(MediaKind.Video,"Generated color","synthetic"),mic=new(MediaKind.Audio,"Generated tone","synthetic");
        // A failed camera must not interrupt the independent microphone worker.
        form.StartMedia([camera,mic],false,0,0,(device,clock,emit,token)=>{
            if(device==camera)throw new IOException("Synthetic camera unavailable");
            emit(new(MediaKind.Audio,1,clock.UtcNow,100,new byte[3200]));
            return Task.Delay(Timeout.Infinite,token);
        });
        await Until(()=>form.MediaSource?.Track(MediaKind.Audio)!=null&&Find<Label>(form,"fleetMediaState").Text.Contains("Device stopped"),"Isolated camera failure");
        form.ShareRun(false,false,false,true);
        var standalone=form.SharedTracks()!;
        Check(standalone.Audio&&!standalone.Video&&standalone.Live,"Standalone microphone grant");
        await form.StopMediaAsync();
        Check(!standalone.Valid(),"Standalone media grant survived stop");
        form.StartMedia([camera,mic],true,5,10,Generate);
        Check(form.SharedTracks()==null,"New device inherited a grant");
        var source=form.MediaSource!;
        await Until(()=>source.Track(MediaKind.Video)?.Count>3&&source.Track(MediaKind.Audio)?.Count>3,"Generated signals");
        Check(form.SharedTracks()==null,"Auto-grant");
        int port;
        using(var lease=new UdpClient(new IPEndPoint(IPAddress.Loopback,0)))port=((IPEndPoint)lease.Client.LocalEndPoint!).Port;
        var endpoint=new InputOptions("Instrument","nmea0183","UDP","127.0.0.1",port,0);
        string file=Path.Combine(Runner.OutputDirectory,"sync53.marine");
        form.StartSingle(endpoint,file);
        var input=form.Connections.Single();
        await Until(()=>input.Status!="Opening"&&Find<Button>(form,"fleetReceiverHealth").Text.Contains("Waiting"),"UDP ready");
        using var sender=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        async Task Send(string body)=>await sender.SendAsync(Encoding.ASCII.GetBytes("$"+body+"*"+SentenceDecoder.Checksum(body)),new IPEndPoint(IPAddress.Loopback,port));
        await Send("IIHDT,17.2,T");
        await Until(()=>input.Count==1,"First reading");
        Check(source==form.MediaSource,"Bus start discarded preview");
        string instance=Guid.NewGuid().ToString("N");
        Task<AgentReply> Call(string name,object args)=>AgentBridge.Send(form.ShareAddress!,
            new AgentCall("marine_media_"+name,JsonSerializer.SerializeToElement(args)){Instance=instance},default);
        form.ShareRun(true,true);
        var denied=await Call("status",new{});
        Check(!denied.Failed&&!denied.Body.GetProperty("data").GetProperty("shared").GetBoolean(),"Control or private access included media · "+denied.Body);
        form.ShareRun(false,false,true,true);
        var live=form.SharedTracks()!;
        Check(live.Live&&live.Source!=source&&live.Video&&live.Audio,"Live grant");
        await Until(()=>live.Source.Track(MediaKind.Video)?.Count>=3&&live.Source.Track(MediaKind.Audio)?.Count>=3,"Shared tracks");
        Check(live.Source.Track(MediaKind.Audio)!.Start>=live.Start&&live.Source.Track(MediaKind.Video)!.Start>=live.Start,"Pre-consent leak");
        var status=await Call("status",new{});
        var runId=status.Body.GetProperty("runId").GetString();
        var streamId=status.Body.GetProperty("data").GetProperty("streamId").GetString();
        var frame=await Call("frame",new{runId,streamId,afterSequence=0});
        var audio=await Call("audio",new{runId,streamId,afterSequence=0,blocks=2});
        Check(frame.Media is [255,216,..]&&audio.Media is [82,73,70,70,..],"Desktop bridge media · "+frame.Body+" · "+audio.Body);
        var cursor=frame.Body.GetProperty("data").GetProperty("nextSequence").GetInt64();
        var next=await Call("frame",new{runId,streamId,afterSequence=cursor});
        Check(next.Media!=null&&next.Body.GetProperty("data").GetProperty("sequence").GetInt64()>cursor,"Frame cursor");
        await Send("IIHDT,36.8,T");
        await Until(()=>Find<PictureBox>(view,"mediaFrame").Image!=null&&input.Count==2,"Live preview");
        var health=await Call("health",new{runId,streamId});
        Check(!health.Failed&&health.Media==null&&health.Body.GetProperty("data").GetProperty("health")
            .GetProperty("audio").GetProperty("blocks").GetInt32()>0,"Live health on granted tracks");
        Check((await Call("health",new{runId,streamId,seconds=.1})).Failed,"Live health accepted a replay cursor");
        var traffic=await AgentBridge.Send(form.ShareAddress!,new AgentCall("marine_traffic",
            JsonSerializer.SerializeToElement(new{runId,limit=2})){Instance=instance},default);
        var wires=traffic.Body.GetProperty("data").GetProperty("items");
        var network=wires[0].GetProperty("network").GetString();
        Check((await Call("at_packet",new{runId,streamId,network,sequence=wires[1].GetProperty("sequence").GetInt64()})).Failed,
            "A packet before consent resolved to live media");
        await Task.Delay(250);
        var paired=await Call("at_packet",new{runId,streamId,network,sequence=wires[0].GetProperty("sequence").GetInt64()});
        Check(!paired.Failed&&paired.Media==null&&paired.Body.GetProperty("data").GetProperty("packetUtc").GetDateTime()==
            wires[0].GetProperty("utc").GetDateTime(),"Correlated packet clock");
        VesselWorkspaceTests.Render(view,"media53-live");
        VesselWorkspaceTests.Render(form,"media53-workspace");
        await Task.Delay(1250);
        await Send("IIHDT,61.5,T");
        await Until(()=>input.Count==3,"Last reading");
        await Task.Delay(250);
        Find<Button>(form,"fleetRecord").PerformClick();
        await Until(()=>Find<Button>(form,"fleetRecord").Enabled&&Find<Button>(form,"fleetRecord").Text.Contains("Start"),"Save");
        Check(input.Open&&form.MediaSource==null&&!live.Valid(),"Recording stop leaked camera or revoked bus");
        Check((await Call("frame",new{runId,streamId})).Failed,"Old grant active");
        Check((await Call("health",new{runId,streamId})).Failed,"Health survived stop");
        await form.StopConnection(input);
        var info=MarineArchive.Inspect(file);
        Check(info.Packets==3&&info.MediaMask==3&&File.Exists(file+".media"),"Bus manifest");
        using(var stored=MediaArchive.Open(file,info.RunId)!)
        {
            Check(!stored.Incomplete&&stored.VideoDelayMs==5&&stored.AudioDelayMs==10,"Calibration metadata");
            foreach(var kind in new[]{MediaKind.Audio,MediaKind.Video})
            {
                var t=stored.Track(kind);
                Check(t!=null&&t.Count>=10&&t.FirstSequence>1&&t.Start<=info.Start.AddMilliseconds(400)&&t.End>=info.End.AddMilliseconds(-400),"Common timeline "+kind+" "+t);
            }
            Check(stored.At(MediaKind.Video,live.Start)!=null,"Media clock alignment");
        }
        form.OpenRecordingPaths([file]);
        await Until(()=>Find<Button>(form,"fleetOpen").Enabled&&form.MediaSource is MediaArchive,"Open companion");
        form.MoveTo(.5);
        await Until(()=>Find<Button>(form,"fleetOpen").Enabled&&Find<PictureBox>(view,"mediaFrame").Image!=null&&Find<Button>(view,"mediaListen").Enabled,"Paused review");
        VesselWorkspaceTests.Render(view,"media53-replay");
        using(var settings=new MarineCentre.AgentAccess(ViewStyle.For(false),form))
        {
            settings.StartPosition=FormStartPosition.Manual;settings.Location=new(-26000,-26000);
            settings.ShowInTaskbar=false;settings.Show(form);
            var shareVideo=Find<CheckBox>(settings,"allowCamera");
            var shareAudio=Find<CheckBox>(settings,"allowMicrophone");
            Check(!shareVideo.Checked&&!shareAudio.Checked&&shareVideo.Text.Contains("recorded"),"Media sharing persisted");
            shareAudio.Checked=true;
            VesselWorkspaceTests.Render(settings,"media53-consent");
            Find<Button>(settings,"agentToggle").PerformClick();
            settings.Close();
        }
        var playback=form.SharedTracks()!;
        Check(!playback.Live&&playback.Audio&&!playback.Video&&playback.StreamId!=streamId,"Recording grant");
        var check=await Call("status",new{});
        runId=check.Body.GetProperty("runId").GetString();streamId=playback.StreamId;
        Check((await Call("frame",new{runId,streamId})).Failed,"Camera escaped microphone grant");
        var response=await Call("audio",new{runId,streamId});
        Check(response.Media!=null&&response.Body.GetProperty("data").GetProperty("offsetMs").GetDouble() is >-100 and <=0,"Cursor audio · "+response.Body);
        form.MoveTo(.25);
        await Until(()=>Find<Button>(form,"fleetOpen").Enabled&&form.SharedTracks()?.Cursor<playback.Cursor,"Reverse seek");
        form.StartExample(false);
        await Until(()=>Find<Button>(form,"fleetOpen").Enabled&&form.MediaSource==null,"Clear on source change");
        Check(!playback.Valid()&&form.ShareAddress==null,"Source change retained media grant");
        File.Move(file+".media",file+".removed");
        form.OpenRecordingPaths([file]);
        await Until(()=>Find<Button>(form,"fleetOpen").Enabled&&Find<Label>(form,"fleetMediaState").Text.Contains("unavailable"),"Missing companion warning");
        Check(form.MediaSource==null&&Find<Button>(form,"fleetPlay").Enabled,"Missing media blocked bus review");
        var trace=MediaGaugeExample.Create();
        form.OpenRecordingPaths([trace],cursor:MediaGaugeExample.Start.AddMilliseconds(4875));
        await Until(()=>Find<Button>(form,"fleetOpen").Enabled&&Find<PictureBox>(view,"mediaFrame").Image!=null&&
            Find<Label>(view,"mediaTime").Text.Contains("Frame 49 ")&&Find<Button>(view,"mediaListen").Enabled,"Synthetic response");
        VesselWorkspaceTests.Render(view,"media53-heading");
        form.ShareRun(true,false,true,true);
        var gauge=await Call("status",new{});
        runId=gauge.Body.GetProperty("runId").GetString();
        streamId=form.SharedTracks()!.StreamId;
        var edge=await Call("audio",new{runId,streamId,seconds=4.8,blocks=1});
        var hit=edge.Body.GetProperty("data");
        Check(hit.GetProperty("sequence").GetInt64()==49&&hit.GetProperty("offsetMs").GetDouble()==0&&
            hit.GetProperty("levels").GetProperty("peak").GetDouble()>0.15,"Fractional MCP boundary selected previous sample");
        var seek=await AgentBridge.Send(form.ShareAddress!,new AgentCall("marine_seek",JsonSerializer.SerializeToElement(new{runId,seconds=4.8})){Instance=instance},default);
        Check(!seek.Failed,"Could not seek to alarm");
        await Until(()=>Find<Button>(form,"fleetOpen").Enabled&&form.SharedTracks()?.Cursor==MediaGaugeExample.Start.AddMilliseconds(4800),"Fractional seek");
        var atCursor=await Call("frame",new{runId,streamId,metadataOnly=true});
        Check(atCursor.Body.GetProperty("data").GetProperty("sequence").GetInt64()==49,"Alarm frame at seek");
        var atAlarm=await Call("health",new{runId,streamId,seconds=4.95});
        Check(!atAlarm.Failed&&atAlarm.Body.GetProperty("data").GetProperty("health").GetProperty("audio")
            .GetProperty("dominantHz").GetDouble()>100,"Alarm tone missing at replay cursor");
        var tone=await Call("event",new{runId,streamId,seconds=5.1,kind="tone",threshold=.1,frequencyHz=880,windowMs=1000});
        Check(!tone.Failed&&tone.Media==null&&tone.Body.GetProperty("data").GetProperty("sampleUtc").GetDateTime()==
            MediaGaugeExample.Start.AddMilliseconds(4800),"Shared alarm onset");
        var wrongTone=await Call("event",new{runId,streamId,seconds=5.1,kind="tone",threshold=.1,frequencyHz=1500,windowMs=1000});
        Check(!wrongTone.Failed&&wrongTone.Body.GetProperty("data").GetProperty("state").GetString()=="no_match","Unrelated tone reported");
        view.Close();
    }
}
