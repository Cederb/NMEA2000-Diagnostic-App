using System;
using System.Buffers.Binary;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class AgentInstrumentTests
{
    static AgentCall Request(string name,object args)=>new("marine_"+name,JsonSerializer.SerializeToElement(args));
    static JsonElement Data(AgentReply reply)
    {
        Check(!reply.Failed&&reply.Media==null&&reply.Body.GetRawText().Length<8192,reply.Body.GetRawText());
        return reply.Body.GetProperty("data");
    }
    static string? Error(AgentReply reply)=>reply.Failed?reply.Body.GetProperty("code").GetString():null;
    internal static void Run()=>Task.Run(Measure).GetAwaiter().GetResult();
    static async Task Measure()
    {
        var ring=new MediaRing();
        var start=DateTime.UtcNow.AddSeconds(-3);
        byte[] image=VesselFaultExampleTests.Display(92,true);
        for(int i=0;i<30;i++)
        {
            var when=start.AddMilliseconds(i*100);
            ring.Push(new(MediaKind.Video,i+1,when,100,image));
            var pcm=new byte[3200];
            if(i is 10 or 11 or 14 or 15)
                for(int j=0;j<1600;j++)BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(2*j),(short)(8000*Math.Sin(2*Math.PI*880*j/16000)));
            ring.Push(new(MediaKind.Audio,i+1,when,100,pcm));
        }
        var streamId=Guid.NewGuid().ToString("N");
        var grant=new MediaAccess(streamId,ring,false,start,true,true,start.AddSeconds(2),()=>true);
        var session=new AgentSession(new([]),new MarineRun()){SharedMedia=()=>grant};
        string runId=session.RunId;
        AgentReply Video(object args)=>session.Execute(Request("visual_measure",args),default);
        AgentReply Sound(object args)=>session.Execute(Request("alarm_analyze",args),default);
        var query=new{runId,streamId,preset="digits",seconds=2,expected=9.2,tolerance=.1};
        var dial=Data(Video(new{runId,streamId,preset="dial",seconds=2,expected=9.2,tolerance=.5}));
        Check(dial.GetProperty("comparison").GetProperty("outcome").GetString()=="Pass",dial.GetRawText());
        var display=Data(await session.ExecuteMediaAsync(Request("visual_measure",query),default));
        Check(display.GetProperty("reading").GetProperty("value").GetDouble()==9.2&&
            display.GetProperty("comparison").GetProperty("outcome").GetString()=="Pass","Generated digits mismatch.");
        var timeline=Data(Video(new{runId,streamId,kind="digits",x=366,y=95,width=222,height=104,
            digits=3,decimals=1,expected=12.6,tolerance=.1,windowMs=2000}));
        Check(timeline.GetProperty("total").GetInt32()==21&&timeline.GetProperty("nextOffset").GetInt32()==16&&
            timeline.GetProperty("comparison").GetProperty("outcome").GetString()=="Fail",timeline.GetRawText());
        var last=Data(Video(new{runId,streamId,preset="digits",windowMs=2000,offset=16}));
        Check(last.GetProperty("returned").GetInt32()==5&&!last.GetProperty("hasMore").GetBoolean(),"Visual paging.");
        var samples=new{runId,streamId,windowMs=2000,threshold=.1,frequencyHz=880};
        var sound=Data(Sound(samples));
        Check(display.TryGetProperty("measurementId",out _)&&sound.TryGetProperty("measurementId",out _),"Missing governed media references");
        var fixture=VesselFaultExample.Build(true);
        var flight=new FleetReplay(fixture);
        var replayRun=new MarineRun();flight.Advance(replayRun,flight.Start.AddSeconds(12));
        var controller=new AgentSession(new([]),replayRun,flight,true){SharedMedia=()=>grant};
        AgentReply Action(string name,object args)=>controller.Execute(Request(name,args),default);
        var key=controller.RunId;
        var scan=Data(Action("correlate",new{runId=key}));
        var incident=scan.GetProperty("items")[0].GetProperty("incident").GetString();
        var scanId=scan.GetProperty("context").GetProperty("scanId").GetString();
        var investigation=Data(Action("investigation",new{runId=key,action="start",scanId,incident})).GetProperty("investigation").GetString();
        var citation=Data(Action("visual_measure",new{runId=key,streamId,preset="digits",seconds=2})).GetProperty("measurementId").GetString();
        var link=new{runId=key,action="link",investigation,measurementId=citation};
        Data(Action("investigation",link));
        Check(Data(Action("investigation",link)).GetProperty("duplicate").GetBoolean(),"Duplicate measurement");
        var priorGrant=grant;
        grant=grant with {Video=false};
        var masked=Data(Action("report_prepare",new{runId=key,investigation})).GetProperty("context");
        Check(masked.GetProperty("measurements").GetArrayLength()==0&&masked.GetProperty("withheld").GetInt32()==1&&
            Error(Action("investigation",new{runId=key,action="submit",investigation}))=="permission","Linked measurement survived camera revocation");
        grant=priorGrant;
        Check(sound.GetProperty("total").GetInt32()==2&&sound.GetProperty("repeatMs").GetDouble()==400&&
            sound.GetProperty("items")[0].GetProperty("durationMs").GetInt32()==200,sound.GetRawText());
        Check(Data(Sound(new{runId,streamId,windowMs=2000,frequencyHz=1250})).GetProperty("state").GetString()=="no_match","Unrelated tone.");
        Check(Error(Video(new{runId,streamId,preset="lamp",x=2}))=="invalid_arguments"&&
            Error(Video(new{runId,streamId,preset="display",expected=8}))=="invalid_arguments"&&
            Error(Video(new{runId,streamId,kind="dial",x=620,y=0,width=50,height=60}))=="invalid_arguments"&&
            Error(Video(new{runId,streamId,preset="digits",windowMs=30001}))=="invalid_arguments"&&
            Error(Sound(new{runId,streamId,windowMs=60001}))=="invalid_arguments","Invalid calibration, region or interval accepted.");
        Check(Error(Video(new{runId,streamId="other",preset="lamp"}))=="stale_stream"&&
            Error(Sound(new{runId="other",streamId,windowMs=100}))=="stale_run","Reference pinning.");
        grant=grant with {Video=false};
        Check(Error(Video(query))=="permission","Camera grant bypass.");
        grant=grant with {Video=true,Audio=false};
        Check(Error(Sound(samples))=="permission","Microphone grant bypass.");
        grant=grant with {Live=true,Audio=true,Start=start.AddMilliseconds(1700)};
        Check(Error(Video(query))=="invalid_time","Live accepted a replay instant.");
        Check(Data(Sound(new{runId,streamId,windowMs=60000})).GetProperty("total").GetInt32()==0,"Audio before consent disclosed.");
        int calls=0;
        grant=grant with {Live=false,Start=start,Valid=()=>++calls<6};
        var revoked=await session.ExecuteMediaAsync(Request("visual_measure",new{runId,streamId,preset="dial",windowMs=1000}),default);
        Check(revoked.Failed&&revoked.Media==null&&!revoked.Body.GetRawText().Contains("reading"),"Revoked window disclosed.");
        try{await session.ExecuteMediaAsync(Request("visual_measure",query),new CancellationToken(true));throw new Exception("Cancellation ignored.");}
        catch(OperationCanceledException){}
    }
}
