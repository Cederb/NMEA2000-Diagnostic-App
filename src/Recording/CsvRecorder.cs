using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

/// <summary>A single ordered, bounded writer. Only TryEnqueue runs per frame on the capture
/// thread. Completion includes final flush and disposal. A failed file may contain fewer
/// rows than Written, which counts rows given to the stream writer before a flush error.</summary>
public sealed class CsvRecorder : IRecorder
{
    public const string HeaderLine = "\"timestamp_utc\",\"elapsed_seconds\",\"adapter_port\",\"serial_baud\",\"mode\",\"can_id\",\"frame_type\",\"remote\",\"priority\",\"pgn\",\"pgn_description\",\"source\",\"destination\",\"dlc\",\"data\"";
    public const string CanHeader = HeaderLine + ",\"can_profile\",\"can_kbps\",\"can_width\",\"can_address\"";
    public const int DefaultCapacity = 16384;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private readonly object _gate = new();
    private readonly BlockingCollection<Frame> _pending;
    private readonly IClock _clock;
    private readonly Func<int, string> _describe;
    private readonly string _path;
    private long _start;
    private long? _stop;
    private long _accepted, _written, _rejected;
    private string? _error;
    private RecordingState _state = RecordingState.Recording;
    private int _highWater;

    public Task<RecordingStatus> Completion { get; }
    public int QueueHighWater { get { lock (_gate) return _highWater; } }
    public RecordingStatus Status => SnapshotStatus();
    private RecordingStatus SnapshotStatus()
    {
        lock (_gate)
            return new(_state, _path, _accepted, _written, _rejected,
                Math.Max(0, (_stop ?? _clock.Ticks) - _start) / (double)_clock.Frequency, _error);
    }

    public CsvRecorder(string path, IClock clock, Func<int, string>? describePgn = null,
        bool overwrite = false, int capacity = DefaultCapacity)
        : this(() => new FileStream(path, overwrite ? FileMode.Create : FileMode.CreateNew,
            FileAccess.Write, FileShare.Read, 65536, FileOptions.SequentialScan),
            Path.GetFullPath(path), clock, describePgn, capacity) { }

    public CsvRecorder(Stream output, string path, IClock clock, Func<int, string>? describePgn = null,
        int capacity = DefaultCapacity)
        : this(() => output ?? throw new ArgumentNullException(nameof(output)), path, clock, describePgn, capacity) { }

    internal CsvRecorder(FileStream prepared, IClock clock, Func<int, string>? describePgn, bool truncate, CanSettings? can = null)
        : this(() => prepared, prepared.Name, clock, describePgn, DefaultCapacity, truncate, can) { }

    private CsvRecorder(Func<Stream> open, string path, IClock clock, Func<int, string>? describePgn,
        int capacity, bool truncate = false, CanSettings? can = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (clock.Frequency <= 0) throw new ArgumentOutOfRangeException(nameof(clock));
        _clock = clock;
        _path = path;
        _describe = describePgn ?? (_ => "");
        _pending = new(capacity);
        Stream? stream = null;
        try
        {
            stream = open();
            _start = clock.Ticks;
            Completion = Task.Factory.StartNew(() => WriteLoop(stream, truncate, can), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        catch
        {
            _pending.Dispose();
            stream?.Dispose();
            throw;
        }
    }

    internal void BeginInterval()
    {
        lock (_gate)
        {
            if (_state == RecordingState.Recording && _accepted == 0) _start = _clock.Ticks;
        }
    }

    public bool TryEnqueue(Frame frame)
    {
        lock (_gate)
        {
            if (_state != RecordingState.Recording) return false;
            if (!_pending.TryAdd(frame))
            {
                ++_rejected;
                _error = "Recording queue full. Recording stopped and the file is incomplete.";
                StopAdmission();
                return false;
            }
            ++_accepted;
            _highWater = Math.Max(_highWater, _pending.Count);
            return true;
        }
    }

    private void StopAdmission()
    {
        if (_state != RecordingState.Recording) return;
        _stop = _clock.Ticks;
        _state = RecordingState.Stopping;
        _pending.CompleteAdding();
    }

    public void RequestStop() { lock (_gate) StopAdmission(); }

    private RecordingStatus WriteLoop(Stream output, bool truncate, CanSettings? can)
    {
        Exception? failure = null;
        try
        {
            using (output)
            using (var writer = new StreamWriter(output, new UTF8Encoding(false), 65536, leaveOpen: true))
            {
                if (truncate) output.SetLength(0);
                writer.NewLine = "\r\n";
                string suffix = CanColumns(can);
                writer.WriteLine(HeaderFor(can));
                writer.Flush();
                var flushTimer = Stopwatch.StartNew();
                while (!_pending.IsCompleted)
                {
                    if (_pending.TryTake(out Frame? frame, 100))
                    {
                        string description = frame.Header is Header header ? _describe(header.Pgn) : "";
                        double elapsed = Math.Max(0, frame.Ticks - _start) / (double)_clock.Frequency;
                        if (can != frame.Context.Can) throw new InvalidDataException("CAN profile changed during recording.");
                        writer.WriteLine(FormatRow(frame, elapsed, description) + suffix + FdColumns(frame));
                        lock (_gate) ++_written;
                    }
                    if (flushTimer.ElapsedMilliseconds >= 1000)
                    {
                        writer.Flush();
                        flushTimer.Restart();
                    }
                }
                writer.Flush();
            }
        }
        catch (Exception ex) { failure = ex; }
        lock (_gate)
        {
            StopAdmission();
            if (failure != null)
            {
                _error = (_error == null ? "" : _error + " ") + "Partial recording. " + failure.Message;
                _state = RecordingState.Failed;
            }
            else _state = _error != null ? RecordingState.Incomplete : RecordingState.Saved;
            _pending.Dispose();
            return Status;
        }
    }

    public static string HeaderFor(CanSettings? can) => can == null ? HeaderLine :
        can.Bus.DataKbps == null ? CanHeader : CanHeader + ",can_data_kbps,can_fd,can_brs,can_esi";

    public static string FdColumns(Frame f) => f.Context.Can?.Bus.DataKbps is int rate
        ? string.Create(Inv, $",{rate},{(f.IsFd?1:0)},{(f.Flags.HasFlag(CanFrameFlags.BitRateSwitch)?1:0)},{(f.Flags.HasFlag(CanFrameFlags.ErrorStateIndicator)?1:0)}")
        : "";

    public static string CanColumns(CanSettings? can)
    {
        if (can == null) return "";
        can.Validate();
        return string.Create(Inv, $",\"{can.Profile}\",\"{can.Bus.Kbps}\",\"{(can.Bus.Extended ? 29 : 11)}\",\"{can.Address:X}\"");
    }

    private static string Escape(string value)
    {
        // A replayed port name can come from an external CSV. Quoting alone does not
        // prevent spreadsheet software from evaluating formulas on export.
        var text=value.AsSpan().TrimStart();
        if (!text.IsEmpty && text[0] is '=' or '+' or '-' or '@') value="'"+value;
        return value.Replace("\"", "\"\"");
    }

    public static string FormatRow(Frame frame, double elapsedSeconds, string description)
    {
        Header? h = frame.Header;
        string destination = h == null ? "" : h.Destination?.ToString(Inv) ?? "global";
        string data = string.Create(Math.Max(0, frame.Data.Length * 3 - 1), frame.Data, static (span, bytes) =>
        {
            for (int i = 0; i < bytes.Length; i++)
            {
                if (i > 0) span[i * 3 - 1] = ' ';
                bytes[i].TryFormat(span.Slice(i * 3, 2), out _, "X2", Inv);
            }
        });
        return string.Create(Inv,
            $"\"{frame.Utc:O}\",\"{elapsedSeconds:F6}\",\"{Escape(frame.Context.Port)}\",\"{frame.Context.Baud}\",\"{frame.Context.Mode}\",\"0x{frame.CanId:X8}\",\"{(frame.Extended ? "extended" : "standard")}\",\"{(frame.Remote ? 1 : 0)}\",\"{h?.Priority}\",\"{h?.Pgn}\",\"{Escape(description)}\",\"{h?.Source}\",\"{destination}\",\"{frame.Dlc}\",\"{data}\"");
    }

    public async ValueTask DisposeAsync()
    {
        RequestStop();
        await Completion.ConfigureAwait(false);
    }
}
