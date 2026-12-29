using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

internal sealed record WatchInputState(string Network,string Protocol,string State,long Packets,long Gaps,
    long Dropped,int Retries,DateTime? LastUtc,DateTime? RetryUtc,bool Quiet);

internal sealed record WatchInterval(string Network,DateTime StartUtc,DateTime? EndUtc,string Reason);

internal sealed record WatchSnapshot(bool Running,string State,string? Error,DateTime StartedUtc,DateTime? StoppedUtc,
    string Folder,long Packets,long Saved,long Gaps,long Dropped,long Bytes,long? FreeBytes,TimeSpan? Remaining,
    int Segments,int Expired,bool Awake,WatchInputState[] Inputs,WatchInterval[] Intervals);

// A long-running worker owns the entire lifecycle. Receivers feed their own
// bounded queues. Nothing relies on a Forms timer, window or desktop share.
internal sealed class LongWatch
{
    readonly WatchProfile profile;
    readonly DateTime started=DateTime.UtcNow;
    readonly WatchStorage storage;
    readonly List<WatchInterval> intervals=[];
    readonly Lane[] lanes;
    readonly object lifecycle=new();
    readonly ManualResetEventSlim stop=new();
    WatchSnapshot current;
    bool awake,writeFailed;
    long published,lastCheckpoint;
    string? error;
    internal Task Completion {get;}
    internal string DirectoryPath=>storage.Folder;

    sealed class Lane(InputOptions input)
    {
        internal readonly InputOptions Input=input;
        internal MarineReceiver? Receiver;
        internal long Packets,Gaps,PreviouslyDropped,Sequence,RetryAt,HeardAt;
        internal DateTime Latest;
        internal DateTime? LastUtc,RetryUtc;
        internal int Retries;
        internal WatchInterval? Outage;
        internal bool Quiet=>Outage?.Reason=="No packets";
        internal WatchInputState Snapshot(bool ended)
        {
            string state=ended?"Stopped":RetryUtc.HasValue?"Retry pending":Receiver==null?"Offline":
                Quiet?"Quiet":Receiver.Status=="Opening"?"Opening":Outage!=null?"Awaiting data":LastUtc.HasValue?"Receiving":"Listening";
            return new(Input.Network,Input.Protocol,state,Packets,Gaps,PreviouslyDropped+(Receiver?.Lost??0),
                Retries,LastUtc,ended?null:RetryUtc,Quiet);
        }
    }

    internal static bool Supports(InputOptions input)
    {
        if(input==null||input.NeedsPolling)return false;
        try
        {
            input.Validate();
            if(input.IsAdapter)
            {
                if(input.Register!=null||CanAdapters.Driver(input.Adapter)!=input.Transport)return false;
                return CanAdapters.Mode(input.Adapter) switch
                {
                    CanMode.Silent=>CanAdapters.Features(input.Transport).ListenOnly,
                    CanMode.Gateway=>WaveNetwork.IsGateway(input.Transport),
                    _=>false
                };
            }
            if(input.Protocol=="modbus")
                return input.Register is {MonitorOnly:true}&&input.Transport is "TCP" or InputOptions.Usb485;
            return input.Register==null&&input.Transport is "TCP" or "UDP" or "Serial" or InputOptions.Usb422 or InputOptions.Usb485;
        }
        catch(Exception e) when(e is ArgumentException or IOException or FormatException or InvalidOperationException)
        {return false;}
    }
    internal static void Validate(WatchProfile profile)
    {
        // The serialized form also checks identity, bounds, passive modes,
        // endpoint conflicts and the size of the stored configuration.
        profile.ToJson();
        WatchStorage.CheckFolder(profile.Folder);
    }
    internal LongWatch(WatchProfile profile)
    {
        this.profile=profile with {Inputs=profile.Inputs?.ToArray()??[]};
        Validate(this.profile);
        lanes=this.profile.Inputs.Select(x=>new Lane(x)).ToArray();
        storage=new(this.profile,started);
        current=State(null);
        Completion=Task.Factory.StartNew(Run,CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
    }
    internal static string Recover(string sessionFolder)=>WatchStorage.Recover(sessionFolder);
    internal static MarineArchiveInfo[] ListSegments(string sessionFolder)=>WatchStorage.List(sessionFolder);
    internal WatchSnapshot Snapshot()
    {
        var state=Volatile.Read(ref current);
        return state with {Inputs=state.Inputs.ToArray(),Intervals=state.Intervals.ToArray()};
    }
    internal Task StopAsync()
    {
        lock(lifecycle)if(!stop.IsSet)stop.Set();
        return Completion;
    }
    WatchSnapshot State(DateTime? ended)
    {
        var input=lanes.Select(l=>l.Snapshot(ended.HasValue)).ToArray();
        string status=ended.HasValue?error==null?"Stopped":"Stopped with an error":
            input.Any(i=>i.State is "Offline" or "Retry pending")?"Input interrupted":
            input.Any(i=>i.Quiet)?"Input quiet":
            input.All(i=>i.State=="Opening")?"Opening":"Recording";
        var notices=intervals.Concat(lanes.Select(l=>l.Outage).OfType<WatchInterval>()).OrderBy(x=>x.StartUtc).ToArray();
        return new(!ended.HasValue,status,error,started,ended,storage.Folder,input.Sum(i=>i.Packets),storage.Saved,
            input.Sum(i=>i.Gaps),input.Sum(i=>i.Dropped),storage.Bytes,storage.FreeBytes,storage.Remaining,
            storage.Segments,storage.Expired,awake,input,notices);
    }
    void Publish(bool checkpoint=false)
    {
        long now=Environment.TickCount64;
        if(!checkpoint&&now-published<125)return;
        published=now;
        var state=State(null);
        Volatile.Write(ref current,state);
        if(checkpoint||now-lastCheckpoint>=5000)
        {
            storage.Checkpoint(state);
            lastCheckpoint=now;
        }
    }
    void EndInterval(Lane lane,DateTime now)
    {
        if(lane.Outage is not {} gap)return;
        lane.Outage=null;
        Remember(gap with {EndUtc=now<gap.StartUtc?gap.StartUtc:now});
    }
    void Remember(WatchInterval interval)
    {
        if(intervals.Count>=128)intervals.RemoveAt(0);
        intervals.Add(interval);
    }
    void Open(Lane lane,bool retry)
    {
        lock(lifecycle)
        {
            if(stop.IsSet)return;
            if(retry)lane.Retries++;
            lane.RetryUtc=null;
            lane.HeardAt=Environment.TickCount64;
            lane.Receiver=new MarineReceiver(lane.Input,startSequence:lane.Sequence,previousUtc:lane.Latest);
        }
    }
    static void Release(Lane lane)
    {
        if(lane.Receiver is not {} receiver)return;
        receiver.DisposeAsync().AsTask().GetAwaiter().GetResult();
        lane.PreviouslyDropped+=receiver.Lost;
        lane.Receiver=null;
    }
    void Accept(Lane lane,MarinePacket p)
    {
        lane.Latest=p.Utc;
        lane.Sequence=p.Sequence;
        DateTime time=p.ArrivalUtc??p.Utc;
        if(p.Gap==null)
        {
            lane.Packets++;lane.LastUtc=time;
            lane.HeardAt=Environment.TickCount64;
            EndInterval(lane,time);
        }
        else
        {
            lane.Gaps++;
            if(p.Gap.StartsWith("Input backlog",StringComparison.Ordinal))
            {
                p=p with {Gap="Background receive queue overflow · "+p.Gap};
                Remember(new(lane.Input.Network,time,time,"Receive queue overflow"));
            }
            else
            {
                string detail=new(p.Gap.Take(120).Where(c=>!char.IsControl(c)).ToArray());
                Remember(new(lane.Input.Network,time,time,"Input interruption · "+detail));
            }
        }
        // Even when the disk has failed, finish counting the already queued
        // packets as unrecorded before closing the session.
        if(!writeFailed)
        {
            try{storage.Accept(p);return;}
            catch(Exception e){writeFailed=true;error??=e.GetBaseException().Message;}
        }
        if(p.Gap==null)lane.PreviouslyDropped++;
    }
    int Poll(Lane lane)
    {
        if(lane.Receiver is not {} receiver)
        {
            if(lane.RetryUtc!=null&&Environment.TickCount64>=lane.RetryAt)Open(lane,true);
            return 0;
        }
        int count=0;
        while(count<256&&!writeFailed&&receiver.Read(out var p))
        {
            Accept(lane,p!);
            count++;
        }
        if(receiver.Finished&&receiver.PendingCount==0)
        {
            bool ended=receiver.Status.StartsWith("Stopped · ",StringComparison.Ordinal);
            Release(lane);
            if(stop.IsSet)return count;
            var now=DateTime.UtcNow;
            if(lane.Quiet)EndInterval(lane,now);
            lane.Outage??=new(lane.Input.Network,now,null,"Disconnected");
            if(ended&&lane.Retries<profile.RetryLimit)
            {
                lane.RetryAt=Environment.TickCount64+profile.RetrySeconds*1000L;
                lane.RetryUtc=now.AddSeconds(profile.RetrySeconds);
            }
            Publish(true);
        }
        else if(lane.Outage==null&&receiver.PendingCount==0&&Environment.TickCount64-lane.HeardAt>=profile.QuietSeconds*1000L)
            lane.Outage=new(lane.Input.Network,lane.LastUtc??started,null,"No packets");
        return count;
    }

    // Execution state is thread-local. Request and release on this exact worker.
    [DllImport("kernel32.dll")]
    static extern uint SetThreadExecutionState(uint flags);
    const uint Continuous=0x80000000,SystemRequired=1;
    void Run()
    {
        try
        {
            if(profile.PreventSleep&&OperatingSystem.IsWindows())
            {
                awake=SetThreadExecutionState(Continuous|SystemRequired)!=0;
                if(!awake)throw new IOException("Windows could not keep the computer awake.");
            }
            Publish(true);
            foreach(var lane in lanes)Open(lane,false);
            while(!stop.IsSet)
            {
                int count=0;
                foreach(var lane in lanes)
                {
                    count+=Poll(lane);
                    if(writeFailed)break;
                }
                if(writeFailed)break;
                if(!stop.IsSet&&lanes.All(l=>l.Receiver==null&&l.RetryUtc==null))
                    throw new IOException("All inputs disconnected. Check interfaces and retry settings.");
                storage.Tick();
                Publish();
                if(count==0)stop.Wait(12);
            }
        }
        catch(Exception e){error=e.GetBaseException().Message;}
        finally
        {
            foreach(var lane in lanes)lane.Receiver?.RequestStop();
            foreach(var lane in lanes)
            {
                try
                {
                    if(lane.Receiver is {} receiver)
                    {
                        receiver.DisposeAsync().AsTask().GetAwaiter().GetResult();
                        while(receiver.Read(out var packet))Accept(lane,packet!);
                        lane.PreviouslyDropped+=receiver.Lost;
                        lane.Receiver=null;
                    }
                    EndInterval(lane,DateTime.UtcNow);
                }
                catch(Exception e){error??=e.GetBaseException().Message;}
            }
            if(awake){SetThreadExecutionState(Continuous);awake=false;}
            try{storage.Finish();}
            catch(Exception e){error??=e.GetBaseException().Message;}
            var ended=DateTime.UtcNow;
            try{storage.Checkpoint(State(ended));}
            catch(Exception e){error??=e.GetBaseException().Message;}
            try{storage.Dispose();}
            catch(Exception e){error??=e.GetBaseException().Message;}
            Volatile.Write(ref current,State(ended));
        }
    }
}
