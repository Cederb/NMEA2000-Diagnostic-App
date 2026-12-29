using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

internal sealed partial class AgentSession
{
    internal Func<WatchSnapshot?>? SharedWatch {get;init;}
    internal string[] AuthorizedHistory {get;init;}=[];
    internal string HistoryFolder {get;init;}=Path.Combine(WatchStartup.LocalRoot,"History");
    object? WatchHealth()
    {
        if(SharedWatch?.Invoke() is not {} s)return null;
        return new{s.Running,s.State,s.StartedUtc,s.StoppedUtc,s.Packets,s.Saved,s.Gaps,s.Dropped,s.Bytes,s.Segments,s.Expired,
            s.Awake,fault=s.Error!=null,remainingSeconds=s.Remaining?.TotalSeconds,
            inputs=s.Inputs.Select(i=>new{network=Network(i.Network),i.Protocol,i.Packets,i.Gaps,i.Dropped,i.Retries,i.LastUtc,i.RetryUtc,i.Quiet})};
    }

    sealed class IndexWork(string? client):IProgress<HistoryProgress>
    {
        internal readonly string? Client=client;
        internal readonly CancellationTokenSource Stop=new();
        internal Task<HistoryIndex>? Building;
        internal Task<HistoryPage>? Searching;
        internal HistoryQuery? Query;
        internal Task<HistoryIndex.Range[]>? Bins;
        internal (HistoryStream Stream,DateTime From,DateTime End,int Count)? Trend;
        internal RecurringOptions? Options;
        internal string? ReportId;
        internal Task<RecurringReport>? Analysis;
        internal volatile HistoryProgress? Progress;
        public void Report(HistoryProgress value)=>Progress=value;
    }
    IndexWork? historyJob;
    internal void ClearHistoryJob()
    {
        var job=historyJob;historyJob=null;
        if(job==null)return;
        job.Stop.Cancel();
        var last=Task.WhenAll((Task?)job.Bins??Task.CompletedTask,(Task?)job.Searching??Task.CompletedTask,(Task?)job.Analysis??Task.CompletedTask,(Task?)job.Building??Task.CompletedTask);
        _=last.ContinueWith(done=>{_=done.Exception;job.Stop.Dispose();},TaskScheduler.Default);
    }
    bool VisibleKey(string key,string unit)
    {
        if(key.StartsWith("metric:",StringComparison.Ordinal)||key.StartsWith("alarm:",StringComparison.Ordinal))
            return Private||allowed.Contains(key[(key.IndexOf(':')+1)..])&&units.Contains(unit);
        return key is "claim" or "gap" or "stop"||key.StartsWith("pgn:",StringComparison.Ordinal)&&int.TryParse(key.AsSpan(4),out _)
            ||Private;
    }
    async Task<AgentReply> SearchHistory(AgentCall call,CancellationToken cancel)
    {
        var paths=desktop?AuthorizedHistory:Source is "recording · UTC" or "indexed history"?options.Captures:[];
        if(Replay==null&&Source!="indexed history"||paths.Length==0||paths.Any(p=>!p.EndsWith(".marine",StringComparison.OrdinalIgnoreCase)))
            return AgentReply.Error("no_history","Open completed UTC .marine recordings. Desktop access covers the shared single recording only.");
        var action=call.Get("action");
        bool busy=historyJob?.Building is {IsCompleted:false}||historyJob?.Searching is {IsCompleted:false}||historyJob?.Analysis is {IsCompleted:false}||historyJob?.Bins is {IsCompleted:false};
        if(historyJob!=null&&historyJob.Client!=call.Instance)
        {
            if(busy||action=="cancel")return Denied();
            ClearHistoryJob();
        }
        if(action=="cancel"){ClearHistoryJob();return Result(new{state="canceled"});}
        var job=historyJob??=new(call.Instance);
        var token=job.Stop.Token;
        bool Current()=>historyJob==job&&(IsCurrent?.Invoke()??true);
        async Task<bool> Ready(Task work)
        {
            if(!work.IsCompleted)await Task.WhenAny(work,Task.Delay(1200,cancel));
            cancel.ThrowIfCancellationRequested();
            return work.IsCompleted;
        }
        try
        {
            var build=job.Building??=Task.Run(()=>HistoryIndex.Build(paths,options.IndexDirectory??HistoryFolder,token,job),token);
            if(!await Ready(build))return Current()?Result(new{state="indexing",rows=job.Progress?.Rows,total=job.Progress?.Total}):WrongRun();
            var index=await build;
            if(!Current())return WrongRun();
            if(call.Name=="marine_recurring")return await Patterns(call,index,job,cancel);
            string Rec(string id)=>Alias("archive",id);
            string? recording=call.Get("recording"),network=call.Get("network"),key=call.Get("key");
            var matched=index.Streams.Where(s=>VisibleKey(s.Key,s.Unit)&&(network==null||network==Network(s.Network))&&
                (recording==null||recording==Rec(s.Recording))&&(key==null||key==s.Key)).ToArray();
            if((network!=null||recording!=null||key!=null)&&matched.Length==0)return Missing();
            var origin=index.Recordings.Min(r=>r.Start);var endUtc=index.Recordings.Max(r=>r.End);
            var context=new{startUtc=origin,endUtc,files=index.Recordings.Length,index.Rows,index.Gaps,index.Uncertain,index.Rejected,index.Limited,
                recovered=index.Recordings.Any(r=>r.Recovered),basis="Original UTC. A pause is not proof of device failure."};
            if(action=="streams")
                return Paged(call,matched.Select(s=>new{recording=Rec(s.Recording),network=Network(s.Network),
                    key=Clip(s.Key,128),unit=Clip(s.Unit,32),s.Count,s.First,s.Last,s.Minimum,s.Maximum}),context);
            if(key==null)return InvalidStudy("Select a key from the streams action before searching.");
            if(!Private&&index.Streams.Any(s=>s.Key==key&&!VisibleKey(s.Key,s.Unit)))return Denied();
            double? Number(string name)=>call.Arguments.TryGetProperty(name,out var p)?p.GetDouble():null;
            var from=Number("fromSeconds");var through=Number("throughSeconds");
            if(from>through||from>(endUtc-origin).TotalSeconds||through>(endUtc-origin).TotalSeconds)return BadTime();
            var query=new HistoryQuery(recording==null?null:matched[0].Recording,network==null?null:matched[0].Network,key,
                from.HasValue?AtSeconds(origin,from.Value):null,through.HasValue?AtSeconds(origin,through.Value):null,
                call.Int("offset"),call.Int("limit",12),Number("below"),Number("above"),call.Get("group")=="episodes",
                call.Int("quietMs",1000),call.Get("group")=="interruptions",call.Get("unit"));
            if(action=="trend")
            {
                if(query.Above!=null||query.Below!=null||query.Recurring||query.Interruptions)return InvalidStudy("Choose a numeric stream without thresholds or grouping.");
                var streams=matched.Where(s=>query.Unit==null||s.Unit==query.Unit).ToArray();
                if(streams.Length!=1)return InvalidStudy("Select one recording, network, numeric key and unit from streams.");
                var s=streams[0];var a=query.From??s.First;var b=query.Through??s.Last;int n=call.Int("bins",60);
                var request=(s,a,b,n);
                if(job.Trend!=request)
                {
                    if(job.Bins is {IsCompleted:false})return AgentReply.Error("busy","Cancel or complete the pending trend request.");
                    job.Trend=request;job.Bins=Task.Run(()=>index.Ranges(s,a,b,n,token),token);
                }
                if(!await Ready(job.Bins!))return Current()?Result(new{state="searching"}):WrongRun();
                var series=await job.Bins!;
                if(!Current())return WrongRun();
                return Paged(call,series,new{context,bins=series.Length,unit=Clip(s.Unit,32),s.Key,network=Network(s.Network),recording=Rec(s.Recording)});
            }
            if(job.Query!=query)
            {
                if(job.Searching is {IsCompleted:false})return AgentReply.Error("busy","Repeat the pending search or cancel first.");
                job.Query=query;job.Searching=Task.Run(()=>index.Search(query,token),token);
            }
            if(!await Ready(job.Searching!))return Current()?Result(new{state="searching"}):WrongRun();
            var page=await job.Searching!;
            if(!Current())return WrongRun();
            return Result(new{state="complete",context,page.Total,page.HasMore,nextOffset=page.HasMore?(int?)(query.Offset+query.Limit):null,
                items=page.Items.Select(hit=>new{recording=Rec(hit.Recording),network=Network(hit.Network),hit.Sequence,hit.Utc,
                    seconds=(hit.Utc-origin).TotalSeconds,hit.Uncertain,key,hit.Value,unit=Clip(hit.Unit,32)})});
        }
        catch(OperationCanceledException) when(!cancel.IsCancellationRequested){return WrongRun();}
        catch(OperationCanceledException){if(Current())ClearHistoryJob();throw;}
        catch(ArgumentException){return InvalidStudy("Check the selected key, bounds, offset and grouping. Use numeric filters only on signals.");}
        catch(Exception){if(Current())ClearHistoryJob();return AgentReply.Error("history_unavailable","Verify completed recordings, index integrity and local storage.");}
    }
}
