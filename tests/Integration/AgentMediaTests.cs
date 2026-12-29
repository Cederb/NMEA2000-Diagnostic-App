using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class AgentMediaTests
{
    static AgentCall Call(string name,object? args=null)=>new("marine_"+name,JsonSerializer.SerializeToElement(args??new{}));
    static JsonElement Data(AgentReply reply)
    {
        Check(!reply.Failed,reply.Body.GetRawText());
        return reply.Body.GetProperty("data");
    }
    static string? Error(AgentReply reply)=>reply.Failed?reply.Body.GetProperty("code").GetString():null;
    internal static void Run()=>Task.Run(async()=>
    {
        var path=Path.Combine(Directory.CreateDirectory(Path.Combine(Runner.OutputDirectory,"agent-media")).FullName,"synthetic.marine");
        var image=Frame(Color.Teal);
        await Fixture(path,image);
        Offline(path,image);
        await Live(image);
        await Wire(image);
    }).WaitAsync(TimeSpan.FromSeconds(35)).GetAwaiter().GetResult();

    static byte[] Frame(Color color)
    {
        using var buffer=new MemoryStream();
        using var image=new Bitmap(640,360);
        using(var g=Graphics.FromImage(image))g.Clear(color);
        image.Save(buffer,ImageFormat.Jpeg);
        return buffer.ToArray();
    }

    // Both the unit suite and build/Test-McpMedia.ps1 use this generated recording.
    static async Task Fixture(string path,byte[] image)
    {
        using var bus=new MarineWriter(path);
        bus.ExpectMedia(3);
        using var writer=new MediaWriter(path,bus.RunId,80,40);
        byte[] other=Frame(Color.Orange);
        var start=new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc);
        byte[] tone=new byte[3200];
        for(int i=0;i<1600;i++)
        {
            short value=(short)(16384*Math.Sin(Math.PI*i/8));
            tone[2*i]=(byte)value;tone[2*i+1]=(byte)(value>>8);
        }
        for(int i=0;i<=10;i++)
        {
            var utc=start.AddMilliseconds(100*i);
            bus.Append(new MarinePacket("Hidden boat","nmea2000",i+1,utc,[(byte)i,0,(byte)(10+i),255,127,255,127,252]){CanId=0x09F11228});
            if(i is >=3 and <7)continue;
            writer.Offer(new(MediaKind.Video,i+11,utc,100,i<3?image:other));
            writer.Offer(new(MediaKind.Audio,i+11,utc,100,i<3?tone:new byte[3200]));
        }
        await bus.FinishAsync();
        await writer.FinishAsync();
        Check(writer.Progress.Saved==14 && writer.Progress.Fault==null,"Synthetic media not saved");
    }

    static void Offline(string path,byte[] image)
    {
        foreach(string[] flags in new string[][]{
            ["--media-video"],["--media-audio","--attach",Guid.NewGuid().ToString("N")],
            ["--media-video","--capture",path,"--capture",path],
            ["--media-audio","--capture",path+".index.json"],["--media-video","--media-video","--capture",path]})
        {
            bool rejected=false;
            try {AgentOptions.Parse(["--mcp",..flags]);}catch(ArgumentException){rejected=true;}
            Check(rejected,"Invalid media options accepted");
        }
        foreach(string? flag in new string?[]{null,"--media-video","--media-audio"})
        {
            var session=new AgentSession(AgentOptions.Parse(flag==null?["--mcp","--capture",path,"--private"]:["--mcp","--capture",path,flag]));
            AgentReply Do(string name,object? args=null)=>session.Execute(Call(name,args),default);
            try
            {
                var open=Data(Do("open",new{source="captures"}));
                string runId=session.RunId;
                var status=Data(Do("media_status"));
                bool enabled=flag!=null,video=flag=="--media-video";
                Check(status.GetProperty("shared").GetBoolean()==enabled &&
                    open.GetProperty("permissions").GetProperty("canReadMedia").GetBoolean()==enabled &&
                    status.GetProperty("tracks").GetArrayLength()==(enabled?1:0) &&
                    !status.GetRawText().Contains("Hidden boat")&&!status.GetRawText().Contains("synthetic.marine"),"Offline media minimization");
                string streamId=enabled?status.GetProperty("streamId").GetString()!:"withheld";
                Check(Error(Do(video?"media_audio":"media_frame",new{runId,streamId}))=="permission","Track separation");
                if(!enabled)
                {
                    Check(Error(Do("media_health",new{runId,streamId}))=="permission" &&
                        Error(Do("media_at_packet",new{runId,streamId,network="n1",sequence=1}))=="permission","Media evidence requires a separate grant");
                    continue;
                }
                var packet=Data(Do("traffic")).GetProperty("items")[0];
                var network=packet.GetProperty("network").GetString();
                var sequence=packet.GetProperty("sequence").GetInt64();
                var related=Do("media_at_packet",new{runId,streamId,network,sequence});
                var match=Data(related);
                var shown=match.GetProperty(video?"video":"audio");
                Check(related.Media==null && shown.GetProperty("sequence").GetInt64()==11 &&
                    !shown.GetProperty("payloadIncluded").GetBoolean() && shown.GetProperty("offsetMs").GetDouble()==0 &&
                    match.GetProperty(video?"audio":"video").ValueKind==JsonValueKind.Null,"Correlate only granted media with packet UTC");
                Check(Error(Do("media_at_packet",new{runId,streamId,network,sequence=9999}))=="packet_evicted","Missing packet");
                var healthReply=Do("media_health",new{runId,streamId,seconds=.24});
                var health=Data(healthReply).GetProperty("health");
                Check(healthReply.Media==null && health.GetProperty(video?"audio":"video").ValueKind==JsonValueKind.Null &&
                    !health.GetRawText().Contains("Hidden boat"),"Media health scope");
                Check(Error(Do("media_health",new{runId,streamId="wrong"}))=="stale_stream","Media health requires current grant");
                var track=status.GetProperty("tracks")[0];
                Check(track.GetProperty("correctedDelayMs").GetInt32()==(video?80:40) &&
                    track.GetProperty("gaps").GetInt64()==1 && track.GetProperty("dropped").GetInt64()==4,
                    "Calibration, discontinuities and dropped counts must be separate");
                string tool=video?"media_frame":"media_audio";
                Check(Error(Do(tool,new{runId,streamId="wrong"}))=="stale_stream" &&
                    Error(Do(tool,new{runId="wrong",streamId}))=="stale_run" &&
                    Error(Do(tool,new{runId,streamId,seconds=0,afterSequence=10}))=="invalid_arguments" &&
                    Error(Do(tool,new{runId,streamId,seconds=0,path}))=="invalid_arguments" &&
                    Error(Do(tool,new{runId}))=="invalid_arguments","Media grant and scope validation");
                var first=Do(tool,new{runId,streamId,seconds=.045});
                var info=Data(first);
                Check(info.GetProperty("offsetMs").GetDouble()==-45 && info.GetProperty("sequence").GetInt64()==11 &&
                    Data(Do("status")).GetProperty("permissions").GetProperty("canReadRaw").GetBoolean()==false,"Media time and independent permissions");
                if(video)Check(first.Media!.SequenceEqual(image),"Frame bytes");
                else
                {
                    Check(first.Media!.Length==44+3*3200 && first.Media.AsSpan(0,4).SequenceEqual("RIFF"u8) &&
                        info.GetProperty("levels").GetProperty("peak").GetDouble()==.5 && info.GetProperty("gap").GetBoolean(),
                        "WAV lengths, levels and gap cutoff");
                    Check(Error(Do(tool,new{runId,streamId,blocks=31}))=="invalid_arguments","Audio window cap");
                }
                var gap=Do(tool,new{runId,streamId,seconds=.55});
                Check(Data(gap).GetProperty("state").GetString()=="gap" && gap.Media==null,"Suppressed stale media");
                Data(Do("seek",new{runId,seconds=.71}));
                var later=Do(tool,new{runId,streamId,metadataOnly=true});
                Check(Data(later).GetProperty("sequence").GetInt64()==18 && later.Media==null,"Replay cursor metadata only");
                var resumed=Data(Do(tool,new{runId,streamId,afterSequence=13}));
                Check(resumed.GetProperty("skipped").GetInt32()==4 && resumed.GetProperty("gap").GetBoolean(),"Recording gap accounting");
                Data(Do("open",new{source="captures",alignStarts=true}));
                Check(!Data(Do("media_status")).GetProperty("shared").GetBoolean(),"Aligned recordings cannot reuse original media");
                Data(Do("open",new{source="captures"}));
                Check(Error(Do(tool,new{runId=session.RunId,streamId}))=="stale_stream","Reopened recording requires new grant ID");
                Data(Do("open",new{source="demo"}));
                Check(!Data(Do("media_status")).GetProperty("shared").GetBoolean(),"Simulation cannot inherit recording grant");
            }
            finally {session.CloseMedia();}
        }
    }

    sealed class ChangingSource(MediaRing ring,Action changed) : IMediaSource
    {
        public MediaTrack? Track(MediaKind kind)=>ring.Track(kind);
        public MediaSample? At(MediaKind kind,DateTime utc)=>ring.At(kind,utc);
        public MediaSample? Next(MediaKind kind,long afterSequence){changed();return ring.Next(kind,afterSequence);}
    }

    static async Task Live(byte[] image)
    {
        var ring=new MediaRing();
        var start=DateTime.UtcNow.AddSeconds(-5);
        string streamId=Guid.NewGuid().ToString("N");
        MediaAccess? grant=new(streamId,ring,true,start,true,false,null,()=>true);
        var session=new AgentSession(new([]),new MarineRun()){SharedMedia=()=>grant};
        string runId=session.RunId;
        AgentReply Read(long afterSequence)=>session.Execute(Call("media_frame",new{runId,streamId,afterSequence}),default);
        Check(Data(Read(0)).GetProperty("state").GetString()=="waiting","No live samples yet");
        for(int i=1;i<=35;i++)ring.Push(new(MediaKind.Video,i,start.AddMilliseconds(100*i),100,image));
        var overrun=Data(Read(1));
        Check(overrun.GetProperty("skipped").GetInt32()==2 && overrun.GetProperty("nextSequence").GetInt32()==4 &&
            overrun.GetProperty("hasMore").GetBoolean(),"Overrun cursor");
        Check(Data(Read(35)).GetProperty("state").GetString()=="waiting" && Error(Read(36))=="cursor_ahead","Live cursor bounds");
        var stale=session.Execute(Call("media_frame",new{runId,streamId}),default);
        Check(Data(stale).GetProperty("state").GetString()=="gap" && stale.Media==null,"Stalled feed");
        Check(Error(session.Execute(Call("media_frame",new{runId,streamId,seconds=.1}),default))=="invalid_time","Live cannot use replay seconds");
        grant=grant with {Start=start.AddSeconds(1)};
        Check(Read(1).Media==null,"Live samples before consent are unavailable");
        grant=grant with {Start=start};
        bool valid=true;
        grant=grant with {Source=new ChangingSource(ring,()=>valid=false),Valid=()=>valid};
        var revoked=await session.ExecuteMediaAsync(Call("media_frame",new{runId,streamId,afterSequence=1}),default);
        Check(Error(revoked)=="permission" && revoked.Media==null,"Grant revoked in flight");
        grant=null;
        Check(Error(Read(1))=="permission","Grant revoked");
        Check(Enumerable.Range(0,20).Any(_=>Error(Read(1))=="rate_limit"),"Bounded poll budget");
    }

    static async Task Wire(byte[] image)
    {
        var ring=new MediaRing();
        var start=DateTime.UtcNow;
        // Fill a legal JPEG comment block series to the transport limit, including many '+' in base64.
        using var jpeg=new MemoryStream();
        jpeg.Write(image,0,2);
        int extra=AgentReply.MaxMediaBytes-image.Length;
        while(extra>0)
        {
            int n=extra<=65536?extra:60000;
            jpeg.Write([255,254,(byte)((n-2)>>8),(byte)(n-2)]);
            var padding=new byte[n-4];
            Array.Fill(padding,(byte)251);
            jpeg.Write(padding);
            extra-=n;
        }
        jpeg.Write(image,2,image.Length-2);
        ring.Push(new(MediaKind.Video,1,start,100,jpeg.ToArray()));
        ring.Push(new(MediaKind.Audio,1,start,100,new byte[3200]));
        string streamId=Guid.NewGuid().ToString("N");
        var session=new AgentSession(new([]),new MarineRun()){SharedMedia=()=>new(streamId,ring,true,start,true,true,null,()=>true)};
        using var bridge=new AgentBridge((call,token)=>session.ExecuteMediaAsync(call,token));
        var server=new AgentServer(new([],Attach:bridge.Address));
        string runId=session.RunId;
        async Task<JsonElement> Request(string method,object parameters)
        {
            var root=JsonSerializer.SerializeToElement(new{jsonrpc="2.0",id=4,method,@params=parameters});
            var response=await server.Respond(root,default);
            byte[] line=JsonSerializer.SerializeToUtf8Bytes(response,AgentReply.Json);
            Check(line.Length<600*1024,"Unexpected base64 expansion or duplication");
            return JsonSerializer.Deserialize<JsonElement>(line).GetProperty("result");
        }
        await Request("initialize",new{protocolVersion="2024-11-05",clientInfo=new{},capabilities=new{}});
        await server.Respond(JsonSerializer.SerializeToElement(new{jsonrpc="2.0",method="notifications/initialized"}),default);
        var args=new{runId,streamId,afterSequence=0};
        var legacy=await Request("tools/call",new{name="marine_media_audio",arguments=args});
        Check(legacy.GetProperty("structuredContent").GetProperty("code").GetString()=="audio_unsupported","Legacy client audio restriction");
        var levels=await Request("tools/call",new{name="marine_media_audio",arguments=new{runId,streamId,afterSequence=0,metadataOnly=true}});
        Check(!levels.GetProperty("isError").GetBoolean() && levels.GetProperty("content").GetArrayLength()==1 &&
            levels.GetProperty("structuredContent").GetProperty("data").GetProperty("levels").GetProperty("rms").GetDouble()==0,
            "Legacy metadata through Windows named pipe · "+levels.GetProperty("structuredContent").GetRawText());
        foreach(bool video in new[]{true,false})
        {
            var result=await Request("tools/call",new{name=video?"marine_media_frame":"marine_media_audio",arguments=args,
                _meta=new System.Collections.Generic.Dictionary<string,object>{
                    {"io.modelcontextprotocol/protocolVersion","2026-07-28"},{"io.modelcontextprotocol/clientCapabilities",new{}}}});
            var content=result.GetProperty("content");
            Check(result.GetProperty("resultType").GetString()=="complete" && !result.GetProperty("isError").GetBoolean() &&
                content.GetArrayLength()==2 && content[0].GetProperty("text").GetString()!.Length<4096 &&
                content[1].GetProperty("type").GetString()==(video?"image":"audio") &&
                content[1].GetProperty("mimeType").GetString()==(video?"image/jpeg":"audio/wav") &&
                content[1].GetProperty("data").GetBytesFromBase64().SequenceEqual(video?jpeg.ToArray():MediaAudio.Wav(new byte[3200])),
                "Structured result and native content through desktop pipe");
        }
    }
}
