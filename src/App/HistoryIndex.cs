using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Nmea.Diagnostics;

internal sealed record HistoryProgress(int Recording,int Recordings,long Rows,long Total,string Phase);
internal sealed record HistoryRecording(string Id,string Path,DateTime Start,DateTime End,long Rows,long Packets,long Gaps,
    long Uncertain,bool Recovered,long Rejected,bool Limited);
internal sealed record HistoryStream(string Recording,string Network,string Protocol,string Key,long Count,DateTime First,
    DateTime Last,double? Minimum,double? Maximum,string Unit);
internal sealed record HistoryQuery(string? Recording=null,string? Network=null,string? Key=null,DateTime? From=null,
    DateTime? Through=null,int Offset=0,int Limit=100,double? Below=null,double? Above=null,bool Recurring=false,int QuietMs=1000,bool Interruptions=false,
    string? Unit=null);
internal sealed record HistoryHit(string Recording,string Network,long Sequence,DateTime Utc,string Key,int Part,long Offset,
    bool Uncertain,double? Value,string Unit,string Protocol);
internal sealed record HistoryPage(HistoryHit[] Items,long Total,bool HasMore);

// The directory only contains page boundaries and summaries. Measurements,
// packet locators and their selected source bytes are loaded lazily.
internal sealed partial class HistoryIndex
{
    readonly Recording[] data;
    internal HistoryRecording[] Recordings {get;}
    internal HistoryStream[] Streams {get;}
    internal long Rows=>Recordings.Sum(r=>r.Rows);
    internal long Gaps=>Recordings.Sum(r=>r.Gaps);
    internal long Uncertain=>Recordings.Sum(r=>r.Uncertain);
    internal long Rejected=>Recordings.Sum(r=>r.Rejected);
    internal bool Limited=>Recordings.Any(r=>r.Limited);
    internal long CacheBytes {get;}
    internal int ReusedPages {get;}
    HistoryIndex(Recording[] scans)
    {
        data=scans;
        Recordings=scans.Select(d=>d.Summary).ToArray();
        Streams=scans.SelectMany(d=>d.Streams).ToArray();
        CacheBytes=scans.Sum(d=>d.Pages.Sum(p=>p.StoredBytes));
        ReusedPages=scans.Sum(d=>d.Reused);
    }
    sealed record Recording(HistoryRecording Summary,HistoryStream[] Streams,Stamp[] Files,Page[] Pages,int Reused);
    sealed record Stamp(string File,long Length,long Changed)
    {
        internal static Stamp Read(string path)
        {
            var info=MarineManifest.LocalFile(path);
            return new(path,info.Length,info.LastWriteTimeUtc.Ticks);
        }
        internal void Check()
        {
            if(Read(File)!=this)throw new IOException("The recording changed. Build the history again.");
        }
    }
    readonly record struct Channel(string Network,string Protocol,string Key,string Unit);
    internal readonly record struct Bin(double Value,int Count);
    sealed record Stats(Channel Channel,int Count,DateTime First,DateTime Last,double? Minimum,double? Maximum,Bin[]? Levels);
    sealed record PageInfo(int Version,int Part,long Offset,int Length,int Rows,int Packets,int Gaps,int Uncertain,
        int Rejected,bool Limited,DateTime Start,DateTime End,Stats[] Stats,string Hash,string Payload,int Expanded);
    sealed record Page(string File,PageInfo Info,int HeaderBytes,long StoredBytes);
    readonly record struct Point(long Ticks,long Sequence,int Offset,ushort Column,byte Flags,int Reporter,ulong Name)
    {
        internal bool Uncertain=>(Flags&1)!=0;
        internal bool Rejected=>(Flags&2)!=0;
    }
    readonly record struct Number(int Row,ushort Column,double Value,int Reporter,byte Reference);
    sealed record Batch(Point[] Points,Number[] Numbers);
    const int MaxInputs=4096,MaxPages=65536,MaxStats=512000,MaxStreams=65536;
    const int PageRows=8192,PageBytes=4*1024*1024,MaxNumbers=65536,MaxColumns=4096,MaxHeader=2*1024*1024;
    const int Version=3,MaxLevels=8;
    const int PointSize=35,NumberSize=19;
    const long MaxDisk=16L*1024*1024*1024,Reserve=512L*1024*1024;
    static InvalidDataException Invalid()=>new("Invalid or changed recording or history cache. Check the original and choose a new index folder.");
    static bool Numeric(string key)=>key.StartsWith("metric:",StringComparison.Ordinal)||key.StartsWith("alarm:",StringComparison.Ordinal);
    static string? FilterKey(HistoryQuery q)=>q.Key=="pgn:60928"?"claim":q.Key;
    static bool Matches(Channel c,HistoryQuery q)=> (q.Network==null||q.Network==c.Network)&&
        (q.Unit==null||q.Unit==c.Unit)&&(q.Key==null?!Numeric(c.Key):c.Key==FilterKey(q));
    static bool Includes(HistoryQuery q,DateTime time)=>!(time<q.From||time>q.Through);
    static bool Within(HistoryQuery q,double? value)=>
        (q.Above==null||value>q.Above)&&(q.Below==null||value<q.Below);
    sealed class State
    {
        internal long Rows,Total,Disk;
        internal int Pages,Stats,Streams;
        internal void Include(Page page)
        {
            if(++Pages>MaxPages||(Stats+=page.Info.Stats.Length)>MaxStats||(Disk+=page.StoredBytes)>MaxDisk)
                throw new IOException("This index reached its storage or metadata limit. Select fewer recordings.");
            Rows+=page.Info.Rows;
        }
    }
    internal static HistoryIndex Build(string[] paths,string folder,CancellationToken cancel=default,IProgress<HistoryProgress>? progress=null)
    {
        cancel.ThrowIfCancellationRequested();
        if(paths.Length is <1 or >MaxInputs)throw new ArgumentException($"Choose 1–{MaxInputs} recordings.");
        var state=new State();
        long manifests=0;
        var plans=paths.Select(p=>{
            cancel.ThrowIfCancellationRequested();
            var file=new FileInfo(MarineManifest.Base(p)+MarineManifest.Suffix);
            if(file.Exists&&(manifests+=file.Length)>MarineManifest.MaxIndex)
                throw new IOException("Combined recording manifests exceed 64 MiB. Choose fewer recordings.");
            return OpenPlan(p,cancel);
        }).ToArray();
        if(plans.Select(p=>p.Id).Distinct().Count()!=plans.Length)
            throw new InvalidDataException("A recording was selected more than once. Choose distinct recording identities.");
        state.Total=plans.Sum(p=>p.Manifest?.Parts.Sum(x=>(long)x.Rows)??0);
        folder=Directory.CreateDirectory(Path.GetFullPath(folder)).FullName;
        CheckFolder(folder);
        var scans=new List<Recording>();
        foreach(var plan in plans)
        {
            cancel.ThrowIfCancellationRequested();
            void Report(string phase,long extra=0)=>
                progress?.Report(new(scans.Count+1,plans.Length,state.Rows+extra,Math.Max(state.Total,state.Rows+extra),phase));
            Report("Checking recording");
            scans.Add(Scan(plan,folder,state,cancel,Report));
        }
        cancel.ThrowIfCancellationRequested();
        progress?.Report(new(scans.Count,scans.Count,state.Rows,state.Rows,"Ready"));
        return new(scans.ToArray());
    }
    Recording Find(string recording)=>data.FirstOrDefault(d=>d.Summary.Id==recording)??
        throw new ArgumentException("Choose a recording in this index.");
    static void Check(Recording scan,CancellationToken cancel)
    {
        foreach(var file in scan.Files){cancel.ThrowIfCancellationRequested();file.Check();}
    }
}
