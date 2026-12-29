using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class InvestigationLogTests
{
    internal static void Run()=>Task.Run(Exercise).GetAwaiter().GetResult();
    static void Exercise()
    {
        string root=Directory.CreateDirectory(Path.Combine(Runner.OutputDirectory,"jobs"+Guid.NewGuid().ToString("N"))).FullName;
        var options=AgentOptions.Parse(["--mcp","--investigation-dir",root,"--report-dir",root]);
        var session=new AgentSession(options);
        AgentReply Call(string name,object args,string client="one")=>session.Execute(new("marine_"+name,JsonSerializer.SerializeToElement(args))
            {Instance=client},CancellationToken.None);
        JsonElement Data(string tool,object args)
        {
            var reply=Call(tool,args);
            Check(!reply.Failed,tool+" "+reply.Body);
            return reply.Body.GetProperty("data");
        }
        JsonElement Log(object args)=>Data("investigation_log",args);
        Data("open",new{source="demo"});
        var runId=session.RunId;
        var log=Log(new{runId,action="create",objective="Private workshop name <Test>"}).GetProperty("log").GetString();
        Check(Call("investigation_log",new{runId,action="review",log},"another").Failed,"Cross-client access");
        var scan=Data("correlate",new{runId});
        var scanId=scan.GetProperty("context").GetProperty("scanId").GetString();
        var incident=scan.GetProperty("items")[0].GetProperty("incident").GetString();
        var investigation=Data("investigation",new{runId,action="start",scanId,incident}).GetProperty("investigation").GetString();
        var link=new{runId,log,action="append",investigation};
        Check(Log(link).GetProperty("entries").GetInt32()==1&&Log(link).GetProperty("duplicate").GetBoolean(),"Duplicate entry");
        var plan=Data("procedure_prepare",new{runId,preset="navigation"});
        var result=Data("procedure_simulate",new{runId,procedureId=plan.GetProperty("procedureId").GetString()});
        var resultId=result.GetProperty("resultId").GetString();
        Log(new{runId,action="append",log,resultId});
        Data("open",new{source="serial"});runId=session.RunId;
        Check(Call("investigation_log",new{runId,log,action="append",investigation}).Failed,"Old case carried over");
        Log(new{runId,action="append",log,coverage=true});
        string checkpoint=Log(new{runId,log,action="save"}).GetProperty("checkpoint").GetString()!;
        string path=Path.Combine(root,"Investigation-"+checkpoint+".json");
        var snapshot=File.ReadAllText(path);
        Check(!snapshot.Contains(resultId!)&&!snapshot.Contains(investigation!)&&!snapshot.Contains("Engine 1"),"Authority or device leak");
        session=new AgentSession(options);runId=session.RunId;
        Check(Call("investigation_log",new{runId,log,action="review"}).Failed,"In-memory handle survived");
        Check(Call("investigation_log",new{runId,action="resume",checkpoint="../invalid"}).Failed,"Path accepted");
        log=Log(new{runId,action="resume",checkpoint}).GetProperty("log").GetString();
        Check(Log(new{runId,log,action="review"}).GetProperty("items").GetArrayLength()==3,"Missing evidence");
        Check(session.Source=="empty"&&session.Replay==null&&session.Exchange==null&&!Data("media_status",new{runId}).GetProperty("shared").GetBoolean(),"Restored capabilities");
        var html=File.ReadAllText(Path.Combine(root,Log(new{runId,log,action="export"}).GetProperty("file").GetString()!));
        Check(!html.Contains("Private workshop")&&!html.Contains("net_")&&html.Contains("simulation")&&html.Contains("procedure"),"Report redaction");
        session=new(new([]),new MarineRun(),null,false);
        Check(Call("investigation_log",new{runId=session.RunId,action="create",objective="Unknown"}).Failed,"Desktop read-only log");
        session=new(new([]));runId=session.RunId;
        log=Log(new{runId,action="create",objective="No storage"}).GetProperty("log").GetString();
        Check(Call("investigation_log",new{runId,log,action="save"}).Failed&&Call("investigation_log",new{runId,action="resume",checkpoint}).Failed,"Missing grant");
    }
}
