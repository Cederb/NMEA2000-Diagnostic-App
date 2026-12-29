using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class AgentPatternTests
{
    internal static void Run()=>Task.Run(Exercise).GetAwaiter().GetResult();
    static void Exercise()
    {
        string root=Directory.CreateDirectory(Path.Combine(Runner.OutputDirectory,"queries"+Guid.NewGuid().ToString("N"))).FullName;
        var paths=new[]{"Fault","Repeated"}.Select(label=>{
            var path=Path.Combine(root,label+".marine");
            using(var output=new MarineWriter(path))
                foreach(var p in VesselFaultExample.Build(true))output.Append(p);
            return path;
        }).ToArray();
        new OperatingLibrary(root).Save("Engine idling",VesselBaseline.Create(StudySlice.Build(VesselFaultExample.Build(false))));
        var options=AgentOptions.Parse(["--mcp","--conditions-dir",root,"--capture",paths[0]]);
        var session=new AgentSession(options){HistoryFolder=Path.Combine(root,"index")};
        AgentReply Ask(string name,object args,string client="one")=>session.Execute(new("marine_"+name,JsonSerializer.SerializeToElement(args))
            {Instance=client},CancellationToken.None);
        JsonElement Data(string tool,object args)
        {
            for(int i=0;i<15;i++)
            {
                var reply=Ask(tool,args);
                Check(!reply.Failed,tool+" "+reply.Body);
                var value=reply.Body.GetProperty("data");
                string raw=value.ToString();
                Check(!raw.Contains("Bridge")&&!raw.Contains(".marine")&&!raw.Contains("C:\\")&&!raw.Contains("Fault.marine"),"Private evidence");
                if(!value.TryGetProperty("state",out var state)||state.GetString()=="complete")return value;
            }
            throw new Exception(tool+" stalled");
        }
        var status=Data("open",new{source="captures"});
        var condition=status.GetProperty("conditions")[0].GetProperty("condition").GetString();
        string runId=session.RunId;
        var scanId=Data("correlate",new{runId,condition}).GetProperty("context").GetProperty("scanId").GetString();
        var devices=Data("topology",new{runId,scanId,view="devices"}).GetProperty("items");
        Check(devices.GetArrayLength()>0&&devices[0].GetProperty("model").ValueKind==JsonValueKind.Null,"Topology redaction");
        Data("topology",new{runId,scanId,view="links",device=devices[0].GetProperty("device").GetString()});
        Check(Ask("topology",new{runId,scanId,view="changes"},"two").Failed,"Scan isolation");
        Check(Data("baseline_compare",new{runId,scanId}).GetProperty("context").GetProperty("available").GetBoolean(),"Operating condition");
        session=new(new(paths)){HistoryFolder=Path.Combine(root,"index")};
        Data("open",new{source="history"});
        runId=session.RunId;
        var streams=Data("search_history",new{runId,action="streams",key="metric:battery.voltage"}).GetProperty("items");
        var first=streams[0];
        var trend=Data("search_history",new{runId,action="trend",bins=6,recording=first.GetProperty("recording").GetString(),
            network=first.GetProperty("network").GetString(),key="metric:battery.voltage"}).GetProperty("items");
        Check(trend.GetArrayLength()==6&&trend.EnumerateArray().Any(v=>v.GetProperty("low").GetDouble()<10.5),"Trend is missing a transient");
        var items=Data("recurring",new{runId,action="patterns",minimum=2}).GetProperty("items");
        Check(items.GetArrayLength()>0,"Missing repeated event");
        string pattern=items[0].GetProperty("pattern").GetString()!;
        var events=Data("recurring",new{runId,action="occurrences",pattern}).GetProperty("items");
        Check(events.GetArrayLength()>=2&&events[0].GetProperty("evidence").GetArrayLength()>0,"Packet provenance");
        Data("recurring",new{runId,action="patterns",minimum=1});
        Check(Ask("recurring",new{runId,action="occurrences",pattern}).Failed,"Stale pattern");
        var index=HistoryIndex.Build(paths,Path.Combine(root,"index"));
        var stream=index.Streams.First(s=>s.Key=="metric:battery.voltage");
        foreach(int n in new[]{1,60,360})
        {
            var bins=index.Ranges(stream,stream.First,stream.Last,n,default);
            Check(bins.Sum(b=>b.Count)==stream.Count&&bins.Min(b=>b.Low)==stream.Minimum&&bins.Max(b=>b.High)==stream.Maximum,"Lost extrema");
        }
        try{index.Ranges(stream,stream.First,stream.Last,100,new(true));throw new Exception("Ignored cancellation");}
        catch(OperationCanceledException){}
    }
}
