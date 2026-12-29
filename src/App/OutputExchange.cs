using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

// This lane contains driver observations only. Never feed an outbound proposal
// into the response decoder or into the operator's recording.
internal sealed class OutputInbox(InputOptions target)
{
    internal InputOptions Target=>target;
    readonly Channel<MarinePacket> pending=Channel.CreateBounded<MarinePacket>(4096);
    internal MarineRun Observed {get;}=new();
    long sequence;
    DateTime last;
    internal long Sequence=>Interlocked.Read(ref sequence);
    internal long Decoded {get;private set;}
    internal void Bytes(byte[] data)=>Push(data);
    internal void Gap(string reason)=>Push([],gap:reason);
    internal void Frame(ParsedPacket frame)=>Push(frame.Data,frame);
    internal void Issue(ParserIssue issue)
    {
        Gap(issue.Reason);
        throw new IOException("CAN receive error · "+issue.Reason);
    }
    void Push(byte[] bytes,ParsedPacket? frame=null,string? gap=null)
    {
        var now=DateTime.UtcNow;
        if(now>last)last=now;
        var packet=new MarinePacket("Output replies",target.Protocol,Interlocked.Increment(ref sequence),last,bytes)
        {
            Can=target.Can,Register=target.Register,CanId=frame?.CanId,Extended=frame?.Extended??true,
            RemoteDlc=frame?.Remote==true?frame.Dlc:null,Flags=frame?.Flags??CanFrameFlags.None,Gap=gap
        };
        if(!pending.Writer.TryWrite(packet))throw new IOException("Reply backlog exceeded. Observations incomplete.");
    }
    // Called only on the owning UI thread.
    internal void Pump()
    {
        DateTime time=Observed.Now;
        for(int i=0;i<1024&&pending.Reader.TryRead(out var packet);i++)
        {
            Observed.Accept(packet);
            Decoded=packet.Sequence;
            if(time<packet.Utc)time=packet.Utc;
        }
        var now=DateTime.UtcNow;
        if(Decoded>0&&(time!=Observed.Now||now-Observed.Now>TimeSpan.FromMilliseconds(500)))
            Observed.Publish(now>time?now:time);
    }
}

internal sealed record OutputClient(string Instance,int Pid)
{
    internal string Code=>Instance[..10].ToUpperInvariant();
    public override string ToString()=>$"{Code} · process {Pid}";
}

internal sealed record OutputLimits(int Seconds,int Count,int MinimumMs,bool AllowChanges)
{
    internal void Validate()
    {
        if(Seconds is <1 or >1800||Count is <1 or >1000||MinimumMs is <10 or >60000)
            throw new ArgumentOutOfRangeException(nameof(Count));
    }
}

// One app-owned channel per local grant. No remote open, retarget, extension,
// approval or automatic retry. An accepted command consumes its budget even
// if cancellation or a driver failure makes its delivery uncertain.
internal sealed class OutputExchange
{
    internal sealed record Receipt(string RequestId,int Row,string State,long AfterSequence,DateTime? StartedUtc,DateTime? SubmittedUtc);
    sealed record Submission(string Id,MarinePacket Packet,int Spacing);
    readonly object gate=new();
    readonly Dictionary<string,(int Row,string? Message,Receipt Receipt)> receipts=new(StringComparer.Ordinal);
    readonly List<string> audit=[];
    internal string[] LogSince(int offset){lock(gate)return audit.Skip(offset).ToArray();}
    readonly CancellationTokenSource stop=new();
    readonly Func<InputOptions,IExchangePort> create;
    readonly Func<bool> connected;
    readonly long deadline;
    long heartbeat,next;
    volatile bool opened;
    Submission? pending;
    string? reason;
    int submitted;
    string? lastRequest;
    internal string Id {get;}=Guid.NewGuid().ToString("N");
    internal OutputClient Client {get;}
    internal OutputPlan Plan {get;}
    internal OutputLimits Limits {get;}
    internal OutputInbox Inbox {get;}
    internal Task Completion {get;}
    internal int RemainingMs=>(int)Math.Max(0,deadline-Environment.TickCount64);
    internal int Submitted=>Volatile.Read(ref submitted);
    internal int Remaining {get{lock(gate)return Limits.Count-receipts.Count;}}
    internal int WaitMs {get{lock(gate)return (int)Math.Max(0,next-Environment.TickCount64);}}
    internal bool Active=>!stop.IsCancellationRequested&&RemainingMs>0;
    internal string State {get{lock(gate)return !Active?Completion.IsCompleted?"closed":"closing":!opened?"opening":
        pending!=null?"sending":Remaining==0?"receive_only":WaitMs!=0?"cooldown":"ready";}}
    internal string? EndReason {get{lock(gate)return reason;}}
    internal Receipt? ReceiptFor(string? request=null)
    {
        lock(gate)return receipts.TryGetValue(request??lastRequest??"",out var entry)?entry.Receipt:null;
    }
    internal bool PossibleEcho(string request,MarinePacket response)
    {
        lock(gate)
        {
            if(!receipts.TryGetValue(request,out var entry))return true;
            var sent=Message(entry.Row,entry.Message);
            return sent.CanId==response.CanId && sent.Data.AsSpan().SequenceEqual(response.Data);
        }
    }

    internal OutputExchange(OutputApproval approval,OutputClient client,OutputLimits limits,Func<bool> connected,
        Func<InputOptions,IExchangePort>? factory=null)
    {
        limits.Validate();
        Plan=approval.Take();Client=client;Limits=limits;
        if(Plan.Steps.Count>64)throw new ArgumentException("Select up to 64 messages for interactive output.");
        if(limits.AllowChanges&&Plan.Target.Protocol=="modbus")throw new ArgumentException("Only listed Modbus reads are available.");
        this.connected=connected;
        create=factory??(o=>(IExchangePort)OutputRegistry.Create(o));
        Inbox=new(Plan.Target);
        heartbeat=Environment.TickCount64;
        deadline=heartbeat+1000L*limits.Seconds;
        Completion=Task.Factory.StartNew(Work,CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
    }
    internal void Pulse()=>Interlocked.Exchange(ref heartbeat,Environment.TickCount64);
    internal void Revoke(string cause)
    {
        lock(gate)reason??=cause;
        stop.Cancel();
    }
    void Check()
    {
        try
        {
            if(RemainingMs==0)Revoke("Approval expired");
            else if(Environment.TickCount64-Interlocked.Read(ref heartbeat)>2000)Revoke("Review window stopped responding");
            else if(!connected())Revoke("MCP client disconnected");
        }
        catch(Exception){Revoke("MCP client unavailable");}
    }
    internal static string SentenceName(MarinePacket p)=>Encoding.ASCII.GetString(p.Data).Split(',', '*')[0];
    internal MarinePacket Message(int row,string? replacement)
    {
        if(row<1||row>Plan.Steps.Count)throw new ArgumentException("Choose a reviewed row.");
        var original=Plan.Steps[row-1].Packet;
        if(replacement==null)return original;
        if(!Limits.AllowChanges||original.RemoteDlc!=null)throw new ArgumentException("Only the reviewed message is allowed.");
        var target=Plan.Target;
        var packet=OutputRegistry.CanFrames(target)?OutputPlan.CanMessage(target,replacement):StreamOutput.Manual(target,replacement);
        if(OutputRegistry.CanFrames(target))
        {
            if(packet.CanId!=original.CanId||packet.Extended!=original.Extended||packet.Flags!=original.Flags||
                packet.RemoteDlc!=null||packet.Data.Length!=original.Data.Length)
                throw new ArgumentException("Keep the approved identifier, frame type and byte count.");
        }
        else if(target.Protocol=="nmea0183")
        {
            if(SentenceName(packet)!=SentenceName(original))throw new ArgumentException("Keep the approved NMEA address.");
        }
        else if(StreamOutput.Encode(target,packet).Length!=StreamOutput.Encode(target,original).Length)
            throw new ArgumentException("Keep the approved wire length.");
        return packet;
    }
    internal (Receipt? Receipt,string? Error,bool Duplicate) Submit(string id,int row,string? message)
    {
        lock(gate)
        {
            if(receipts.TryGetValue(id,out var prior))
                return prior.Row==row&&prior.Message==message?(prior.Receipt,null,true):(null,"request_conflict",false);
            if(!Active)return(null,"expired",false);
            if(!opened||pending!=null)return(null,"busy",false);
            if(Remaining==0)return(null,"budget_exhausted",false);
            if(WaitMs>0)return(null,"rate_limit",false);
            var packet=Message(row,message);
            int spacing=Math.Max(Limits.MinimumMs,OutputPlan.ValidatePacket(Plan.Target,packet));
            var receipt=new Receipt(id,row,"queued",Inbox.Sequence,null,null);
            receipts.Add(id,(row,message,receipt));lastRequest=id;
            audit.Add($"TX requested · Row {row} · "+(message==null?"exact":message));
            pending=new(id,packet,spacing);
            return(receipt,null,false);
        }
    }
    void Work()
    {
        var cancel=stop.Token;
        using var watch=new System.Threading.Timer(_=>Check(),null,100,100);
        try
        {
            Check();cancel.ThrowIfCancellationRequested();
            using var link=create(Plan.Target);
            link.Observe(Inbox);
            link.Open(Plan.Target,cancel);
            opened=true;
            while(!cancel.IsCancellationRequested)
            {
                bool received=link.Poll(cancel);
                Submission? item;
                lock(gate)item=pending;
                if(item==null)
                {
                    if(!received)cancel.WaitHandle.WaitOne(4);
                    continue;
                }
                Check();cancel.ThrowIfCancellationRequested();
                lock(gate)
                {
                    var r=receipts[item.Id];
                    receipts[item.Id]=(r.Row,r.Message,r.Receipt with {State="sending",StartedUtc=DateTime.UtcNow,AfterSequence=Inbox.Sequence});
                }
                cancel.ThrowIfCancellationRequested();
                link.Send(item.Packet,cancel);
                lock(gate)
                {
                    var r=receipts[item.Id];
                    receipts[item.Id]=(r.Row,r.Message,r.Receipt with {State="submitted",SubmittedUtc=DateTime.UtcNow});
                    next=Environment.TickCount64+item.Spacing;
                    Interlocked.Increment(ref submitted);
                    pending=null;
                }
            }
        }
        catch(OperationCanceledException)when(cancel.IsCancellationRequested){}
        catch(Exception e)
        {
            lock(gate)reason="Driver fault · "+e.GetBaseException().Message;
        }
        finally
        {
            lock(gate)
            {
                if(pending is {} item)
                {
                    var r=receipts[item.Id];
                    receipts[item.Id]=(r.Row,r.Message,r.Receipt with {State=r.Receipt.StartedUtc==null?"cancelled":"uncertain"});
                    pending=null;
                }
            }
            Revoke("Stopped");
        }
    }
}
