using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace Nmea.Diagnostics;

// Private, declarative snapshot. Evidence points to the original recording.
// No executable expressions, paths, packet bodies or media are stored.
internal sealed record VesselBaseline(int Version,DateTime Start,DateTime End,bool Partial,bool ClockUncertain,
    VesselBaseline.Bus[] Inputs,VesselBaseline.Device[] Devices,VesselBaseline.Series[] Channels,VesselBaseline.Link[] Links)
{
    internal sealed record Bus(string Network,string Protocol,int Count,double SpanSeconds,double? Load,StudyEvidence First);
    internal sealed record Device(string Network,string Source,string Identity,string Model,string Firmware,string Serial,
        int Count,StudyEvidence First,StudyEvidence Last,StudyEvidence? Announcement);
    internal sealed record Key(string Network,string Source,string Metric,string Unit,string Field,bool Message);
    internal sealed record Series(Key Id,int Count,double? PeriodMs,double? JitterMs,double? Minimum,double? Maximum,
        StudyEvidence First,StudyEvidence? Low,StudyEvidence? High);
    internal sealed record Link(Key Left,Key Right,int Pairs,double OffsetMs,bool Configured,StudyEvidence Source,StudyEvidence Target);
    sealed record Sample(MarinePacket Packet,double? Number,string? Signal);
    const int MaxChannels=4096,MaxDevices=2048,MaxLinks=128,MaxBytes=8*1024*1024;
    internal string Summary=>$"{Inputs.Length} inputs · {Devices.Length} sources · {Channels.Length} streams · {Links.Length} links · {(End-Start).TotalSeconds:N1} s"+
        (Partial?" · limited coverage":"")+(ClockUncertain?" · check timing":"");
    static readonly JsonSerializerOptions json=new()
    {
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,MaxDepth=12,AllowDuplicateProperties=false,
        RespectNullableAnnotations=true,RespectRequiredConstructorParameters=true
    };
    internal void Save(string path)
    {
        Validate();
        var data=JsonSerializer.SerializeToUtf8Bytes(this,json);
        if(data.Length>MaxBytes)throw new IOException("Choose a smaller baseline with fewer signals.");
        using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        output.Write(data);output.Flush(true);
    }
    internal static VesselBaseline Load(string path)
    {
        try
        {
            using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(input.Length is <1 or >MaxBytes)throw new InvalidDataException("Choose a vessel baseline up to 8 MiB.");
            var result=JsonSerializer.Deserialize<VesselBaseline>(input,json)??throw new InvalidDataException("Empty baseline.");
            result.Validate();
            return result;
        }
        catch(JsonException ex){throw new InvalidDataException("Invalid vessel baseline file.",ex);}
    }
    void Validate()
    {
        bool Text(string s)=>s.Length<=1024&&!s.Any(char.IsControl);
        bool Time(DateTime t)=>t.Kind==DateTimeKind.Utc&&t>=Start&&t<=End;
        bool Good(StudyEvidence e,string network)=>e.Network==network&&Time(e.Utc)&&e.Sequence>0&&Text(e.Detail);
        bool Finite(double? d)=>d==null||double.IsFinite(d.Value);
        void Require(bool ok){if(!ok)throw new InvalidDataException("Invalid or incompatible vessel baseline.");}
        Require(Version==1&&Start!=default&&Time(Start)&&Time(End)&&Inputs.Length is >=1 and <=16&&Devices.Length<=MaxDevices&&
            Channels.Length<=MaxChannels&&Links.Length<=MaxLinks);
        var inputs=new HashSet<string>();
        foreach(var b in Inputs)
            Require(b!=null&&Text(b.Network)&&b.Network.Length>0&&Text(b.Protocol)&&inputs.Add(b.Network)&&b.Count>0&&
                double.IsFinite(b.SpanSeconds)&&b.SpanSeconds>=0&&Finite(b.Load)&&!(b.Load<0)&&Good(b.First,b.Network));
        var devices=new HashSet<(string,string)>();
        foreach(var d in Devices)
            Require(d!=null&&inputs.Contains(d.Network)&&devices.Add((d.Network,d.Source))&&d.Count>0&&
                Text(d.Source)&&Text(d.Identity)&&Text(d.Model)&&Text(d.Firmware)&&Text(d.Serial)&&Good(d.First,d.Network)&&
                Good(d.Last,d.Network)&&(d.Announcement==null||Good(d.Announcement,d.Network)));
        var ids=new HashSet<Key>();
        foreach(var c in Channels)
            Require(c!=null&&ids.Add(c.Id)&&inputs.Contains(c.Id.Network)&&Text(c.Id.Source)&&Text(c.Id.Metric)&&
                Text(c.Id.Unit)&&Text(c.Id.Field)&&c.Count>0&&Finite(c.PeriodMs)&&!(c.PeriodMs<=0)&&Finite(c.JitterMs)&&!(c.JitterMs<0)&&
                Finite(c.Minimum)&&Finite(c.Maximum)&&!(c.Minimum>c.Maximum)&&Good(c.First,c.Id.Network)&&
                (c.Low==null||Good(c.Low,c.Id.Network))&&(c.High==null||Good(c.High,c.Id.Network)));
        var links=new HashSet<(Key,Key)>();
        foreach(var l in Links)
            Require(l!=null&&ids.Contains(l.Left)&&ids.Contains(l.Right)&&l.Left!=l.Right&&links.Add((l.Left,l.Right))&&
                l.Pairs>=3&&double.IsFinite(l.OffsetMs)&&Good(l.Source,l.Left.Network)&&Good(l.Target,l.Right.Network));
    }

    static StudyEvidence At(MarinePacket p,string detail)=>new(p.Utc,p.Network,p.Sequence,detail);
    static string Clean(string? text)=>new((text??"").Where(c=>!char.IsControl(c)).Take(256).ToArray());
    static double Middle(IEnumerable<double> numbers)
    {
        var sorted=numbers.Order().ToArray();
        return sorted.Length%2==1?sorted[sorted.Length/2]:(sorted[sorted.Length/2-1]+sorted[sorted.Length/2])/2;
    }
    static Header? Decode(MarinePacket p)
    {
        if(p.Protocol is not ("nmea2000" or "ydraw" or "j1939")||!p.Extended)return null;
        if(p.Protocol=="ydraw"&&YachtRaw.TryParse(p.Data,out _,out uint raw,out _))return Header.Decode(raw,true);
        return p.CanId is uint id?Header.Decode(id,true):null;
    }
    static string Stream(MarinePacket p,Header? h)
    {
        if(h!=null)return "PGN "+h.Pgn;
        if(p.CanId is uint id)return "CAN "+id.ToString("X");
        if(p.Protocol=="nmea0183"&&p.Data.Length>=6&&p.Data[0] is 33 or 36)
            return Clean(Encoding.ASCII.GetString(p.Data,1,5));
        if(p.Register is {} m)return $"Modbus {m.Unit}/{m.Address}";
        return p.Protocol;
    }
    static Series Summarize(Key key,List<Sample> values)
    {
        var n=values.Count;
        var periods=values.Skip(1).Select((v,i)=>(v.Packet.Utc-values[i].Packet.Utc).TotalMilliseconds).Where(t=>t>0).ToArray();
        double? period=periods.Length>=3?Middle(periods):null;
        double? jitter=period.HasValue?periods.Select(t=>Math.Abs(t-period.Value)).Order().ElementAt((int)((periods.Length-1)*.95)):null;
        var valid=values.Where(s=>s.Number.HasValue);
        var lo=valid.MinBy(s=>s.Number);
        var hi=valid.MaxBy(s=>s.Number);
        return new(key,n,period,jitter,lo?.Number,hi?.Number,At(values[0].Packet,key.Metric),
            lo==null?null:At(lo.Packet,"Observed minimum"),hi==null?null:At(hi.Packet,"Observed maximum"));
    }
    internal static VesselBaseline Create(StudySlice slice,CancellationToken cancel=default)
    {
        cancel.ThrowIfCancellationRequested();
        var inputs=new List<Bus>();
        var units=new List<Device>();
        var traces=new Dictionary<Key,List<Sample>>();
        bool partial=slice.Gaps>0||slice.Rejected>0||slice.Truncated||slice.Frames.Any(f=>f.Packet.Gap==MarinePacket.OperatorStop&&f.Packet.Utc<slice.End);
        void Add(Key key,MarinePacket p,double? number=null,string? id=null)
        {
            if(!traces.TryGetValue(key,out var items))
            {
                if(traces.Count>=MaxChannels){partial=true;return;}
                traces[key]=items=[];
            }
            if(items.Count!=0&&items[^1].Packet.Sequence==p.Sequence)return;
            items.Add(new(p,number,id));
        }
        foreach(var lane in slice.Frames.Where(f=>f.Packet.Gap==null&&!f.Rejected).GroupBy(f=>f.Packet.Network))
        {
            cancel.ThrowIfCancellationRequested();
            string network=lane.Key;
            var rows=lane.ToArray();
            var first=rows[0].Packet;
            double seconds=(rows[^1].Packet.Utc-first.Utc).TotalSeconds;
            var inventory=new Dictionary<string,(int? Address,List<(MarinePacket Packet,int? Pgn)> Frames)>();
            long bits=0;
            foreach(var frame in rows)
            {
                cancel.ThrowIfCancellationRequested();
                var p=frame.Packet;
                var h=Decode(p);
                string source=h!=null?"SA "+h.Source:Clean(frame.Values.FirstOrDefault()?.Source??p.Protocol);
                if(!inventory.TryGetValue(source,out var device))
                {
                    if(units.Count+inventory.Count>=MaxDevices){partial=true;continue;}
                    inventory[source]=device=(h?.Source,[]);
                }
                device.Frames.Add((p,h?.Pgn));
                if(h!=null)bits+=(67+p.Data.Length*8)*6/5;
                Add(new(network,source,Stream(p,h),"","",true),p);
                foreach(var v in frame.Values)
                {
                    if(v.Tentative||v.Stale||v.Validity!=FieldValidity.Valid||v.Sequence!=p.Sequence)continue;
                    string field=FormattableString.Invariant($"{v.Pgn}/{v.Spn}/{v.Instance}/{Clean(v.Label)}");
                    Add(new(network,source,Clean(v.Metric),Clean(v.Unit),field,false),p,
                        v.Value is double x&&double.IsFinite(x)?x:null,v.Id);
                }
            }
            double? load=seconds>=1&&bits>0?100d*bits/(seconds*(first.Can?.Bus.Kbps??250)*1000d):null;
            inputs.Add(new(network,first.Protocol,rows.Length,seconds,load,At(first,"Input observed")));
            var state=slice.Run.SnapshotFor(network);
            foreach(var (source,(address,frames)) in inventory)
            {
                var n=address is int a?state?.Devices.FirstOrDefault(d=>d.Address==a):null;
                var j=address is int b?state?.Can?.Engines.FirstOrDefault(d=>d.Address==b):null;
                var announcement=frames.LastOrDefault(x=>x.Pgn is 126996 or 65242).Packet??
                    frames.LastOrDefault(x=>x.Pgn is 65259 or 60928).Packet;
                units.Add(new(network,source,Clean(n?.NameHex??j?.NameHex),Clean(n?.Model??j?.Model),
                    Clean(n?.Firmware??j?.Software),Clean(n?.Serial??j?.Serial),frames.Count,
                    At(frames[0].Packet,"First observation"),At(frames[^1].Packet,"Last observation"),
                    announcement==null?null:At(announcement,"Device announcement")));
            }
        }
        if(inputs.Count==0)throw new InvalidDataException("A baseline needs at least one usable input.");
        var series=traces.Select(kv=>{cancel.ThrowIfCancellationRequested();return Summarize(kv.Key,kv.Value);}).ToArray();
        var links=MeasureLinks(traces,slice.Run.Diagnostics.Links,cancel);
        var result=new VesselBaseline(1,slice.Start,slice.End,partial,slice.Uncertain>0,inputs.ToArray(),units.ToArray(),series,links);
        result.Validate();
        return result;
    }
    static Link[] MeasureLinks(Dictionary<Key,List<Sample>> traces,IEnumerable<GatewayPair> configured,CancellationToken cancel)
    {
        var links=new List<Link>();
        var explicitPairs=configured.ToArray();
        foreach(var group in traces.Where(kv=>!kv.Key.Message&&kv.Value.Count>=3)
            .GroupBy(kv=>(kv.Key.Metric,kv.Key.Unit)))
        {
            cancel.ThrowIfCancellationRequested();
            var items=group.OrderBy(kv=>kv.Key.Network,StringComparer.Ordinal).ToArray();
            if(items.Length<2||links.Count>=MaxLinks)continue;
            var pairs=new List<(int A,int B,bool Linked)>();
            foreach(var pair in explicitPairs)
            {
                int a=Array.FindIndex(items,t=>t.Value[0].Signal==pair.Original);
                int b=Array.FindIndex(items,t=>t.Value[0].Signal==pair.Translated);
                if(a>=0&&b>=0&&a!=b)pairs.Add((a,b,true));
            }
            if(pairs.Count==0&&items.Length==2&&items[0].Key.Network!=items[1].Key.Network)
                pairs.Add((0,1,false));
            foreach(var (a,b,known) in pairs)
            {
                if(links.Count>=MaxLinks)break;
                cancel.ThrowIfCancellationRequested();
                var left=items[a];var right=items[b];
                // Changes only. Repeated static observations are ambiguous.
                double Bin(double x)=>Math.Round(x,group.Key.Unit switch {"°"=>1,"rpm"=>0,_=>2});
                var matches=new List<(double Ms,Sample A,Sample B)>();
                var byNumber=right.Value.Where(s=>s.Number.HasValue).GroupBy(s=>Bin(s.Number!.Value))
                    .ToDictionary(g=>g.Key,g=>new Queue<Sample>(g));
                double? last=null;
                foreach(var s in left.Value)
                {
                    if(s.Number is not double n)continue;
                    double key=Bin(n);
                    if(last==key)continue;
                    last=key;
                    if(!byNumber.TryGetValue(key,out var peers))continue;
                    while(peers.TryPeek(out var old)&&(s.Packet.Utc-old.Packet.Utc).TotalSeconds>2)peers.Dequeue();
                    if(!peers.TryPeek(out var peer))continue;
                    double delta=(peer.Packet.Utc-s.Packet.Utc).TotalMilliseconds;
                    if(delta>2000)continue;
                    peers.Dequeue();matches.Add((delta,s,peer));
                }
                if(matches.Count<3||matches.Select(m=>Bin(m.A.Number!.Value)).Distinct().Take(3).Count()<3)continue;
                double median=Middle(matches.Select(m=>m.Ms));
                var example=matches.MinBy(m=>Math.Abs(m.Ms-median));
                links.Add(new(left.Key,right.Key,matches.Count,median,known,
                    At(example.A.Packet,"First side of matched pair"),At(example.B.Packet,"Second side of matched pair")));
            }
        }
        return links.ToArray();
    }

    internal StudyFinding[] Compare(StudySlice slice,CancellationToken cancel=default,VesselBaseline? currentSnapshot=null)
    {
        cancel.ThrowIfCancellationRequested();
        if(!slice.Frames.Any(f=>!f.Rejected&&f.Packet.Gap==null))
            return [new("baseline_coverage","No usable comparison","Low","Only gaps or rejected packets were available.",
                "The receiver or recording may have been interrupted.","Check the selected inputs and capture a complete interval.",[])];
        var now=currentSnapshot??Create(slice,cancel);
        var findings=new List<StudyFinding>();
        bool incomplete=Partial||now.Partial;
        bool timing=ClockUncertain||now.ClockUncertain;
        const string context="The time window, operating conditions or enabled senders may differ.";
        const string repeat="Compare equal periods in the same operating mode and confirm the packet evidence.";
        void Add(string kind,string title,string confidence,string observation,string alternative,string next,params StudyEvidence[] evidence)
        {
            if(findings.Count>=256)return;
            findings.Add(new("baseline_"+kind,title,incomplete?"Low":confidence,observation,alternative,next,evidence));
        }
        if(incomplete||timing)
            Add("coverage","Limited comparison coverage","Low","One scan contains interruptions, truncation or uncertain timestamps.",
                "A capture interruption can resemble equipment loss or a rate change.","Compare uninterrupted recordings with verified timestamp sources.",
                now.Inputs[0].First);
        var priorBus=Inputs.ToDictionary(b=>b.Network);
        var currentBus=now.Inputs.ToDictionary(b=>b.Network);
        bool Same(string network)=>priorBus.TryGetValue(network,out var a)&&currentBus.TryGetValue(network,out var b)&&a.Protocol==b.Protocol;
        bool Comparable(string network)=>!incomplete&&Same(network)&&currentBus[network].SpanSeconds>=Math.Max(2,priorBus[network].SpanSeconds*.7);
        foreach(var original in Inputs)
        {
            if(!Same(original.Network))
            {
                Add("input","Input absent or protocol changed","Low",$"{original.Network} · {original.Protocol} has no matching input in the scan.",
                    "The input may have been renamed, disabled or omitted from the excerpt.","Check the input list and labels before comparing equipment.");
                continue;
            }
            var scan=currentBus[original.Network];
            if(!Comparable(scan.Network)&&!incomplete)
                Add("short","Short comparison interval","Low",$"{scan.Network} covers {scan.SpanSeconds:N1} s against {original.SpanSeconds:N1} s. Absence checks skipped.",context,repeat,scan.First);
            if(scan.Load is double load&&original.Load is double old&&Math.Abs(load-old)>=Math.Max(3,old*.25))
                Add("load","Estimated CAN load changed",timing?"Low":"Moderate",
                    $"{scan.Network} · estimated frame load {old:N1}% → {load:N1}%.","Bitrate settings and network activity affect this estimate.",repeat,scan.First);
            else if(original.SpanSeconds>=2&&scan.SpanSeconds>=2&&original.Count>=20)
            {
                double oldRate=original.Count/original.SpanSeconds,rate=scan.Count/scan.SpanSeconds;
                if(Math.Abs(rate-oldRate)>oldRate*.25)
                    Add("rate","Input traffic rate changed",timing?"Low":"Moderate",$"{scan.Network} · {oldRate:N1} → {rate:N1} packets per second.",context,repeat,scan.First);
            }
        }
        foreach(var input in now.Inputs.Where(b=>!priorBus.ContainsKey(b.Network)))
            Add("new_input","Additional input observed","Moderate",$"{input.Network} · {input.Protocol}.","This may be a renamed input.","Check the receiver configuration.",input.First);
        var oldUnits=Devices.ToDictionary(d=>(d.Network,d.Source));
        var units=now.Devices.ToDictionary(d=>(d.Network,d.Source));
        foreach(var prior in Devices)
        {
            cancel.ThrowIfCancellationRequested();
            if(!Same(prior.Network))continue;
            string description=$"{prior.Network} · {prior.Source}";
            var sameName=prior.Identity==""?[]:now.Devices.Where(d=>d.Network==prior.Network&&d.Identity==prior.Identity).Take(2).ToArray();
            var current=units.GetValueOrDefault((prior.Network,prior.Source));
            if(sameName.Length==1&&sameName[0].Source!=prior.Source)
            {
                current=sameName[0];
                Add("moved","Device address changed","High",$"{description} now appears at {current.Source} with the same reported identity.",
                    "Address arbitration or a replaced transmitter can change source assignment.",
                    "Inspect address claims and check for duplicate identities.",current.First);
            }
            if(current==null)
            {
                if(Comparable(prior.Network)&&prior.Count>=3)
                    Add("missing","Expected source unobserved","Moderate",$"{description} was previously seen {prior.Count:N0} times.",context,
                        "Check transmitter power and address changes before concluding a device is absent.",currentBus[prior.Network].First);
                continue;
            }
            bool Changed(string old,string value)=>old!=""&&value!=""&&old!=value;
            if(Changed(prior.Identity,current.Identity)||Changed(prior.Serial,current.Serial)||Changed(prior.Model,current.Model))
                Add("identity","Reported identity changed","High",$"{description} · {prior.Model} {prior.Identity} {prior.Serial} → {current.Model} {current.Identity} {current.Serial}.",
                    "This address may have been assigned to a different device.","Verify labels and address claims before assuming a replacement.",
                    current.Announcement??current.First);
            else if(Changed(prior.Firmware,current.Firmware))
                Add("firmware","Reported firmware changed","High",$"{description} · {current.Model} · {prior.Firmware} → {current.Firmware}.",
                    "An address can be reused by equipment with a different software revision.","Verify the reported device identity and service history.",
                    current.Announcement??current.First);
        }
        foreach(var d in now.Devices)
            if(Same(d.Network)&&!oldUnits.ContainsKey((d.Network,d.Source))&&
               (d.Identity==""||!Devices.Any(old=>old.Network==d.Network&&old.Identity==d.Identity)))
                Add("additional","Additional source observed","Moderate",$"{d.Network} · {d.Source} · {d.Model}.",context,
                    "Check for address changes, replacement sensors and newly active sources.",d.First);
        foreach(var prior in Links)
        {
            var link=now.Links.FirstOrDefault(l=>l.Left==prior.Left&&l.Right==prior.Right);
            if(link==null)
            {
                if(Comparable(prior.Left.Network)&&Comparable(prior.Right.Network))
                    Add("link","Reading relationship unconfirmed","Low",$"{prior.Left.Metric} · {prior.Left.Network} and {prior.Right.Network} no longer have enough matching changes.",
                        "The instruments may be steady or the forwarded source may differ.","Review the original and translated signals together.",currentBus[prior.Left.Network].First,currentBus[prior.Right.Network].First);
            }
            else if(Math.Abs(link.OffsetMs-prior.OffsetMs)>=50)
                Add("skew","Matched reading delay changed",timing?"Low":"Moderate",
                    $"{link.Left.Metric} · {link.Right.Network} relative to {link.Left.Network} · median {prior.OffsetMs:N0} → {link.OffsetMs:N0} ms over {link.Pairs} matched readings.",
                    "Sampling rates, host clocks, buffering and coincident values can alter the apparent delay.",
                    "Verify both sources and clock offsets before attributing delay to a gateway.",link.Source,link.Target);
        }
        var earlier=Channels.ToDictionary(c=>c.Id);
        var latest=now.Channels.ToDictionary(c=>c.Id);
        foreach(var c in now.Channels.OrderBy(c=>c.Id.Message?1:0))
        {
            cancel.ThrowIfCancellationRequested();
            string net=c.Id.Network;
            if(!Same(net))continue;
            string description=$"{net} · {c.Id.Source} · {c.Id.Metric}";
            if(!earlier.TryGetValue(c.Id,out var prior))
            {
                if(c.Count>=3&&c.Id.Message)
                    Add("stream","Additional message observed","Moderate",$"{description} · {c.Count} packets.",context,repeat,c.First);
                else if(c.Count>=3&&!c.Id.Message&&Channels.Any(s=>!s.Id.Message&&s.Id.Network==net&&s.Id.Metric==c.Id.Metric&&s.Id.Source!=c.Id.Source))
                    Add("reporter","Additional signal source","Moderate",$"{description} now reports the measurement.","A second reporter may provide the same data.",
                        "Check configured source selection on the receiving instrument.",c.First);
                continue;
            }
            if(c.Id.Message&&prior.PeriodMs is double old&&c.PeriodMs is double period&&prior.Count>=6&&c.Count>=6)
            {
                if(Math.Abs(period-old)>=Math.Max(5,old*.25))
                    Add("cadence","Message period changed",timing?"Low":"Moderate",$"{description} · median {old:N1} → {period:N1} ms.",context,repeat,c.First);
                if(c.JitterMs is double jitter&&prior.JitterMs is double j&&jitter>Math.Max(j*2,j+Math.Max(10,old*.2)))
                    Add("jitter","Message jitter increased",timing?"Low":"Moderate",$"{description} · 95th percentile deviation {j:N1} → {jitter:N1} ms.",
                        "Gateway buffering or combined packet delivery can produce uneven spacing.",repeat,c.First);
            }
            if(c.Id.Message||prior.Count<3||prior.Minimum is not double lo||prior.Maximum is not double hi||
                c.Minimum is not double mn||c.Maximum is not double mx||c.Low==null||c.High==null)continue;
            double margin=Math.Max(1e-8,Math.Max((hi-lo)*.1,Math.Max(Math.Abs(lo),Math.Abs(hi))*.02));
            if(mn<lo-margin||mx>hi+margin)
                Add("range","Outside observed signal range","Moderate",
                    $"{description} · observed range {lo:G6}–{hi:G6} → {mn:G6}–{mx:G6} {c.Id.Unit}.",
                    "Load, weather, location and vessel operation can change the range.","Verify the operating mode and equipment specifications.",mn<lo-margin?c.Low:c.High);
        }
        foreach(var c in Channels)
            if(c.Id.Message&&c.Count>=6&&Comparable(c.Id.Network)&&!latest.ContainsKey(c.Id)&&units.ContainsKey((c.Id.Network,c.Id.Source)))
                Add("unobserved","Expected message unobserved","Moderate",$"{c.Id.Network} · {c.Id.Source} · {c.Id.Metric} was previously seen {c.Count} times.",context,repeat,
                    units[(c.Id.Network,c.Id.Source)].First);
        // Compare order only among the same observed sources. The start and end
        // of a recording are not necessarily power-up and shutdown boundaries.
        if(!timing&&!incomplete)
        foreach(var bus in Inputs.Where(b=>Comparable(b.Network)))
        {
            var common=Devices.Where(d=>d.Network==bus.Network&&units.ContainsKey((d.Network,d.Source))).ToArray();
            if(common.Length<2)continue;
            foreach(bool end in new[]{false,true})
            {
                StudyEvidence Mark(Device d)=>end?d.Last:d.First;
                var first=common.OrderBy(d=>Mark(d).Utc).First();
                var current=common.Select(d=>units[(d.Network,d.Source)]).OrderBy(d=>Mark(d).Utc).First();
                if(first.Source==current.Source)continue;
                var nowFirst=units[(first.Network,first.Source)];
                var oldCurrent=oldUnits[(current.Network,current.Source)];
                if((Mark(oldCurrent).Utc-Mark(first).Utc).TotalMilliseconds<250||
                   (Mark(nowFirst).Utc-Mark(current).Utc).TotalMilliseconds<250)continue;
                Add("order",end?"Final observation order changed":"First observation order changed","Low",
                    $"{bus.Network} · {first.Source} previously preceded {current.Source}. The order reversed.",
                    "The boundaries of the two recordings may differ.","Repeat from a known startup or shutdown event.",Mark(current),Mark(nowFirst));
            }
        }
        if(findings.Count>=256)findings[^1]=new("baseline_limit","More changes than displayed","Low","Results are limited to 256 findings.",
            "A different selection of inputs can produce numerous differences.","Choose shorter matching intervals.",[]);
        return findings.ToArray();
    }
}
