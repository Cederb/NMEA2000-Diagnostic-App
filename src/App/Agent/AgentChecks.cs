using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

internal sealed partial class AgentSession
{
    readonly List<WorkshopCheck> loggedChecks=[];
    readonly Dictionary<(string?,string),(string Arguments,AgentReply Reply)> checkReceipts=[];
    bool checking;
    sealed record Expectation(MarineValue Signal,string Reference,DateTime From,DateTime Through,
        string Rule,double Expected,double Tolerance);
    sealed record Checked(Expectation Check,EquipmentVerdict Verdict)
    {
        internal object Data()=>new{signal=Check.Reference,metric=Clip(Check.Signal.Metric),unit=Clip(Check.Signal.Unit),
            fromUtc=Check.From,throughUtc=Check.Through,Check.Rule,expected=Check.Rule=="value"?Check.Expected:(double?)null,
            tolerance=Check.Rule=="value"?Check.Tolerance:(double?)null,Verdict.Outcome,Verdict.Reason,Verdict.Observed,
            Verdict.ObservedUtc,Verdict.Sequence,Verdict.Samples,offsetMs=(Verdict.ObservedUtc-Check.From)?.TotalMilliseconds};
        internal WorkshopCheck Report(bool simulation)
        {
            string target=Check.Rule=="value"?$"{Check.Expected:G6} ± {Check.Tolerance:G6} {Check.Signal.Unit}":Check.Rule;
            string actual=Verdict.ObservedUtc is {} t?$" {Verdict.Observed:G6} {Check.Signal.Unit} at {t:HH:mm:ss.fff} UTC (#{Verdict.Sequence}).":"";
            return new($"MCP · {Clip(Check.Signal.Metric)} · {target}",Verdict.Outcome,
                $"{Check.From:HH:mm:ss.fff}–{Check.Through:HH:mm:ss.fff} UTC. {Verdict.Reason}"+actual,Check.Through,simulation);
        }
    }

    // Decode the bounded packet snapshot independently. The graph samples on
    // display can miss short alarms and are unsuitable for pass/fail checks.
    static Checked[] EvaluatePacketWindows(MarineRun scan,MarineWire[] wires,List<Expectation> checks,CancellationToken cancel)
    {
        var ids=checks.Select(c=>c.Signal.Id).ToHashSet();
        var networks=checks.Select(c=>c.Signal.Network).ToHashSet();
        var samples=new List<MarineValue>();
        var lost=new List<MarinePacket>();
        DateTime published=default;
        foreach(var w in wires)
        {
            cancel.ThrowIfCancellationRequested();
            var p=w.Packet;
            if(!networks.Contains(p.Network))continue;
            var read=scan.AcceptPacket(p);
            if(p.Gap!=null||w.Rejected||read.Rejected){lost.Add(p);continue;}
            if(p.Utc>published)published=p.Utc;
            scan.Publish(published);
            foreach(var value in scan.Signals)
                if(ids.Contains(value.Id)&&value.Network==p.Network&&value.Sequence==p.Sequence)
                    samples.Add(value);
        }
        return checks.Select(c=>{
            var network=c.Signal.Network;
            var input=wires.Where(w=>w.Packet.Network==network).Select(w=>w.Packet).ToArray();
            var values=samples.Where(s=>s.Id==c.Signal.Id&&s.Network==network&&
                s.Metric==c.Signal.Metric&&s.Unit==c.Signal.Unit).ToArray();
            bool gap=lost.Any(p=>p.Network==network&&p.Utc>=c.From&&p.Utc<=c.Through);
            bool covered=input.Length>0&&input[0].Utc<=c.From;
            // Do not infer silence when a sender was never established, an input
            // stopped, or the relevant interval fell out of the packet buffer.
            if(c.Rule=="silence")covered&=values.Any(v=>v.Utc<c.From)&&input[^1].Utc>=c.Through;
            var verdict=EquipmentTest.Evaluate(values,c.From,c.Through,c.Rule,c.Expected,c.Tolerance,covered,gap);
            return new Checked(c,verdict);
        }).ToArray();
    }

    internal async Task<AgentReply> CheckResponses(AgentCall call,CancellationToken cancel,bool background)
    {
        if(Validate(call,cancel) is {} problem)return problem;
        bool save=call.Name=="marine_test_log";
        var key=(call.Instance,call.Get("requestId")??"");
        var criteria=call.Arguments.GetProperty("checks");
        if(save&&checkReceipts.TryGetValue(key,out var prior))
            return prior.Arguments==criteria.GetRawText()?prior.Reply:
                AgentReply.Error("request_conflict","Choose a fresh requestId for a different test.");
        if(checking)return AgentReply.Error("busy","A response check is being evaluated.");
        if(save&&loggedChecks.Count+criteria.GetArrayLength()>256)
            return AgentReply.Error("result_limit","The service record has reached 256 checks. Review the current results.");
        var owner=Run;
        DateTime cursor=owner.Now;
        List<Expectation> plan=[];
        foreach(var row in criteria.EnumerateArray())
        {
            string reference=row.GetProperty("signal").GetString()!;
            if(FindSignal(reference) is not {} signal)return Missing();
            int ago=row.TryGetProperty("endAgoMs",out var a)?a.GetInt32():0;
            int window=row.GetProperty("windowMs").GetInt32();
            if(cursor.Ticks<(ago+window)*TimeSpan.TicksPerMillisecond)return BadTime();
            DateTime end=cursor.AddMilliseconds(-ago);
            plan.Add(new(signal,reference,end.AddMilliseconds(-window),end,row.GetProperty("rule").GetString()!,
                row.TryGetProperty("expected",out var e)?e.GetDouble():0,
                row.TryGetProperty("tolerance",out var t)?t.GetDouble():0));
        }
        bool simulation=Source.Contains("simulation",StringComparison.OrdinalIgnoreCase)||Source.Contains("virtual bench",StringComparison.OrdinalIgnoreCase);
        var wires=owner.Traffic.Reverse().ToArray();
        var scan=owner.ForReplay();
        checking=true;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            var token=limit.Token;
            var rows=background?await Task.Run(()=>EvaluatePacketWindows(scan,wires,plan,token),token):
                EvaluatePacketWindows(scan,wires,plan,token);
            token.ThrowIfCancellationRequested();
            if(Run!=owner||IsCurrent?.Invoke()==false||Replay!=null&&cursor!=owner.Now)return WrongRun();
            var result=Result(new{cursorUtc=cursor,simulated=simulation,logged=save,items=rows.Select(r=>r.Data()),
                scope="Retained packet observations. A target match does not prove that an instrument responded. Check loss and independent evidence."});
            if(save)
            {
                foreach(var r in rows)
                {
                    var item=r.Report(simulation);
                    loggedChecks.Add(item);
                    SharedCheck?.Invoke(item);
                }
                checkReceipts[key]=(criteria.GetRawText(),result);
            }
            return result;
        }
        catch(OperationCanceledException) when(!cancel.IsCancellationRequested)
        {return AgentReply.Error("check_timeout","Use a shorter capture or fewer inputs.");}
        finally{checking=false;}
    }
}
