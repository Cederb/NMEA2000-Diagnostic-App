using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nmea.Diagnostics;

// This document is declarative. It carries no path, device handle, grant, command or arming action.
internal sealed record FlightRule(string Join,FlightCondition[] Conditions,int SequenceMs=2000,int CooldownMs=0,int Version=1)
{
    internal const int MaxBytes=32768;
    internal bool NeedsVideo=>Conditions.Any(c=>c.Kind=="light");
    internal bool NeedsAudio=>Conditions.Any(c=>c.Kind=="tone");
    internal string Summary=>Conditions.Length==1?Conditions[0].Caption:
        $"{Conditions.Length} conditions · "+(Join=="all"?"all required":Join=="any"?"any match":$"in order within {SequenceMs} ms");
    static readonly JsonSerializerOptions format=new(){
        PropertyNamingPolicy=JsonNamingPolicy.CamelCase,MaxDepth=5,AllowDuplicateProperties=false,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,WriteIndented=true};
    internal static FlightRule Parse(string json)
    {
        if(string.IsNullOrWhiteSpace(json)||Encoding.UTF8.GetByteCount(json)>MaxBytes)
            throw new ArgumentException("Choose a rule up to 32 KiB.");
        try
        {
            var rule=JsonSerializer.Deserialize<FlightRule>(json,format)??throw new ArgumentException("Missing rule.");
            rule.Validate();
            return rule;
        }
        catch(JsonException e){throw new ArgumentException("Check the rule JSON and field names.",e);}
    }
    internal string ToJson(){Validate();return JsonSerializer.Serialize(this,format);}
    internal void Validate()
    {
        if(Version!=1||Join is not ("all" or "any" or "sequence")||
            Conditions is not {Length:>=1 and <=8}||Conditions.Any(c=>c==null))
            throw new ArgumentException("Use rule version 1 with all, any or sequence and 1–8 conditions.");
        if(SequenceMs is <1 or >3600000||CooldownMs is <0 or >3600000||Join=="sequence"&&Conditions.Length<2)
            throw new ArgumentException("Sequences need at least two conditions. Keep ordering and cooldown within one hour.");
        foreach(var c in Conditions)c.Validate();
        if(JsonSerializer.SerializeToUtf8Bytes(this,format).Length>MaxBytes)throw new ArgumentException("Shorten the rule to 32 KiB.");
    }
}

internal sealed record FlightCondition(string Kind,string Network="",string Metric="",string Unit="",double Limit=0,
    int WindowMs=1000,int HoldMs=0,double Hysteresis=0,string Peer="",int Pgn=0,int? Address=null,
    int FrequencyHz=0,string Signal="",string PeerSignal="",int FreshMs=2000)
{
    internal static readonly string[] Kinds=["below","above","fall","rise","difference","missing","claim","tone","light"];
    internal bool Numeric=>Kind is "below" or "above" or "fall" or "rise" or "difference";
    internal bool FromMedia=>Kind is "tone" or "light";
    internal string Caption=>Kind switch {
        "missing"=>$"No PGN {Pgn} for {WindowMs} ms",
        "claim"=>"Repeated address claim",
        "tone"=>FrequencyHz==0?"Audio peak":$"Tone near {FrequencyHz} Hz",
        "light"=>"Brightness change",
        _=>$"{Metric} {Kind} {Limit:G6} {Unit}"};
    internal void Validate()
    {
        static bool Bad(string s,int max)=>s==null||s.Length>max||s.Any(char.IsControl)||s.Trim()!=s;
        if(!Kinds.Contains(Kind)||Bad(Network,128)||Bad(Peer,128)||Bad(Metric,128)||Bad(Unit,64)||Bad(Signal,512)||Bad(PeerSignal,512))
            throw new ArgumentException("Check the condition type and use short, unpadded identifiers.");
        if(!double.IsFinite(Limit)||Math.Abs(Limit)>1e12||!double.IsFinite(Hysteresis)||Hysteresis<0||Hysteresis>1e12||
           HoldMs is <0 or >3600000||WindowMs is <1 or >3600000||FreshMs is <1 or >3600000)
            throw new ArgumentException("Check the limit, hysteresis and interval. Times use milliseconds up to one hour.");
        if(Numeric!= (Metric.Length>0)||!Numeric&&(Unit!=""||Signal!="")||FromMedia&&Network!=""||Signal!=""&&Network=="")
            throw new ArgumentException("Set a metric for numeric conditions. A specific signal also needs a network.");
        if(Kind=="difference"?(Network==""||Peer==""||Peer==Network&&(Signal==""||PeerSignal==""||Signal==PeerSignal)):
            Peer!=""||PeerSignal!="")throw new ArgumentException("For a difference select two distinct networks or two specific signals.");
        if(Kind=="missing" ? Pgn is <1 or >262143 : Pgn!=0)
            throw new ArgumentException("Only a missing message takes a PGN from 1 to 262143.");
        if(Address is <0 or >253||Address.HasValue&&Kind is not ("missing" or "claim"))
            throw new ArgumentException("Use source address 0–253 only for missing PGN or repeated claim.");
        if(FrequencyHz!=0&&(Kind!="tone"||FrequencyHz is <30 or >7900))
            throw new ArgumentException("Tone frequency must be 30–7900 Hz or zero for any sound.");
        if(FromMedia&&Limit is <.001 or >1||Kind is "rise" or "fall" or "difference"&&Limit<=0||
            Kind is not ("above" or "below")&&Hysteresis>0&&Hysteresis>=Limit)
            throw new ArgumentException("Choose a positive change, or a media level from 0.001 to 1. Keep hysteresis smaller than the change.");
        if(Kind is "claim" or "missing"&&(Hysteresis!=0||Limit!=0||HoldMs!=0))
            throw new ArgumentException("Remove level, hysteresis and hold for message events. Set silence with the window.");
    }
}

// One consumer owns all state. Every condition has its own freshness, debounce
// and latch. A discontinuity cancels pending evidence, including ordered matches.
internal sealed class FlightTriggers
{
    readonly FlightRule rule;
    readonly State[] states;
    readonly DateTime started;
    DateTime? last,first,stepTime;
    int position;
    bool previous;
    internal FlightTriggers(FlightRule rule,DateTime startedUtc)
    {
        rule.Validate();
        this.rule=rule;started=startedUtc;
        states=rule.Conditions.Select(c=>new State(c)).ToArray();
    }
    internal void Reset()
    {
        position=0;previous=false;first=stepTime=null;
        foreach(var s in states)s.Reset();
    }
    internal bool Offer(MarinePacket packet,IEnumerable<MarineValue> fresh,DateTime now)
    {
        if(now<started)return false;
        if(packet.Gap!=null){Reset();return false;}
        if(packet.Protocol is "nmea2000" or "ydraw" or "j1939"&&packet.Extended&&packet.RemoteDlc==null)
        {
            uint? id=packet.CanId;
            var bytes=packet.Data;
            if(packet.Protocol=="ydraw"&&YachtRaw.TryParse(packet.Data,out _,out uint raw,out var data)){id=raw;bytes=data;}
            if(id is uint can&&can<=0x1fffffff&&Header.Decode(can,true) is {Source:<254} h)
                foreach(var s in states)s.Message(packet.Network,h,bytes,now);
        }
        foreach(var v in fresh)
        {
            if(v.Network!=packet.Network||v.Sequence!=packet.Sequence)continue;
            foreach(var s in states)if(s.C.Numeric&&s.C.Metric==v.Metric&&s.C.Unit==v.Unit)s.Reading(v,now);
        }
        return Tick(now);
    }
    long videoSeq,audioSeq;
    internal bool Media(MediaSample sample)
    {
        bool video=sample.Kind==MediaKind.Video;
        if(sample.Utc<started||!(video?rule.NeedsVideo:rule.NeedsAudio))return false;
        ref long seq=ref (video?ref videoSeq:ref audioSeq);
        if(sample.Discontinuity||seq!=0&&sample.Sequence!=seq+1)Reset();
        seq=sample.Sequence;
        if(!MediaArchiveFormat.Valid(sample)){Reset();return false;}
        double level;
        try{level=video?MediaCalibration.Brightness(sample):MediaAudio.Level(sample.Data).Peak;}
        catch(Exception ex) when(ex is ArgumentException or IOException or InvalidDataException)
        {Reset();return false;}
        double? hz=!video&&states.Any(s=>s.C.FrequencyHz>0)?MediaHealth.Spectrum(sample.Data).Hz:null;
        foreach(var s in states)if(s.C.Kind==(video?"light":"tone"))s.Sample(level,hz,sample.Utc);
        return Tick(sample.Utc);
    }
    internal bool Tick(DateTime now)
    {
        if(now<started)return false;
        bool all=true,anyEdge=false,match=false,claim=false;
        // A corrected camera sample may arrive after a newer packet. It cannot
        // advance a sequence in reverse time, or invalidate earlier progress.
        if(position>0&&(now-first!.Value).TotalMilliseconds>rule.SequenceMs)position=0;
        int next=position;
        for(int i=0;i<states.Length;i++)
        {
            bool active=states[i].Check(now,out bool edge);
            all&=active;anyEdge|=edge;claim|=edge&&states[i].C.Kind=="claim";
            if(rule.Join!="sequence"||!edge||i!=next||position>0&&now<stepTime)continue;
            if(position==0)first=now;
            stepTime=now;
            if(++position==states.Length){match=true;position=0;}
        }
        if(rule.Join=="any")match=anyEdge;
        if(rule.Join=="all")
        {
            match=all&&(!previous||claim);
            previous=all;
        }
        if(!match||last is {} t&&(now-t).TotalMilliseconds<rule.CooldownMs)return false;
        last=now;return true;
    }

    sealed class Lane
    {
        internal DateTime? Seen,Since;
        internal bool On;
        internal double? Value;
        internal readonly Queue<(DateTime At,double Value)> Samples=[];
        internal void Clear(){On=false;Since=null;Seen=null;Value=null;Samples.Clear();}
    }

    sealed class State(FlightCondition c)
    {
        internal readonly FlightCondition C=c;
        readonly Dictionary<string,Lane> lanes=[];
        readonly Dictionary<(string,int),DateTime> messages=[];
        readonly HashSet<(string,ulong)> claims=[];
        readonly Lane left=new(),right=new(),common=new();
        bool before,pulse;
        double? brightness;
        internal void Reset()
        {
            lanes.Clear();messages.Clear();claims.Clear();left.Clear();right.Clear();common.Clear();
            brightness=null;before=pulse=false;
        }
        internal void Message(string network,Header h,byte[] bytes,DateTime now)
        {
            if(C.Network!=""&&C.Network!=network||C.Address is int expected&&h.Source!=expected)return;
            if(C.Kind=="missing"&&h.Pgn==C.Pgn)
            {
                var key=(network,h.Source);
                if(messages.Count<512||messages.ContainsKey(key))messages[key]=now;
            }
            if(C.Kind=="claim"&&h.Pgn==60928&&bytes.Length==8)
            {
                var key=(network,BitConverter.ToUInt64(bytes));
                if(claims.Contains(key))pulse=true;
                else if(claims.Count<1024)claims.Add(key);
            }
        }
        bool Old(Lane lane,DateTime now)=>lane.Seen is {} at&&(now-at).TotalMilliseconds>C.FreshMs;
        void Observe(Lane lane,double number,DateTime now)
        {
            if(Old(lane,now))lane.Clear();
            double margin=lane.Since.HasValue?C.Hysteresis:0;
            bool met=C.Kind=="below"?number<C.Limit+margin:
                C.Kind=="above"?number>C.Limit-margin:number>=C.Limit-margin;
            lane.Seen=now;
            if(!met){lane.On=false;lane.Since=null;return;}
            lane.Since??=now;
            lane.On=(now-lane.Since.Value).TotalMilliseconds>=C.HoldMs;
        }
        internal void Reading(MarineValue v,DateTime now)
        {
            bool a=(C.Network==""||v.Network==C.Network)&&(C.Signal==""||v.Id==C.Signal);
            bool b=C.Kind=="difference"&&C.Peer==v.Network&&(C.PeerSignal==""||v.Id==C.PeerSignal);
            if(!a&&!b)return;
            bool valid=v.Value.HasValue&&double.IsFinite(v.Value.Value)&&v.Validity==FieldValidity.Valid&&!v.Stale&&!v.Tentative;
            double n=v.Value.GetValueOrDefault();
            if(C.Kind=="difference")
            {
                Lane side=a?left:right;
                if(!valid){side.Clear();common.Clear();return;}
                side.Value=n;side.Seen=now;
                if(!left.Seen.HasValue||!right.Seen.HasValue||Old(left,now)||Old(right,now)||
                    Math.Abs((left.Seen.Value-right.Seen.Value).TotalMilliseconds)>C.WindowMs){common.Clear();return;}
                double diff=left.Value!.Value-right.Value!.Value;
                if(C.Unit=="°"&&C.Metric is "navigation.heading" or "navigation.magneticHeading" or "navigation.cog" or "wind.angle")
                    diff=Math.IEEERemainder(diff,360);
                Observe(common,Math.Abs(diff),now);
                return;
            }
            if(!lanes.TryGetValue(v.Id,out var lane))
            {
                if(lanes.Count>=128)return;
                lanes.Add(v.Id,lane=new());
            }
            if(!valid){lane.Clear();return;}
            if(Old(lane,now))lane.Clear();
            if(C.Kind is "fall" or "rise")
            {
                var history=lane.Samples;
                while(history.TryPeek(out var oldest)&&(now-oldest.At).TotalMilliseconds>C.WindowMs)history.Dequeue();
                double biggest=0;
                foreach(var prior in history)biggest=Math.Max(biggest,C.Kind=="fall"?prior.Value-n:n-prior.Value);
                if(history.Count>=512)history.Dequeue();
                history.Enqueue((now,n));
                n=biggest;
            }
            Observe(lane,n,now);
        }
        internal void Sample(double level,double? hz,DateTime now)
        {
            if(C.Kind=="light")
            {
                if(Old(common,now))brightness=null;
                brightness??=level;
                level=Math.Abs(level-brightness.Value);
            }
            else if(C.FrequencyHz>0&&(!hz.HasValue||Math.Abs(hz.Value-C.FrequencyHz)>25))level=0;
            Observe(common,level,now);
        }
        internal bool Check(DateTime now,out bool edge)
        {
            bool active=false;
            if(C.Kind=="missing")
            {
                foreach(var t in messages.Values)if((now-t).TotalMilliseconds>=C.WindowMs){active=true;break;}
            }
            else if(C.Kind=="claim")active=pulse;
            else if(C.Kind=="difference"||C.FromMedia)
                active=common.On&&!Old(common,now)&&(C.Kind!="difference"||!Old(left,now)&&!Old(right,now));
            else foreach(var lane in lanes.Values)if(lane.On&&!Old(lane,now)){active=true;break;}
            edge=active&&(!before||pulse);
            before=active;pulse=false;
            return active;
        }
    }
}
