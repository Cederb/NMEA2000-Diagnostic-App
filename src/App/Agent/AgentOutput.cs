using System;
using System.IO;
using System.Linq;

namespace Nmea.Diagnostics;

internal sealed partial class AgentSession
{
    internal OutputExchange? Exchange {get;set;}
    internal Action<int,bool>? OutputAudit {get;init;}

    OutputExchange? Granted(AgentCall? call)=>desktop&&control&&Exchange is {} grant&&grant.Client==call?.Client?grant:null;
    object OutputStatus(AgentCall? call)
    {
        var g=Granted(call);
        return new{clientCode=desktop&&control?call?.Client?.Code:null,localReviewRequired=g?.Active!=true,
            canStartOutput=g?.State=="ready",canArmOutput=false,grantId=g?.Id,state=g?.State??"unapproved"};
    }
    AgentReply ExchangeCommand(AgentCall call)
    {
        if(!desktop||!control)return Denied();
        var g=Granted(call);
        bool status=call.Name=="marine_output_status";
        if(status&&g==null&&call.Get("grantId")==null)return Result(OutputStatus(call));
        if(g==null)return Denied();
        if(call.Get("grantId") is {} expected&&g.Id!=expected)return AgentReply.Error("stale_grant","This approval has ended. Check marine_status.");
        AgentReply Physical(object data)=>AgentReply.Done(new {runId=RunId,source="physical_output",
            observedUtc=g.Inbox.Observed.Now==default?(DateTime?)null:g.Inbox.Observed.Now,
            elapsedSeconds=(double?)null,privacy=Private?"private":"minimized",data});
        if(call.Name=="marine_output_stop")
        {
            g.Revoke("Stopped by MCP client");
            return Physical(new{grantId=g.Id,state=g.State,revoked=true});
        }
        try {g.Inbox.Pump();}
        catch(Exception){g.Revoke("Response decoding failed");return AgentReply.Error("receive_error","Response decoding failed. Output stopped.");}
        if(status)
        {
            var target=g.Plan.Target;
            var rows=g.Plan.Steps.Select((s,i)=>{
                var packet=s.Packet;
                string? address=target.Protocol=="nmea0183"?OutputExchange.SentenceName(packet):null;
                bool can=OutputRegistry.CanFrames(target);
                string? line=can?OutputPlan.Text(packet):null;
                return new{row=i+1,canFormat=line?.Split(' ')[0],address,
                    bytes=can?packet.Data.Length:StreamOutput.Encode(target,packet).Length,packet.RemoteDlc,
                    allowChanges=g.Limits.AllowChanges&&packet.RemoteDlc==null,
                    message=Private?Clip(line??(address!=null?System.Text.Encoding.ASCII.GetString(packet.Data).TrimEnd('\r','\n'):
                        Convert.ToHexString(StreamOutput.Encode(target,packet))),256):null};
            }).ToArray();
            return Physical(new{grantId=g.Id,clientCode=g.Client.Code,g.State,target.Protocol,rows,
                g.Limits.MinimumMs,g.WaitMs,g.Remaining,g.RemainingMs,g.Submitted,observed=g.Inbox.Sequence,
                receipt=g.ReceiptFor(call.Get("requestId")),deliveryVerified=false,
                ended=g.EndReason!=null,driverFault=g.EndReason?.StartsWith("Driver fault")==true,
                next="Select a row when ready. Check the receipt and use its afterSequence for marine_output_receive."});
        }
        if(call.Name=="marine_output_receive")
        {
            var lane=g.Inbox.Observed;
            long after=call.Arguments.TryGetProperty("afterSequence",out var field)?field.GetInt64():0;
            if(after>g.Inbox.Sequence)return AgentReply.Error("cursor_ahead","Cursor exceeds this session. Start at zero.");
            int limit=call.Int("limit",8);
            var packets=lane.Traffic.Reverse().Where(w=>w.Packet.Sequence>after).Take(limit+1).ToArray();
            var items=packets.Take(limit).Select(w=>{
                var p=w.Packet;
                return new{p.Sequence,p.Utc,p.Protocol,pgn=Pgn(p),w.Rejected,gap=p.Gap!=null,bytes=p.Data.Length,
                    rawHex=Private?Convert.ToHexString(p.Data):null,canId=Private?p.CanId:null,
                    extended=Private&&p.CanId!=null?(bool?)p.Extended:null,remoteDlc=Private?p.RemoteDlc:null,
                    flags=Private&&p.CanId!=null?p.Flags.ToString():null,detail=Private?Clip(w.Detail,256):null};
            }).ToArray();
            long cursor=items.LastOrDefault()?.Sequence??after;
            var chosen=lane.Signals.Where(v=>Visible(v)&&(call.Get("metric") is not string metric||v.Metric==metric)).ToArray();
            int offset=call.Int("signalOffset");
            var signals=chosen.Skip(offset).Take(32).Select(v=>new{signal=Alias("response",g.Id+v.Id),metric=Clip(v.Metric),unit=Clip(v.Unit,25),validity=v.Validity.ToString(),v.Sequence,v.Utc,
                value=v.Value is double x&&double.IsFinite(x)?(double?)x:null,v.Stale,v.Alarm,v.Tentative,v.Pgn,v.Spn,v.Instance,
                source=Private?Clip(v.Source):null}).ToArray();
            return Physical(new{grantId=g.Id,g.State,items,nextSequence=cursor,hasMore=packets.Length>limit,
                possibleGap=items.Any(p=>p.gap)||items.Length>0&&items[0].Sequence>after+1||g.Inbox.Decoded>after&&items.Length==0,
                pending=g.Inbox.Sequence-g.Inbox.Decoded,signals,totalSignals=chosen.Length,withheld=lane.Signals.Count(v=>!Visible(v)),
                observationUtc=lane.Now==default?(DateTime?)null:lane.Now,
                note="Latest signals may predate this command. Check sequence, timestamps and echoes. Responses do not prove causation."});
        }
        if(call.Name=="marine_output_evaluate")
        {
            if(!g.Active)return Denied();
            var receipt=g.ReceiptFor(call.Get("requestId"));
            if(receipt is not {State:"submitted",StartedUtc:DateTime start}||receipt!=g.ReceiptFor())
                return AgentReply.Error("stale_request","Use the latest submitted request before sending a follow-up.");
            var lane=g.Inbox.Observed;
            var v=lane.Signals.FirstOrDefault(x=>Visible(x)&&Alias("response",g.Id+x.Id)==call.Get("signal"));
            if(v==null)return Missing();
            var deadline=start.AddMilliseconds(call.Int("windowMs"));
            if(DateTime.UtcNow<deadline||g.Inbox.Decoded<g.Inbox.Sequence)
                return Physical(new{state="waiting",throughUtc=deadline,deliveryVerified=false});
            var frames=lane.Traffic.Where(w=>w.Packet.Sequence>receipt.AfterSequence&&w.Packet.Utc<=deadline).ToArray();
            bool lost=frames.Any(w=>w.Packet.Gap!=null||w.Rejected)||
                frames.Length>0&&frames[^1].Packet.Sequence!=receipt.AfterSequence+1;
            var samples=lane.Diagnostics.Samples(v.Id).Append(v).DistinctBy(x=>x.Sequence)
                .Where(x=>Visible(x)&&x.Unit==v.Unit&&x.Metric==v.Metric&&x.Sequence>receipt.AfterSequence&&x.Utc>=start&&x.Utc<=deadline).ToArray();
            bool echo=samples.Any(s=>frames.FirstOrDefault(w=>w.Packet.Sequence==s.Sequence) is not {} w||
                g.PossibleEcho(receipt.RequestId,w.Packet));
            string rule=call.Get("rule")!;
            var verdict=EquipmentTest.Evaluate(samples,start,deadline,rule,rule=="value"?call.Number("expected"):0,
                rule=="value"?call.Number("tolerance"):0,!echo&&g.Inbox.Decoded>receipt.AfterSequence,lost);
            // The output inbox publishes sampled values. Positive observations
            // can be cited. Absence of a match cannot establish a hardware fault.
            if((rule=="silence"?verdict.Outcome=="Pass":verdict.Outcome=="Fail")||echo)
                verdict=verdict with {Outcome="Inconclusive",Reason=echo?"Possible echo or missing evidence.":"No conclusive observation in the sampled feedback."};
            return Physical(new{state="complete",receipt.RequestId,signal=call.Get("signal"),fromUtc=start,throughUtc=deadline,
                metric=Clip(v.Metric),unit=Clip(v.Unit,25),verdict,offsetMs=(verdict.ObservedUtc-start)?.TotalMilliseconds,
                possibleEcho=echo,deliveryVerified=false,note="A reply may be unrelated to the submitted message. Confirm independent evidence."});
        }
        if(call.Name!="marine_output_send")return Denied();
        int row=call.Int("row");
        string? text=call.Get("message");
        try
        {
            var result=g.Submit(call.Get("requestId")!,row,text);
            if(result.Error!=null)return AgentReply.Error(result.Error,result.Error switch
            {
                "rate_limit"=>"Wait for the minimum interval. Inspect waitMs in marine_output_status.",
                "busy"=>"Wait for the channel or previous send. Check marine_output_status.",
                "request_conflict"=>"This requestId already refers to a different message.",
                _=>"No further sends permitted under this approval."
            });
            if(!result.Duplicate)OutputAudit?.Invoke(row,text!=null);
            return Physical(new{grantId=g.Id,result.Receipt,result.Duplicate,g.Remaining,deliveryVerified=false,
                next="Poll marine_output_status with this requestId until submitted or terminal. Read marine_output_receive from the receipt afterSequence."});
        }
        catch(Exception ex)when(ex is FormatException or ArgumentException or IOException or InvalidOperationException or InvalidDataException)
        {
            return AgentReply.Error("outside_scope","Use a listed row. Only explicitly permitted value changes in the approved format are accepted.");
        }
    }
}
