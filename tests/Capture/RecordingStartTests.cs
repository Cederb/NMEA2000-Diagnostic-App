using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

public static class RecordingStartTests
{
    private static readonly byte[] Packet = Convert.FromHexString("AAE820FFEE18010203040506070855");

    public static Task Run() => Task.Run(VerifyAsync).WaitAsync(TimeSpan.FromSeconds(30));

    private static async Task VerifyAsync()
    {
        foreach (string outcome in new[] { "commit", "cancel", "disconnect", "fault", "close" })
            await SimulateDelayedOpen(outcome);

        string path = Path.Combine(AppContext.BaseDirectory, "existing-" + Guid.NewGuid().ToString("N") + ".csv");
        string original = new('x', 8192);
        File.WriteAllText(path, original);
        var clock = new CaptureClock();
        var prepared = RecordingDestination.PrepareAsync(path, true, null, CancellationToken.None);
        await prepared;
        await RecordingDestination.AbandonAsync(prepared);
        Check(File.ReadAllText(path) == original, "Cancel before admission truncated an existing file");

        var source = new ScriptedSource();
        await using var live = new CaptureSession(() => source, clock, new CaptureProbe());
        Check((await live.ConnectAsync(new("TEST"))).Success, "Disk test setup");
        Check(!(await live.StartRecordingAsync(path)).Success && File.ReadAllText(path) == original,
            "Unconfirmed overwrite through capture");
        Check((await live.StartRecordingAsync(path, true)).Success, "Confirmed overwrite failed");
        source.Feed(Packet);
        Until(() => live.Latest.Sequence == 1, "Missing disk frame");
        Check((await live.StopRecordingAsync()).Success, "Cannot close confirmed overwrite");
        string[] lines = File.ReadAllLines(path);
        Check(lines.Length == 2 && lines[0] == CsvRecorder.HeaderLine && lines[1].Contains("0x18EEFF20"),
            "Old bytes persisted after confirmed overwrite");
    }

    private static async Task SimulateDelayedOpen(string outcome)
    {
        var source = new ScriptedSource();
        var clock = new CaptureClock();
        var output = new MemoryStream();
        using var waiting = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var cancellation = new CancellationTokenSource();
        CsvRecorder? writer = null;
        IRecorder Open(string path, bool replace)
        {
            writer = new CsvRecorder(output, path, clock);
            waiting.Set();
            Check(release.Wait(10000), "Delayed file test timed out");
            return writer;
        }

        var session = new CaptureSession(() => source, clock, new CaptureProbe(), recorderFactory: Open);
        try
        {
            Check((await session.ConnectAsync(new("TEST"))).Success, "Delayed open setup");
            var start = session.StartRecordingAsync("fake", cancellationToken: cancellation.Token);
            Check(waiting.Wait(3000), "No destination preparation");
            source.Feed(Packet);
            Until(() => session.Latest.Sequence == 1, "File open blocked capture");
            clock.Advance(2000);
            Check(!start.IsCompleted && session.Latest.Recording.State == RecordingState.Idle &&
                !(await session.StartRecordingAsync("duplicate")).Success,
                "Admitted recording before destination was ready");
            Check((await session.SetModeAsync(CanMode.Normal)).Success, "Pending file blocked commands");

            if (outcome == "commit")
            {
                release.Set();
                Check((await start).Success && session.Latest.Recording.ElapsedSeconds == 0,
                    "Recording began at file selection instead of admission");
                source.Feed(Packet);
                Until(() => session.Latest.Sequence == 2, "Post-open frame lost");
                Check((await session.StopRecordingAsync()).Success && session.Latest.Recording.Written == 1,
                    "Wrong admission boundary");
            }
            else
            {
                switch (outcome)
                {
                    case "cancel": cancellation.Cancel(); break;
                    case "disconnect":
                        Check((await session.DisconnectAsync()).Success, "Pending open blocked disconnect");
                        Check((await session.ConnectAsync(new("TEST2"))).Success, "Cannot reconnect after canceled open");
                        break;
                    case "fault": source.FailQuery(1167); break;
                    case "close": await session.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3)); break;
                }
                Check(!(await start.WaitAsync(TimeSpan.FromSeconds(3))).Success,
                    "Start survived cancellation or session retirement");
                release.Set();
                var abandoned = await writer!.Completion.WaitAsync(TimeSpan.FromSeconds(3));
                Check(abandoned.Written == 0 && !output.CanWrite &&
                    session.Latest.Recording.State == RecordingState.Idle, "Late writer leaked into another session");
            }
        }
        finally
        {
            release.Set();
            await session.DisposeAsync();
        }
    }
}
