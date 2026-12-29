using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using HistorySample=Nmea.Diagnostics.HistoryIndex.Sample;

namespace Nmea.Diagnostics;

internal sealed partial class RecurringFaults
{
    sealed class Lane(Source source)
    {
        internal readonly Source Source=source;
        internal HistorySample Last;
        internal DateTime LastDrop;
        internal int Consecutive;
        internal double Period;
        internal bool Running;
        internal HistorySample? Stationary;
        internal long Observations;
        internal List<PairState>? Connections;
    }
    sealed class Context(Source source,HistorySample before,HistorySample point,bool startup)
    {
        internal readonly Source Source=source;
        internal readonly HistorySample Previous=before,Anchor=point;
        internal readonly bool Startup=startup;
        internal readonly Dictionary<string,HistorySample[]> Links=[];
    }

    sealed partial class Pass(RecurringFaults report,HistoryRecording recording,CancellationToken cancel)
    {
        readonly Dictionary<(string Network,int Address),ulong> addresses=[];
        readonly Dictionary<(string Network,ulong Name),HistorySample> claims=[];
        readonly Dictionary<Source,Lane> lanes=[];
        readonly List<Context> pending=[];
        readonly Queue<(string Kind,HistorySample[] Points)> recent=[];
        bool Uncertain=>recording.Uncertain>0||recording.Limited;
        void Event(string kind,Source source,DateTime utc,string detail,params HistorySample[] points)=>
            report.Add(new(kind,source,default),utc,Uncertain,detail,points);

        // A new recording, capture break, address reassignment or rejected row
        // ends all comparisons so evidence cannot straddle a discontinuity.
        internal void Finish()
        {
            foreach(var context in pending)Complete(context);
            pending.Clear();recent.Clear();lanes.Clear();addresses.Clear();claims.Clear();pairs.Clear();
        }
        void Link(string kind,params HistorySample[] points)
        {
            var t=points[^1].Utc;
            foreach(var c in pending)
            {
                double elapsed=(t-c.Anchor.Utc).TotalSeconds;
                if(elapsed<0||elapsed>10||!c.Startup&&kind=="voltage")continue;
                if(kind=="heading pause"&&Math.Abs((points[0].Utc-c.Anchor.Utc).TotalSeconds)>2)continue;
                if(kind=="alert"&&elapsed>3)continue;
                c.Links.TryAdd(kind,points);
            }
            if(recent.Count>=256){recent.Dequeue();report.limited=true;}
            recent.Enqueue((kind,points));
        }
        void Begin(Lane lane,HistorySample prior,HistorySample p,bool startup)
        {
            if(pending.Count>=128){report.limited=true;return;}
            var c=new Context(lane.Source,prior,p,startup);
            foreach(var previous in recent)
            {
                var point=previous.Points[^1];
                double age=(p.Utc-point.Utc).TotalSeconds;
                if(age<0||age>(startup?3:.25)||!startup&&previous.Kind!="alert")continue;
                c.Links.TryAdd(previous.Kind,previous.Points);
            }
            pending.Add(c);
        }
        void Complete(Context context)
        {
            var p=context.Anchor;var before=context.Previous;
            if(context.Startup&&context.Links.Count==0)return;
            string detail=context.Startup?
                $"{p.Network} RPM rose from {before.Value:G5} to {p.Value:G5}.":
                $"{p.Network} {p.Key[7..]} fell from {before.Value:G5} to {p.Value:G5} V.";
            string kind=context.Startup?"startup_events":context.Links.Count>0?"supply_disturbance":"voltage_drop";
            if(context.Links.Count>0)detail+=" Nearby observations include "+
                string.Join(", ",context.Links.Select(k=>$"{k.Key} ({(k.Value[^1].Utc-p.Utc).TotalSeconds:+0.000;-0.000;0} s)"))+".";
            // Count a repeated association only when the classes of linked
            // observations agree. A lone alarm cannot stand in for a claim.
            int classes=0;
            foreach(var name in context.Links.Keys)
                classes|=name switch {"voltage"=>1,"heading pause"=>2,"repeated claim"=>4,"alert"=>8,_=>0};
            report.Add(new(kind,context.Source,default,classes),p.Utc,Uncertain,detail,
                [before,p,..context.Links.Values.SelectMany(a=>a)]);
        }
        void Claim(HistorySample p)
        {
            if(p.Name is 0 or ulong.MaxValue||p.Reporter is <1 or >254)return;
            var where=(p.Network,p.Reporter);
            if(addresses.TryGetValue(where,out var old)&&old!=p.Name)Finish();
            addresses[where]=p.Name;
            var device=(p.Network,p.Name);
            if(claims.TryGetValue(device,out var prior))
            {
                var source=new Source(p.Network,p.Protocol,p.Key,0,0,p.Name);
                Event("repeated_claim",source,p.Utc,
                    $"{p.Network} saw the same NAME again {(p.Utc-prior.Utc).TotalSeconds:G5} s later.",prior,p);
                Link("repeated claim",p);
            }
            if(claims.Count>=4096&&!claims.ContainsKey(device)){report.limited=true;return;}
            claims[device]=p;
        }
        internal void Read(HistorySample p)
        {
            if(p.Key is "rejected" or "gap" or "stop"){Finish();return;}
            while(pending.Count>0&&(p.Utc-pending[0].Anchor.Utc).TotalSeconds>10)
            {Complete(pending[0]);pending.RemoveAt(0);}
            while(recent.TryPeek(out var old)&&(p.Utc-old.Points[^1].Utc).TotalSeconds>3)recent.Dequeue();
            if(p.Key=="claim"){Claim(p);return;}
            bool raw=p.Key=="pgn:127250";
            int address=raw?p.Reporter:p.Reporter>>16;
            ulong name=address==0?0:addresses.GetValueOrDefault((p.Network,address));
            var source=new Source(p.Network,p.Protocol,p.Key,p.Reporter,p.Reference,name);
            if(!lanes.TryGetValue(source,out var lane))
            {
                if(lanes.Count>=1024){report.limited=true;return;}
                lanes[source]=lane=new(source);
                if(p.Key is "metric:navigation.heading" or "metric:navigation.magneticHeading" or "metric:engine.rpm")Pair(lane,p);
            }
            var prev=lane.Last;
            double dt=(p.Utc-prev.Utc).TotalSeconds;
            bool first=lane.Observations++==0;
            if(raw)
            {
                if(!first&&p.Reporter is >=1 and <=254&&Pause(lane,dt))
                {
                    Event("heading_pause",source,p.Utc,$"{p.Network} source {p.Reporter-1} resumed heading after {dt:F2} s.",prev,p);
                    Link("heading pause",prev,p);
                }
            }
            else if(p.Key.StartsWith("alarm:",StringComparison.Ordinal))
            {
                if(first||dt>=5)
                {
                    Event("alarm",source,p.Utc,$"Active {p.Key[6..]} on {p.Network}.",p);
                    Link("alert",p);
                }
            }
            else if(p.Unit=="V")
            {
                if(!first&&dt<=1&&prev.Value is double before&&before>0&&p.Value>=0&&
                    before-p.Value>=Math.Max(1,before*.10)&&(p.Utc-lane.LastDrop).TotalSeconds>3)
                {
                    lane.LastDrop=p.Utc;Begin(lane,prev,p,false);Link("voltage",p);
                }
            }
            else if(p.Key=="metric:engine.rpm"&&p.Unit=="rpm")
            {
                if(p.Value is >=0 and <=50){lane.Stationary=p;lane.Running=false;}
                else if(p.Value>=300&&!lane.Running)
                {
                    if(lane.Stationary is {} stationary&&(p.Utc-stationary.Utc).TotalSeconds<=3)
                        Begin(lane,stationary,p,true);
                    lane.Running=true;
                }
            }
            if(lane.Connections!=null)Compare(lane,p,first,dt);
            lane.Last=p;
        }
        static bool Pause(Lane lane,double dt)
        {
            if(dt<=0)return false;
            bool pause=lane.Consecutive>=5&&dt>=Math.Max(1,lane.Period*4);
            if(lane.Period==0||dt<lane.Period*.5||dt>lane.Period*1.5)
            {
                if(!pause)lane.Period=dt;
                lane.Consecutive=0;
            }
            else
            {
                lane.Period+=.2*(dt-lane.Period);
                lane.Consecutive++;
            }
            return pause;
        }
    }
}
