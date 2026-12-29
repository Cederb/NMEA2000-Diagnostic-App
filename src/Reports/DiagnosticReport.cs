using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;

namespace Nmea.Diagnostics;

public sealed record ReportCoverage(
    long? RecordingFrames=null, double? StartSeconds=null, double? EndSeconds=null, double? CursorSeconds=null,
    int ImportWarnings=0, long? Gaps=null, long DriverErrors=0, long DecodeErrors=0, long NoiseBytes=0,
    RecordingStatus? Writer=null, long? ArchiveSaved=null, bool ArchiveFailed=false, bool ArchiveFinished=false,
    bool CaptureFault=false, bool ArchiveUncertain=false);

public static class DiagnosticReport
{
    public static string Render(AnalysisSnapshot data,string inputType,VesselProfile profile,DateTime utc, bool includeIdentifiers=false,
        string? quality=null,IEnumerable<string>? comparison=null, ReportCoverage? coverage=null)
    {
        var b = new StringBuilder("""
            <!doctype html><html lang="en"><meta charset="utf-8">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'">
            <title>NMEA 2000 diagnostic report</title>
            <style>
            body{max-width:1100px;margin:3rem auto;padding:0 2rem;color:#183346;font:15px/1.5 Segoe UI,sans-serif}
            h1{margin-bottom:0;font-size:30px}h2{font-size:19px;border-top:2px solid #087f83;padding-top:.7rem;margin-top:2rem}
            table{width:100%;border-collapse:collapse;font-size:14px}td,th{padding:.5rem;text-align:left;border-bottom:1px solid #dce5eb;overflow-wrap:anywhere}
            th{background:#edf5f7}tr{break-inside:avoid}a{color:#087f83}small{color:#50687b}
            @media print{body{margin:0;padding:0}thead{display:table-header-group}}
            </style><h1>NMEA 2000 diagnostics</h1>
            """);
        string H(object? value) => WebUtility.HtmlEncode(value?.ToString() ?? "—");
        void Row(params object?[] items) => b.Append("<tr>"+string.Concat(items.Select(x=>"<td>"+H(x)+"</td>"))+"</tr>");
        void Table(string title,params string[] columns) => b.Append($"<h2>{H(title)}</h2><table><thead><tr>"+
            string.Concat(columns.Select(x=>"<th>"+H(x)+"</th>"))+"</tr></thead><tbody>");
        void End() => b.Append("</tbody></table>");
        // An address can be reused. Historical findings belong to the binding that
        // generated their evidence, even after another device takes its address.
        var ids = data.Sources.Select((s,i)=>(s.Source,s.Epoch,id:"Source "+(i+1)))
            .ToDictionary(t=>(t.Source,t.Epoch),t=>t.id);
        var retired = new Dictionary<(int, long),string>();
        var destinations = new Dictionary<int,string>();
        var references = new Dictionary<string,string>();
        string Source(int? address,long epoch)
        {
            if (address is not int addr) return "Unbound";
            if (ids.TryGetValue((addr,epoch),out var current))
                return includeIdentifiers ? $"{addr} · binding {epoch}" : current;
            if (includeIdentifiers) return $"{addr} · historical binding {epoch}";
            if (!retired.TryGetValue((addr,epoch),out var prior))
                retired[(addr,epoch)] = prior = $"Historical source {retired.Count+1}";
            return prior;
        }
        string Destination(int? address)
        {
            if (address is not int addr) return "Global";
            if (addr == 255) return "Addressed broadcast";
            if (includeIdentifiers) return addr.ToString();
            if (!destinations.TryGetValue(addr,out var alias))
                destinations[addr] = alias = $"Target {destinations.Count+1}";
            return alias;
        }
        string Reference(string name)
        {
            if (name.Length==0) return "—";
            if (includeIdentifiers || name is "True" or "Magnetic" or "Apparent" or "True boat" or "True water"
                or "True north" or "Magnetic north" or "Transducer" or "Engine" or "Battery" or "GNSS") return name;
            if (!references.TryGetValue(name,out var alias))
                references[name] = alias = $"Reference {references.Count+1}";
            return alias;
        }
        string Stream(StreamKey key) =>
            $"{Source(key.Source,key.Epoch)} / {key.Pgn} / {key.Instance?.ToString()??"—"} / {Reference(key.Reference)} / {Destination(key.Destination)}";
        string Stamp(DateTime instant) => (profile.UseUtc ? instant : instant.ToLocalTime()).ToString("yyyy-MM-dd HH:mm:ss.fff");
        string basis=profile.UseUtc?"UTC":"Local";
        string Code(string code) => includeIdentifiers || code is "CaptureGap" or "HighLoad" or "Intermittent" or "RapidStream"
            or "MissingStream" or "HeadingDifference" or "IncompleteTransfer" or "InvalidMeasurement" or "CSV" or
            "PossibleConflict" or "IdentityEvicted" or "ObservedLimit" or "AddressChanged" or "DriverError" ? code : "Other";
        if (!includeIdentifiers && inputType is not ("Replay" or "Demo" or "Live session")) inputType="Session";
        b.Append($"<small>Preview 2.0.0-preview.72 · catalog {H(data.CatalogVersion ?? PgnCatalog.Version)} · {H(inputType)} · snapshot {Stamp(utc)} {basis}</small>");
        if (data.FirstFrameUtc is {} first && data.RawFrames.FirstOrDefault() is {} last)
            b.Append($"<p>First to last frame · {Stamp(first)} – {Stamp(last.Utc)} {basis}</p>");
        b.Append(includeIdentifiers ? $"<p>Private report · {H(profile.Name)} · may contain locations and identities.</p>" : "<p>Redacted report · identity labels apply only within this snapshot.</p>");
        b.Append($"<p>{data.TotalFrames:N0} frames · {data.CompletedMessages:N0} complete messages · {data.FailedTransfers:N0} failed transfers · {data.ActiveSources:N0} active sources · {data.BusLoadPercent:0.00}% estimated load</p>");
        b.Append($"<p>Inactivity threshold {profile.InactiveSeconds}s · high load {profile.HighLoad}%</p>");
        if (includeIdentifiers && quality!=null) b.Append($"<p>{H(quality)}</p>");
        b.Append($"<h2>Coverage and recording</h2><p>{data.RawFrames.Count:N0} recent frames retained · {data.Findings.Count:N0} retained findings · {Math.Min(100,data.Events.Count)} of {data.Events.Count} retained events shown.</p>");
        if (coverage is { RecordingFrames:{} count } replay)
        {
            b.Append($"<p>Replay through {replay.CursorSeconds:N3} s · {data.TotalFrames:N0} of {count:N0} frames · recording spans {replay.StartSeconds:N3}–{replay.EndSeconds:N3} s.</p>");
            b.Append($"<p>Whole file · {replay.ImportWarnings:N0} import warnings · capture gap incidents {replay.Gaps?.ToString("N0")??"unknown"} · original writer status unknown.</p>");
            if (replay.ArchiveUncertain) b.Append("<p>Archive continuity could not be verified.</p>");
        }
        else if (coverage is {} live)
        {
            b.Append($"<p>Driver errors {live.DriverErrors:N0} · rejected packets {live.DecodeErrors:N0} · skipped bytes {live.NoiseBytes:N0}"+(live.CaptureFault?" · capture fault reported":"")+"</p>");
            if (live.Writer is {} w)
                b.Append($"<p>CSV writer · {w.State} · {w.Accepted:N0} accepted · {w.Written:N0} written · {w.Rejected:N0} rejected"+
                    (w.Error==null?"":includeIdentifiers?" · "+H(w.Error):" · writer error")+"</p>");
            var archive=live.ArchiveFailed?"Failed or incomplete":live.ArchiveSaved==null?"Off":live.ArchiveFinished?"Stopped":"Active";
            b.Append($"<p>Archive · {archive} · {live.ArchiveSaved??0:N0} frames written. Active writer counts are provisional.</p>");
        }
        Table("Devices","Source","State","Manufacturer","Model","Firmware","NAME / serial","Observed PGNs");
        foreach (var d in data.Devices)
            Row(Source(d.Address ?? (d.AddressHistory.Count>0 ? d.AddressHistory[^1] : null),d.Epoch),
                d.Address==null?"Historical":d.Active?"Active":"Inactive",includeIdentifiers?d.Manufacturer:"Omitted",
                includeIdentifiers?d.Model:"Omitted",includeIdentifiers?d.Firmware:"Omitted",
                includeIdentifiers?d.NameHex+" / "+d.Serial:"Omitted",string.Join(", ",d.ObservedPgns));
        End();
        const string streamLabel = "Source / PGN / Instance / Reference / Destination";
        Table("Streams",streamLabel,"Hz","Mean interval (ms)","Longest gap (ms)","Last frame");
        foreach (var s in data.Streams)
            Row(Stream(s.Key),s.Hertz.ToString("0.00"),s.MeanIntervalMs?.ToString("0.0"),s.MaxIntervalMs?.ToString("0.0"),s.LastSequence);
        End();
        if (includeIdentifiers)
        {
            Table("Latest measurements",streamLabel,"Field","Value","Unit","Meaning / text","Validity",basis);
            foreach (var m in data.Measurements)
                Row(Stream(m.Key),m.Field.Key,m.Field.Value?.ToString("R"),m.Field.Unit,m.Field.Meaning,m.Field.Validity,Stamp(m.Utc));
            End();
        }
        Table("Incidents","Severity","Rule","State","Last "+basis,streamLabel,"Evidence","Observed / threshold","Details");
        foreach (var f in data.Findings)
            Row(f.Severity,Code(f.Code),f.State,Stamp(f.LastUtc),
                f.Stream is {} key ? Stream(key) : "Session",$"Frames {f.FirstSequence}–{f.LastSequence} · {f.Count} occurrences",
                includeIdentifiers?$"{f.Observed} / {f.Threshold} {f.Unit}":"Omitted",
                includeIdentifiers?f.Reason+" "+f.NextCheck:"Review referenced frames in the local capture.");
        End();
        Table("Capture events",basis,"Level","Type","Frame","Event");
        foreach(var e in data.Events.Take(100))
            Row(Stamp(e.Utc),e.Severity,Code(e.Code),e.Sequence,includeIdentifiers?e.Reason:"Details omitted");
        End();
        if (comparison!=null)
        {
            b.Append("<h2>Session comparison</h2>");
            if (includeIdentifiers) foreach(var line in comparison) b.Append("<p>"+H(line)+"</p>");
            else b.Append($"<p>{comparison.Count()} comparison entries. Identity and value details omitted.</p>");
        }
        b.Append("<h2>Interpretation</h2><p>PC timestamps can include buffering. Bus load is estimated from delivered traffic. A missing message alone cannot establish the cause of a wiring or equipment fault. CSV replay lacks earlier claims, clear actions and host faults absent from the log. Event and raw history are bounded.</p></html>");
        return b.ToString();
    }

    // Display our fixed report template as inert text. Decode user data only after removing markup.
    public static string Preview(string html)
    {
        string body = html[html.IndexOf("<h1>",StringComparison.Ordinal)..]
            .Replace("</td><td>","    |    ").Replace("</th><th>","    |    ");
        foreach(string tag in new[]{"</h1>","</small>","</h2>","</p>","</tr>","</table>"})
            body=body.Replace(tag,Environment.NewLine);
        return WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(body,"<[^>]+>",""));
    }
}
