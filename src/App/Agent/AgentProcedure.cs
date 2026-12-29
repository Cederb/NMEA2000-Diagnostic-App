using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

internal sealed partial class AgentSession
{
    readonly record struct ProcedureOwner(string? Client,int Pid);
    sealed record PreparedTest(string Id,string Run,ProcedureTrace Trace);
    sealed record TestCitation(string Id,string Run,ProcedureOwner Owner,string? Stream,bool Video,bool Audio,
        DateTime From,WorkshopCheck[] Items);
    readonly Dictionary<ProcedureOwner,PreparedTest> procedurePlans=[];
    readonly Queue<TestCitation> procedureCitations=[];
    bool procedureBusy;
    internal static bool IsProcedureTool(string name)=>name is
        "marine_procedure_prepare" or "marine_procedure_simulate" or "marine_procedure_evaluate";
    internal void ResetProcedures(){procedurePlans.Clear();procedureCitations.Clear();}
    static ProcedureOwner CallerOf(AgentCall call)=>new(call.Instance,call.Pid);
    internal bool TryProcedureEvidence(AgentCall call,string resultId,out WorkshopCheck[] checks)
    {
        checks=[];
        var item=procedureCitations.FirstOrDefault(x=>x.Id==resultId&&x.Run==RunId&&x.Owner==CallerOf(call));
        if(item==null||IsCurrent?.Invoke()==false)return false;
        if(item.Stream!=null&&(MediaPermission() is not {} media||media.StreamId!=item.Stream||
            item.Video&&!media.Video||item.Audio&&!media.Audio||media.Start>item.From))return false;
        checks=[..item.Items];
        return true;
    }

    static IEnumerable<MarinePacket> ObservationRows(StudySource source,DateTime start,DateTime end,CancellationToken cancel)
    {
        long bytes=0;
        int count=0;
        foreach(var row in source.Recording?.Rows()??source.Recent)
        {
            cancel.ThrowIfCancellationRequested();
            if(row.Utc<start)continue;
            if(row.Utc>end){if(source.Recording!=null)yield break;continue;}
            if(++count>StudySlice.MaxPackets||(bytes+=FlightInbox.Cost(row))>48L*1024*1024)
                throw new InvalidDataException("Shorten the procedure or select a smaller capture.");
            yield return row;
        }
    }

    internal async Task<AgentReply> Procedure(AgentCall call,CancellationToken cancel,bool background)
    {
        if(Validate(call,cancel) is {} problem)return problem;
        if(!IsProcedureTool(call.Name)||IsCurrent?.Invoke()==false)return Denied();
        if(procedureBusy)return AgentReply.Error("busy","A previous procedure is still being processed.");
        var client=CallerOf(call);
        var owner=Run;
        bool Current()=>RunId==call.Get("runId")&&owner==Run&&IsCurrent?.Invoke()!=false;
        procedureBusy=true;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        var token=limit.Token;
        Task<T> Work<T>(Func<T> compute)=>background?Task.Run(compute,token):Task.FromResult(compute());
        try
        {
            if(call.Name=="marine_procedure_prepare")
            {
                var plan=ReadProcedure(call);
                Procedures.Validate(plan);
                var input=plan.Replay!=null?Replay?.Fork():null;
                var trace=await Work(()=>Procedures.Prepare(plan,input?.Rows(),token));
                token.ThrowIfCancellationRequested();
                if(!Current())return WrongRun();
                if(procedurePlans.Count>=4&&!procedurePlans.ContainsKey(client))
                    procedurePlans.Remove(procedurePlans.Keys.First());
                var prepared=new PreparedTest(Guid.NewGuid().ToString("N"),RunId,trace);
                procedurePlans[client]=prepared;
                return Result(new{procedureId=prepared.Id,plan.Title,trace.DurationMs,frames=trace.Tape.Length,trace.Skipped,
                    source=plan.Replay==null?"virtual channels":"private replay",checks=plan.Checks.Select(DescribeCheck),
                    sequence=plan.Sequence?.Steps.Select(s=>new{s.Stimulus,s.Seconds,s.From,s.To}),
                    sent=false,next="Use marine_procedure_simulate to inspect the virtual result. Use marine_procedure_evaluate for independent evidence."});
            }
            if(!procedurePlans.TryGetValue(client,out var active)||active.Run!=RunId||active.Id!=call.Get("procedureId"))
                return Missing();
            var test=active.Trace;
            if(call.Name=="marine_procedure_simulate")
            {
                if(Has(call,"offset")&&!Has(call,"grantId"))return InvalidStudy("An offset requires an active grantId.");
                var grant=Has(call,"grantId")?Granted(call):null;
                if(Has(call,"grantId")&&(grant==null||grant.Id!=call.Get("grantId")||!grant.Active))return Denied();
                var result=await Work(()=>(
                    Report:Procedures.Simulate(test,token),
                    Rows:grant==null?null:MatchRows(grant.Plan,test,call.Int("offset"),token)));
                token.ThrowIfCancellationRequested();
                if(!Current())return WrongRun();
                if(grant!=null&&(!grant.Active||Granted(call)!=grant))return Denied();
                return RememberProcedure(client,active,result.Report,true,null,result.Rows);
            }

            var source=StudySource.Capture(Run,Replay);
            DateTime origin,end;
            bool live=source.Recording==null;
            if(!live)
            {
                double offset=NumberOr(call,"startSeconds",0);
                if(Has(call,"endAgoMs"))return InvalidStudy("Use startSeconds for replay.");
                if(!InRange(offset))return BadTime();
                origin=AtSeconds(source.Recording!.Start,offset);
                end=source.Recording.End;
            }
            else
            {
                if(Has(call,"startSeconds"))return InvalidStudy("Use endAgoMs for live input.");
                if(source.Recent.Length==0)return Gone();
                end=source.Cursor.AddMilliseconds(-call.Int("endAgoMs"));
                origin=end.AddMilliseconds(-test.DurationMs);
                if(origin<source.Recent.Min(p=>p.Utc))return Gone();
            }
            var stop=origin.AddMilliseconds(test.DurationMs);
            if(end>stop)end=stop;
            bool video=test.Plan.Checks.Any(c=>c.Kind=="visual"),audio=test.Plan.Checks.Any(c=>c.Kind=="audio");
            MediaAccess? grantMedia=null;
            if(video||audio)
            {
                if(MediaPermission() is not {} access||video&&!access.Video||audio&&!access.Audio||live!=access.Live||origin<access.Start)
                    return Denied();
                if(call.Get("streamId")!=access.StreamId)
                    return AgentReply.Error("stale_stream","Pass the current streamId from marine_media_status.");
                if(pendingMedia is {IsCompleted:false})return AgentReply.Error("busy","A previous media read is still finishing.");
                if(video&&!videoBudget.Take()||audio&&!audioBudget.Take())
                    return AgentReply.Error("rate_limit","Wait before reading shared media again.");
                grantMedia=access;
            }
            else if(Has(call,"streamId"))return InvalidStudy("A streamId is only used for camera or audio checks.");
            EquipmentVerdict Read(ProcedureCheck check,DateTime from,DateTime through)
            {
                if(grantMedia==null||!grantMedia.Valid()||from<grantMedia.Start||
                    !(check.Kind=="visual"?grantMedia.Video:grantMedia.Audio))throw new UnauthorizedAccessException();
                return ProcedureMedia.Evaluate(grantMedia.Source,check,from,through,token,grantMedia.Valid);
            }
            var task=Work(()=>Procedures.Observe(test,ObservationRows(source,origin,end,token),origin,end,token,Read,Visible));
            if(grantMedia!=null)pendingMedia=task;
            var report=await task;
            token.ThrowIfCancellationRequested();
            if(!Current())return WrongRun();
            if(grantMedia!=null&&(!grantMedia.Valid()||MediaPermission() is not {} current||current.StreamId!=grantMedia.StreamId||
                current.Source!=grantMedia.Source||current.Start>origin||video&&!current.Video||audio&&!current.Audio))return Denied();
            bool simulated=Source.Contains("simulation",StringComparison.OrdinalIgnoreCase)||
                Source.Contains("virtual bench",StringComparison.OrdinalIgnoreCase);
            return RememberProcedure(client,active,report,simulated,grantMedia,null);
        }
        catch(OperationCanceledException) when(!cancel.IsCancellationRequested)
        {return AgentReply.Error("procedure_timeout","Use a shorter test or fewer checks.");}
        catch(UnauthorizedAccessException){return Denied();}
        catch(KeyNotFoundException){return Missing();}
        catch(ArgumentException e){return InvalidStudy(Clip(e.Message,240)!);}
        catch(Exception e) when(e is IOException or InvalidOperationException or InvalidDataException or FormatException or NotSupportedException or OverflowException)
        {return AgentReply.Error("procedure_unavailable","Check plan limits, source coverage, replay filters and authorized tracks.");}
        finally{procedureBusy=false;if(pendingMedia?.IsCompleted==true)pendingMedia=null;}
    }
}
