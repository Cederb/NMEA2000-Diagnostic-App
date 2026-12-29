using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class AgentProcedureTests
{
    static AgentCall Request(string action,object args)=>new("marine_procedure_"+action,JsonSerializer.SerializeToElement(args));
    static JsonElement Data(AgentReply reply)
    {
        Check(!reply.Failed&&reply.Media==null&&reply.Body.GetRawText().Length<32768,reply.Body.GetRawText());
        return reply.Body.GetProperty("data");
    }
    static string? Error(AgentReply reply)=>reply.Failed?reply.Body.GetProperty("code").GetString():null;
    internal static void Run()=>Task.Run(Exercise).GetAwaiter().GetResult();

    static async Task Exercise()
    {
        var tools=AgentTools.All.Where(t=>AgentSession.IsProcedureTool(t.Name)).ToArray();
        Check(tools.Length==3&&tools.All(t=>!t.Changes&&t.Available(true)&&t.Available(false)),"Procedure discovery");
        var schema=JsonSerializer.Serialize(tools.Select(t=>t.Describe()));
        Check(schema.Contains("stimulus")&&schema.Contains("frequencyHz")&&schema.Contains("edits"),"Missing nested schemas");
        var packets=VesselFaultExample.Build(true);
        var replay=new FleetReplay(packets);
        var run=new MarineRun();
        replay.Advance(run,replay.Start.AddSeconds(15));
        var cursor=replay.Position;
        var ring=new MediaRing();
        byte[] image=VesselFaultExampleTests.Display(92,true);
        for(int i=0;i<20;i++)
        {
            DateTime utc=replay.Start.AddMilliseconds(12000+100*i);
            ring.Push(new(MediaKind.Video,i+1,utc,100,image));
            ring.Push(new(MediaKind.Audio,i+1,utc,100,new byte[3200]));
        }
        string streamId=Guid.NewGuid().ToString("N");
        var media=new MediaAccess(streamId,ring,false,replay.Start,true,true,run.Now,()=>true);
        var session=new AgentSession(new([]),run,replay,true){SharedMedia=()=>media,Source="recording"};
        string runId=session.RunId;
        AgentReply Call(string action,object args)=>session.Execute(Request(action,args),default);
        var prepared=Data(Call("prepare",new{runId,preset="power"}));
        string procedureId=prepared.GetProperty("procedureId").GetString()!;
        var simulated=Data(Call("simulate",new{runId,procedureId}));
        Check(simulated.GetProperty("simulated").GetBoolean()&&simulated.GetProperty("results").GetArrayLength()==4&&
            !simulated.GetProperty("sent").GetBoolean(),"Virtual power procedure");
        var result=Data(Call("evaluate",new{runId,procedureId,startSeconds=0}));
        Check(!result.GetProperty("simulated").GetBoolean()&&replay.Position==cursor,"Evaluation moved cursor");
        Check(Error(Call("simulate",new{runId="other",procedureId}))=="stale_run"&&
            Error(Call("simulate",new{runId,procedureId,grantId="missing"}))=="permission"&&
            Error(session.Execute(Request("simulate",new{runId,procedureId}) with {Instance="another"},default))=="missing_reference",
            "Procedure crossed authorization boundary");
        Check(Error(Call("prepare",new{runId,preset="power",network="hidden"}))=="invalid_arguments"&&
            Error(Call("prepare",new{runId,network="hidden",lengthMs=1000}))=="permission"&&
            Error(Call("prepare",new{runId,preset="power",expectations=new[]{new{kind="signal",metric="position.latitude",rule="alarm",
                startMs=0,endMs=1200}}}))=="permission"&&
            Error(Call("prepare",new{runId,preset="panel",expectations=new[]{new{kind="signal",metric="battery.voltage",rule="value",
                startMs=0,endMs=200,expected=2}}}))=="invalid_arguments"&&
            Error(Call("prepare",new{runId,preset="power",expectations=new[]{new{kind="visual",rule="value",expected=1,tolerance=0,
                startMs=0,endMs=200,preset="lamp",x=5}}}))=="invalid_arguments"&&
            Error(Call("prepare",new{runId,preset="power",stimuli=new[]{new{stimulus="Battery V",seconds=3,path="x",rule="silence"}}}))=="invalid_arguments",
            "Invalid procedure accepted");
        var stimuli=new[]{new{stimulus="Battery V",seconds=2,from=9.2,rule="value",expected=9.2,tolerance=.1}};
        var expectations=new object[]{
            new{kind="signal",metric="battery.voltage",unit="V",startMs=0,endMs=1000,rule="value",expected=9.2,tolerance=.1},
            new{kind="visual",preset="lamp",startMs=0,endMs=1000,rule="value",expected=1,tolerance=0},
            new{kind="audio",startMs=0,endMs=1000,rule="silence",frequencyHz=880}};
        procedureId=Data(Call("prepare",new{runId,stimuli,expectations})).GetProperty("procedureId").GetString()!;
        Check(Error(Call("evaluate",new{runId,procedureId,startSeconds=12}))=="stale_stream","Implicit media read");
        var call=Request("evaluate",new{runId,procedureId,startSeconds=12,streamId});
        var mixed=Data(await session.Procedure(call,default,true));
        Check(mixed.GetProperty("outcome").GetString()=="Pass"&&!mixed.GetRawText().Contains("Bridge"),mixed.GetRawText());
        string resultId=mixed.GetProperty("resultId").GetString()!;
        Check(session.TryProcedureEvidence(call,resultId,out var evidence)&&evidence.Length==3&&
            !session.TryProcedureEvidence(call with {Instance="another"},resultId,out _),"Result citation scope");
        AgentReply Log(object args)=>session.Execute(new("marine_investigation_log",JsonSerializer.SerializeToElement(args)),default);
        var log=Data(Log(new{runId,action="create",objective="Compare lamp and supply"})).GetProperty("log").GetString();
        Data(Log(new{runId,action="append",log,resultId}));
        var entry=Data(Log(new{runId,action="review",log})).GetProperty("items")[0];
        Check(entry.GetProperty("type").GetString()=="procedure"&&entry.GetProperty("passed").GetInt32()==3&&
            !entry.GetProperty("simulation").GetBoolean(),"Investigation counts");
        media=media with {Audio=false};
        Check(!session.TryProcedureEvidence(call,resultId,out _)&&Error(session.Execute(call,default))=="permission",
            "Media approval not rechecked");
        media=media with {Audio=true,Start=replay.Start.AddSeconds(13)};
        Check(Error(session.Execute(call,default))=="permission","Media read predates approval");
        session.IsCurrent=()=>false;
        Check(Error(Call("simulate",new{runId,procedureId}))=="permission","Expired desktop share");
        session.IsCurrent=null;
        try{await session.Procedure(call,new CancellationToken(true),true);throw new Exception("Cancellation ignored");}
        catch(OperationCanceledException){}
        session.ResetProcedures();
        Check(Error(Call("simulate",new{runId,procedureId}))=="missing_reference","Old plan survived reset");
        var watch=new AgentSession(new([]),run);
        string liveId=Data(watch.Execute(Request("prepare",new{runId=watch.RunId,stimuli}),default)).GetProperty("procedureId").GetString()!;
        var live=Data(watch.Execute(Request("evaluate",new{runId=watch.RunId,procedureId=liveId,endAgoMs=1000}),default));
        Check(live.GetProperty("outcome").GetString()=="Pass","Retained live observations");
        var privateSession=new AgentSession(new([],Private:true),run,replay);
        runId=privateSession.RunId;
        var inputs=Data(privateSession.Execute(new("marine_status",JsonSerializer.SerializeToElement(new{})),default)).GetProperty("inputs");
        string network=inputs.EnumerateArray().Single(i=>i.GetProperty("name").GetString()=="Bridge").GetProperty("network").GetString()!;
        long sequence=packets.First(p=>p.CanId==0x19f21424).Sequence;
        var privatePlan=Data(privateSession.Execute(Request("prepare",new{runId,network,startMs=0,lengthMs=5000,filter="pgn=127508",
            edits=new[]{new{sequence,offset=1,hex="9803"}},expectations=new[]{expectations[0]}}),default));
        procedureId=privatePlan.GetProperty("procedureId").GetString()!;
        var changed=Data(privateSession.Execute(Request("simulate",new{runId,procedureId}),default));
        Check(changed.GetProperty("outcome").GetString()=="Pass"&&replay.Position==cursor,"Private replay edits");
        Grant();
    }

    sealed class Fake : IExchangePort
    {
        public void Observe(OutputInbox inbox){}
        public bool Poll(CancellationToken cancel)=>false;
        public void Open(InputOptions target,CancellationToken cancel){}
        public void Send(MarinePacket packet,CancellationToken cancel)=>throw new Exception("Unexpected send");
        public void Dispose(){}
    }
    static void Grant()
    {
        var client=new OutputClient(Guid.NewGuid().ToString("N"),Environment.ProcessId);
        var target=new InputOptions("Private","nmea2000","Waveshare","COM38",0,2000000);
        var trace=Procedures.Prepare(Procedures.Preset(2));
        var plan=OutputPlan.Build(target,[trace.Tape[0]]);
        var session=new AgentSession(new([]),new MarineRun(),control:true);
        string runId=session.RunId;
        AgentReply Send(string action,object args)=>session.Execute(Request(action,args) with {Instance=client.Instance,Pid=client.Pid},default);
        string procedureId=Data(Send("prepare",new{runId,preset="power"})).GetProperty("procedureId").GetString()!;
        var grant=new OutputExchange(new(plan,plan.Endpoint,true),client,new(30,2,200,false),()=>true,_=>new Fake());
        try
        {
            session.Exchange=grant;
            Check(SpinWait.SpinUntil(()=>grant.State=="ready",2000),"No fake grant");
            var query=new{runId,procedureId,grantId=grant.Id};
            var mapped=Data(Send("simulate",query)).GetProperty("approvedRows");
            Check(mapped.GetProperty("items")[0].GetProperty("row").GetInt32()==1&&!mapped.GetRawText().Contains("COM38")&&
                grant.Remaining==2&&grant.Submitted==0,"Exact grant mapping sent or disclosed data");
            grant.Revoke("Fixture stop");
            Check(Error(Send("simulate",query))=="permission","Expired grant mapped");
        }
        finally{grant.Revoke("Cleanup");grant.Completion.Wait(1800);}
    }
}
