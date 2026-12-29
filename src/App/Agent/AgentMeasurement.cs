using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Nmea.Diagnostics;

internal sealed partial class AgentSession
{
    // Keep only citations to measurements, never frame or audio bytes. Pin each
    // citation to the receiving client, authorized stream and original run.
    sealed record Measurement(string Id,string? Client,string Stream,string Kind,long Sequence,DateTime Utc,string Summary);
    readonly Queue<Measurement> measurements=[];
    bool StillGranted(Measurement m)=>MediaPermission() is {} access&&access.StreamId==m.Stream&&
        (m.Kind=="audio"?access.Audio:access.Video)&&m.Utc>=access.Start;

    AgentReply RememberReading(AgentCall call,object data,MediaAccess access)
    {
        var doc=JsonSerializer.SerializeToElement(data,AgentReply.Json);
        static bool Flag(JsonElement e,string key)=>e.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.True;
        if(!doc.TryGetProperty("state",out var state)||state.GetString() is not ("detected" or "measured")||
           Flag(doc,"incomplete")||Flag(doc,"discontinuity")||Flag(doc,"trackIncomplete"))return Result(doc);
        var kind=doc.GetProperty("kind").GetString()!;
        JsonElement point;
        string summary;
        if(kind=="audio")
        {
            var pulses=doc.GetProperty("items");
            if(pulses.GetArrayLength()==0||Flag(pulses[0],"partial"))return Result(doc);
            point=pulses[0];
            summary=$"{doc.GetProperty("total").GetInt32()} detected pulse(s) · cited pulse {point.GetProperty("durationMs").GetInt32()} ms";
            if(point.TryGetProperty("frequencyHz",out var frequency)&&frequency.ValueKind==JsonValueKind.Number)
                summary+=$" near {frequency.GetDouble():F0} Hz";
        }
        else
        {
            point=doc.GetProperty("reading");
            if(!Flag(point,"reliable"))return Result(doc);
            summary=point.TryGetProperty("value",out var number)&&number.ValueKind==JsonValueKind.Number?
                $"Reading {number.GetDouble():G7} on the selected scale":"Calibrated visual observation";
            summary+=$" · confidence {point.GetProperty("confidence").GetDouble():P0}";
        }
        var link=new Measurement(KeyFor("measure"),call.Instance,access.StreamId,kind,
            point.GetProperty("sequence").GetInt64(),point.GetProperty("utc").GetDateTime(),summary);
        if(!StillGranted(link))return Denied();
        if(measurements.Count>=64)measurements.Dequeue();
        measurements.Enqueue(link);
        var output=doc.EnumerateObject().ToDictionary(p=>p.Name,p=>p.Value);
        output.Add("measurementId",JsonSerializer.SerializeToElement(link.Id));
        return Result(output);
    }
}
