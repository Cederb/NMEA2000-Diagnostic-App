using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace Nmea.Diagnostics;

public static class LogTools
{
    static string Csv(Frame f, double elapsed) =>
        CsvRecorder.FormatRow(f,elapsed,f.Header is { } h ? PgnCatalog.Name(h.Pgn) : "") + CsvRecorder.CanColumns(f.Context.Can) + CsvRecorder.FdColumns(f);

    public static void ExportSelection(string path,IReadOnlyList<Frame> selected,string input="",long frequency=0)
    {
        if (selected.Count == 0) throw new InvalidOperationException("No selected frames.");
        var ordered = selected.OrderBy(x => x.Sequence).ToArray();
        var can = ordered[0].Context.Can;
        if (ordered.Any(f=>f.Context.Can!=can)) throw new InvalidDataException("Mixed CAN profiles in selection.");
        OutputFiles.Write(path, writer =>
        {
            writer.WriteLine(CsvRecorder.HeaderFor(can));
            foreach (var f in ordered)
            {
                double offset=frequency>0 ? (f.Ticks-ordered[0].Ticks)/(double)frequency : (f.Utc-ordered[0].Utc).TotalSeconds;
                writer.WriteLine(Csv(f,Math.Max(0,offset)));
            }
        },input);
    }

    public static int ExportRange(string path,LogInfo source,double start,double end,CancellationToken cancel)
    {
        if (!double.IsFinite(start) || !double.IsFinite(end) || start < 0 || end < start || end > source.Seconds+0.001)
            throw new ArgumentOutOfRangeException(nameof(end),"Check the selected interval.");
        var archive=ArchiveContext.Read(source,cancel);
        if (archive.Blocked) throw new InvalidDataException(archive.Note);
        int count=0;
        OutputFiles.Write(path, writer =>
        {
            writer.WriteLine(CsvRecorder.HeaderFor(source.RecordedCan));
            string? pendingGap = null;
            foreach (var r in TrafficLog.Read(source.Path, Guid.Empty,cancel))
            {
                double position = r.Ticks / (double)TimeSpan.TicksPerSecond;
                // A skipped row is anchored at the previous good time. Its true position
                // can lie anywhere up to the next valid row. Never silently join fragments.
                if (r.Gap) pendingGap ??= r.Warning ?? $"Row {r.Number}";
                if (pendingGap != null && position >= start)
                    throw new InvalidDataException($"Cannot preserve an input gap in a CSV interval. {pendingGap}");
                if (r.Frame != null) pendingGap = null;
                if (position>end) break;
                if (r.Frame is {} f && position>=start) { writer.WriteLine(Csv(f,position)); count++; }
            }
            if (pendingGap != null)
                throw new InvalidDataException($"Cannot preserve a trailing input gap in a CSV interval. {pendingGap}");
            cancel.ThrowIfCancellationRequested();
        },source.Path);
        return count;
    }

    public static IReadOnlyList<string> Compare(LogInfo a,LogInfo b,AnalysisOptions options,CancellationToken token) =>
        CompareTrips(a,b,options,token).Lines();

    public static TripComparison CompareTrips(LogInfo a,LogInfo b,AnalysisOptions options,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (a.RecordedCan!=null || b.RecordedCan!=null)
            throw new InvalidDataException("Trip comparison requires NMEA 2000 recordings. Open CAN files in Battery / Raw CAN.");
        long start = Math.Max(a.FirstTicks, b.FirstTicks);
        long end = Math.Min(a.Duration, b.Duration);
        if (a.Count == 0 || b.Count == 0 || end <= start)
            return new("Uncertain · No common elapsed interval. Both recordings need traffic in an overlapping time range.",[],[]);
        double duration = (end - start) / (double)TimeSpan.TicksPerSecond;
        var snapA = Analyze(a);
        var snapB = Analyze(b);
        if (snapA.FrameCount == 0 || snapB.FrameCount == 0)
            return new("Uncertain · No comparable traffic. One recording has no frames in the common elapsed interval.",[],[]);
        var summary=$"Common elapsed interval {TimeSpan.FromTicks(start).TotalSeconds:N3}–{TimeSpan.FromTicks(end).TotalSeconds:N3} s · {duration:N3} s · {snapA.FrameCount:N0} → {snapB.FrameCount:N0} raw frames";
        var notes=new List<string>();
        var changes=new List<TripChange>();
        bool gap=snapA.Gap || snapB.Gap;
        if (gap) notes.Add("Uncertain · Capture gaps or an incomplete archive prevent reliable comparison.");
        else if (a.WarningCount+b.WarningCount>0) notes.Add("Input warnings may affect this comparison.");
        notes.Add("Rates count complete messages during the overlap. New and missing describe observations only.");
        var left=Devices(snapA.End);
        var right=Devices(snapB.End);
        var unknownA=Unknown(snapA,left,"A");
        var unknownB=Unknown(snapB,right,"B");
        if (unknownA || unknownB)
            notes.Add("A source without a unique NAME cannot establish a device match or absence.");
        foreach (var id in left.Keys.Union(right.Keys).Order(StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            left.TryGetValue(id,out var one);
            right.TryGetValue(id,out var two);
            bool unclaimed=(one==null && unknownA) || (two==null && unknownB);
            bool changedBinding=one?.AddressHistory.Distinct().Count()>1 || two?.AddressHistory.Distinct().Count()>1;
            var evidence=gap?"Gap in coverage":unclaimed?"Missing claim":changedBinding?"Last binding only":
                one==null||two==null?"One trip only":"Confirmed NAME";
            void Add(string kind,string stream="",double? before=null,double? after=null) =>
                changes.Add(new(gap||unclaimed||(changedBinding && stream.Length>0)?"Uncertain":kind,id,
                    one?.Address,two?.Address,stream,before,after,evidence));
            if (one==null || two==null) { Add(one==null?"New":"Missing"); continue; }
            if (one.Address!=two.Address) Add("Moved");
            var streamsA=Streams(snapA,one); var streamsB=Streams(snapB,two);
            foreach (var key in streamsA.Keys.Union(streamsB.Keys))
            {
                bool had=streamsA.TryGetValue(key,out double before);
                bool has=streamsB.TryGetValue(key,out double after);
                if (before!=after || !had || !has)
                    Add(!had?"New":!has?"Missing":"Changed",key.ToString(),before,after);
            }
        }
        if (gap && changes.Count==0)
            changes.Add(new("Uncertain","—",null,null,"",null,null,"Gap in coverage"));
        notes.Add($"Active findings at interval end · {snapA.End.Findings.Count(f=>f.State==FindingState.Active)} → {snapB.End.Findings.Count(f=>f.State==FindingState.Active)}");
        foreach (var (label,snapshot) in new[]{("A",snapA),("B",snapB)})
        {
            var top=duration >= 5 ? snapshot.End.Streams.MaxBy(s=>s.BusLoadPercent) : null;
            if (top != null) notes.Add($"{label} · Largest current contributor · source {top.Key.Source}, PGN {top.Key.Pgn} · {top.BusLoadPercent:N2}% estimated");
            foreach (var code in snapshot.End.Findings.Where(f=>f.FirstUtc>=snapshot.StartUtc).GroupBy(f=>f.Code))
                notes.Add($"{label} · {code.Key} · {code.Count()} retained incidents opened in the interval");
        }
        return new(summary,changes,notes);

        ComparisonWindow Analyze(LogInfo info)
        {
            using var timeline = new ReplayTimeline(info,c=>new NetworkAnalysis(c,options));
            // Reconstruct identity before the cut, but exclude preceding traffic from totals.
            bool damaged=ArchiveContext.Read(info,token).Blocked;
            timeline.RowRead+=row=>damaged|=row.Gap;
            var prefix = start > 0 ? timeline.Advance(start - 1,token:token).Analysis : AnalysisSnapshot.Empty;
            var final = timeline.Advance(end,token:token).Analysis;
            return new(final,final.TotalFrames - prefix.TotalFrames,info.StartUtc.AddTicks(start),
                prefix.Streams.ToDictionary(s=>s.Key,s=>s.Count),damaged);
        }
        Dictionary<string,DeviceSnapshot> Devices(AnalysisSnapshot data) =>
            data.Devices.Where(d=>d.NameHex.Length>0 && d.Address.HasValue && d.AgeMs <= duration*1000 + .0001).GroupBy(d=>d.NameHex)
                .Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.Single());
        bool Unknown(ComparisonWindow window,Dictionary<string,DeviceSnapshot> devices,string label)
        {
            bool any=false;
            foreach(var s in window.End.Sources.Where(s=>s.AgeMs<=duration*1000+.0001))
            {
                if (devices.TryGetValue(s.NameHex,out var d) && d.Address==s.Source && d.Epoch==s.Epoch) continue;
                changes.Add(new("Uncertain","Unidentified",label=="A"?s.Source:null,label=="B"?s.Source:null,"",null,null,label+" lacks unique NAME"));
                any=true;
            }
            return any;
        }
        Dictionary<ComparedStream,double> Streams(ComparisonWindow window,DeviceSnapshot device) =>
            window.End.Streams.Where(s=>s.Key.Epoch==device.Epoch && s.Key.Source==device.Address)
               .Where(s=>s.Count > window.PriorCounts.GetValueOrDefault(s.Key))
               .ToDictionary(s=>new ComparedStream(s.Key.Pgn,s.Key.Instance,s.Key.Reference,s.Key.Destination),
                   s=>(s.Count - window.PriorCounts.GetValueOrDefault(s.Key)) / duration);
    }

    private sealed record ComparisonWindow(AnalysisSnapshot End, long FrameCount, DateTime StartUtc,
        Dictionary<StreamKey,long> PriorCounts,bool Gap);
    private readonly record struct ComparedStream(int Pgn,int? Instance,string Reference,int? Destination)
    {
        public override string ToString() =>
            $"PGN {Pgn} / {Instance?.ToString()??"–"} / {(Reference.Length==0?"–":Reference)} / {Destination?.ToString()??"global"}";
    }
}

public sealed record TripChange(string Status,string Name,int? AddressA,int? AddressB,string Stream,
    double? Before,double? After,string Confidence)
{
    public string Addresses => $"{AddressA?.ToString()??"—"} → {AddressB?.ToString()??"—"}";
    public double? Delta => After-Before;
    public string Describe() => $"{Status} · {Name} · address {Addresses}"+
        (Stream.Length==0?"":$" · {Stream} · {Before:G4} → {After:G4} Hz · Δ {Delta:G4} Hz")+$" · {Confidence}";
}

public sealed record TripComparison(string Summary,IReadOnlyList<TripChange> Changes,IReadOnlyList<string> Notes)
{
    public IReadOnlyList<string> Lines() => [Summary,..Changes.Select(c=>c.Describe()),..Notes];
}
