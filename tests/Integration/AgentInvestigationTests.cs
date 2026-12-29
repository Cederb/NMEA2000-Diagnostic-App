using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class AgentInvestigationTests
{
    static AgentCall Request(string tool,object args,string client="one")=>new("marine_"+tool,JsonSerializer.SerializeToElement(args)){Instance=client};
    static string? Error(AgentReply reply)=>reply.Failed?reply.Body.GetProperty("code").GetString():null;
    static JsonElement Data(AgentReply reply)
    {
        Check(!reply.Failed,reply.Body.GetRawText());
        return reply.Body.GetProperty("data");
    }
    internal static void Run()=>System.Threading.Tasks.Task.Run(Exercise).GetAwaiter().GetResult();
    static void Exercise()
    {
        var baseline=VesselBaseline.Create(StudySlice.Build(VesselFaultExample.Build(false)));
        var replay=new FleetReplay(VesselFaultExample.Build(true));
        var run=new MarineRun();var cursor=replay.Start.AddSeconds(12.5);
        replay.Advance(run,cursor);
        var logged=new List<WorkshopCheck>();
        var desktop=new AgentSession(new([]),run,replay,true){SharedBaseline=()=>baseline,SharedCheck=logged.Add,
            SharedEvents=()=>[new(cursor,"Advanced rule","Private.marine",8,1024,false,"Saved")]};
        AgentReply Call(string name,object args,string client="one")=>desktop.Execute(Request(name,args,client),default);
        var runId=desktop.RunId;
        Check(!Data(Call("incidents",new{runId,source="monitor"})).GetRawText().Contains("Private.marine"),"Watch leaked a filename");
        var review=Data(desktop.Investigate(Request("correlate",new{runId}),default,true).GetAwaiter().GetResult());
        string scanId=review.GetProperty("context").GetProperty("scanId").GetString()!;
        string incident=review.GetProperty("items").EnumerateArray().First(x=>x.GetProperty("kind").GetString()=="supply_disturbance")
            .GetProperty("incident").GetString()!;
        var request=new{runId,scanId,incident};
        var evidence=Data(Call("incident_evidence",request));
        Check(evidence.GetProperty("evidence").GetArrayLength()>2&&evidence.GetRawText().Contains("Voltage",StringComparison.OrdinalIgnoreCase)
            &&!evidence.GetRawText().Contains("Bridge")&&!evidence.GetRawText().Contains("Gateway\"")&&run.Now==cursor,"Evidence privacy or changed playback");
        Check(Error(Call("incident_evidence",request,"other"))=="stale_scan","Cross-client cache");
        Check(Error(Call("correlate",new{runId="wrong"}))=="stale_run"&&Error(Call("correlate",new{runId,fromSeconds=29,throughSeconds=3}))=="invalid_time",
            "Run or time validation");
        var comparison=Data(Call("baseline_compare",new{runId,scanId,limit=40}));
        Check(comparison.GetRawText().Contains("baseline_firmware")&&!comparison.GetRawText().Contains("Bridge"),"Firmware evidence or baseline leaked");
        var change=comparison.GetProperty("items")[0].GetProperty("incident").GetString();
        var investigation=Data(Call("investigation",new{runId,scanId,incident,action="start"})).GetProperty("investigation").GetString();
        var add=new{runId,scanId,incident=change,investigation,action="add",assessment="uncertain"};
        Data(Call("investigation",add));Data(Call("investigation",add));
        var draft=Data(Call("report_prepare",new{runId,investigation}));
        Check(draft.GetProperty("returned").GetInt32()==2&&logged.Count==0&&Error(Call("report_prepare",new{runId,investigation},"other"))=="missing_reference",
            "Case separation, review or duplicate");
        var submit=new{runId,investigation,action="submit"};
        Data(Call("investigation",submit));Data(Call("investigation",submit));
        Check(logged.Count==2&&logged.All(c=>c.Outcome=="Pending")&&Error(Call("investigation",add))=="submitted","Unexpected case writes");
        var net=Data(Call("status",new{})).GetProperty("inputs")[0].GetProperty("network").GetString();
        var rule=new{runId,join="sequence",conditions=new object[]{new{kind="fall",network=net,metric="battery.voltage",unit="V",limit=2,windowMs=200},
            new{kind="claim"}}};
        var proposed=Data(Call("trigger_prepare",rule));
        Check(!proposed.GetProperty("armed").GetBoolean()&&desktop.ProposedRule!=null&&proposed.GetProperty("document").ValueKind==JsonValueKind.Null,
            "Trigger armed or private network exposed");
        Check(Error(Call("trigger_prepare",new{runId,join="all",conditions=new[]{new{kind="missing",address=244}}}))=="invalid_arguments",
            "Missing PGN was accepted");
        Check(Error(Call("trigger_prepare",new{runId,join="all",conditions=new[]{new{kind="below",metric="navigation.latitude",unit="°",limit=40}}}))=="permission",
            "Hidden signal proposal");
        var guest=new AgentSession(new([]),run,replay);
        Check(Error(guest.Execute(Request("trigger_prepare",new{runId=guest.RunId,join="any",conditions=new[]{new{kind="claim"}}}),default))=="permission",
            "Read-only guest changed proposal");
        Data(Call("correlate",new{runId,fromSeconds=10,throughSeconds=17}));
        Check(Error(Call("incident_evidence",request))=="stale_scan","Stale clue survived rescan");
        Check(Data(Call("report_prepare",new{runId,investigation})).GetProperty("returned").GetInt32()==2,"Pinned case lost on rescan");
        desktop.IsCurrent=()=>false;
        Check(Error(Call("correlate",new{runId}))=="stale_run","Revoked scan was published");
        var file=Path.Combine(Runner.OutputDirectory,"Boat-reference.baseline.json");
        baseline.Save(file);
        var options=AgentOptions.Parse(["--mcp","--baseline",file]);
        Check(options.Baseline?.Summary==baseline.Summary,"CLI failed to load reference");
        try{AgentOptions.Parse(["--mcp","--attach",Guid.NewGuid().ToString("N"),"--baseline",file]);throw new Exception("Mixed attachment and local reference");}
        catch(ArgumentException){}
    }
}
