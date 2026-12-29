using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

internal sealed class CaptureClock : IClock
{
    private long _ticks;
    public long Frequency => 1000;
    public long Ticks => Interlocked.Read(ref _ticks);
    public DateTime UtcNow => DateTime.UnixEpoch.AddMilliseconds(Ticks);
    public void Advance(long ticks) => Interlocked.Add(ref _ticks, ticks);
}

internal sealed class CaptureProbe : IAnalysisSession
{
    private readonly List<Observation> _events = [];
    private readonly List<Frame> _frames = [];
    public bool ThrowOnAccept;
    public int Ticks;
    public void Accept(Frame frame)
    {
        if (ThrowOnAccept) throw new InvalidDataException("Synthetic analysis failure");
        _frames.Add(frame);
    }
    public void Reset(ResetReason reason)
    {
        if (reason is ResetReason.Connect or ResetReason.Clear)
        {
            _events.Clear();
            _frames.Clear();
        }
    }
    public void Tick(long ticks) => Interlocked.Increment(ref Ticks);
    public void Observe(Observation observation) => _events.Add(observation);
    public AnalysisSnapshot Snapshot() => AnalysisSnapshot.Empty with
    {
        TotalFrames = _frames.Count,
        RawFrames = _frames.AsEnumerable().Reverse().ToArray(),
        Events = _events.ToArray()
    };
}

public static class CaptureTests
{
    private sealed class StalledDisk : MemoryStream
    {
        public readonly ManualResetEventSlim Waiting = new();
        public readonly ManualResetEventSlim Release = new();
        public override void Flush()
        {
            Waiting.Set();
            if (!Release.Wait(10000)) throw new TimeoutException("Test did not release stalled disk");
            base.Flush();
        }
    }

    private static readonly byte[] Packet = Convert.FromHexString("AAE820FFEE18010203040506070855");
    internal static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    internal static void Until(Func<bool> ready, string message) =>
        Check(SpinWait.SpinUntil(ready, 5000), message);

    public static Task Run() => Task.Run(VerifyAsync).WaitAsync(TimeSpan.FromSeconds(30));

    private static async Task VerifyAsync()
    {
        var clock = new CaptureClock();
        var source = new ScriptedSource();
        var analysis = new CaptureProbe();
        var files = new List<MemoryStream>();
        IRecorder Create(string path, bool overwrite)
        {
            files.Add(new());
            return new CsvRecorder(files[^1], path, clock);
        }
        var session = new CaptureSession(() => source, clock, analysis, recorderFactory: Create);
        try
        {
            Check(!(await session.StartRecordingAsync("bad")).Success, "Recording while disconnected");
            source.FailOpen = "Synthetic open fault";
            Check(!(await session.ConnectAsync(new("TEST"))).Success &&
                session.Latest.State == CaptureState.Faulted && !source.IsOpen, "Open failure");
            source.FailOpen = null;
            source.FailConfiguration = "Write failed";
            Check(!(await session.ConnectAsync(new("TEST"))).Success && !source.IsOpen && source.Closes == 1,
                "Failed configuration leaked source");
            source.FailConfiguration = null;
            Check((await session.ConnectAsync(new("TEST", Mode: CanMode.Normal))).Success, "Connect failed");
            Guid first = session.Latest.SessionId;
            Check(first != Guid.Empty && source.IsOpen && session.Latest.Sequence == 0, "Session missing");
            int ticks = Volatile.Read(ref analysis.Ticks);
            Until(() => Volatile.Read(ref analysis.Ticks) > ticks, "No ticks on silence");

            source.FailConfiguration = "Rejected mode";
            int writes = source.Configurations.Count;
            Check(!(await session.SetModeAsync(CanMode.Silent)).Success && session.Latest.ModeUncertain &&
                session.Latest.Context.Mode == CanMode.Normal && source.Configurations.Count == writes + 1,
                "Failed mode changed context or retried");
            source.FailConfiguration = null;
            Check((await session.SetModeAsync(CanMode.Silent)).Success, "Mode failed");
            source.Feed(Packet);
            Until(() => session.Latest.Sequence == 1, "First claim missing");
            Check((await session.StartRecordingAsync("recording")).Success, "No recording");
            source.Feed([..Packet, ..Packet[..6]]);
            Until(() => session.Latest.Sequence == 2 && session.Latest.BufferedBytes == 6, "Partial packet");
            long generation = session.Latest.Generation;
            clock.Advance(1000);
            Check((await session.ClearAsync()).Success && session.Latest.Generation == generation + 1 &&
                session.Latest.Sequence == 2 && session.Latest.BufferedBytes == 6 &&
                session.Latest.Analysis.TotalFrames == 0 && session.Latest.Recording.ElapsedSeconds == 1,
                "Clear reset sequence, parser or recording");
            Check((await session.SetModeAsync(CanMode.Normal)).Success, "Mode change during partial");
            source.Feed(Packet[6..]);
            Until(() => session.Latest.Sequence == 3, "Partial frame lost");
            Check(session.Latest.Analysis.RawFrames.Single().Context.Mode == CanMode.Normal, "Partial mode boundary");
            source.Feed(Packet[..6]);
            Until(() => session.Latest.BufferedBytes == 6, "No partial before gap");
            source.Signal(SerialErrors.Overrun | SerialErrors.Overflow | SerialErrors.Framing | SerialErrors.Parity);
            Until(() => session.Latest.DriverErrors == 4 && session.Latest.BufferedBytes == 0, "Missing driver gap");
            source.Feed([1, 2, 0xAA, 0xE9, ..Packet]);
            Until(() => session.Latest.Sequence == 4 && session.Latest.NoiseBytes == 2 && session.Latest.DecodeErrors == 1,
                "Parser counter split");
            source.FailRead("Synthetic unplug");
            Until(() => session.Latest.State == CaptureState.Faulted &&
                session.Latest.Recording.State == RecordingState.Saved, "Unplug did not stop and save");
            Check(!source.IsOpen && session.Latest.LastFault!.Contains("Synthetic unplug") &&
                session.Latest.Analysis.Events.Any(e => e.Code == "SourceFault" && e.IsGap) &&
                session.Latest.Recording.Written == 3, "Original fault lost after flush");
            var lines = Encoding.UTF8.GetString(files[0].ToArray()).Split("\r\n");
            Check(lines.Length == 5 && lines[1].Contains("Silent") && lines[2].Contains("Normal"),
                "Mode was recomputed in writer");

            for (int i = 0; i < 5; i++)
            {
                Check((await session.ConnectAsync(new("TEST"))).Success && session.Latest.SessionId != first &&
                    session.Latest.Sequence == 0 && session.Latest.BufferedBytes == 0, "Stale reconnect");
                source.FailQuery(1167);
                Until(() => session.Latest.State == CaptureState.Faulted, "Failed query reported connected");
                Check(session.Latest.LastFault!.Contains("1167") && !source.IsOpen && source.Opens == source.Closes,
                    "Missing native fault or leaked source");
            }

            analysis.ThrowOnAccept = true;
            Check((await session.ConnectAsync(new("TEST"))).Success, "No restart");
            Check((await session.StartRecordingAsync("raw")).Success, "No restart log");
            source.Feed([..Packet, ..Packet, ..Packet]);
            Until(() => session.Latest.Sequence == 3, "Analysis failure interrupted capture");
            Check((await session.StopRecordingAsync()).Success && session.Latest.Recording.Written == 3 &&
                session.Latest.Analysis.Events.Count(e => e.Code == "AnalysisFailure") == 1,
                "Raw evidence lost or failure flooded");

            Check((await session.StartRecordingAsync("closing")).Success, "No close recording");
            source.Feed(Packet);
            Until(() => session.Latest.Sequence == 4, "Missing final frame");
        }
        finally { await session.DisposeAsync(); }
        Check(session.Latest.State == CaptureState.Closed && session.Latest.Recording.Written == 1 &&
            source.Opens == source.Closes && !(await session.ClearAsync()).Success,
            "Close did not save or did not reject later commands");
        await session.DisposeAsync();

        var blocked = new StalledDisk();
        CsvRecorder? writer = null;
        var stall = new CaptureSession(() => source, clock, new CaptureProbe(),
            recorderFactory: (_, _) => writer = new CsvRecorder(blocked, "stall", clock));
        try
        {
            Check((await stall.ConnectAsync(new("TEST"))).Success, "Cannot connect for slow close");
            Check((await stall.StartRecordingAsync("stall")).Success && blocked.Waiting.Wait(3000),
                "Could not block writer");
            source.Feed(Packet);
            Until(() => stall.Latest.Sequence == 1, "Blocked file stalled capture");
            var stop = stall.StopRecordingAsync();
            Until(() => stall.Latest.Recording.State == RecordingState.Stopping, "Stop did not close admission");
            await stall.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(6));
            Check(!(await stop).Success && !source.IsOpen &&
                stall.Latest.Recording.State == RecordingState.Incomplete &&
                stall.Latest.Recording.Error != null, "Blocked shutdown declared success");
        }
        finally
        {
            blocked.Release.Set();
            await stall.DisposeAsync();
            if (writer != null) await writer.Completion.WaitAsync(TimeSpan.FromSeconds(3));
            blocked.Release.Dispose();
            blocked.Waiting.Dispose();
        }
    }
}
