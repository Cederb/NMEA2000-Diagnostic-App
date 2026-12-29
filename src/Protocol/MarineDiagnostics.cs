using System;
using System.Collections.Generic;
using System.Linq;

namespace Nmea.Diagnostics;

public sealed record MarineRuleSettings(double Heading=15,double Temperature=15,double Depth=2,
    double TankJump=20,double PositionMetres=100,double CellSpread=100,double StaleSeconds=10,
    double? BankMinimum=null,double? BankMaximum=null)
{
    public void Validate()
    {
        if(new[]{Heading,Temperature,Depth,TankJump,PositionMetres,CellSpread,StaleSeconds}.Any(n=>!double.IsFinite(n)||n<=0) ||
            Heading>180 || TankJump>100 || BankMinimum>=BankMaximum ||
            !double.IsFinite(BankMinimum??0) || !double.IsFinite(BankMaximum??0))
            throw new ArgumentException("Check positive tolerances and bank voltage bounds.");
    }
}

public sealed record MarineIncident(string Id,string Check,Severity Severity,string Confidence,
    DateTime Started,DateTime Last,string State,string Cause,string Action,MarineValue[] Evidence)
{
    public TimeSpan Duration=>Last-Started;
    public GatewayPair? Link {get;internal init;}
}

public sealed record GatewayPair(string Original,string Translated,double Tolerance,double MaxSkewSeconds);
public sealed record Comparison(string State,double? Difference,double? SkewSeconds,int Pairs,double? Correlation);

public sealed class MarineDiagnostics
{
    readonly Dictionary<string,MarineIncident> active=[];
    readonly Queue<MarineIncident> closed=[];
    sealed class Trace : Queue<MarineValue>
    {
        public MarineValue? Latest;
    }
    readonly Dictionary<string,Trace> traces=[];
    readonly Dictionary<string,GatewayPair> pairs=[];
    MarineRuleSettings rules=new();
    public MarineRuleSettings Rules { get=>rules; set {value.Validate();rules=value;} }
    public IEnumerable<MarineIncident> History=>active.Values.OrderByDescending(a=>a.Started).Concat(closed.Reverse());
    public IEnumerable<GatewayPair> Links=>pairs.Values;
    public MarineValue[] Samples(string id)=>traces.TryGetValue(id,out var trace)?trace.ToArray():[];
    public void Link(GatewayPair pair)
    {
        if(string.IsNullOrWhiteSpace(pair.Original) || string.IsNullOrWhiteSpace(pair.Translated) ||
            pair.Original==pair.Translated || pair.Tolerance<0 || !double.IsFinite(pair.Tolerance) ||
            pair.MaxSkewSeconds<=0 || !double.IsFinite(pair.MaxSkewSeconds))
            throw new ArgumentException("Select distinct signals and valid tolerances.");
        if(pairs.Count>=128 && !pairs.ContainsKey(pair.Translated)) throw new InvalidOperationException("128 comparisons already configured.");
        pairs[pair.Translated]=pair;
    }
    public void Unlink(string target)=>pairs.Remove(target);
    public void Reset(bool keepLinks=false)
    {
        active.Clear();closed.Clear();traces.Clear();
        if(!keepLinks) pairs.Clear();
    }
    void Close(MarineIncident incident,DateTime utc,string state)
    {
        active.Remove(incident.Id);
        closed.Enqueue(incident with {Last=utc,State=state});
        if(closed.Count>2048) closed.Dequeue();
    }
    public void Interrupt(string network,DateTime utc)
    {
        foreach(var i in active.Values.Where(i=>i.Evidence.Any(v=>v.Network==network)).ToArray())
            Close(i,utc,"Interrupted");
        foreach(var key in traces.Where(kv=>kv.Value.Latest?.Network==network).Select(kv=>kv.Key).ToArray())
            traces.Remove(key);
    }
    static bool Valid(MarineValue v)=>!v.Stale && v.Validity==FieldValidity.Valid && !v.Tentative &&
        (!v.Value.HasValue || double.IsFinite(v.Value.Value));
    // Native decoders preserve the reference alongside the field definition.
    static string Reference(MarineValue v)
    {
        bool Ends(string name)=>v.Definition.EndsWith(" · "+name,StringComparison.Ordinal);
        if(v.Metric is "wind.angle" or "wind.speed")
        {
            if(v.Protocol=="nmea0183")
                return v.Source.EndsWith(" · apparent",StringComparison.Ordinal)?"Apparent":
                    v.Source.EndsWith(" · true",StringComparison.Ordinal)?"True boat":"Unknown";
            if(v.Protocol=="fastnet")
                return Ends("Apparent")?"Apparent":Ends("True boat")?"True boat":"Unknown";
            if(v.Protocol=="gill")return "Sensor";
            if(v.Pgn==130306)
                return Ends("Apparent")?"Apparent":Ends("True boat")?"True boat":
                    Ends("True water")?"True water":Ends("True north")?"True north":
                    Ends("Magnetic north")?"Magnetic north":"Unknown";
        }
        if(v.Metric=="navigation.magneticHeading")return "Magnetic";
        if(v.Metric is not ("navigation.heading" or "navigation.cog")) return "";
        if(v.Pgn is not (127250 or 129026))return "True";
        return Ends("Magnetic")?"Magnetic":Ends("True")?"True":"Unknown";
    }
    static string Quantity(MarineValue v)=>v.Metric=="navigation.magneticHeading"?"navigation.heading":v.Metric;
    public static (string Quantity,string Unit,string Reference) ComparisonKey(MarineValue v)=>(Quantity(v),v.Unit,Reference(v));
    public static bool Compatible(MarineValue a,MarineValue b)=>
        a.Id!=b.Id && ComparisonKey(a)==ComparisonKey(b) && Reference(a)!="Unknown";
    static bool Numeric(MarineValue v)=>Valid(v) && v.Value is double n && double.IsFinite(n);
    public static double Difference(MarineValue a,MarineValue b)
    {
        double d=b.Value!.Value-a.Value!.Value;
        if(a.Metric=="time.utc" && a.Unit=="s") return Math.IEEERemainder(d,86400);
        return a.Unit=="°" && a.Metric is "navigation.heading" or "navigation.magneticHeading" or "navigation.cog" or "navigation.longitude" or "wind.angle" or "ais.cog"
            ? Math.IEEERemainder(d,360) : d;
    }
    public Comparison Compare(GatewayPair pair,IReadOnlyDictionary<string,MarineValue> values)
    {
        if(!values.TryGetValue(pair.Original,out var a)||!values.TryGetValue(pair.Translated,out var b))
            return new("Missing",null,null,0,null);
        if(!Compatible(a,b) || a.Id!=pair.Original || b.Id!=pair.Translated)
            return new("Incompatible",null,null,0,null);
        if(a.AgeSeconds>=Rules.StaleSeconds || b.AgeSeconds>=Rules.StaleSeconds)
            return new("Missing",null,null,0,null);
        if(!Numeric(a)||!Numeric(b)||a.Utc==default||b.Utc==default)
            return new(a.Stale||b.Stale?"Missing":"Insufficient",null,null,0,null);
        double dt=(b.Utc-a.Utc).TotalSeconds;
        double delta=Difference(a,b);
        string state=Math.Abs(dt)>pair.MaxSkewSeconds?"Time offset":
            Math.Abs(delta)>pair.Tolerance?"Disagreement":"Matched";
        int n=0;double mx=0,my=0,xx=0,yy=0,xy=0;
        if(traces.TryGetValue(a.Id,out var src)&&traces.TryGetValue(b.Id,out var dst))
        {
            var targets=dst.ToArray();
            int j=0;
            foreach(var x in src)
            {
                if(j>=targets.Length) break;
                double Distance(int k)=>Math.Abs((targets[k].Utc-x.Utc).TotalSeconds);
                while(j+1<targets.Length && Distance(j+1)<Distance(j)) j++;
                if(Distance(j)>pair.MaxSkewSeconds) continue;
                double vx=x.Value!.Value,vy=targets[j++].Value!.Value;
                n++;
                double dx=vx-mx,dy=vy-my;
                mx+=dx/n;my+=dy/n;
                xx+=dx*(vx-mx);yy+=dy*(vy-my);xy+=dx*(vy-my);
            }
        }
        double correlation=xy/Math.Sqrt(xx)/Math.Sqrt(yy);
        double? r=n>=3 && xx>0 && yy>0 && a.Unit!="°" && a.Metric!="time.utc" && double.IsFinite(correlation)
            ? Math.Clamp(correlation,-1,1):null;
        return new(state,delta,dt,n,r);
    }

    public void Update(DateTime utc,IReadOnlyList<MarineValue> signals)
    {
        var index=new Dictionary<string,MarineValue>(signals.Count);
        foreach(var value in signals)
            index[value.Id]=value.AgeSeconds>=Rules.StaleSeconds && !value.Stale ? value with {Stale=true}:value;
        var raised=new HashSet<string>();
        var unknown=new HashSet<string>();
        var matched=new HashSet<GatewayPair>();
        GatewayPair? comparing=null;
        var priorReadings=active.Values.Where(i=>i.Check is "Level jump" or "Unchanging sensor" or "Unstable sensor")
            .ToLookup(i=>i.Evidence[0].Id);
        void Flag(string rule,string cause,string action,string confidence,Severity severity,params MarineValue[] evidence)
        {
            // A missing endpoint cannot supply evidence, but remains part of link identity.
            string key=rule+"|"+(comparing==null ? string.Concat(evidence.Select(e=>$"{e.Id.Length}:{e.Id}"))
                : $"{comparing.Original.Length}:{comparing.Original}{comparing.Translated}");
            raised.Add(key);
            if(!active.TryGetValue(key,out var old) && active.Count>=2048) return;
            active[key]=new(key,rule,severity,confidence,old?.Started??utc,utc,"Active",cause,action,evidence)
                {Link=comparing};
        }
        void Suspect(string rule,string cause,string action,params MarineValue[] v)=>
            Flag(rule,cause,action,"Suspected",Severity.Warning,v);
        foreach(var id in traces.Keys.Where(id=>!index.ContainsKey(id)).ToArray()) traces.Remove(id);
        foreach(var v in index.Values)
        {
            if(v.Stale)
            {
                traces.Remove(v.Id);
                // Retain the age of historical reports and identification fields without expecting a periodic update.
                if(v.Metric is not ("engine.previousFaults" or "ais.mmsi" or "ais.name") &&
                    (v.Value!=null || v.Alarm || v.Metric=="engine.faults"))
                    Flag("Update overdue","No fresh reading. An inactive source or delayed gateway is possible.",
                        "Compare other signals from this source and check the recording for gaps.","Insufficient evidence",Severity.Warning,v);
                continue;
            }
            if(v.Alarm || v.Validity==FieldValidity.Error)
                Flag(v.LimitAlert?"Local limit":"Reported alert",v.Definition,
                    "Check device status and the original frame. Confirm the condition on the instrument.",
                    v.Tentative?"Unverified":"Observed",Severity.Error,v);
            if(!Numeric(v)) {traces.Remove(v.Id);continue;}
            if(v.Metric=="battery.voltage" && v.Unit=="V" && (v.Value<Rules.BankMinimum || v.Value>Rules.BankMaximum))
                Suspect("Bank voltage","Reading outside the configured voltage band.","Verify the voltage band and compare with the battery monitor.",v);
            if(!traces.TryGetValue(v.Id,out var series))
            {
                if(traces.Count>=1024) continue;
                traces[v.Id]=series=new();
            }
            var previous=series.Latest;
            if(previous!=null && previous.Sequence==v.Sequence)
            {
                foreach(var prior in priorReadings[v.Id])
                {
                    active[prior.Id]=prior with {Last=utc};
                    raised.Add(prior.Id);
                }
                continue;
            }
            if(previous!=null && (v.Utc<previous.Utc || (v.Utc-previous.Utc).TotalSeconds>=Rules.StaleSeconds ||
                previous.Unit!=v.Unit || previous.Metric!=v.Metric || previous.EquipmentId!=v.EquipmentId))
            {
                series.Clear();
                previous=null;
                unknown.Add(v.Id);
            }
            if(previous!=null && v.Metric=="tank.level" && v.Unit=="%" && Math.Abs(Difference(previous,v))>Rules.TankJump &&
                (v.Utc-previous.Utc).TotalSeconds<=5)
                Suspect("Level jump","Large change within five seconds. Slosh or instance reuse is possible.",
                    "Check tank instance, sender calibration and vessel motion.",v,previous);
            series.Enqueue(v);
            series.Latest=v;
            if(series.Count>240) series.Dequeue();
            if(series.Count>=8 && Quantity(v) is "navigation.heading" or "depth.depth" or "wind.speed")
            {
                var tail=series.TakeLast(8).ToArray();
                double threshold=Quantity(v)=="navigation.heading"?Rules.Heading:v.Metric=="depth.depth"?Rules.Depth:5;
                var steps=tail.Zip(tail.Skip(1),Difference).ToArray();
                if(steps.Count(d=>Math.Abs(d)>threshold)>=5 && steps.Zip(steps.Skip(1),(x,y)=>Math.Sign(x)!=Math.Sign(y)).Count(x=>x)>=5)
                    Suspect("Unstable sensor","Rapidly reversing readings.","Compare a second instrument and check environmental conditions.",v,tail[0]);
                if((v.Utc-series.Peek().Utc).TotalSeconds>=20 && series.All(p=>p.Value==v.Value))
                    Flag("Unchanging sensor","Identical readings over at least 20 seconds can also be normal.",
                        "Look for expected movement or compare another source.","Insufficient evidence",Severity.Info,v,series.Peek());
            }
        }
        var fresh=index.Values.Where(Numeric).ToArray();
        foreach(var g in fresh.Where(v=>v.Metric=="battery.cellVoltage" && v.Unit=="mV")
            .GroupBy(v=>(v.Network,v.EquipmentId,v.Instance)))
        {
            var low=g.MinBy(v=>v.Value)!;var high=g.MaxBy(v=>v.Value)!;
            if(Math.Abs((high.Utc-low.Utc).TotalSeconds)>2) {unknown.Add(high.Id);unknown.Add(low.Id);continue;}
            if(high.Value-low.Value>Rules.CellSpread) Suspect("Cell spread","Cell range exceeds the configured spread.",
                "Confirm the bank and compare simultaneous BMS readings.",low,high);
        }
        foreach(var group in fresh.Where(v=>Quantity(v) is "navigation.heading" or "depth.depth" or "engine.coolantTemp" or
            "tank.level" or "ais.mmsi" or "time.utc")
            .Where(v=>Reference(v)!="Unknown").GroupBy(v=>(v.Network,Quantity(v),v.Unit,Reference(v))))
        {
            var peers=group.OrderBy(v=>v.Id,StringComparer.Ordinal).Take(24).ToArray();
            for(int i=0;i<peers.Length;i++) for(int j=i+1;j<peers.Length;j++)
            {
                var a=peers[i];var b=peers[j];
                if(a.EquipmentId==b.EquipmentId && (a.Instance==b.Instance || a.Instance==null || b.Instance==null)) continue;
                if(Math.Abs((a.Utc-b.Utc).TotalSeconds)>2) {unknown.Add(a.Id);unknown.Add(b.Id);continue;}
                double diff=Math.Abs(Difference(a,b));
                if(a.Metric=="time.utc") diff=Math.Abs(Math.IEEERemainder(Difference(a,b)-(b.Utc-a.Utc).TotalSeconds,86400));
                if(a.Metric=="tank.level" && a.Instance!=null && a.Instance==b.Instance)
                    Suspect("Shared tank instance","Two senders use the same instance.","Verify fluid type and sender assignments.",a,b);
                if(a.Metric=="ais.mmsi" && diff==0)
                    Suspect("Repeated AIS identity","Two receivers reported the same MMSI.","Check for duplicate gateway forwarding before suspecting a duplicate identity.",a,b);
                if(Quantity(a)=="navigation.heading" && diff>Rules.Heading || a.Metric=="depth.depth" && diff>Rules.Depth ||
                    a.Metric=="engine.coolantTemp" && diff>Rules.Temperature || a.Metric=="time.utc" && diff>5)
                    Suspect("Source difference","Differences may reflect offsets, reference frames, engine load or clocks.",
                        "Confirm that both sources measure comparable quantities and use the same reference.",a,b);
            }
        }
        var positions=fresh.Where(x=>x.Metric is "navigation.latitude" or "navigation.longitude")
            .GroupBy(x=>(x.Network,x.Source,x.EquipmentId,x.Sequence))
            .Select(g=>(lat:g.FirstOrDefault(x=>x.Metric=="navigation.latitude"),lon:g.FirstOrDefault(x=>x.Metric=="navigation.longitude")))
            .Where(p=>p.lat!=null && p.lon!=null).Take(32).ToArray();
        for(int i=0;i<positions.Length;i++) for(int j=i+1;j<positions.Length;j++)
        {
            var a=positions[i];var b=positions[j];
            if(a.lat!.Network!=b.lat!.Network || a.lat.EquipmentId==b.lat.EquipmentId || Math.Abs((a.lat.Utc-b.lat.Utc).TotalSeconds)>2) continue;
            double dy=Difference(a.lat,b.lat),dx=Math.IEEERemainder(Difference(a.lon!,b.lon!),360)*Math.Cos(Math.PI*a.lat.Value!.Value/180);
            if(111195*Math.Sqrt(dx*dx+dy*dy)>Rules.PositionMetres)
                Suspect("Position difference","Simultaneous positions exceed the configured separation.",
                    "Compare fix quality, antenna location and receiver time.",a.lat,a.lon!,b.lat,b.lon!);
        }
        foreach(var pair in pairs.Values)
        {
            var comparison=Compare(pair,index);
            if(comparison.State=="Matched") {matched.Add(pair);continue;}
            comparing=pair;
            var evidence=new[]{pair.Original,pair.Translated}.Where(index.ContainsKey).Select(k=>index[k]).ToArray();
            if(evidence.Length==0) continue;
            Flag("Gateway · "+comparison.State,"Pair selected by operator. "+(comparison.Difference is double d?
                $"Difference {d:G5}, capture offset {comparison.SkewSeconds:0.###} s.":"One or both inputs cannot be compared."),
                "Check the selected endpoints, units, clock alignment and gateway configuration.",
                comparison.Difference==null?"Insufficient evidence":"Suspected",Severity.Warning,evidence);
        }
        foreach(var issue in active.Values.Where(i=>!raised.Contains(i.Id)).ToArray())
        {
            bool lost=issue.Evidence.Any(e=>!index.TryGetValue(e.Id,out var v)||!Valid(v)||unknown.Contains(e.Id) ||
                e.Value.HasValue && !v.Value.HasValue);
            // Unlinking or changing failure mode cannot prove recovery.
            if(issue.Link is {} gateway) lost=!matched.Contains(gateway);
            Close(issue,utc,lost?"Interrupted":"Recovered");
        }
    }
}
