using System;
using System.Collections.Generic;
using HistorySample=Nmea.Diagnostics.HistoryIndex.Sample;

namespace Nmea.Diagnostics;

internal sealed partial class RecurringFaults
{
    sealed class PairState(Lane left,Lane right,bool heading)
    {
        internal readonly Lane Left=left,Right=right;
        internal readonly bool Heading=heading;
        internal long UsedLeft,UsedRight;
        internal HistorySample OriginLeft,OriginRight,FirstBadLeft,FirstBadRight,Middle;
        internal double Origin,Previous;
        internal int Comparisons,Rising,Large,Similar,Between;
        internal bool Drift,MatchedChanges;
        internal double FirstMatch;
        internal void Restart()
        {
            Comparisons=Rising=Large=Similar=Between=0;Drift=MatchedChanges=false;
        }
    }
    sealed partial class Pass
    {
        readonly List<PairState> pairs=[];
        void Pair(Lane lane,HistorySample p)
        {
            bool heading=p.Key!="metric:engine.rpm";
            if(heading?(p.Unit!="°"||p.Reference==0):p.Unit!="rpm")return;
            foreach(var other in lanes.Values)
            {
                if(other==lane||other.Observations==0)continue;
                var b=other.Last;
                if(b.Key is not ("metric:navigation.heading" or "metric:navigation.magneticHeading" or "metric:engine.rpm")||
                    b.Unit!=p.Unit||b.Reference!=p.Reference||b.Network==p.Network&&b.Reporter==p.Reporter)continue;
                int aInstance=p.Reporter&65535,bInstance=b.Reporter&65535;
                if(aInstance!=0&&bInstance!=0&&aInstance!=bInstance)continue;
                if(pairs.Count>=128||lane.Connections?.Count>=8||other.Connections?.Count>=8)
                {report.limited=true;continue;}
                bool serial=p.Protocol=="nmea0183"&&b.Protocol!="nmea0183";
                bool earlier=serial||p.Protocol==b.Protocol&&(string.CompareOrdinal(p.Network,b.Network)>0||
                    p.Network==b.Network&&p.Reporter>b.Reporter)||b.Protocol!="nmea0183"&&string.CompareOrdinal(p.Protocol,b.Protocol)>0;
                var pair=earlier?new PairState(other,lane,heading):new PairState(lane,other,heading);
                (lane.Connections??=[]).Add(pair);
                (other.Connections??=[]).Add(pair);
                pairs.Add(pair);
            }
        }
        void Compare(Lane lane,HistorySample current,bool first,double dt)
        {
            bool pause=!first&&Pause(lane,dt);
            foreach(var pair in lane.Connections!)
            {
                var a=pair.Left;var b=pair.Right;
                var x=lane==a?current:a.Last;
                var y=lane==b?current:b.Last;
                bool gateway=pair.Heading&&b.Source.Protocol=="nmea0183"&&a.Source.Protocol is "nmea2000" or "ydraw";
                if(gateway&&lane==a&&b.Observations>0&&(current.Utc-y.Utc).TotalSeconds>=.3)
                {
                    if(pair.Between++==1)pair.Middle=current;
                }
                if(pause&&gateway&&lane==b&&pair.Similar>=6&&pair.MatchedChanges&&pair.Between>=3&&
                    x.Utc>lane.Last.Utc&&(current.Utc-x.Utc).TotalSeconds<=1)
                {
                    cancel.ThrowIfCancellationRequested();
                    report.Add(new("gateway_loss",a.Source,b.Source),current.Utc,Uncertain,
                        $"{current.Network} heading resumed after {dt:F2} s. {x.Network} had {pair.Between} updates while the serial feed was quiet.",
                        lane.Last,pair.Middle,x,current);
                }
                if(lane==b)pair.Between=0;
                if(pause||!first&&dt>3)pair.Restart();
                if(pair.UsedLeft==a.Observations||pair.UsedRight==b.Observations||
                    Math.Abs((x.Utc-y.Utc).TotalSeconds)>.3)continue;
                pair.UsedLeft=a.Observations;pair.UsedRight=b.Observations;
                double n=x.Value!.Value,m=y.Value!.Value;
                double difference=Math.Abs(pair.Heading?Math.IEEERemainder(n-m,360):n-m);
                double tolerance=pair.Heading?15:100;
                if(pair.Heading&&difference<=1)
                {
                    if(pair.Similar++==0)pair.FirstMatch=n;
                    if(Math.Abs(Math.IEEERemainder(n-pair.FirstMatch,360))>.5)pair.MatchedChanges=true;
                }
                else{pair.Similar=0;pair.MatchedChanges=false;}
                if(pair.Comparisons==0)
                {pair.OriginLeft=x;pair.OriginRight=y;pair.Origin=difference;}
                else if(difference>pair.Previous)pair.Rising++;
                pair.Comparisons++;pair.Previous=difference;
                string networks()=>$"{x.Network} and {y.Network} {x.Key[7..]}";
                if(difference>tolerance)
                {
                    if(++pair.Large==1){pair.FirstBadLeft=x;pair.FirstBadRight=y;}
                    if(pair.Large==3)
                    {
                        cancel.ThrowIfCancellationRequested();
                        report.Add(new("sensor_difference",a.Source,b.Source),current.Utc,Uncertain,
                            $"{networks()} differed by over {tolerance} {x.Unit} for three consecutive pairs.",
                            pair.FirstBadLeft,pair.FirstBadRight,x,y);
                    }
                }
                else pair.Large=0;
                if(!pair.Drift&&pair.Comparisons>=6&&(x.Utc-pair.OriginLeft.Utc).TotalSeconds>=5&&
                    difference-pair.Origin>tolerance&&pair.Rising>=.75*(pair.Comparisons-1))
                {
                    pair.Drift=true;
                    report.Add(new("sensor_drift",a.Source,b.Source),current.Utc,Uncertain,
                        $"{networks()} separation increased from {pair.Origin:G4} to {difference:G4} {x.Unit}.",
                        pair.OriginLeft,pair.OriginRight,x,y);
                }
                if((x.Utc-pair.OriginLeft.Utc).TotalSeconds>60)
                {
                    // New trend window, with continuous disagreement counted once.
                    pair.Comparisons=pair.Rising=0;pair.Drift=false;
                }
            }
        }
    }
}
