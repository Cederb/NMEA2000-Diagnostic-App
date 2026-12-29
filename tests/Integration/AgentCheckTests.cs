using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class AgentCheckTests
{
    static AgentCall Request(string name,object args)=>new("marine_"+name,JsonSerializer.SerializeToElement(args));
    static JsonElement Data(AgentReply reply)
    {
        Check(!reply.Failed,reply.Body.GetRawText());
        return reply.Body.GetProperty("data");
    }
    static string? Error(AgentReply reply)=>reply.Failed?reply.Body.GetProperty("code").GetString():null;
    static readonly DateTime start=new(2026,1,1,0,0,0,DateTimeKind.Utc);
    internal static void Run()
    {
        var run=new MarineRun();
        for(int i=0;i<=10;i++)
        {
            int raw=(int)Math.Round((i==4?90:15)*Math.PI*10000/180);
            run.Accept(new MarinePacket("Hidden boat","nmea2000",i+1,start.AddMilliseconds(i*100),
                [(byte)i,(byte)raw,(byte)(raw>>8),255,127,255,127,252]){CanId=0x09F11228});
        }
        run.Publish(start.AddSeconds(1));
        var stored=new List<WorkshopCheck>();
        var session=new AgentSession(new([]),run,control:true){SharedCheck=stored.Add,Source="Simulation"};
        var runId=session.RunId;
        AgentReply Call(string n,object a)=>session.Execute(Request(n,a),default);
        var signal=Data(Call("signals",new{metric="navigation.heading"})).GetProperty("items")[0].GetProperty("signal").GetString();
        var checks=new[]{new{signal,rule="value",expected=90,tolerance=.1,windowMs=600,endAgoMs=200},
            new{signal,rule="value",expected=90,tolerance=.1,windowMs=400,endAgoMs=0},
            new{signal,rule="value",expected=15,tolerance=1.0,windowMs=2000,endAgoMs=0}};
        var result=Data(Call("test_evaluate",new{runId,checks}));
        var items=result.GetProperty("items");
        Check(items[0].GetProperty("outcome").GetString()=="Pass"&&items[0].GetProperty("sequence").GetInt64()==5&&
            items[0].GetProperty("offsetMs").GetDouble()==200&&items[1].GetProperty("outcome").GetString()=="Fail"&&
            items[2].GetProperty("outcome").GetString()=="Inconclusive"&&stored.Count==0&&run.Now==start.AddSeconds(1),
            "Transient observation, missed deadline, retention or unintended logging");
        var save=new{runId,checks,requestId="saved"};
        Data(Call("test_log",save));Data(Call("test_log",save));
        Check(stored.Count==3&&stored.All(s=>s.Simulated)&&Error(Call("test_log",new{runId,checks=checks[..1],requestId="saved"}))=="request_conflict",
            "Log retry or simulation scope");
        Check(!Data(Call("test_results",new{runId})).GetRawText().Contains("Hidden boat"),"Unapproved identifiers");
        Check(Error(Call("test_evaluate",new{runId,checks=new[]{new{signal,rule="value",windowMs=200}}}))=="invalid_arguments"&&
            Error(Call("test_evaluate",new{runId,checks=new[]{new{signal,rule="alarm",windowMs=100,expected=0}}}))=="invalid_arguments"&&
            Error(Call("test_evaluate",new{runId,checks=Enumerable.Repeat(checks[0],17)}))=="invalid_arguments"&&
            Error(Call("test_evaluate",new{runId="other",checks}))=="stale_run","Bounded expectations and run pinning");
        var guest=new AgentSession(new([]),run);
        Check(Error(guest.Execute(Request("test_log",new{runId=guest.RunId,requestId="no",checks}),default))=="permission","Read-only saved checks");
        session.IsCurrent=()=>false;
        Check(Error(Call("test_log",new{runId,checks,requestId="revoked"}))=="stale_run"&&stored.Count==3,"Revoked check written");
        Media();
    }

    static void Media()
    {
        static byte[] Frame(Color color)
        {
            using var picture=new Bitmap(320,180);
            using(var g=Graphics.FromImage(picture))g.Clear(color);
            using var stream=new MemoryStream();
            picture.Save(stream,ImageFormat.Jpeg);
            return stream.ToArray();
        }
        var ring=new MediaRing();
        string streamId=Guid.NewGuid().ToString("N");
        bool valid=true;
        var grant=new MediaAccess(streamId,ring,false,start,true,false,start.AddMilliseconds(600),()=>valid);
        var session=new AgentSession(new([]),new MarineRun()){SharedMedia=()=>grant};
        string runId=session.RunId;
        AgentReply Call(object args)=>session.Execute(Request("media_event",args),default);
        for(int i=0;i<=6;i++)
            ring.Push(new(MediaKind.Video,i+1,start.AddMilliseconds(i*100),100,Frame(i<3?Color.Black:Color.White)));
        var query=new{runId,streamId,kind="brightness",threshold=.5,windowMs=600};
        var flash=Call(query);
        Check(flash.Media==null&&Data(flash).GetProperty("sequence").GetInt64()==4,"Timed flash detection");
        Check(Error(Call(new{runId,streamId,kind="tone",threshold=.2,windowMs=500}))=="permission"&&
            Error(Call(new{runId,streamId,kind="brightness",threshold=.2,windowMs=500,frequencyHz=700}))=="invalid_arguments",
            "Track or argument separation");
        valid=false;
        Check(Error(Call(query))=="permission","Revocation");
    }
}
