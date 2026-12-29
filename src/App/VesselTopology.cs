using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace Nmea.Diagnostics;

// Topology represents what was observable in the selected packet interval.
// A silent consumer, cable, terminator or power feed needs separate evidence.
internal sealed record VesselTopology(DateTime Start,DateTime End,bool Partial,bool ClockUncertain,
    VesselTopology.Device[] Devices,VesselTopology.Link[] Links,VesselTopology.Change[] Changes)
{
    internal sealed record Device(string Id,string Network,string Protocol,string Source,string Identity,
        string Model,string Firmware,string Serial,int Count,string[] Signals,StudyEvidence First,StudyEvidence Last)
    {
        internal DateTime[] Activity {get;init;}=[];
        internal StudyEvidence[] SignalPoints {get;init;}=[];
        internal bool ActiveAt(DateTime cursor)
        {
            int n=Array.BinarySearch(Activity,cursor);
            if(n>=0)return true;
            n=~n-1;
            return n>=0&&(cursor-Activity[n]).TotalSeconds<=2;
        }
    }
    internal sealed record Link(string From,string To,string Kind,string Evidence,string Metric,int Count,double? OffsetMs,StudyEvidence[] Points);
    internal sealed record Change(string DeviceId,string Kind,string Detail,StudyEvidence[] Points);
    sealed record Claim(string Identity,string Source,StudyEvidence Point);
    sealed class Lane(string id,string source,string identity,MarinePacket initial)
    {
        internal readonly string Id=id,Source=source,Identity=identity;
        internal readonly MarinePacket First=initial;
        internal MarinePacket Last=initial;
        internal readonly List<DateTime> Times=[];
        internal readonly Dictionary<string,StudyEvidence> Signals=[];
    }
    static string Clean(string? text)=>new((text??"").Where(c=>!char.IsControl(c)).Take(256).ToArray());
    static string Key(string network,string protocol,string source,string identity)
    {
        var encoded=JsonSerializer.SerializeToUtf8Bytes(new[]{network,protocol,source,identity});
        return Convert.ToHexString(SHA256.HashData(encoded));
    }
    static StudyEvidence At(MarinePacket p,string label)=>new(p.Utc,p.Network,p.Sequence,label);
    internal static VesselTopology Build(StudySlice slice,CancellationToken cancel=default)
    {
        cancel.ThrowIfCancellationRequested();
        var reference=VesselBaseline.Create(slice,cancel);
        var inventory=reference.Devices.ToDictionary(d=>(d.Network,d.Source));
        var lanes=new Dictionary<(string Network,string Source,string Identity),Lane>();
        var owners=new Dictionary<(string Network,string Source),Claim>();
        var locations=new Dictionary<(string Network,string Identity),Claim>();
        var latest=new Dictionary<(string Network,string Source),Lane>();
        var changes=new List<Change>();
        var duplicates=new HashSet<(string,string)>();
        var edges=new Dictionary<(string From,string To,string Kind,string Metric),Link>();
        var points=new Dictionary<(string,long),Lane>();
        var breaks=new HashSet<string>();
        var activeNetworks=new HashSet<string>();
        bool partial=reference.Partial;
        int signals=0;
        void Event(string id,string kind,string detail,params StudyEvidence[] evidence)
        {
            if(changes.Count>=1024){partial=true;return;}
            changes.Add(new(id,kind,detail,evidence));
        }
        foreach(var frame in slice.Frames)
        {
            cancel.ThrowIfCancellationRequested();
            var packet=frame.Packet;
            string network=packet.Network;
            if(packet.Gap!=null||frame.Rejected)
            {
                if(packet.Gap!=null&&(packet.Gap!=MarinePacket.OperatorStop||packet.Utc<slice.End)&&activeNetworks.Remove(network))
                {
                    // Input loss can hide address changes. Require a fresh claim
                    // before attributing new activity to a previous identity.
                    foreach(var key in owners.Keys.Where(k=>k.Network==network).ToArray())owners.Remove(key);
                    foreach(var key in locations.Keys.Where(k=>k.Network==network).ToArray())locations.Remove(key);
                    foreach(var key in latest.Keys.Where(k=>k.Network==network).ToArray())latest.Remove(key);
                    breaks.Add(network);
                }
                continue;
            }
            Header? h=null;
            byte[] data=packet.Data;
            if(packet.Extended&&packet.RemoteDlc==null)
            {
                if(packet.Protocol=="ydraw"&&YachtRaw.TryParse(packet.Data,out _,out uint raw,out var bytes))
                {h=Header.Decode(raw,true);data=bytes;}
                else if(packet.Protocol is "nmea2000" or "j1939"&&packet.CanId is uint id)h=Header.Decode(id,true);
            }
            string source=h==null?Clean(frame.Values.FirstOrDefault()?.Source??packet.Protocol):"SA "+h.Source;
            if(h?.Source>=254)continue;
            owners.TryGetValue((network,source),out var prior);
            string identity=prior?.Identity??"";
            Claim? announced=null;
            ulong name=h?.Pgn==60928&&data.Length==8?BinaryPrimitives.ReadUInt64LittleEndian(data):0;
            if(name is >0 and <ulong.MaxValue)
            {
                identity=name.ToString("X16");
                announced=new(identity,source,At(packet,"Address claim · "+source));
            }
            var keyId=(network,source,identity);
            if(!lanes.TryGetValue(keyId,out var lane))
            {
                if(lanes.Count>=2048){partial=true;continue;}
                lanes[keyId]=lane=new(Key(network,packet.Protocol,source,identity),source,identity,packet);
            }
            lane.Last=packet;
            activeNetworks.Add(network);
            lane.Times.Add(packet.Utc);
            latest[(network,source)]=lane;
            points[(network,packet.Sequence)]=lane;
            locations.TryGetValue((network,identity),out var previous);
            if(announced!=null)
            {
                if(prior!=null)
                {
                    if(prior.Identity==identity)
                        Event(lane.Id,"Claim repeated",source+" announced the same NAME again. Check startup and discovery requests.",
                            prior.Point,announced.Point);
                    else
                    {
                        Event(lane.Id,"Address reused",source+" announced a different NAME. Check equipment changes.",prior.Point,announced.Point);
                        if((announced.Point.Utc-prior.Point.Utc).TotalSeconds<=2)
                            Event(lane.Id,"Possible conflict","Different NAMEs claimed "+source+" within two seconds.",prior.Point,announced.Point);
                    }
                }
                if(previous!=null&&previous.Source!=source)
                    Event(lane.Id,"Address changed",previous.Source+" → "+source+" for the same NAME.",previous.Point,announced.Point);
                locations[(network,identity)]=owners[(network,source)]=announced;
            }
            else if(prior!=null&&previous!=null&&previous.Source!=source&&duplicates.Add((lane.Id,previous.Source)))
                Event(lane.Id,"Possible duplicate",source+" continued after the same NAME appeared on "+previous.Source+
                    ". Check address reuse and capture loss.",prior.Point,previous.Point,At(packet,"Traffic on earlier address"));
            foreach(var value in frame.Values)
            {
                if(value.Tentative||value.Stale||value.Validity!=FieldValidity.Valid||value.Sequence!=packet.Sequence)continue;
                string metric=Clean(value.Metric);
                if(metric.Length==0||lane.Signals.ContainsKey(metric))continue;
                if(signals>=8192||lane.Signals.Count>=256){partial=true;break;}
                lane.Signals.Add(metric,At(packet,metric));signals++;
            }
            if(h?.Destination is not int destination||destination>=254||destination==h.Source||
                !latest.TryGetValue((network,"SA "+destination),out var target))continue;
            bool request=h.Pgn==59904&&data.Length==3;
            int pgn=request?data[0]|data[1]<<8|data[2]<<16:h.Pgn;
            string kind=request?"Request":"Addressed";
            string field="PGN "+pgn;
            var edge=(lane.Id,target.Id,kind,field);
            if(edges.TryGetValue(edge,out var existing))
                edges[edge]=existing with {Count=existing.Count+1};
            else if(edges.Count<1024)
                edges[edge]=new(lane.Id,target.Id,kind,"Observed",field,1,null,
                    [At(packet,request?"ISO request for "+field:"Addressed "+field),At(target.Last,"Destination previously observed")]);
            else partial=true;
        }
        var devices=lanes.Values.Select(l=>{
            var p=l.First;
            inventory.TryGetValue((p.Network,l.Source),out var info);
            // The final inventory belongs to the last address owner only.
            if(!latest.TryGetValue((p.Network,l.Source),out var final)||final!=l||
               !string.IsNullOrEmpty(info?.Identity)&&!string.Equals(l.Identity,info.Identity.Replace("0x","",StringComparison.OrdinalIgnoreCase),StringComparison.OrdinalIgnoreCase)||
               l.Identity==""&&breaks.Contains(p.Network))info=null;
            var fields=l.Signals.Keys.Order(StringComparer.Ordinal).ToArray();
            return new Device(l.Id,p.Network,p.Protocol,l.Source,l.Identity,info?.Model??"",info?.Firmware??"",info?.Serial??"",
                l.Times.Count,fields,At(l.First,"First observed"),At(l.Last,"Last observed"))
                {Activity=l.Times.Order().ToArray(),SignalPoints=fields.Select(s=>l.Signals[s]).ToArray()};
        }).OrderBy(d=>d.Network,StringComparer.Ordinal).ThenBy(d=>d.Source,StringComparer.Ordinal).ToArray();
        foreach(var group in devices.Where(d=>d.Serial.Length>1&&d.Model.Length>0)
            .GroupBy(d=>(d.Network,d.Model,d.Serial)))
        {
            var first=group.First();
            foreach(var peer in group.Skip(1))
                if(first.Identity==""||peer.Identity!=first.Identity)
                    Event(peer.Id,"Duplicate serial","Same reported model and serial on "+first.Source+" and "+peer.Source+
                        ". Check default identifiers.",first.First,peer.First);
        }
        var links=edges.Values.ToList();
        foreach(var pair in reference.Links)
        {
            cancel.ThrowIfCancellationRequested();
            if(!points.TryGetValue((pair.Source.Network,pair.Source.Sequence),out var a)||
               !points.TryGetValue((pair.Target.Network,pair.Target.Sequence),out var b)||a.Id==b.Id)continue;
            bool reverse=!pair.Configured&&pair.OffsetMs<0;
            links.Add(new(reverse?b.Id:a.Id,reverse?a.Id:b.Id,"Gateway",pair.Configured?"Configured":"Candidate",pair.Left.Metric,
                pair.Pairs,reverse?-pair.OffsetMs:pair.OffsetMs,reverse?[pair.Target,pair.Source]:[pair.Source,pair.Target]));
        }
        return new(slice.Start,slice.End,partial,reference.ClockUncertain,devices,links.ToArray(),
            changes.OrderByDescending(c=>c.Points[^1].Utc).ToArray());
    }
}

internal sealed record TopologyNotes(int Version,TopologyNotes.Label[] Labels,TopologyNotes.Connection[] Relations)
{
    internal sealed record Label(string DeviceId,string Name,string Location,string Supply);
    internal sealed record Connection(string From,string To,string Kind,string Metric);
    internal static readonly TopologyNotes Empty=new(1,[],[]);
    static readonly JsonSerializerOptions Options=new(){MaxDepth=8,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties=false,RespectNullableAnnotations=true,RespectRequiredConstructorParameters=true,WriteIndented=true};
    const int Limit=2*1024*1024;
    internal void Validate()
    {
        static bool Key(string k)=>k is {Length:64}&&k.All(char.IsAsciiHexDigit);
        static bool Text(string s)=>s!=null&&s.Length<=256&&!s.Any(char.IsControl);
        if(Version!=1||Labels==null||Relations==null||Labels.Length>2048||Relations.Length>2048||
            Labels.Any(l=>l==null||!Key(l.DeviceId)||!Text(l.Name)||!Text(l.Location)||!Text(l.Supply))||
            Labels.DistinctBy(l=>l.DeviceId).Count()!=Labels.Length||
            Relations.Any(r=>r==null||!Key(r.From)||!Key(r.To)||r.From==r.To||!Text(r.Metric)||
                !(r.Kind=="Power"&&r.Metric==""||r.Kind=="Consumer"&&r.Metric.Trim().Length>0))||
            Relations.Distinct().Count()!=Relations.Length)
            throw new InvalidDataException("Check equipment labels, unique links and source identifiers.");
    }
    internal void Save(string path)
    {
        Validate();
        var data=JsonSerializer.SerializeToUtf8Bytes(this,Options);
        if(data.Length>Limit)throw new InvalidDataException("Equipment notes exceed 2 MiB.");
        using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
        output.Write(data);output.Flush(true);
    }
    internal static TopologyNotes Load(string path)
    {
        try
        {
            using var input=File.OpenRead(path);
            if(input.Length is <1 or >Limit)throw new InvalidDataException("Choose a map file up to 2 MiB.");
            var value=JsonSerializer.Deserialize<TopologyNotes>(input,Options)??throw new InvalidDataException("Empty map notes.");
            value.Validate();
            return value;
        }
        catch(JsonException e){throw new InvalidDataException("Unrecognized equipment map notes.",e);}
    }

    internal VesselTopology.Link[] Resolve(VesselTopology map)
    {
        Validate();
        var nodes=map.Devices.ToDictionary(d=>d.Id);
        return Relations.Where(r=>nodes.TryGetValue(r.From,out var source)&&nodes.ContainsKey(r.To)&&
            (r.Kind=="Power"||source.Signals.Contains(r.Metric))).Select(r=>
                new VesselTopology.Link(r.From,r.To,r.Kind,"Manual",r.Metric,0,null,[])).ToArray();
    }
}
