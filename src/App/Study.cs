using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Nmea.Diagnostics;

internal sealed record StudyEvidence(DateTime Utc,string Network,long Sequence,string Detail);
internal sealed record StudyFinding(string Kind,string Title,string Confidence,string Observation,
    string Alternative,string Next,StudyEvidence[] Evidence);
internal sealed record StudyFrame(MarinePacket Packet,MarineValue[] Values,bool Rejected);

internal sealed record StudySlice(StudyFrame[] Frames,MarineRun Run,bool Truncated,bool Live)
{
    internal const int MaxPackets=100000,MaxValues=300000;
    internal DateTime Start {get;}=Frames.Length==0?default:Frames.Min(f=>f.Packet.Utc);
    internal DateTime End {get;}=Frames.Length==0?default:Frames.Max(f=>f.Packet.Utc);
    internal int Gaps {get;}=Frames.Count(f=>f.Packet.Gap!=null&&f.Packet.Gap!=MarinePacket.OperatorStop);
    internal int Rejected {get;}=Frames.Count(f=>f.Rejected&&f.Packet.Gap==null);
    internal int Uncertain {get;}=Frames.Count(f=>f.Packet.ClockNote!=null||f.Packet.ArrivalUtc is {} arrival&&arrival!=f.Packet.Utc);

    // Every analysis uses its own decoder. A replay scan must never seek the
    // operator's clock. Live snapshots can be safely enumerated off the UI thread.
    internal static StudySlice Build(IEnumerable<MarinePacket> packets,MarineRun? template=null,
        bool truncated=false,bool live=false,CancellationToken cancel=default)
    {
        var run=template?.ForReplay()??new MarineRun();
        var frames=new List<StudyFrame>();
        long bytes=0;
        int signals=0;
        DateTime end=default;
        foreach(var packet in packets)
        {
            cancel.ThrowIfCancellationRequested();
            bytes+=FlightInbox.Cost(packet);
            if(frames.Count>=MaxPackets||signals>=MaxValues||bytes>48L*1024*1024){truncated=true;break;}
            var read=run.AcceptFresh(packet,out var values);
            frames.Add(new(packet,values,read.Rejected));
            signals+=values.Length;
            if(packet.Utc>end)end=packet.Utc;
        }
        if(frames.Count==0)throw new InvalidDataException("No packets in the selected interval. Choose a wider range or wait for input.");
        cancel.ThrowIfCancellationRequested();
        run.Publish(end);
        return new(frames.ToArray(),run,truncated,live);
    }
}

internal sealed record StudySource(MarineRun Decoder,FleetReplay? Recording,MarinePacket[] Recent,DateTime Cursor,bool Clipped)
{
    internal static StudySource Capture(MarineRun run,FleetReplay? replay)
    {
        var packets=replay==null?run.Traffic.Reverse().Select(w=>w.Packet).ToArray():[];
        bool clipped=packets.Length>0&&(packets[0].Utc>run.Start||run.Inputs.Sum(i=>i.Count)>packets.Length);
        return new(run.ForReplay(),replay?.Fork(),packets,run.Now,clipped);
    }
    internal StudySlice Scan(CancellationToken cancel,DateTime? from=null,DateTime? through=null)
    {
        if(from>through)throw new ArgumentException("Choose a start before the end.");
        IEnumerable<MarinePacket> Selected()
        {
            foreach(var p in Recording?.Rows()??Recent)
            {
                cancel.ThrowIfCancellationRequested();
                if(p.Utc<from)continue;
                if(p.Utc>through){if(Recording!=null)yield break;continue;}
                yield return p;
            }
        }
        return StudySlice.Build(Selected(),Decoder,Clipped,Recording==null,cancel);
    }
}
