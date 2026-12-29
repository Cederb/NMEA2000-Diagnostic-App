using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class AgentTests
{
    static AgentCall Call(string name,object? args=null)=>new("marine_"+name,JsonSerializer.SerializeToElement(args??new{}));
    static JsonElement Items(AgentReply reply)=>reply.Body.GetProperty("data").GetProperty("items");
    internal static void Run()
    {
        Task.Run(Protocol).WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        Offline();
        MissingEvidence();
        using var form=new MarineCentre(ViewStyle.For(false),"Never share this",()=>new(Guid.Empty,1,"nmea2000",
            DateTime.UnixEpoch,AnalysisSnapshot.Empty,"Idle"))
            {ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(-27000,-27000)};
        Exception? error=null;
        form.Shown+=(_,_)=>form.BeginInvoke(new Action(async ()=>
        {
            try {await Desktop(form);}
            catch(Exception e){error=e;}
            finally {form.Close();}
        }));
        Application.Run(form);
        if(error!=null)throw new Exception("Desktop bridge",error);
    }

    static void MissingEvidence()
    {
        var run=new MarineRun();
        var value=new MarineValue("a",VesselSystem.Propulsion,"engine.rpm","Private equipment","owner","Engine",
            "nmea2000","rpm",1500,null,null,null,0,false,FieldValidity.Valid,false,DateTime.UnixEpoch,105)
            {Frames=[101,102,105],RawHex="CAFE"};
        run.Follow(value.Utc,"nmea2000",AnalysisSnapshot.Empty,[value,value with {Id="b",Unit="unknown"}]);
        var shared=new AgentSession(new([]),run);
        var readings=Items(shared.Execute(Call("signals"),default));
        Check(readings.GetArrayLength()==1,"Unlisted units should remain private");
        var data=shared.Execute(Call("evidence",new{signal=readings[0].GetProperty("signal")}),default).Body.GetProperty("data");
        Check(data.GetProperty("missing").GetInt32()==3 && data.GetProperty("referenced").GetInt32()==3 &&
            data.GetProperty("frames").EnumerateArray().All(f=>!f.GetProperty("retained").GetBoolean()) &&
            !data.GetRawText().Contains("Private equipment") && !data.GetRawText().Contains("CAFE"),"Missing multipart evidence");
    }

    static async Task Protocol()
    {
        var reqs=new List<string>();
        void Req(int id,string method,object args)=>reqs.Add(JsonSerializer.Serialize(new{jsonrpc="2.0",id,method,@params=args}));
        Req(1,"initialize",new{protocolVersion="2025-11-25",clientInfo=new{name="Test",version="1"},capabilities=new{}});
        reqs.Add("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        Req(2,"tools/list",new{});
        Req(3,"tools/call",new{name="marine_status"});
        Req(4,"tools/call",new{name="marine_open",arguments=new{source="captures",path="C:/not-approved"}});
        Req(5,"tools/call",new{name="marine_signals",arguments=new{limit=41}});
        Req(6,"tools/call",new{name="marine_connect"});
        Req(7,"tools/call",new{name="marine_open",arguments=new{source="captures"}});
        reqs.Add("{");reqs.Add(new string('a',66000));
        Req(8,"ping",new{});
        var replies=await Exchange(reqs);
        Check(replies.Length==10 && replies[0].GetProperty("result").GetProperty("protocolVersion").GetString()=="2025-11-25","Legacy negotiation");
        Check(AgentTools.All.Count(t=>t.Available(true))==58 && AgentTools.Find("marine_scan",true)==null &&
            AgentTools.Find("marine_show",false)==null,"Mode isolation");
        var tools=replies[1].GetProperty("result").GetProperty("tools");
        Check(tools.GetArrayLength()==54 && tools.EnumerateArray().All(t=>t.GetProperty("outputSchema").GetProperty("type").GetString()=="object") &&
            tools.EnumerateArray().Any(t=>t.GetProperty("name").GetString()=="marine_open") &&
            tools.EnumerateArray().All(t=>t.GetProperty("inputSchema").GetProperty("additionalProperties").ValueKind==JsonValueKind.False),"Schemas");
        var r=replies[2].GetProperty("result");
        Check(r.GetProperty("content")[0].GetProperty("text").GetString()==r.GetProperty("structuredContent").GetRawText(),"Structured content mismatch");
        Check(replies.Skip(3).Take(2).All(v=>v.GetProperty("result").GetProperty("isError").GetBoolean() &&
            v.GetProperty("result").GetProperty("structuredContent").GetProperty("code").GetString()=="invalid_arguments") &&
            replies[5].GetProperty("error").GetProperty("code").GetInt32()==-32602 && !replies[3].GetRawText().Contains("not-approved"),"Tool argument validation");
        Check(replies[6].GetProperty("result").GetProperty("isError").GetBoolean(),"Missing capture approval");
        Check(replies.Skip(7).Take(2).All(v=>v.GetProperty("error").GetProperty("code").GetInt32()==-32700)&&
            replies[^1].GetProperty("id").GetInt32()==8,"Framing recovery");
        reqs.Clear();
        object Meta(string version="2026-07-28")=>new Dictionary<string,object>{
            {"io.modelcontextprotocol/protocolVersion",version},{"io.modelcontextprotocol/clientCapabilities",new{}}};
        Req(1,"tools/list",new{_meta=Meta()});
        Req(2,"server/discover",new{_meta=Meta()});
        Req(3,"tools/call",new{_meta=Meta(),name="marine_status"});
        Req(4,"tools/list",new{_meta=Meta("2099-01-01")});
        Req(5,"prompts/list",new{_meta=Meta()});
        Req(6,"prompts/get",new{_meta=Meta(),name="diagnose_run",arguments=new{}});
        Req(7,"prompts/get",new{_meta=Meta(),name="diagnose_run",arguments=new{source="private"}});
        Req(8,"prompts/get",new{_meta=Meta(),name="unavailable"});
        replies=await Exchange(reqs);
        Check(replies[1].GetProperty("result").GetProperty("capabilities").TryGetProperty("prompts",out _) &&
            replies[4].GetProperty("result").GetProperty("prompts").GetArrayLength()==7 &&
            replies[5].GetProperty("result").GetProperty("messages")[0].GetProperty("content").GetProperty("text").GetString()==AgentPrompt.Starter(false).Text &&
            replies.Skip(6).All(r=>r.GetProperty("error").GetProperty("code").GetInt32()==-32602) &&
            AgentPrompt.List(true).Count()==6 && !AgentPrompt.Starter(true).Text.Contains("marine_open"),"Mode-specific prompt discovery");
        Check(replies.Take(3).All(v=>v.GetProperty("result").GetProperty("resultType").GetString()=="complete")&&
            replies[1].GetProperty("result").GetProperty("supportedVersions")[0].GetString()=="2026-07-28" &&
            replies[3].GetProperty("error").GetProperty("code").GetInt32()==-32022,"Per-request versioning");
        static async Task<JsonElement[]> Exchange(List<string> lines)
        {
            using var input=new MemoryStream(Encoding.UTF8.GetBytes(string.Join("\n",lines)+"\n"));
            using var output=new MemoryStream();
            await new AgentServer(new([])).Run(input,output);
            return Encoding.UTF8.GetString(output.ToArray()).Split('\n',StringSplitOptions.RemoveEmptyEntries)
                .Select(s=>JsonSerializer.Deserialize<JsonElement>(s)).ToArray();
        }
    }

    static void Offline()
    {
        var tmp=Directory.CreateDirectory(Path.Combine(Runner.OutputDirectory,"agent-fixture")).FullName;
        var path=Path.Combine(tmp,"private.marine");
        using(var writer=new MarineWriter(path))
            foreach(var p in MarineExample.Create())writer.Append(p);
        var config=AgentOptions.Parse(["--mcp","--capture",path,"--report-dir",tmp]);
        var s=new AgentSession(config){SharedConnections=()=>[new("Private engine room","modbus","Polling",true,84,1)]};
        var feed=s.Execute(Call("status"),default).Body.GetProperty("data").GetProperty("connections")[0];
        Check(feed.GetProperty("polling").GetBoolean() && !feed.ToString().Contains("Private engine room"),"Shared connection privacy");
        AgentReply Do(string name,object? args=null)=>s.Execute(Call(name,args),default);
        var nested=s.Execute(new AgentCall("bench_prepare",JsonSerializer.SerializeToElement(new{runId=s.RunId,
            mode="synthetic",steps=new[]{new{seconds=5,rpm=987654}}})),default).Body.GetProperty("message").GetString()!;
        Check(nested.Contains("steps[0]") && nested.Contains("rpm") && !nested.Contains("987654"),"Field-specific validation");
        var start=Do("open",new{source="demo"});
        var runId=s.RunId;
        Check(!start.Failed && start.Body.GetProperty("elapsedSeconds").GetDouble()==17,"Demo");
        var readings=Items(Do("signals",new{query="engine.rpm",limit=2}));
        Check(readings.GetArrayLength()==2 && Items(Do("signals",new{query="engine.rpm",offset=2})).GetArrayLength()==3,"Paging");
        var pick=readings[0];
        string signal=pick.GetProperty("signal").GetString()!;
        string network=pick.GetProperty("network").GetString()!;
        long sequence=pick.GetProperty("sequence").GetInt64();
        Check(Items(Do("history",new{signal})).GetArrayLength()>=2,"Numeric history");
        Check(Items(Do("signals",new{signal})).GetArrayLength()==1,"Exact reference lookup");
        Check(Items(Do("traffic",new{pgn=127488}))[0].GetProperty("pgn").GetInt32()==127488,"Traffic PGN");
        var pkt=Do("packet",new{network,sequence});
        Check(pkt.Body.GetProperty("data").GetProperty("rawHex").ValueKind==JsonValueKind.Null &&
            Do("packet",new{network,sequence=900000}).Failed,"Evidence minimization");
        Check(Items(Do("signals",new{query="latitude"})).GetArrayLength()==0 && Items(Do("signals",new{query="999123456"})).GetArrayLength()==0,"Hidden searches");
        foreach(var name in new[]{"status","signals","findings","gateways","energy","summary","switches","triage","equipment","scan"})
        {
            var result=Do(name);
            string body=result.Body.GetRawText();
            Check(!result.Failed && !new[]{"Backbone","Bridge","999123456","latitude","longitude","VE.Direct","Port engine",tmp}
                .Any(secret=>body.Contains(secret,StringComparison.Ordinal)),name+" privacy");
        }
        var pair=Items(Do("gateways"))[0];
        string original=pair.GetProperty("original").GetString()!,translated=pair.GetProperty("translated").GetString()!;
        JsonElement Data(string tool,object? args=null)
        {
            var reply=Do(tool,args);
            Check(!reply.Failed,tool+" "+(reply.Failed?reply.Body.GetRawText():""));
            return reply.Body.GetProperty("data");
        }
        Check(Do("triage",new{runId="other"}).Failed && Do("evidence").Failed &&
            Do("evidence",new{signal,finding="other"}).Failed && Do("evidence",new{signal,includeRaw=true}).Failed &&
            Do("evidence",new{finding="other"}).Failed,"Evidence and run boundaries");
        var history=Data("history",new{signal,limit=1}).GetProperty("context");
        Check(history.GetProperty("retained").GetInt32()>1 && history.GetProperty("minimum").GetDouble()<=history.GetProperty("maximum").GetDouble(),"History summary");
        var evidence=Data("evidence",new{signal});
        Check(evidence.GetProperty("frames").EnumerateArray().Any(f=>f.GetProperty("sequence").GetInt64()==sequence &&
            f.GetProperty("retained").GetBoolean()&&f.GetProperty("rawHex").ValueKind==JsonValueKind.Null),"Packet trail");
        var equipment=pick.GetProperty("equipment").GetString();
        Check(Items(Do("equipment",new{network,query="engine.rpm"})).EnumerateArray().Any(e=>e.GetProperty("equipment").GetString()==equipment) &&
            Items(Do("signals",new{equipment,metric="engine.rpm",protocol=pick.GetProperty("protocol")})).GetArrayLength()>0,"Equipment drill-down");
        var triage=Data("triage",new{runId,limit=1});
        var finding=triage.GetProperty("findings")[0].GetProperty("finding").GetString();
        Check(Data("evidence",new{finding}).GetProperty("finding").GetProperty("finding").GetString()==finding &&
            Items(Do("findings",new{finding})).GetArrayLength()==1,"Finding evidence");
        var firstPage=Data("traffic",new{network,afterSequence=0,limit=2});
        long cursor=firstPage.GetProperty("nextSequence").GetInt64();
        var secondPage=Data("traffic",new{network,afterSequence=cursor,limit=2});
        Check(firstPage.GetProperty("hasMore").GetBoolean() && secondPage.GetProperty("items")[0].GetProperty("sequence").GetInt64()>cursor &&
            Do("traffic",new{afterSequence=0}).Failed && Do("traffic",new{network,afterSequence=0,offset=1}).Failed &&
            Do("traffic",new{network,afterSequence=5000000000L}).Body.GetProperty("code").GetString()=="cursor_ahead","Incremental traffic");
        var empty=Data("traffic",new{network,afterSequence=cursor,pgn=262143});
        Check(empty.GetProperty("returned").GetInt32()==0 && empty.GetProperty("nextSequence").GetInt64()>cursor,"Filtered cursor stalled");
        var scan=Data("scan",new{query="Gateway Recovered",throughSeconds=28});
        Check(scan.GetProperty("items").GetArrayLength()>0 && scan.GetProperty("context").GetProperty("throughSeconds").GetDouble()==28 &&
            s.Run.Now==s.Replay!.Start.AddSeconds(17) && s.RunId==runId && Do("scan",new{throughSeconds=99999}).Failed,"Scan isolation");
        Check(Items(Do("candidates",new{signal=original})).EnumerateArray().Any(x=>
            x.GetProperty("candidate").GetProperty("signal").GetString()==translated && x.GetProperty("alreadyLinked").GetBoolean()) &&
            pair.GetProperty("translatedReading").GetProperty("value").GetDouble()-pair.GetProperty("originalReading").GetProperty("value").GetDouble()==-200,
            "Candidate inspection");
        Check(pair.GetProperty("difference").GetDouble()==-200 &&
            !Do("compare",new{runId,original,translated,tolerance=25,maxOffset=1.2}).Failed,"Compare");
        Check(Items(Do("catalog",new{pgn=127488})).GetArrayLength()>0,"PGN lookup");
        Check(!Do("report",new{runId}).Failed && !File.ReadAllText(Directory.GetFiles(tmp,"*.html").Single()).Contains("<td>Backbone</td>"),"Report");
        Check(!Do("seek",new{runId,seconds=28}).Failed &&
            Items(Do("gateways"))[0].GetProperty("state").GetString()=="Matched" &&
            Do("findings",new{query="Gateway"}).Body.GetRawText().Contains("Recovered"),"Recovered comparison");
        Check(!Do("seek",new{runId,seconds=3}).Failed && s.Run.Now==s.Replay!.Start.AddSeconds(3)
            && !Do("history",new{signal}).Failed && s.Run.Diagnostics.History.All(i=>i.Last<=s.Run.Now),"Seek retained future observations");
        using var cancelled=new CancellationTokenSource();
        cancelled.Cancel();
        try {s.Execute(Call("seek",new{runId,seconds=20}),cancelled.Token);throw new Exception("Cancelled seek");}
        catch(OperationCanceledException){}
        Check(s.Run.Now==s.Replay!.Start.AddSeconds(3),"Cancellation changed cursor");
        Check(Items(Do("scan",new{query="Gateway Recovered"})).GetArrayLength()>0,"Linked scan");
        Check(!Do("unlink",new{runId,translated}).Failed && !s.Run.Diagnostics.Links.Any(),"Remove comparison");
        Check(Items(Do("scan",new{query="Gateway Recovered"})).GetArrayLength()==0,"Stale scan after unlink");
        var fresh=Do("open",new{source="captures"});
        Check(!fresh.Failed && s.RunId!=runId && Do("seek",new{runId,seconds=5}).Failed && Do("history",new{signal}).Failed,
            "Stale references survived a replacement");
        var rich=new AgentSession(new([],Private:true));
        rich.Execute(Call("open",new{source="demo"}),default);
        var position=Items(rich.Execute(Call("signals",new{query="latitude"}),default))[0];
        var raw=rich.Execute(Call("evidence",new{signal=position.GetProperty("signal"),includeRaw=true}),default);
        Check(raw.Body.GetProperty("data").GetProperty("frames")[0].GetProperty("rawHex").GetString()!.Length>0,"Consented raw evidence");
        var proof=rich.Execute(Call("packet",new{network=position.GetProperty("network"),sequence=position.GetProperty("sequence")}),default);
        Check(proof.Body.GetProperty("data").GetProperty("rawHex").GetString()!.Length>0,"Private evidence");
        try {AgentOptions.Parse(["--mcp","--attach",Guid.NewGuid().ToString("N"),"--private"]);throw new Exception("Escalated attached access");}
        catch(ArgumentException){}
    }

    static async Task Desktop(MarineCentre form)
    {
        T Find<T>(string name) where T:Control=>(T)form.Controls.Find(name,true).Single();
        async Task Idle()
        {
            var watch=Stopwatch.StartNew();
            while(!Find<Button>("fleetOpen").Enabled && watch.Elapsed.TotalSeconds<15)await Task.Delay(20);
            Check(Find<Button>("fleetOpen").Enabled,"Busy");
        }
        form.StartExample(false);await Idle();
        using(var settings=new MarineCentre.AgentAccess(ViewStyle.For(false),form,@"C:\Marine\NMEA2000Diagnostics-2.0.0-preview.66-win-x64.exe"))
        {
            settings.StartPosition=FormStartPosition.Manual;settings.Location=new(-26000,-26000);
            settings.ShowInTaskbar=false;settings.Show(form);settings.Refresh();
            VesselWorkspaceTests.Render(settings,"agent-setup");
            var toggle=(Button)settings.Controls.Find("agentToggle",true).Single();
            var config=(TextBox)settings.Controls.Find("agentConfig",true).Single();
            Check(config.Text.Contains("marine_offline") && !config.Text.Contains("--attach"),"Offline config");
            toggle.PerformClick();
            Check(form.ShareAddress!=null && config.Text.Contains(form.ShareAddress) && config.Text.Contains("--attach"),"Shared config");
            toggle.PerformClick();
            Check(form.ShareAddress==null && !config.Text.Contains("--attach"),"Revoked config");
            settings.Close();
        }
        form.ShareRun(false,false);
        string address=form.ShareAddress!;
        Task<AgentReply> Send(string name,object? args=null)=>AgentBridge.Send(address,Call(name,args),default);
        var status=await Send("status");
        Check(!status.Failed,"Pipe status "+status.Body);
        string runId=status.Body.GetProperty("runId").GetString()!;
        Check((await Send("show",new{runId,page="signals"})).Failed && (await Send("open",new{source="demo"})).Failed,"Escaped read-only scope");
        form.Enabled=false;
        Check((await Send("signals")).Failed,"Disabled owner accepted commands");
        form.Enabled=true;
        form.ShareRun(true,false);
        var prior=address;address=form.ShareAddress!;
        // Optional end-to-end check of the actual portable client over stdio plus the local pipe.
        string? executable=Environment.GetCommandLineArgs().FirstOrDefault(a=>a.StartsWith("--agent-client=",StringComparison.Ordinal));
        if(executable!=null)await PortableClient(executable["--agent-client=".Length..],address,form);
        Check(address!=prior && (await Send("show",new{runId,page="signals"})).Failed,"Revoked ID");
        runId=(await Send("status")).Body.GetProperty("runId").GetString()!;
        var rpm=Items(await Send("signals",new{query="engine.rpm"}))[0];
        string? signal=rpm.GetProperty("signal").GetString();
        Check(!(await Send("show",new{runId,page="signals",signal})).Failed && Find<Label>("fleetTitle").Text.Contains("Signals"),"Focus by reference");
        var issue=Items(await Send("findings",new{activeOnly=true}))[0].GetProperty("finding");
        var gateway=Items(await Send("gateways"))[0].GetProperty("translated");
        Check(!(await Send("show",new{runId,page="faults",finding=issue})).Failed &&
            !(await Send("show",new{runId,page="equipment",equipment=rpm.GetProperty("equipment")})).Failed &&
            !(await Send("show",new{runId,page="gateways",translated=gateway})).Failed &&
            (await Send("show",new{runId,page="faults",signal})).Failed,"Desktop evidence navigation");
        foreach(var destination in new[]{"connections","topology","dashboard","equipment","activity","search","gateways"})
            Check(!(await Send("show",new{runId,page=destination})).Failed,"Navigate to "+destination);
        Check(!(await Send("playback",new{runId,action="play",speed="0.5"})).Failed &&
            (await Send("status")).Body.GetProperty("data").GetProperty("playbackRate").GetDouble()==.5 &&
            !(await Send("playback",new{runId,action="pause"})).Failed,"Play and pause");
        Check((await Send("show",new{runId,page="traffic",network=rpm.GetProperty("network"),sequence=rpm.GetProperty("sequence")})).Failed,
            "Raw focus required private access");
        Check(!(await Send("seek",new{runId,seconds=28})).Failed,"Seek request");await Idle();
        Check(Items(await Send("gateways"))[0].GetProperty("state").GetString()=="Matched","Bridge seek");
        VesselWorkspaceTests.Render(form,"agent-desktop");
        Find<Button>("fleetRevoke").PerformClick();
        Check(form.ShareAddress==null && !Find<Button>("fleetRevoke").Visible,"Revocation");
        form.ShareRun(false,false);
        Find<Button>("fleetCurrent").PerformClick();
        Check(form.ShareAddress==null,"Sharing followed different source");
    }

    static async Task PortableClient(string path,string address,MarineCentre owner)
    {
        var info=new ProcessStartInfo(Path.GetFullPath(path))
        {
            UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=Encoding.UTF8
        };
        info.ArgumentList.Add("--mcp");info.ArgumentList.Add("--attach");info.ArgumentList.Add(address);
        using var client=Process.Start(info)!;
        using var timeout=new CancellationTokenSource(50000);
        int sequence=0;
        async Task<JsonElement> Request(string name,object? args=null)
        {
            var meta=new Dictionary<string,object>{{"io.modelcontextprotocol/protocolVersion","2026-07-28"},
                {"io.modelcontextprotocol/clientCapabilities",new{}}};
            var request=new{jsonrpc="2.0",id=++sequence,method="tools/call",
                @params=new{_meta=meta,name=name.StartsWith("bench_")?name:"marine_"+name,arguments=args??new{}}};
            await client.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request));
            await client.StandardInput.FlushAsync();
            string line=await client.StandardOutput.ReadLineAsync(timeout.Token)??throw new IOException("Client closed");
            var reply=JsonSerializer.Deserialize<JsonElement>(line);
            Check(reply.GetProperty("id").GetInt32()==sequence,"Reply order");
            var r=reply.GetProperty("result");
            Check(!r.GetProperty("isError").GetBoolean(),"Published desktop client "+r.GetProperty("content")[0].GetProperty("text").GetString());
            return r.GetProperty("structuredContent");
        }
        try
        {
            var result=await Request("status");
            var runId=result.GetProperty("runId").GetString();
            Check(result.GetProperty("data").GetProperty("mode").GetString()=="desktop","Client did not attach");
            var watch=await Request("monitor_status",new{runId});
            Check(!watch.GetProperty("data").GetProperty("canArm").GetBoolean(),"Monitor arming exposed");
            var drafted=await Request("trigger_prepare",new{runId,join="all",conditions=new[]{new{kind="claim"}}});
            Check(drafted.GetProperty("data").GetProperty("staged").GetBoolean()&&owner.IncidentSummary()==null,
                "A proposal must leave watch arming to the operator");
            var correlated=(await Request("correlate",new{runId})).GetProperty("data");
            var scanId=correlated.GetProperty("context").GetProperty("scanId").GetString();
            var incident=correlated.GetProperty("items")[0].GetProperty("incident").GetString();
            var observations=await Request("incident_evidence",new{runId,scanId,incident});
            Check(observations.GetProperty("data").GetProperty("evidence").GetArrayLength()>0,"Desktop incident evidence");
            var started=await Request("investigation",new{runId,scanId,incident,action="start"});
            var investigation=started.GetProperty("data").GetProperty("investigation").GetString();
            var prepared=await Request("report_prepare",new{runId,investigation});
            var topology=await Request("topology",new{runId,scanId,view="devices"});
            Check(topology.GetProperty("data").GetProperty("items").GetArrayLength()>0,"Desktop topology");
            var log=(await Request("investigation_log",new{runId,action="create",objective="Review the demo"}))
                .GetProperty("data").GetProperty("log").GetString();
            await Request("investigation_log",new{runId,log,action="append",investigation});
            var procedureId=(await Request("procedure_prepare",new{runId,preset="navigation"}))
                .GetProperty("data").GetProperty("procedureId").GetString();
            var rehearsal=(await Request("procedure_simulate",new{runId,procedureId})).GetProperty("data");
            Check(rehearsal.GetProperty("simulated").GetBoolean()&&!rehearsal.GetProperty("sent").GetBoolean(),"Expected a virtual rehearsal");
            var resultId=rehearsal.GetProperty("resultId").GetString();
            await Request("investigation_log",new{runId,log,action="append",resultId});
            var entries=(await Request("investigation_log",new{runId,log,action="review"})).GetProperty("data").GetProperty("items");
            Check(entries.GetArrayLength()==2,"Attached investigation log");
            Console.WriteLine("PASS desktop topology, virtual procedure and local evidence log without transmission");
            Check(!prepared.GetProperty("data").GetProperty("context").GetProperty("submitted").GetBoolean(),"Case auto-submitted");
            Console.WriteLine("PASS portable MCP to desktop · local trigger draft, scan, evidence and pending case");
            var physical=result.GetProperty("data").GetProperty("output");
            Check(physical.GetProperty("localReviewRequired").GetBoolean()&&
                !physical.GetProperty("canArmOutput").GetBoolean()&&!physical.GetProperty("canStartOutput").GetBoolean(),
                "Desktop MCP must report operator-only physical output");
            await OutputExchangeTests.Interactive(owner,Request);
            await Request("show",new{runId,page="energy"});
            Check(owner.Controls.Find("fleetTitle",true).Single().Text.Contains("Energy"),"Client did not move desktop");
            var gateway=await Request("gateways");
            Check(gateway.GetProperty("data").GetProperty("items")[0].GetProperty("difference").GetDouble()==-200,"Desktop mismatch");
            var triage=await Request("triage",new{runId});
            var finding=triage.GetProperty("data").GetProperty("findings")[0].GetProperty("finding");
            await Request("evidence",new{runId,finding});
            await Request("show",new{runId,page="faults",finding});
            await Request("show",new{runId,page="gateways",translated=gateway.GetProperty("data").GetProperty("items")[0].GetProperty("translated")});
            var draft=await Request("bench_prepare",new{runId,mode="synthetic",engine="both",steps=new[]{new{seconds=3,rpm=1800,secondRpm=900}}});
            var planId=draft.GetProperty("data").GetProperty("planId").GetString();
            await Request("bench_preview",new{runId,planId});
            var trial=new{runId,planId,executionId="desktop-twins"};
            await Request("bench_run",trial);
            var results=await Request("bench_results",new{planId,executionId="desktop-twins"});
            Check(results.GetProperty("data").GetProperty("items").GetArrayLength()==2,"Missing twin engine evidence");
            Console.WriteLine("PASS desktop virtual test bench · twin engine simulation");
            client.StandardInput.Close();
            await client.WaitForExitAsync(timeout.Token);
            Check(client.ExitCode==0 && string.IsNullOrEmpty(await client.StandardError.ReadToEndAsync()),"Unexpected client output");
            Console.WriteLine("PASS portable MCP client to desktop · status, energy, gateway evidence and navigation");
        }
        finally {if(!client.HasExited)client.Kill();}
    }
}
