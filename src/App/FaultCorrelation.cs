using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Nmea.Diagnostics;

// Correlation is a bounded, independent pass. A missing or rejected row separates
// evidence on either side. The current view and user-defined links remain intact.
internal sealed class FaultCorrelation
{
    readonly StudySlice slice;
    readonly CancellationToken cancel;
    readonly Dictionary<string,List<StudyFinding>> findings=[];
    readonly GatewayPair[] links;
    readonly List<Pause> pauses=[];
    readonly List<Dip> dips=[];
    readonly List<StudyEvidence> repeats=[],warnings=[];
    readonly Dictionary<string,List<MarineValue>> signals=[];
    readonly Dictionary<(string Net,int Address,int Pgn),List<MarinePacket>> streams=[];
    readonly Dictionary<(string Net,int Address), (ulong Name,MarinePacket Packet)> addresses=[];
    readonly Dictionary<(string Net,ulong Name),MarinePacket> known=[];
    readonly Dictionary<string,MarinePacket> last=[];
    readonly Dictionary<(string Net,long Second),Bus> loads=[];
    sealed class Bus(MarinePacket first)
    {
        internal readonly MarinePacket First=first;
        internal MarinePacket Last=first;
        internal int Bits;
    }
    sealed record Pause(DateTime When,StudyEvidence Before,StudyEvidence After);
    sealed record Dip(MarineValue Before,MarineValue Low,MarineValue? Restored);
    FaultCorrelation(StudySlice s,CancellationToken token)
    {
        slice=s;cancel=token;links=s.Run.Diagnostics.Links.Take(128).ToArray();
    }
    internal static StudyFinding[] Analyze(StudySlice slice,CancellationToken cancel=default)
    {
        cancel.ThrowIfCancellationRequested();
        var report=new FaultCorrelation(slice,cancel);
        foreach(var frame in slice.Frames.OrderBy(f=>f.Packet.Utc))
        {
            cancel.ThrowIfCancellationRequested();
            var p=frame.Packet;
            if(p.Gap!=null||frame.Rejected)
            {
                report.Finish();
                if(p.Gap is MarinePacket.OperatorStop)continue;
                bool gap=p.Gap!=null;
                report.Add(gap?"input_gap":"rejected_packet",gap?"Input interrupted":"Packet rejected","High",
                    gap?$"{p.Network} reports a capture gap.":$"The decoder rejected a packet on {p.Network}.",
                    "An adapter backlog or input configuration can interrupt otherwise healthy traffic.",
                    "Check adapter counters, decoder selection and the adjacent packets before interpreting silence.",
                    Evidence(p,gap?"Gap boundary":"Rejected input"));
                continue;
            }
            report.Read(frame);
        }
        report.Finish();
        return report.findings.Values.SelectMany(x=>x).OrderBy(f=>Priority(f.Kind)).ThenBy(f=>f.Evidence[0].Utc).Take(64).ToArray();
    }
    static int Priority(string kind)=>kind switch {
        "supply_disturbance"=>0,"input_gap" or "rejected_packet" or "address_conflict"=>1,
        "voltage_drop" or "source_silence" or "stream_pause" or "alarm" or "alarm_recovery"=>2,
        "gateway_difference" or "sensor_difference" or "sensor_drift"=>3,_=>4};
    void Add(string kind,string title,string confidence,string observation,string alternative,string next,params StudyEvidence[] evidence)
    {
        if(!findings.TryGetValue(kind,out var rows))findings[kind]=rows=[];
        if(rows.Count>=4||evidence.Length==0)return;
        if(slice.Uncertain>0&&kind is not ("input_gap" or "rejected_packet" or "address_conflict" or "repeated_claim" or "alarm"))
            confidence="Low";
        rows.Add(new(kind,title,confidence,observation,alternative,next,evidence.OrderBy(e=>e.Utc).Take(8).ToArray()));
    }
    static StudyEvidence Evidence(MarinePacket p,string detail)=>new(p.Utc,p.Network,p.Sequence,detail);
    static StudyEvidence Evidence(MarineValue v,string purpose)=>new(v.Utc,v.Network,v.Sequence,
        $"{purpose} · {v.Metric}"+(v.Value.HasValue?$" {v.Value:G6} {v.Unit}":""));
    static bool Valid(MarineValue v)=>!v.Tentative&&!v.Stale&&v.Validity==FieldValidity.Valid&&
        (!v.Value.HasValue||double.IsFinite(v.Value.Value));
    void Read(StudyFrame frame)
    {
        var p=frame.Packet;
        last[p.Network]=p;
        foreach(var v in frame.Values)
        {
            if(!signals.TryGetValue(v.Id,out var values))signals[v.Id]=values=[];
            values.Add(v);
        }
        if(p.RemoteDlc!=null||!p.Extended||p.Protocol is not ("nmea2000" or "ydraw" or "j1939"))return;
        uint? id=p.CanId;
        var bytes=p.Data;
        if(p.Protocol=="ydraw"&&YachtRaw.TryParse(p.Data,out _,out uint raw,out var data)){id=raw;bytes=data;}
        if(id is not uint can||can>0x1fffffff||Header.Decode(can,true) is not {Source:<254} h)return;
        if(h.Pgn==60928&&bytes.Length==8)
        {
            ulong name=BitConverter.ToUInt64(bytes);
            if(name is 0 or ulong.MaxValue)return;
            var address=(p.Network,h.Source);
            if(addresses.TryGetValue(address,out var old)&&old.Name!=name&&(p.Utc-old.Packet.Utc).TotalSeconds<=10)
                Add("address_conflict","Different devices claimed one address","High",
                    $"Two NAME values claimed source {h.Source} on {p.Network} within ten seconds.",
                    "A device may have moved during a normal address negotiation.",
                    "Check both subsequent address claims and which device kept the address.",
                    Evidence(old.Packet,$"Earlier NAME {old.Name:X16}"),Evidence(p,$"New NAME {name:X16}"));
            addresses[address]=(name,p);
            if(known.TryGetValue((p.Network,name),out var prior))
            {
                var again=Evidence(p,$"Repeated claim · source {h.Source}");
                if(repeats.Count<512)repeats.Add(again);
                Add("repeated_claim","Device repeated its address claim","High",
                    $"The same NAME reappeared on {p.Network} after {(p.Utc-prior.Utc).TotalSeconds:G4} s.",
                    "Requests and address negotiation can repeat a claim without a device restart.",
                    "Check for an address request, lost periodic traffic and a startup sequence.",
                    Evidence(prior,$"Earlier NAME {name:X16}"),again);
            }
            known[(p.Network,name)]=p;
        }
        // Exclude management traffic and fragmented messages from cadence checks.
        if(h.Pgn is 127250 or 127251 or 127257 or 127488 or 127508 or 128259 or 128267 or 129025 or 129026 or 130306
            or 61444 or 61443 or 65262 or 65263 or 65271)
        {
            var key=(p.Network,h.Source,h.Pgn);
            if(!streams.TryGetValue(key,out var rows))streams[key]=rows=[];
            rows.Add(p);
        }
        if(bytes.Length<=8&&p.Flags==CanFrameFlags.None&&p.Can?.Bus.DataKbps==null)
        {
            var second=(p.Network,p.Utc.Ticks/TimeSpan.TicksPerSecond);
            if(!loads.TryGetValue(second,out var b))loads[second]=b=new(p);
            b.Last=p;b.Bits+=67+8*bytes.Length;
        }
    }
    void Finish()
    {
        if(last.Count==0)return;
        foreach(var row in streams)
        {
            cancel.ThrowIfCancellationRequested();
            if(row.Value.Count>=7)Cadence(row.Key,row.Value);
        }
        foreach(var lane in signals.Values){cancel.ThrowIfCancellationRequested();Inspect(lane);}
        Compare();
        Supply();
        foreach(var b in loads.Values)
        {
            int? nominal=b.First.Can?.Bus.Kbps??(b.First.Protocol is "nmea2000" or "ydraw"?250:null);
            if(nominal is not >0||(b.Last.Utc-b.First.Utc).TotalSeconds<.9)continue;
            double load=b.Bits/(10d*nominal.Value);
            if(load>=70)Add("bus_load","High estimated CAN traffic","Moderate",
                $"{b.First.Network} carried about {load:F1}% of {nominal} kbit/s in one UTC second before bit stuffing.",
                "Buffered delivery, duplicate frames or a wrong bitrate can inflate the estimate.",
                "Check the configured bitrate, burst timing and measured adapter utilization.",
                Evidence(b.First,"Start of observed burst"),Evidence(b.Last,"End of observed burst"));
        }
        pauses.Clear();dips.Clear();repeats.Clear();warnings.Clear();signals.Clear();streams.Clear();
        addresses.Clear();known.Clear();last.Clear();loads.Clear();
    }
    void Cadence((string Net,int Address,int Pgn) source,List<MarinePacket> packets)
    {
        var elapsed=new double[packets.Count-1];
        for(int i=1;i<packets.Count;i++)elapsed[i-1]=(packets[i].Utc-packets[i-1].Utc).TotalMilliseconds;
        var sorted=elapsed.Where(x=>x>0).Order().ToArray();
        if(sorted.Length<6)return;
        double median=sorted[sorted.Length/2],timeout=Math.Max(500,median*4);
        int established=0;
        string label=$"PGN {source.Pgn} from {source.Address} on {source.Net}";
        for(int i=0;i<packets.Count;i++)
        {
            bool end=i==packets.Count-1;
            var p=packets[i];var next=end?last[source.Net]:packets[i+1];
            double delay=(next.Utc-p.Utc).TotalMilliseconds;
            if(delay>=timeout&&established>=4)
            {
                var before=Evidence(p,$"Last {label}");
                var after=Evidence(next,end?"Other traffic still present":"Stream resumed");
                if(pauses.Count<512)pauses.Add(new(p.Utc.AddMilliseconds(median),before,after));
                Add(end?"source_silence":"stream_pause",end?"Periodic message stopped":"Periodic message paused and resumed","Moderate",
                    $"{label} was absent for {(end?"at least ":"")}{delay:F0} ms. Median period {median:F0} ms.",
                    "The sender may have changed address, operating mode or reporting interval.",
                    "Inspect other messages from this source, gateway filters and receiver loss counters.",before,after);
            }
            established=delay>=median*.5&&delay<=median*1.5?established+1:0;
        }
        var normal=sorted.Where(x=>x<timeout).ToArray();
        if(normal.Length<12||median<10)return;
        double lo=normal[normal.Length/10],hi=normal[(normal.Length*9)/10];
        if(hi-lo<median*.5)return;
        int a=Array.IndexOf(elapsed,lo),b=Array.IndexOf(elapsed,hi);
        Add("timing_jitter","Uneven message intervals","Low",
            $"{label} varied from {lo:F0} to {hi:F0} ms between the 10th and 90th percentiles.",
            "Variable-rate reporting, gateway batching or host timestamping can explain uneven intervals.",
            "Compare arrival and source timing with the specified reporting period.",
            Evidence(packets[a],"Short interval start"),Evidence(packets[a+1],"Short interval end"),
            Evidence(packets[b],"Long interval start"),Evidence(packets[b+1],"Long interval end"));
    }
    void Inspect(List<MarineValue> lane)
    {
        MarineValue? alarm=null,prior=null;
        int dip=-1;
        foreach(var v in lane)
        {
            if(!Valid(v)){prior=null;alarm=null;dip=-1;continue;}
            if((v.Alarm||v.LimitAlert)&&alarm==null)
            {
                alarm=v;
                if(warnings.Count<512)warnings.Add(Evidence(v,"Alert active"));
                Add("alarm","Alert observed","High",$"{v.Metric} was active on {v.Network}.",
                    "The condition may have started before this recording, or reflect a configured limit.",
                    "Inspect the original status field and the equipment indication.",Evidence(v,"Active status"));
            }
            if(alarm!=null&&!v.Alarm&&!v.LimitAlert)
            {
                Add("alarm_recovery","Alert returned to clear","High",
                    $"{v.Metric} cleared {(v.Utc-alarm.Utc).TotalSeconds:G4} s after the first observed active status.",
                    "An acknowledgement, state reset or changed limit can clear the indication.",
                    "Verify the underlying measurement and watch for repeated transitions.",Evidence(alarm,"Active status"),Evidence(v,"Cleared status"));
                alarm=null;
            }
            if(v.Value is not double number){prior=null;dip=-1;continue;}
            if(v.Metric=="battery.soc"&&v.Unit=="%"&&number is <0 or >100||
                v.Metric=="navigation.latitude"&&v.Unit=="°"&&Math.Abs(number)>90||
                v.Metric=="navigation.longitude"&&v.Unit=="°"&&Math.Abs(number)>180||
                v.Metric=="engine.rpm"&&v.Unit=="rpm"&&number<0)
                Add("implausible_value","Reading outside its expected range","Moderate",$"{v.Metric} reported {number:G6} {v.Unit}.",
                    "Incorrect scaling, signedness or a decoder definition may explain this value.",
                    "Verify the raw field, unit and manufacturer definition.",Evidence(v,"Outside expected range"));
            if(v.Unit!="V"||v.Metric is not ("battery.voltage" or "engine.alternatorVoltage"))continue;
            if(dip>=0)
            {
                var d=dips[dip];
                if(number<d.Low.Value)dips[dip]=d with {Low=v};
                if(number>=.95*d.Before.Value){dips[dip]=d with {Restored=v};dip=-1;}
            }
            else if(prior?.Value is double before&&before>0&&number>=0&&before-number>=Math.Max(1,before*.1)&&
                (v.Utc-prior.Utc).TotalSeconds<=1&&dips.Count<256)
            {dip=dips.Count;dips.Add(new(prior,v,null));}
            prior=v;
        }
    }
    void Compare()
    {
        var paired=new HashSet<(string,string)>();
        foreach(var link in links)
        {
            cancel.ThrowIfCancellationRequested();
            if(!signals.TryGetValue(link.Original,out var left)||!signals.TryGetValue(link.Translated,out var right))continue;
            paired.Add((link.Original,link.Translated));paired.Add((link.Translated,link.Original));
            ComparePair(left,right,link.Tolerance,link.MaxSkewSeconds,true);
        }
        var rules=slice.Run.Diagnostics.Rules;
        // Only signals with a known comparison rule and reference are inferred.
        // A declared gateway pair above takes precedence over a candidate.
        foreach(var group in signals.Values.GroupBy(x=>MarineDiagnostics.ComparisonKey(x[0])))
        {
            double tolerance=group.Key.Quantity switch {
                "navigation.heading"=>rules.Heading,"engine.rpm"=>100,
                "engine.coolantTemp" or "engine.oilTemp"=>rules.Temperature,
                "depth.depth" or "depth.belowTransducer"=>rules.Depth,_=>0};
            if(tolerance<=0)continue;
            var lanes=group.Where(x=>x.Count>=3).OrderByDescending(x=>x.Count).Take(8).ToArray();
            for(int i=0;i<lanes.Length;i++)for(int j=i+1;j<lanes.Length;j++)
            {
                cancel.ThrowIfCancellationRequested();
                var a=lanes[i][0];var b=lanes[j][0];
                if(paired.Contains((a.Id,b.Id))||a.Instance!=null&&b.Instance!=null&&a.Instance!=b.Instance||
                    a.Network==b.Network&&a.EquipmentId==b.EquipmentId)continue;
                ComparePair(lanes[i],lanes[j],tolerance,.25,false);
            }
        }
    }
    void ComparePair(List<MarineValue> source,List<MarineValue> target,double tolerance,double skew,bool configured)
    {
        if(!MarineDiagnostics.Compatible(source[0],target[0]))return;
        int j=0,comparisons=0,large=0,offsets=0;
        double largest=-1,firstDelta=0,previousDelta=0;
        (MarineValue Left,MarineValue Right)? first=null,worst=null,delay=null;
        int increasing=0,decreasing=0;
        foreach(var a in source)
        {
            cancel.ThrowIfCancellationRequested();
            if(!Valid(a)||!a.Value.HasValue)continue;
            if(j>=target.Count)break;
            while(j+1<target.Count&&Math.Abs((target[j+1].Utc-a.Utc).Ticks)<Math.Abs((target[j].Utc-a.Utc).Ticks))j++;
            var b=target[j];
            if(!Valid(b)||!b.Value.HasValue||!MarineDiagnostics.Compatible(a,b)){j++;continue;}
            if(Math.Abs((a.Utc-b.Utc).TotalSeconds)>skew)
            {
                if(configured){offsets++;delay??=(a,b);}
                if(b.Utc<a.Utc)j++;
                continue;
            }
            j++;
            double d=MarineDiagnostics.Difference(a,b);
            if(!double.IsFinite(d))continue;
            if(!first.HasValue){first=(a,b);firstDelta=d;}
            else if(d>previousDelta)increasing++;else if(d<previousDelta)decreasing++;
            previousDelta=d;
            if(Math.Abs(d)>tolerance)large++;
            comparisons++;
            if(Math.Abs(d)>largest){largest=Math.Abs(d);worst=(a,b);}
        }
        string alternative=configured?"Check scaling, timestamp alignment and whether the linked fields represent the same measurement.":
            "The sources may be independent instruments, separate engines or differently calibrated sensors.";
        const string next="Confirm source identity, units and reference. Compare both inputs against an independent instrument.";
        if(configured&&offsets>=3&&delay is {} pair)
            Add("gateway_offset","Gateway readings outside pairing window","Low",
                $"{offsets} linked readings had no nearby partner within {skew:G4} s.",
                "Unequal update rates, a missing stream or different clock domains can prevent a match.",
                "Check both update periods and clock alignment before attributing delay to the gateway.",
                Evidence(pair.Left,"Original"),Evidence(pair.Right,"Translation"));
        if(worst is not {} peak||first is not {} initial)return;
        var x=peak.Left;var y=peak.Right;
        if(large>=(configured?1:3))
            Add(configured?"gateway_difference":"sensor_difference",
                configured?"Linked gateway readings disagree":"Comparable sources disagree",configured?"Moderate":"Low",
                $"{x.Metric} differed by up to {largest:G4} {x.Unit} between {x.Network} and {y.Network}. {large} of {comparisons} pairs exceeded {tolerance:G4} {x.Unit}.",
                alternative,next,Evidence(x,configured?"Original":"Source A"),Evidence(y,configured?"Translation":"Source B"));
        if(comparisons>=6&&(x.Utc-initial.Left.Utc).TotalSeconds>=5&&
           largest-Math.Abs(firstDelta)>tolerance&&Math.Max(increasing,decreasing)>=.75*(comparisons-1))
            Add("sensor_drift","Increasing separation between readings","Low",
                $"{x.Metric} separation grew from {Math.Abs(firstDelta):G4} to {largest:G4} {x.Unit} across the comparison.",
                alternative,next,Evidence(initial.Left,"Initial A"),Evidence(initial.Right,"Initial B"),Evidence(x,"Maximum A"),Evidence(y,"Maximum B"));
    }
    void Supply()
    {
        foreach(var d in dips)
        {
            cancel.ThrowIfCancellationRequested();
            var t=d.Low.Utc;
            var pause=pauses.Where(x=>(x.When-t).TotalSeconds is >=0 and <=1.5).OrderBy(x=>x.When).FirstOrDefault();
            var claim=repeats.FirstOrDefault(e=>(e.Utc-t).TotalSeconds is >=0 and <=8);
            var warning=warnings.FirstOrDefault(e=>(e.Utc-t).TotalSeconds is >=0 and <=2);
            List<StudyEvidence> evidence=[Evidence(d.Before,"Previous voltage"),Evidence(d.Low,"Voltage drop")];
            string text=$"{d.Before.Network} fell from {d.Before.Value:G5} to {d.Low.Value:G5} V.";
            if(pause!=null)
            {
                text+=$" A periodic stream missed its next expected update about {(pause.When-t).TotalMilliseconds:F0} ms later.";
                evidence.Add(pause.Before);evidence.Add(pause.After);
            }
            if(claim!=null){text+=$" A repeated claim followed after {(claim.Utc-t).TotalSeconds:F2} s.";evidence.Add(claim);}
            if(warning!=null){text+=" An alert was also active.";evidence.Add(warning);}
            if(d.Restored!=null)evidence.Add(Evidence(d.Restored,"Voltage returned within 5% or higher"));
            bool related=pause!=null||claim!=null||warning!=null;
            Add(related?"supply_disturbance":"voltage_drop",related?"Voltage drop near other events":"Rapid supply voltage drop",
                pause!=null&&(claim!=null||warning!=null)?"Moderate":"Low",text,
                "The voltage may be from another circuit. Load switching, a gateway restart or unrelated traffic can coincide.",
                "Confirm the shared supply and compare with an independent voltage recording at the affected equipment.",evidence.ToArray());
        }
    }
}
