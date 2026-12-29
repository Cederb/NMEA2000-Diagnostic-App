using System;
using System.Linq;

namespace Nmea.Diagnostics;

internal static class FindingPresentation
{
    internal static string Sender(DiagnosticViews host, int source, long epoch)
    {
        var device = host.Data.Devices.FirstOrDefault(d => d.Address == source && d.Epoch == epoch);
        if (device == null || device.NameHex.Length == 0) return $"Source {source} · NAME unknown";
        var label = ViewUi.TextOr(host.LabelFor(device.NameHex),device.Model);
        return (label.Length == 0 ? "" : $"{label} · ") + $"Source {source}";
    }

    private static string Signal(DiagnosticViews host, int pgn) => pgn switch
    {
        127250 => "Heading", 129025 => "Position", 129026 => "Course and speed",
        129029 => "GNSS position", 127508 => "Battery", 128267 => "Depth",
        _ => ViewUi.TextOr(host.Description(pgn),$"PGN {pgn}")
    };

    private static bool Recovering(AnalysisSnapshot data,Finding f) =>
        f.State == FindingState.Active && f.Code == "MissingStream" &&
        data.Streams.Any(s => s.Key == f.Stream && s.LastSequence > f.LastSequence && s.AgeMs < f.Threshold);

    internal static string Title(DiagnosticViews host,Finding f)
    {
        string signal = f.Stream is StreamKey key ? Signal(host,key.Pgn) : "Stream";
        string title = f.Code switch
        {
            "MissingStream" when Recovering(host.Data,f) => signal + " returning",
            "MissingStream" => signal + " overdue",
            "CaptureGap" => "Capture gap · network state unknown",
            "PossibleConflict" => "Possible address conflict",
            "AddressReuse" => "Address reused",
            "HighLoad" => "High estimated bus load",
            "HeadingDifference" => "Heading sources disagree",
            "IncompleteTransfer" => "Incomplete " + signal + " message",
            "InvalidMeasurement" => "Invalid " + signal + " data",
            "Intermittent" => signal + " intermittent",
            "RapidStream" => signal + " faster than expected",
            _ => f.Code
        };
        return f.Stream is StreamKey stream ? title + " · " + Sender(host,stream.Source,stream.Epoch) : title;
    }

    internal static string Timing(Finding f)
    {
        if (f.Observed is not double observed) return f.Reason;
        bool missed = f.Code == "MissingStream";
        string Number(double n) => f.Unit == "ms" ? ViewUi.Age(n) : $"{n:0.##} {f.Unit}".TrimEnd();
        string label = !missed ? "Observed" : f.State == FindingState.Active ? "Last update" : "Recorded delay";
        return $"{label} {Number(observed)}" + (f.Threshold is double limit ? $" · Limit {Number(limit)}" : "");
    }

    internal static string Overview(DiagnosticViews host,Finding f) =>
        Recovering(host.Data,f) ? "Updates resumed · waiting for sustained recovery" : Timing(f);

    internal static string? Integrity(AnalysisSnapshot data)
    {
        if (data.Findings.Any(f => f.Code == "CaptureGap" && f.State == FindingState.Active))
            return "Capture gap · network state unknown";
        var error = data.Events.FirstOrDefault(o => o.Severity == Severity.Error &&
            o.Code is "SourceFault" or "RecordingFailure" or "AnalysisFailure" or "ModeFailed");
        if (error != null) return $"{error.Code} · {error.Reason}";
        if (data.Events.Any(o => o.IsGap) || data.Findings.Any(f => f.Code == "CaptureGap"))
            return "Capture gaps in history · verify coverage";
        return null;
    }

    internal readonly record struct Evidence(string Summary,string Reading,string Peer,string Extra);
    internal static Evidence Explain(DiagnosticViews host,Finding f)
    {
        var data = host.Data;
        if (f.Stream is not StreamKey key || f.Code != "MissingStream")
            return new(Timing(f),"","","");
        string title = Signal(host,key.Pgn);
        var same = data.Measurements.Where(m => m.Key == key && m.Sequence == f.LastSequence);
        var fields = key.Pgn switch
        {
            127250 => same.Where(m => m.Field.Key == "Heading"),
            129025 or 129029 => same.Where(m => m.Field.Key is "Latitude" or "Longitude")
                .OrderBy(m => m.Field.BitOffset),
            _ => same.OrderBy(m => m.Field.BitOffset).Take(1)
        };
        var readings = fields.ToArray();
        var last = data.RawFrames.FirstOrDefault(frame => frame.Sequence == f.LastSequence);
        DateTime? lastUtc = last?.Utc ?? readings.FirstOrDefault()?.Utc;
        string reference = key.Pgn == 127250 ? " " + key.Reference.ToLowerInvariant() : "";
        string Reading(Measurement m,bool detail)
        {
            var unit = DisplayUnit.For(m.Field.Unit,host.Nautical);
            string shown = detail ? unit.Format(m.LastValidValue) : unit.Compact(m.Field.Key,m.LastValidValue);
            if (m.Field.Validity != FieldValidity.Valid)
                return m.Field.Validity + (m.LastValidValue == null ? "" : $" · earlier good {shown} ({ViewUi.Age(m.LastValidAgeMs)} old)");
            return m.Field.Meaning ?? shown;
        }
        string compact = readings.Length == 0 ? "Value unavailable for this frame" :
            "Last " + string.Join(", ",readings.Select(m => Reading(m,false))) + reference;
        string full = readings.Length == 0 ? "" : "Last " + title.ToLowerInvariant() + "  " +
            string.Join(", ",readings.Select(m => Reading(m,true))) + reference +
            "  ·  " + string.Join(", ",readings.Select(m => m.Field.IsText ? "Text" : $"Raw 0x{m.Field.Raw:X}"));
        string when = lastUtc is DateTime time ? host.Stamp(time) : "Timestamp unavailable";
        string extra = "Last update  " + when + (full.Length > 0 ? "  ·  " + full : "");
        if (Recovering(data,f)) return new("Updates resumed · verifying recovery",compact,"",extra);
        string activity = PeerActivity(host,f,key,lastUtc);
        return new($"{compact} · {Timing(f)}",compact,activity,extra);
    }

    private static string PeerActivity(DiagnosticViews host,Finding f,StreamKey key,DateTime? lastUtc)
    {
        if (f.State == FindingState.Indeterminate)
            return "Peer activity unknown · capture or address history was interrupted.";
        if (f.State == FindingState.Resolved)
            return "Updates recovered. Inspect the recording for activity during this interval.";
        if (lastUtc == null || !f.LastSequence.HasValue) return "Peer activity unknown · last timestamp unavailable.";
        var data = host.Data;
        if (data.Findings.Any(x => x.Code == "CaptureGap" && (x.State == FindingState.Active || x.LastUtc >= lastUtc)) ||
            data.Events.Any(e => e.IsGap && (e.Sequence >= f.LastSequence || e.Utc >= lastUtc)))
            return "Peer activity unknown across a capture gap.";
        if (key.Reference is "Error" or "Unavailable") return "Peer activity unknown · reference unavailable.";

        // Count only complete single-frame PGNs whose instance and reference can
        // be identified here. A later source timestamp by itself is insufficient.
        if (key.Pgn is 127250 or 129025 && key.Instance == null)
        {
            bool Match(Frame frame)
            {
                if (frame.Sequence <= f.LastSequence || frame.Utc <= lastUtc ||
                    frame.Header is not Header h || h.Pgn != key.Pgn || h.Source == key.Source ||
                    h.Destination != key.Destination || frame.Remote || frame.Data.Length != 8) return false;
                if (key.Pgn == 129025) return true;
                string reference = (frame.Data[7] & 3) switch { 0 => "True", 1 => "Magnetic", _ => "" };
                return reference.Length > 0 && reference == key.Reference;
            }
            var frames = data.RawFrames.Where(Match).GroupBy(x => x.Header!.Source)
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key).FirstOrDefault();
            if (frames != null)
            {
                var latest = frames.MaxBy(x => x.Sequence)!;
                int count = frames.Count();
                string signal = key.Pgn == 127250 ? "heading" : "position";
                return $"Source {frames.Key} sent {count} later {signal} frame{(count == 1 ? "" : "s")} in history" +
                    $" · latest #{latest.Sequence} at {host.Clock(latest.Utc)} {host.TimeLabel}.";
            }
        }
        var peer = data.Measurements.FirstOrDefault(m => m.Sequence > f.LastSequence && m.Utc > lastUtc &&
            m.Key.Source != key.Source && m.Key.Pgn == key.Pgn && m.Key.Reference == key.Reference &&
            m.Key.Instance == key.Instance && m.Key.Destination == key.Destination);
        if (peer != null) return $"Source {peer.Key.Source} sent a later matching message at {host.Clock(peer.Utc)} {host.TimeLabel}.";
        return "No later matching peer update in retained evidence.";
    }
}
