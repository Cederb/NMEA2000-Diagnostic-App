using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace Nmea.Diagnostics;

internal static partial class Procedures
{
    internal static ProcedureTrace Prepare(ProcedurePlan plan,IEnumerable<MarinePacket>? source=null,CancellationToken cancel=default)
    {
        cancel.ThrowIfCancellationRequested();
        // Detach the plan and all nested arrays from the editor or MCP request.
        plan=Parse(Serialize(plan));
        DateTime start=BenchTrace.Epoch;
        int skipped=0;
        MarinePacket[] tape;
        if(plan.Sequence is {} sequence)tape=EquipmentTest.Simulate(sequence,cancel);
        else
        {
            if(source==null)throw new ArgumentException("Supply an open recording for the selected replay network.");
            tape=Select(plan.Replay!,source,cancel,out start,out skipped);
        }
        if(tape.Length>OutputPlan.MaximumMessages)throw new InvalidDataException("Shorten the procedure to 50,000 messages.");
        var trace=new ProcedureTrace(plan,tape,start,Duration(plan),skipped,"");
        return trace with {Id=Fingerprint(trace,cancel)};
    }
    static MarinePacket[] Select(ProcedureReplay replay,IEnumerable<MarinePacket> source,CancellationToken cancel,
        out DateTime start,out int skipped)
    {
        var selectors=Filters(replay.Filter);
        var patches=(replay.Patches??[]).ToDictionary(p=>p.Sequence);
        List<MarinePacket> tape=[];
        long bytes=0,lastSequence=0;
        skipped=0;
        start=default;
        DateTime previous=default;
        foreach(var row in source)
        {
            cancel.ThrowIfCancellationRequested();
            if(row.Utc.Kind!=DateTimeKind.Utc||row.Utc<previous)
                throw new InvalidDataException("Replay requires a time-ordered UTC recording.");
            previous=row.Utc;
            if(start==default)start=row.Utc.AddMilliseconds(replay.StartMs);
            double ms=(row.Utc-start).TotalMilliseconds;
            if(ms>=replay.LengthMs)break;
            if(ms<0||row.Network!=replay.Network)continue;
            MarineTape.Validate(row);
            if(row.Gap!=null||lastSequence!=0&&row.Sequence<=lastSequence)
                throw new InvalidDataException("A recording boundary or unordered sequence interrupts the selected stimulus.");
            lastSequence=row.Sequence;
            var p=row.Protocol=="ydraw"?StreamOutput.ToCan(row):row;
            if((selectors.Length>0||replay.Address!=null||patches.Count!=0)&&p.CanId==null)
                throw new InvalidDataException("CAN filters, address changes and byte edits require CAN messages.");
            if(selectors.Any(s=>!s(p))){skipped++;continue;}
            if(tape.Count>=OutputPlan.MaximumMessages||(bytes+=FlightInbox.Cost(p))>32L*1024*1024)
                throw new InvalidDataException("Choose a smaller stimulus (50,000 messages or 32 MiB).");
            var data=p.Data.ToArray();
            if(patches.Remove(p.Sequence,out var edit))
            {
                var replacement=Convert.FromHexString(edit.Hex);
                if(edit.Offset+replacement.Length>data.Length)throw new InvalidDataException("An edit exceeds its CAN payload.");
                replacement.CopyTo(data,edit.Offset);
            }
            if(replay.Address is int address)
            {
                if(!p.Extended||p.CanId==null)throw new InvalidDataException("Only extended CAN messages have a replaceable source address.");
                p=p with {CanId=(p.CanId.Value&0x1fffff00u)|(uint)address};
            }
            var scheduled=start.AddTicks((long)Math.Floor((p.Utc-start).Ticks/replay.Speed));
            tape.Add(p with {Utc=scheduled,Data=data});
        }
        if(tape.Count==0)throw new InvalidDataException("No messages match the replay network, interval and filters.");
        if(patches.Count!=0)throw new InvalidDataException("A requested byte edit did not match a selected sequence.");
        return tape.ToArray();
    }
    static string Fingerprint(ProcedureTrace trace,CancellationToken cancel)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(Serialize(trace.Plan)));
        hash.AppendData(BitConverter.GetBytes(trace.Start.ToBinary()));
        hash.AppendData(BitConverter.GetBytes(trace.DurationMs));
        hash.AppendData(BitConverter.GetBytes(trace.Skipped));
        foreach(var row in trace.Tape)
        {
            cancel.ThrowIfCancellationRequested();
            hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(row));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    internal static void Verify(ProcedureTrace trace,CancellationToken cancel=default)
    {
        cancel.ThrowIfCancellationRequested();
        if(trace.Id!=Fingerprint(trace,cancel))throw new InvalidDataException("The prepared procedure changed. Prepare it again.");
    }

    // Staging is pure. It produces the same target-validated schedule that the
    // operator sees. No port acquisition, grant or physical submission here.
    internal static OutputPlan BuildOutput(ProcedureTrace trace,InputOptions target,CancellationToken cancel=default)
    {
        if(target.Protocol=="modbus")
            throw new InvalidDataException("Use configured Modbus reads in the output studio. Replaying a recorded response is unavailable.");
        var tape=trace.Tape.Select(p=>p with {Data=p.Data.ToArray()}).ToArray();
        Verify(trace with {Tape=tape},cancel);
        return OutputPlan.Build(target,tape,cancel:cancel,scheduledOrigin:trace.Start,scheduledExclusions:trace.Skipped);
    }
}
