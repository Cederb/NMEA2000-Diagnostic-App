using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

internal sealed record IncidentRule(string Metric,string Unit,bool Below,double Limit)
{
    internal bool Violated(MarineValue value)=>value.Metric==Metric&&value.Unit==Unit&&
        value.Validity==FieldValidity.Valid&&!value.Stale&&!value.Tentative&&
        value.Value is double n&&double.IsFinite(n)&&(Below?n<Limit:n>Limit);
}
internal sealed record IncidentSettings(int BeforeSeconds=30,int AfterSeconds=15,int CooldownSeconds=60,
    int TimeoutSeconds=10,int BudgetMiB=256,bool Interruptions=true,bool Silence=true,bool SourceLoss=true,
    bool Reconnect=false,IncidentRule? Threshold=null,FlightRule? Rule=null,int MediaMask=0,int KeepEvents=0)
{
    internal void Validate()
    {
        if(BeforeSeconds is <1 or >300||AfterSeconds is <1 or >300||CooldownSeconds is <1 or >3600||
           TimeoutSeconds is <1 or >3600||BudgetMiB is <8 or >8192||KeepEvents is <0 or >IncidentMonitor.MaxFiles)
            throw new ArgumentException("Check the recording window, timeout, retention and disk budget.");
        if(Threshold is {} r&&(!double.IsFinite(r.Limit)||string.IsNullOrWhiteSpace(r.Metric)||r.Metric.Length>128||r.Unit.Length>64))
            throw new ArgumentException("Choose a supported metric and a numeric threshold.");
        Rule?.Validate();
        if(MediaMask is <0 or >3||Rule?.NeedsVideo==true&&(MediaMask&1)==0||Rule?.NeedsAudio==true&&(MediaMask&2)==0)
            throw new ArgumentException("Include the camera or microphone required by the rule.");
    }
}

// Only counts, times and generated labels are shared with an MCP client.
internal sealed record IncidentSnapshot(bool Armed,DateTime StartedUtc,DateTime? StoppedUtc,long Packets,long Interruptions,
    long Triggers,long Suppressed,int Captures,int Partial,int Empty,int Failed,long Bytes,int ReconnectAttempts,
    DateTime? LastPacketUtc,DateTime? LastTriggerUtc,string? LastTrigger,bool Collecting,bool Writing,bool StorageHalted,
    int BufferedRows,long TrimmedRows,int Sources,int QuietSources,bool RetryPending)
{
    public int Inputs {get;init;}
    public int QuietInputs {get;init;}
    public long LostPackets {get;init;}
    public int Rejected {get;init;}
    public bool TimeUncertain {get;init;}
    public int Pending {get;init;}
    public int Expired {get;init;}
}

internal sealed record IncidentEvent(DateTime TriggerUtc,string Reason,string? File,int Rows,long Bytes,bool Shortened,string Result);

// A single worker owns event windows, decoders and rule state. The UI can request
// a manual trigger or read a snapshot under gate. Producers use FlightInbox only.
internal sealed class IncidentMonitor
{
    internal const int MaxRows=65536, MaxFiles=512;
    const long MiB=1024*1024, HalfBuffer=16*MiB, Reserve=512*MiB;
    sealed class Feed(LiveConnection input)
    {
        internal readonly LiveConnection Input=input;
        internal readonly InputOptions Options=input.Options;
        internal readonly long Baseline=input.Sequence;
        internal long Generation=input.Generation;
        internal DateTime? Last,NextRetry;
        internal int Attempts;
        internal bool Quiet;
        internal bool Native=>Options.Protocol is "nmea2000" or "ydraw" or "j1939";
    }
    readonly object gate=new();
    readonly Dictionary<string,Feed> feeds;
    readonly Queue<MarinePacket> history=[];
    readonly Dictionary<(string Network,string Source),DateTime> seen=[];
    readonly HashSet<(string Network,string Source)> missing=[];
    readonly HashSet<string> exceeded=[];
    readonly List<IncidentEvent> events=[];
    readonly DateTime started;
    readonly FlightStorage storage;
    readonly FlightTriggers? triggers;
    readonly FlightInbox? inbox;
    readonly Task? consumer;
    DateTime? stopped,lastPacket,lastTrigger,lastTrimmed;
    DateTime until,cooldown;
    long packets,interruptions,triggerCount,suppressed,trimmed,bufferCost,captureCost;
    bool collecting,shortened,timeUncertain;
    int captureRows,rejected;
    string? reason;
    Task<IncidentEvent>? writing;
    Task? finish;
    internal bool Armed {get{lock(gate)return stopped==null;}}
    internal string? Error {get;private set;}
    internal string? SummaryError {get;private set;}
    internal string Folder {get;}
    internal LiveConnection Input=>Inputs[0];
    internal IReadOnlyList<LiveConnection> Inputs {get;}
    internal bool Includes(LiveConnection input)=>Inputs.Contains(input);
    internal IncidentSettings Settings {get;}
    internal IReadOnlyList<IncidentEvent> Events {get{lock(gate)return events.ToArray();}}
    internal IncidentSnapshot Snapshot()
    {
        lock(gate)return new(stopped==null,started,stopped,packets,interruptions,triggerCount,suppressed,
            events.Count(e=>e.Result=="Saved"),events.Count(e=>e.Shortened),events.Count(e=>e.Result=="No packets"),
            events.Count(e=>e.Result=="Storage stopped"),storage.Bytes,feeds.Values.Sum(f=>f.Attempts),lastPacket,lastTrigger,
            reason,collecting,writing!=null,Error!=null,history.Count,trimmed,seen.Count,missing.Count,
            feeds.Values.Any(f=>f.NextRetry!=null))
        {
            Inputs=feeds.Count,QuietInputs=feeds.Values.Count(f=>f.Quiet),LostPackets=inbox?.Lost??0,Rejected=rejected,
            TimeUncertain=timeUncertain,Pending=inbox?.Pending??0,Expired=events.Count(e=>e.Result=="Expired")
        };
    }

    internal static bool CanRetry(InputOptions input)=>!input.IsAdapter&&!input.NeedsPolling&&input.Register==null&&
        (input.LocalSerial||input.Transport is "TCP" or "UDP");
    // Manual clock constructor used for deterministic, hardware-free checks.
    internal IncidentMonitor(LiveConnection input,IncidentSettings settings,string parent,DateTime now,Func<long>? available=null)
        :this([input],settings,parent,now,null,null,available){}
    internal IncidentMonitor(LiveConnection[] inputs,IncidentSettings settings,string parent,DateTime now,
        MarineRun? probe,FlightMedia? media,Func<long>? available=null)
    {
        settings.Validate();
        if(inputs.Length is <1 or >16||inputs.Select(i=>i.Options.Network).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=inputs.Length)
            throw new ArgumentException("Choose one to sixteen distinct inputs.");
        if(settings.Reconnect&&inputs.Any(i=>!CanRetry(i.Options)))throw new ArgumentException("Only passive network and serial inputs can reconnect.");
        if(settings.MediaMask!=0&&media==null)throw new ArgumentException("Start the selected media first.");
        var directory=new DirectoryInfo(parent);
        if(!directory.Exists||!Path.IsPathFullyQualified(parent)||directory.Root.FullName.StartsWith(@"\\",StringComparison.Ordinal)||
           new DriveInfo(directory.Root.FullName).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException("Choose an existing folder on a local disk.");
        for(var part=directory;part!=null;part=part.Parent)
            if((part.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Choose a local folder without redirected directories.");
        Inputs=inputs.ToArray();feeds=inputs.ToDictionary(i=>i.Options.Network,i=>new Feed(i));
        Settings=settings;started=now;
        if(settings.Rule is {} rule)
        {
            if(rule.Conditions.Any(c=>c.Network!=""&&!feeds.ContainsKey(c.Network)||c.Peer!=""&&!feeds.ContainsKey(c.Peer)))
                throw new ArgumentException("Select all inputs referenced by the advanced rule.");
            triggers=new FlightTriggers(rule,now);
        }
        var free=available??(()=>new DriveInfo(directory.Root.FullName).AvailableFreeSpace);
        if(free()<Reserve+MiB)throw new IOException("Leave at least 513 MiB free for monitoring and the system reserve.");
        Folder=Directory.CreateDirectory(Path.Combine(directory.FullName,$"Watch-{started:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}")).FullName;
        storage=new(Folder,settings,free,media);
        if(probe!=null)
        {
            inbox=new();
            foreach(var input in Inputs)input.SetFlight(inbox);
            consumer=Task.Run(()=>Consume(probe));
        }
    }

    static DateTime Time(MarinePacket p)=>p.ArrivalUtc??p.Utc;
    void Trim(DateTime now)
    {
        while(history.TryPeek(out var first))
        {
            bool expired=(now-Time(first)).TotalSeconds>Settings.BeforeSeconds;
            if(!expired&&history.Count<=MaxRows&&bufferCost<=HalfBuffer)break;
            if(!expired){trimmed++;lastTrimmed=Time(first);}
            bufferCost-=FlightInbox.Cost(history.Dequeue());
        }
    }
    void Source(string network,string id,DateTime now)
    {
        var key=(network,id);
        if(!Settings.SourceLoss||id==""||seen.Count>=1024&&!seen.ContainsKey(key))return;
        if(!seen.TryGetValue(key,out var last)||now>last){seen[key]=now;missing.Remove(key);}
    }
    async Task Consume(MarineRun probe)
    {
        var timer=Stopwatch.StartNew();
        var last=started;
        try
        {
            lock(gate)Checkpoint();
            while(!inbox!.Drained)
            {
                int count=0;
                while(count<256&&inbox.TryRead(out var p))
                {
                    count++;
                    MarineValue[] fresh=[];
                    bool invalid=false;
                    var feed=feeds[p.Network];
                    if(Settings.Threshold!=null||triggers!=null||Settings.SourceLoss&&!feed.Native)
                    {
                        var read=probe.AcceptFresh(p,out fresh);
                        invalid=read.Rejected&&p.Gap==null;
                    }
                    lock(gate)
                    {
                        if(invalid){rejected++;triggers?.Reset();}
                        OfferCore(p,fresh,invalid);
                        if(Time(p)>last)last=Time(p);
                    }
                }
                if(timer.ElapsedMilliseconds>=80)
                {
                    // A backlog must not cause a false timeout on a busy receiver.
                    Tick(inbox.Pending==0?DateTime.UtcNow:last,[]);
                    timer.Restart();
                }
                if(count==0)await Task.Delay(12).ConfigureAwait(false);
            }
        }
        catch(Exception ex)
        {
            inbox!.Close();
            lock(gate){Error=ex.GetBaseException().Message;shortened=true;}
        }
    }

    internal void Offer(MarinePacket p){lock(gate)if(stopped==null)OfferCore(p,[]);}
    void OfferCore(MarinePacket p,MarineValue[] fresh,bool invalid=false)
    {
        var time=Time(p);
        if(!feeds.TryGetValue(p.Network,out var feed)||p.Sequence<=feed.Baseline||time<started&&inbox==null)return;
        if(p.ClockNote!=null||p.ArrivalUtc.HasValue&&p.ArrivalUtc!=p.Utc||time<started||time<feed.Last)timeUncertain=true;
        if(collecting&&time>until&&Settings.MediaMask==0)Seal();
        history.Enqueue(p);bufferCost+=FlightInbox.Cost(p);Trim(time);
        if(collecting&&time<=until)
        {
            if(captureRows>=2*MaxRows||captureCost+FlightInbox.Cost(p)>2*HalfBuffer){shortened=true;Seal();}
            else
            {
                storage.Append(p);captureRows++;captureCost+=FlightInbox.Cost(p);
                shortened|=p.Gap!=null;
            }
        }
        if(p.Gap!=null)
        {
            exceeded.RemoveWhere(id=>id.StartsWith(p.Network+"|",StringComparison.Ordinal));
            if(p.Gap!=MarinePacket.OperatorStop)
            {
                interruptions++;
                if(Settings.Interruptions)Fire(time,"Input interruption");
            }
        }
        else
        {
            if(!lastPacket.HasValue||time>lastPacket)lastPacket=time;
            feed.Last=time;feed.Quiet=false;packets++;
            if(Settings.SourceLoss&&feed.Native&&p.Extended)
            {
                uint? id=p.CanId;
                if(p.Protocol=="ydraw"&&YachtRaw.TryParse(p.Data,out _,out uint raw,out _))id=raw;
                if(id is uint can&&Header.Decode(can,true) is {Source:<254} header)Source(p.Network,header.Source.ToString(),time);
            }
            Readings(fresh,time);
        }
        if(!invalid&&triggers?.Offer(p,fresh,time)==true)Fire(time,"Advanced rule");
    }
    void Readings(MarineValue[] readings,DateTime now)
    {
        foreach(var v in readings)
        {
            if(!feeds.TryGetValue(v.Network,out var feed)||v.Sequence<=feed.Baseline||v.Utc<started&&inbox==null)continue;
            if(!feed.Native&&v.Utc<=now)Source(v.Network,v.EquipmentId==""?v.Source:v.EquipmentId,v.Utc);
            if(Settings.Threshold is not {} rule||v.Metric!=rule.Metric||v.Unit!=rule.Unit||
               v.Stale||v.Tentative||v.Validity!=FieldValidity.Valid||v.Value is not double n||!double.IsFinite(n))continue;
            if(rule.Violated(v))
            {
                if(exceeded.Count<4096&&exceeded.Add(v.Id))Fire(now,"Signal limit");
            }
            else exceeded.Remove(v.Id);
        }
    }
    void DrainMedia(DateTime now)
    {
        if(Settings.MediaMask==0)return;
        storage.DrainMedia(now,sample=>{
            if(triggers?.Media(sample)==true)Fire(now,"Advanced rule");
        });
    }
    internal void Tick(DateTime now,MarineValue[] readings)
    {
        lock(gate)
        {
            if(stopped!=null)return;
            CollectWrite();
            DrainMedia(now);
            Trim(now);
            if(collecting&&now>=until.AddSeconds(Settings.MediaMask==0?0:5))Seal();
            Readings(readings,now);
            if(triggers?.Tick(now)==true)Fire(now,"Advanced rule");
            if(Settings.Silence)
                foreach(var f in feeds.Values)
                    if(!f.Quiet&&(now-(f.Last??started)).TotalSeconds>=Settings.TimeoutSeconds)
                    {
                        f.Quiet=true;Fire(now,"No messages");
                    }
            foreach(var pair in seen)
                if((now-pair.Value).TotalSeconds>=Settings.TimeoutSeconds&&missing.Add(pair.Key))
                    Fire(now,"Source missing");
        }
    }
    internal bool Trigger(DateTime now)
    {
        lock(gate)
        {
            if(stopped!=null)return false;
            CollectWrite();
            return Fire(now,"Manual");
        }
    }
    bool Fire(DateTime now,string why)
    {
        triggerCount++;
        if(Error!=null||now<cooldown||writing!=null||collecting){suppressed++;return false;}
        if(events.Count>=MaxFiles){Error="Event count limit reached. Start another watch.";suppressed++;return false;}
        Trim(now);
        lastTrigger=now;reason=why;
        until=now.AddSeconds(Settings.AfterSeconds);
        captureRows=history.Count;captureCost=bufferCost;
        shortened=(now-started).TotalSeconds<Settings.BeforeSeconds||
            lastTrimmed is {} loss&&(now-loss).TotalSeconds<=Settings.BeforeSeconds||
            history.Any(p=>p.Gap!=null);
        try
        {
            storage.Start(now,why,history.ToArray(),events.Count+1,Settings.BudgetMiB*MiB-storage.Bytes);
            collecting=true;
            return true;
        }
        catch(Exception ex){StorageError(ex);return false;}
    }
    void Seal()
    {
        if(!collecting)return;
        if(captureRows==0&&Settings.MediaMask!=0)
        {
            // Bound the available replay interval using explicit gaps. A single
            // marker would leave a zero-duration replay with no seekable media.
            var lane=feeds.Values.First();
            var from=lastTrigger!.Value.AddSeconds(-Settings.BeforeSeconds);
            if(from<started)from=started;
            var end=stopped is {} stop&&stop<until?stop:until;
            var noTraffic=new MarinePacket(lane.Options.Network,lane.Options.Protocol,lane.Baseline+1,from,[])
                {Can=lane.Options.Can,Register=lane.Options.Register,Gap="No bus traffic in this media event"};
            storage.Append(noTraffic);
            if(end>from)storage.Append(noTraffic with {Sequence=noTraffic.Sequence+1,Utc=end});
            shortened=true;
        }
        bool partial=shortened;
        collecting=false;captureCost=0;
        cooldown=until.AddSeconds(Settings.CooldownSeconds);
        writing=Task.Run(()=>storage.Finish(partial));
    }
    void Checkpoint()
    {
        try{storage.Checkpoint(Snapshot(),events.ToArray());}
        catch(Exception e){SummaryError=e.GetBaseException().Message;}
    }
    void StorageError(Exception e)
    {
        Error=e.GetBaseException().Message;
        events.Add(new(lastTrigger!.Value,reason!,null,0,0,true,"Storage stopped"));
    }
    void CollectWrite()
    {
        if(writing is not {IsCompleted:true} work)return;
        try
        {
            events.Add(work.GetAwaiter().GetResult());
            var expired=storage.ExpiredFiles;
            if(expired.Length>0)
                for(int i=0;i<events.Count;i++)
                    if(events[i].File is {} file&&expired.Contains(file))
                        events[i]=events[i] with {File=null,Result="Expired"};
        }
        catch(Exception e){StorageError(e);}
        writing=null;
        if(stopped==null)Checkpoint();
    }

    internal bool RetryDue(DateTime now,bool failed)=>RetryDue(Input,now,failed);
    internal bool RetryDue(LiveConnection input,DateTime now,bool failed)
    {
        lock(gate)
        {
            var f=feeds[input.Options.Network];
            if(stopped!=null||!Settings.Reconnect||Error!=null||!failed||f.Attempts>=3){f.NextRetry=null;return false;}
            f.NextRetry??=now.AddSeconds(f.Attempts==0?2:f.Attempts==1?5:15);
            return now>=f.NextRetry;
        }
    }
    internal bool Matches=>feeds.Values.All(f=>f.Input.Generation==f.Generation&&ReferenceEquals(f.Input.Options,f.Options));
    internal void Retrying(LiveConnection? input=null)
    {
        lock(gate)
        {
            var f=feeds[(input??Input).Options.Network];f.Attempts++;f.NextRetry=null;
        }
    }
    internal void Reconnected(LiveConnection input)=>feeds[input.Options.Network].Generation=input.Generation;
    internal Task StopAsync(DateTime now)
    {
        lock(gate)
        {
            if(finish!=null)return finish;
            stopped=now;
            foreach(var f in feeds.Values)
            {
                f.NextRetry=null;
                if(inbox!=null)f.Input.SetFlight(null);
            }
            inbox?.Close();
            return finish=Task.Run(()=>Finish(now));
        }
    }
    async Task Finish(DateTime now)
    {
        if(consumer!=null)await consumer.ConfigureAwait(false);
        lock(gate)
        {
            try{DrainMedia(now);}
            catch(Exception e){Error=e.GetBaseException().Message;shortened=true;}
            if(collecting){shortened|=now<until;Seal();}
            history.Clear();bufferCost=0;
        }
        if(writing!=null)
        {
            try{await writing.ConfigureAwait(false);}catch(Exception){/* CollectWrite records the storage failure. */}
        }
        lock(gate){CollectWrite();Checkpoint();}
        try{storage.Dispose();}
        catch(Exception e){SummaryError=e.GetBaseException().Message;}
    }
}
