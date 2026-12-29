using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;

namespace Nmea.Diagnostics;

public sealed record ArchiveContext(bool Blocked, string Note)
{
    public static ArchiveContext Read(LogInfo source,CancellationToken cancel)
    {
        var file=Path.GetFileName(source.Path);
        var index=Path.Combine(Path.GetDirectoryName(source.Path)!,"index.jsonl");
        if (!file.StartsWith("traffic-",StringComparison.OrdinalIgnoreCase) || !File.Exists(index))
            return new(false,"CSV alone cannot confirm capture continuity.");
        // Version 1 stores absolute stopwatch ticks but no clock origin. Do not assign
        // gaps to guessed rows or assume they fall outside a requested window.
        try
        {
            using var stream=new FileStream(index,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
            if (stream.Length>8*1024*1024) return new(true,"Archive index is too large to verify.");
            using var reader=new StreamReader(stream);
            bool started=false,closed=false,pre=false,post=false,gap=false,complete=false;
            int lines=0;
            while (reader.ReadLine() is {} line)
            {
                cancel.ThrowIfCancellationRequested();
                if (++lines>100000 || line.Length>65536) return new(true,"Archive index exceeds inspection limits.");
                using var record=JsonDocument.Parse(line);
                var e=record.RootElement;
                if (lines==1 && e.GetProperty("version").GetInt32()!=1)
                    return new(true,"Unrecognized archive index version.");
                if (e.TryGetProperty("file",out var name) && string.Equals(name.GetString(),file,StringComparison.OrdinalIgnoreCase))
                {
                    if (e.TryGetProperty("firstSequence",out _)) started=true;
                    if (e.TryGetProperty("rows",out var count)) closed=count.GetInt64()==source.Count;
                }
                gap|=e.TryGetProperty("gap",out var missing) && missing.GetBoolean();
                pre|=e.TryGetProperty("preTruncated",out var before) && before.GetBoolean();
                post|=e.TryGetProperty("postTruncated",out var after) && after.GetBoolean();
                if (e.TryGetProperty("saved",out _))
                    complete=e.TryGetProperty("error",out var error) && error.ValueKind==JsonValueKind.Null;
            }
            if (!started || !closed || !complete) return new(true,"Archive or segment is incomplete or unverified.");
            if (gap) return new(true,"The archive reports a gap whose exact position is unknown.");
            return new(false,"Archive segment only."+(pre?" Some pre-event history was cut off.":"")+
                (post?" Final post-event history was cut off.":""));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
            InvalidOperationException or FormatException or KeyNotFoundException)
        {
            return new(true,"Archive index could not be verified.");
        }
    }
}

public sealed record TrafficWindow(double RequestedStart,double RequestedEnd,double Start,double End,
    long Frames,int Sources,double? First,double? Last,bool Damaged,ArchiveContext Archive)
{
    public bool Clipped => Start!=RequestedStart || End!=RequestedEnd;
    public bool CanSave => Frames>0 && !Damaged && !Archive.Blocked;
    public static TrafficWindow Inspect(LogInfo info,double from,double to,CancellationToken token)
    {
        if (!double.IsFinite(from) || !double.IsFinite(to) || to<from) throw new ArgumentException("Check the selected interval.");
        double start=Math.Max(from,info.FirstTicks/(double)TimeSpan.TicksPerSecond);
        double end=Math.Min(to,info.Seconds);
        long frames=0;
        var sources=new HashSet<int>();
        double? first=null,last=null;
        bool damaged=false, pending=false;
        foreach(var row in TrafficLog.Read(info.Path,Guid.Empty,token))
        {
            double at=row.Ticks/(double)TimeSpan.TicksPerSecond;
            pending|=row.Gap;
            if (pending && at>=start) damaged=true;
            if (row.Frame!=null) pending=false;
            if (at>end) break;
            if (at<start || row.Frame is not {} f) continue;
            frames++;
            first??=at;
            last=at;
            if (f.Header is {} h) sources.Add(h.Source);
        }
        return new(from,to,start,end,frames,sources.Count,first,last,damaged||pending,ArchiveContext.Read(info,token));
    }
}
