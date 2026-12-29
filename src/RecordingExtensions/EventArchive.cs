using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

// Optional archival stream, independent of the ordinary Record button.
// One bounded channel carries ordered frames, fault markers and manual triggers.
public sealed class EventArchive : IAsyncDisposable
{
    readonly record struct Entry(Frame? Frame, string? Trigger, bool Gap, long Ticks);
    readonly Channel<Entry> pending = Channel.CreateBounded<Entry>(new BoundedChannelOptions(16384)
        { SingleReader = true, AllowSynchronousContinuations = false });
    readonly Task worker;
    readonly long frequency, pre, segment, limit;
    readonly int historyCapacity;
    readonly IClock clock;
    readonly Guid? sessionId;
    readonly string folder;
    readonly object intake=new();
    long? stoppedAt;
    string? stopReason;
    long saved, consumed;
    int segments;
    string? failure;
    public long Saved => Interlocked.Read(ref saved);
    public string? Error => Volatile.Read(ref failure);
    public bool Finished => worker.IsCompleted;
    public string DirectoryPath => folder;
    public int Queued => pending.Reader.Count;
    public EventArchive(string parent, IClock clock, VesselProfile profile, int historyCapacity=120000, Guid? sessionId=null)
    {
        this.clock = clock;
        this.sessionId = sessionId;
        frequency = clock.Frequency;
        pre = profile.PreEventSeconds * frequency;
        segment = profile.SegmentMinutes * 60L * frequency;
        if (pre <= 0 && segment <= 0) throw new ArgumentException("Choose a segment duration or a fault history length in Settings.");
        this.historyCapacity = Math.Max(1,historyCapacity);
        limit = profile.RecordingBudgetMb * 1024L * 1024;
        folder = Path.Combine(parent,$"Traffic-{clock.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        worker = Task.Run(RunAsync);
    }

    public void Observe(Frame frame)
    {
        if (sessionId==null || sessionId==frame.SessionId) Admit(new(frame,null,false,frame.Ticks));
    }
    public void Incident(Observation e)
    {
        if (sessionId!=null && sessionId!=e.SessionId) return;
        if (e.IsGap || e.Severity != Severity.Info) Admit(new(null,e.Code,e.IsGap,e.Ticks));
        if (e.Code is "SourceFault" or "Disconnected") StopIntake(e.Code,e.Ticks);
    }
    public void Trigger(string code) => Admit(new(null,code,false,clock.Ticks));

    void Admit(Entry entry)
    {
        lock (intake)
        {
            if (stoppedAt.HasValue || pending.Writer.TryWrite(entry)) return;
            Interlocked.CompareExchange(ref failure,"Archive queue full. Partial archive.",null);
            StopIntake("Queue full",entry.Ticks);
        }
    }

    // Capture the input boundary now. A delayed flush must never turn a truncated
    // post-event window into an apparently complete one.
    internal void StopIntake(string reason,long? ticks=null)
    {
        lock (intake)
        {
            if (stoppedAt.HasValue) return;
            stoppedAt=ticks??clock.Ticks;
            stopReason=reason;
            pending.Writer.TryComplete();
        }
    }

    void Account(string line)
    {
        long size = Encoding.UTF8.GetByteCount(line)+2;
        if (consumed + size > limit) throw new IOException("Archive size limit reached. The archive stopped at the last complete row.");
        consumed += size;
    }

    async Task RunAsync()
    {
        var history = new Queue<Frame>();
        long until = -1, start = -1, previous = -1, lastTick = -1, earliest = -1, fileStart = 0;
        bool evicted = false, window = false;
        StreamWriter? csv = null;
        StreamWriter? manifest = null;
        int fileRows = 0;
        string file = "";
        StreamWriter Create(string name) => new(new FileStream(Path.Combine(folder,name),FileMode.CreateNew,
            FileAccess.Write,FileShare.Read),new UTF8Encoding(false)) { NewLine = "\r\n" };
        void Note(object detail)
        {
            var json = JsonSerializer.Serialize(detail);
            Account(json);
            manifest!.WriteLine(json);
            manifest.Flush();
        }
        void CloseFile()
        {
            if (csv == null) return;
            csv.Dispose();
            csv = null;
            Note(new { file, rows=fileRows, lastSequence=previous });
        }
        void Write(Frame f)
        {
            if (f.Sequence <= previous) return;
            if (csv != null && segment > 0 && f.Ticks-fileStart>=segment) CloseFile();
            if (csv == null)
            {
                file = $"traffic-{++segments:0000}.csv";
                csv = Create(file);
                fileStart = f.Ticks;
                fileRows = 0;
                Account(CsvRecorder.HeaderLine);
                csv.WriteLine(CsvRecorder.HeaderLine);
                Note(new { file, firstSequence=f.Sequence, utc=f.Utc });
            }
            string row = CsvRecorder.FormatRow(f,(f.Ticks-start)/(double)frequency,f.Header is {} h ? PgnCatalog.Name(h.Pgn) : "");
            Account(row);
            csv.WriteLine(row);
            if (++fileRows % 256 == 0) csv.Flush();
            previous = f.Sequence;
            Interlocked.Increment(ref saved);
        }

        try
        {
            manifest = Create("index.jsonl");
            Note(new { version=1,frequency,preSeconds=pre/frequency,segmentSeconds=segment/frequency });
            await foreach (var e in pending.Reader.ReadAllAsync())
            {
                lastTick = Math.Max(lastTick,e.Ticks);
                if (window && e.Ticks>until) { CloseFile(); window=false; }
                while (history.TryPeek(out var old) && old.Ticks < e.Ticks-pre) history.Dequeue();
                if (e.Frame is {} f)
                {
                    if (start<0) start=earliest=f.Ticks;
                    if (pre==0 || window) Write(f);
                    if (pre>0)
                    {
                        if (history.Count >= historyCapacity) { history.Dequeue(); evicted=true; }
                        history.Enqueue(f);
                    }
                }
                else
                {
                    Note(new { reason=e.Trigger,gap=e.Gap,e.Ticks,preTruncated=pre>0 && (evicted || earliest<0 || earliest>e.Ticks-pre) });
                    if (pre==0) continue;
                    if (!window) foreach (var item in history) Write(item);
                    until = Math.Max(until,e.Ticks+pre);
                    window=true;
                    evicted=false;
                }
            }
            CloseFile();
            Note(new { saved=Saved, postTruncated=window && Math.Max(lastTick,stoppedAt??lastTick)<until,
                stoppedAt,stopReason,error=Error });
        }
        catch (Exception ex) { Interlocked.Exchange(ref failure,"Partial archive. "+ex.Message); }
        finally
        {
            StopIntake("Writer finished");
            try { csv?.Dispose(); } catch (Exception ex) { Interlocked.Exchange(ref failure,ex.Message); }
            try { manifest?.Dispose(); } catch (Exception ex) { Interlocked.Exchange(ref failure,ex.Message); }
        }
    }

    public async ValueTask DisposeAsync()
    {
        StopIntake("Archive stopped");
        await worker.ConfigureAwait(false);
    }
}
