using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace Nmea.Diagnostics;

// One folder per vessel, one ordinary vessel baseline per operating condition.
// No implicit file selection, inferred operating mode or untrusted manifest paths.
internal sealed class OperatingLibrary
{
    internal static readonly string[] Presets=["Shore power connected","Battery operation","Engine starting",
        "Engine idling","Cruising","Generator running","Heavy electrical load","Battery charging"];
    const string Suffix=".baseline.json";
    const int Capacity=128;
    internal string Folder {get;}
    internal string[] Names {get;}
    internal OperatingLibrary(string folder)
    {
        if(!Path.IsPathFullyQualified(folder)||folder.StartsWith('\\')||folder.StartsWith('/')||folder.AsSpan(2).Contains(':'))
            throw new ArgumentException("Choose a local folder for this vessel.");
        Folder=Path.GetFullPath(folder);
        CheckFolder();
        Names=Directory.EnumerateFiles(Folder,"*"+Suffix).Where(f=>Path.GetFileName(f).Length>Suffix.Length&&
            f.EndsWith(Suffix,StringComparison.OrdinalIgnoreCase)).Take(Capacity+1)
            .Select(f=>Path.GetFileName(f)[..^Suffix.Length]).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        if(Names.Length>Capacity)throw new IOException($"Choose a library with at most {Capacity} baselines.");
    }
    void CheckFolder()
    {
        if(new DriveInfo(Folder).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram))
            throw new IOException("Choose a local drive for vessel baselines.");
        for(var part=new DirectoryInfo(Folder);part!=null;part=part.Parent)
            if(!part.Exists||(part.Attributes&FileAttributes.ReparsePoint)!=0)
                throw new IOException("Choose a local folder without redirected directories.");
    }
    internal bool Contains(string mode)=>Names.Contains(mode,StringComparer.OrdinalIgnoreCase);
    internal string FileFor(string mode)
    {
        if(string.IsNullOrWhiteSpace(mode)||mode.Trim()!=mode||mode.Length>80||mode.Any(char.IsControl)||
            mode.IndexOfAny(Path.GetInvalidFileNameChars())>=0||mode.StartsWith('.')||mode.EndsWith('.'))
            throw new ArgumentException("Use a condition name of 1–80 characters without paths or special filename characters.");
        var stem=mode.Split('.')[0].TrimEnd().ToUpperInvariant();
        if(stem is "CON" or "NUL" or "AUX" or "PRN" or "CONIN$" or "CONOUT$"||
            stem.Length==4&&(stem[..3] is "COM" or "LPT")&&"0123456789²³¹".Contains(stem[3]))
            throw new ArgumentException("Choose a condition name that is not a Windows device.");
        CheckFolder();
        return Path.Combine(Folder,mode+Suffix);
    }
    internal VesselBaseline Load(string mode)
    {
        var path=FileFor(mode);
        if(!Contains(mode))throw new ArgumentException("Select a saved reference or create one from a healthy interval.");
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Choose an original local baseline file.");
        return VesselBaseline.Load(path);
    }
    internal OperatingLibrary Save(string mode,VesselBaseline baseline)
    {
        if(baseline.Partial)throw new InvalidDataException("Choose an uninterrupted reference without gaps, rejected packets or scan limits.");
        if(Names.Length>=Capacity||Contains(mode))throw new IOException("Choose a new condition name or another folder. Each library holds 128 references.");
        baseline.Save(FileFor(mode)); // CreateNew also protects against concurrent writers.
        return new(Folder);
    }
}

internal sealed record OperatingReport(VesselBaseline Reference,VesselBaseline Current,StudyFinding[] Changes,StudyFinding[] Signals)
{
    internal static StudySlice Read(HistoryIndex index,HistoryRecording recording,DateTime? from,DateTime? through,CancellationToken cancel)
        =>StudySlice.Build(index.Window(recording.Id,from??recording.Start,through??recording.End,cancel),cancel:cancel);

    internal static OperatingReport Compare(VesselBaseline reference,StudySlice slice,CancellationToken cancel=default)
    {
        var current=VesselBaseline.Create(slice,cancel);
        var buses=reference.Inputs.Select(b=>(b.Network,b.Protocol)).Intersect(current.Inputs.Select(b=>(b.Network,b.Protocol)))
            .Select(b=>b.Network).ToHashSet();
        var before=reference.Channels.Where(c=>!c.Id.Message&&buses.Contains(c.Id.Network)).ToDictionary(c=>c.Id);
        static string Range(VesselBaseline.Series c)=>c.Minimum==c.Maximum?$"{c.Minimum:G6} {c.Id.Unit}":$"{c.Minimum:G6}–{c.Maximum:G6} {c.Id.Unit}";
        // Keep common numeric channels visible even when the change rules produce no finding.
        var signals=current.Channels.Where(c=>before.ContainsKey(c.Id)&&c.Low!=null&&c.High!=null&&before[c.Id].Low!=null&&before[c.Id].High!=null)
            .OrderBy(c=>c.Id.Metric).ThenBy(c=>c.Id.Network).ThenBy(c=>c.Id.Source)
            .Select(c=>{
                cancel.ThrowIfCancellationRequested();
                var b=before[c.Id];
                var id=c.Id;
                string field=string.Join(" ",id.Field.Split('/',StringSplitOptions.RemoveEmptyEntries));
                return new StudyFinding("matched_signal",id.Metric,"Matched",
                    $"{id.Network} · {id.Source} · {field}   |   Reference {Range(b)} ({b.Count:N0})   →   Selected {Range(c)} ({c.Count:N0})",
                    "Observed ranges depend on the selected time and operating conditions.",
                    "Check both extremes and verify transmitter identity before interpreting the range.",
                    c.Low!.Sequence==c.High!.Sequence?[c.Low! with {Detail="Observed value"}]:[c.Low!,c.High!]);
            }).ToArray();
        return new(reference,current,reference.Compare(slice,cancel,current),signals);
    }
}
