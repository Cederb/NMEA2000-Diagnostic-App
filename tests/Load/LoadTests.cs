using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

/// <summary>Opt-in software load gate. Run on the test host's STA, with a producer and
/// a capture worker that run independently of the real off-screen WinForms display.</summary>
public static class LoadTests
{
    private const int Target = 60000;
    private static readonly IClock Clock = SystemClock.Instance;

    private static uint Id(int n) => n switch
    {
        0 => 0x18EEFF0F, 1 => 0x18EEFF23, _ => (n % 4) switch
        {
            // Exercise the catalog reader on a quarter of the sustained input (127257, attitude).
            0 => 0x09F1120F, 1 => 0x09F11223, 2 => 0x0DF1192A, _ => 0x09FD0231
        }
    };

    private static byte[] Batch(int first, int count)
    {
        byte[] bytes = new byte[count * 15];
        for (int i = 0; i < count; ++i)
        {
            int n = first + i;
            Span<byte> p = bytes.AsSpan(i * 15, 15);
            p[0] = 0xAA;
            p[1] = 0xE8;
            BinaryPrimitives.WriteUInt32LittleEndian(p[2..], Id(n));
            BinaryPrimitives.WriteInt32LittleEndian(p[6..], n);
            p[10] = 0xAA;
            p[11] = 0x55;
            p[12] = 0xFF;
            p[13] = 0xC0;
            p[14] = 0x55;
        }
        return bytes;
    }

    private static double[] Benchmark(bool recording)
    {
        var durations = new List<double>();
        var context = new AdapterContext("BENCH");
        var id = Guid.NewGuid();
        var bytes = Batch(0, 40);
        for (int run = -1; run < 3; run++)
        {
            var parser = new WaveshareParser();
            var analysis = new NetworkAnalysis(Clock);
            var writer = recording ? new CsvRecorder(Stream.Null, "null", Clock, PgnCatalog.Name) : null;
            long sequence = 0;
            void Accept(ParsedPacket p)
            {
                var frame = new Frame(id, ++sequence, Clock.UtcNow, Clock.Ticks, context, p.CanId,
                    p.Extended, p.Remote, p.Dlc, p.Data);
                Check(writer?.TryEnqueue(frame) != false, "Lost benchmark row");
                analysis.Accept(frame);
            }
            var watch = Stopwatch.StartNew();
            for (int j = 0; j < 25; ++j) parser.Feed(bytes, Accept);
            watch.Stop();
            writer?.DisposeAsync().AsTask().GetAwaiter().GetResult();
            Check(sequence == 1000 && (writer == null || writer.Status.Written == 1000), "Benchmark accounting");
            if (run >= 0) durations.Add(watch.Elapsed.TotalMilliseconds);
        }
        return durations.ToArray();
    }

    private static void Success(Task<CommandResult> command)
    {
        var result = command.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        Check(result.Success, result.Message);
    }

    private static void Dispose(CaptureSession session) =>
        session.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();

    private static (int Handles, int Threads, long Bytes) Sample()
    {
        using var process = Process.GetCurrentProcess();
        return (process.HandleCount, process.Threads.Count, process.WorkingSet64);
    }

    private static (int, int, long)[] RepeatedConnections()
    {
        var source = new ScriptedSource();
        var session = new CaptureSession(() => source, Clock, new NetworkAnalysis(Clock), PgnCatalog.Name,
            (_, _) => new CsvRecorder(Stream.Null, "cycles", Clock, PgnCatalog.Name));
        using var seen = new AutoResetEvent(false);
        session.FrameObserved += _ => seen.Set();
        var samples = new List<(int, int, long)>();
        try
        {
            for (int i = 0; i < 50; i++)
            {
                Success(session.ConnectAsync(new("CYCLES")));
                Success(session.StartRecordingAsync("null"));
                source.Feed(Batch(i, 1));
                Check(seen.WaitOne(3000), $"Missing frame after reconnect {i}");
                Success(session.StopRecordingAsync());
                Check(session.Latest.Recording.Written == 1, $"Lost one-row file {i}");
                Success(session.DisconnectAsync());
                if (i % 10 == 9)
                {
                    // Dedicated writer threads leave managed Thread wrappers until collection.
                    // Measure retained handles between sessions, outside the paced test.
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                    samples.Add(Sample());
                }
            }
            Check(source.Opens == 50 && source.Closes == 50, "Source lifetime leak");
        }
        finally { Dispose(session); }
        return samples.ToArray();
    }

    private sealed class DelayedOutput : MemoryStream
    {
        public readonly ManualResetEventSlim Blocked = new();
        public readonly ManualResetEventSlim Release = new();

        public override void Flush()
        {
            Blocked.Set();
            Check(Release.Wait(10000), "Timed out waiting for blocked disk");
            base.Flush();
        }
    }

    private static void Backpressure(bool overflow)
    {
        var source = new ScriptedSource();
        var output = new DelayedOutput();
        var session = new CaptureSession(() => source, Clock, new NetworkAnalysis(Clock), PgnCatalog.Name,
            (_, _) => new CsvRecorder(output, "backpressure", Clock, PgnCatalog.Name, overflow ? 32 : 2048));
        int events = 0;
        session.Incident += e => { if (e.Code == "RecordingFailure") Interlocked.Increment(ref events); };
        try
        {
            Success(session.ConnectAsync(new("DELAYED")));
            Success(session.StartRecordingAsync("null"));
            Check(output.Blocked.Wait(3000), "Writer did not reach the simulated disk");
            source.Feed(Batch(0, 1000));
            Until(() => session.Latest.Sequence == 1000, "Disk stall blocked capture");
            output.Release.Set();
            if (overflow)
            {
                Until(() => session.Latest.Recording.State == RecordingState.Incomplete, "Unreported overflow");
                var status = session.Latest.Recording;
                Check(events == 1 && status.Rejected == 1 && status.Accepted == 32 && status.Written == 32,
                    "Queue saturation not accounted");
            }
            else
            {
                Success(session.StopRecordingAsync());
                Check(session.Latest.Recording.Written == 1000 && events == 0, "Lost data on a temporary stall");
            }
            source.Feed(Batch(1000, 1));
            Until(() => session.Latest.Sequence == 1001, "Capture stopped after recorder completion");
        }
        finally
        {
            output.Release.Set();
            Dispose(session);
            output.Blocked.Dispose();
            output.Release.Dispose();
        }
    }

    private static double Produce(ScriptedSource source)
    {
        // Use absolute deadlines, without synchronizing the feed to the consumer.
        var watch = Stopwatch.StartNew();
        for (int n = 0; n < Target; n += 10)
        {
            byte[] batch = Batch(n, 10);
            while (watch.ElapsedMilliseconds < n + 10) Thread.Sleep(1);
            source.Feed(batch);
        }
        return Target / watch.Elapsed.TotalSeconds;
    }

    private static int VerifyCsv(string file)
    {
        int n = 0;
        foreach (string row in File.ReadLines(file).Skip(1))
        {
            string payload = $"\"{n & 255:X2} {(n >> 8) & 255:X2} 00 00 AA 55 FF C0\"";
            Check(row.EndsWith(payload, StringComparison.Ordinal) &&
                row.Contains($"\"0x{Id(n):X8}\"", StringComparison.Ordinal), $"CSV sequence or bytes mismatch at {n}");
            ++n;
        }
        return n;
    }

    public static void Run()
    {
        string run = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "load-" + Guid.NewGuid().ToString("N"))).FullName;
        string path = Path.Combine(run, "ordered.csv");
        Console.WriteLine("C04 load evidence " + run);
        var bare = Benchmark(false);
        var logging = Benchmark(true);
        var cycles = RepeatedConnections();
        Backpressure(false);
        Backpressure(true);

        using var form = new Form
        {
            StartPosition = FormStartPosition.Manual, Location = new Point(-30000, -30000),
            Size = new Size(1240, 820), ShowInTaskbar = false
        };
        var views = new DiagnosticViews { PgnName = PgnCatalog.Name };
        form.Controls.Add(views);
        form.Show();
        views.Navigate("traffic");
        Application.DoEvents();

        var source = new ScriptedSource();
        CsvRecorder? writer = null;
        var session = new CaptureSession(() => source, Clock, new NetworkAnalysis(Clock), PgnCatalog.Name,
            (name, _) => writer = new(name, Clock, PgnCatalog.Name));
        long expected = 0;
        bool corrupt = false;
        session.FrameObserved += frame =>
        {
            if (frame.Sequence != expected + 1 || BinaryPrimitives.ReadInt32LittleEndian(frame.Data.AsSpan()) != expected)
                corrupt = true;
            ++expected;
        };
        var renders = new List<double>();
        var commands = new List<double>();
        double producerRate;
        long stalledCount = 0;
        try
        {
            Success(session.ConnectAsync(new("PACED")));
            Success(session.StartRecordingAsync(path));
            var producer = Task.Factory.StartNew(() => Produce(source), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
            var deadline = Stopwatch.StartNew();
            long previous = 0;
            while (!producer.IsCompleted || session.Latest.Sequence < Target)
            {
                Check(deadline.Elapsed.TotalSeconds < 75, $"Timed out after {session.Latest.Sequence} frames");
                if (stalledCount == 0 && deadline.ElapsedMilliseconds > 3000)
                {
                    long before = session.Latest.Sequence;
                    Thread.Sleep(2000); // Deliberately stall this UI thread, not either worker.
                    stalledCount = session.Latest.Sequence - before;
                    Check(stalledCount > 0, "No capture progress during UI stall");
                }
                var snapshot = session.Latest;
                if (snapshot.Sequence < previous) throw new InvalidOperationException("Stale UI snapshot");
                if (previous != snapshot.Sequence)
                {
                    var time = Stopwatch.StartNew();
                    views.Apply(snapshot.Analysis, snapshot.SessionId, snapshot.Generation, snapshot.Utc);
                    Application.DoEvents();
                    time.Stop();
                    if (snapshot.Analysis.RawFrames.Count == 500) renders.Add(time.Elapsed.TotalMilliseconds);
                    previous = snapshot.Sequence;
                }
                if (deadline.Elapsed.TotalSeconds >= commands.Count + 1)
                {
                    var time = Stopwatch.StartNew();
                    Success(session.SetModeAsync(CanMode.Silent));
                    commands.Add(time.Elapsed.TotalMilliseconds);
                }
                Thread.Sleep(25);
            }
            producerRate = producer.GetAwaiter().GetResult();
            Success(session.StopRecordingAsync());
            var end = session.Latest;
            views.Apply(end.Analysis, end.SessionId, end.Generation, end.Utc);
            Check(!corrupt && expected == Target && end.Sequence == Target && end.Analysis.TotalFrames == Target &&
                end.Recording.Accepted == Target && end.Recording.Written == Target && end.Recording.Rejected == 0 &&
                end.DecodeErrors == 0 && end.NoiseBytes == 0 && end.DriverErrors == 0 &&
                views.Data.RawFrames[0].Sequence == Target && views.Data.RawFrames.Count == 500, "Final counts disagree");
        }
        finally { Dispose(session); form.Close(); }
        int rows = VerifyCsv(path);
        renders.Sort();
        commands.Sort();
        static double P95(List<double> samples) => samples[(int)Math.Ceiling(.95 * samples.Count) - 1];
        using var process = Process.GetCurrentProcess();
        var summary = new
        {
            os = RuntimeInformation.OSDescription,
            runtime = RuntimeInformation.FrameworkDescription,
            architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            cpu = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER"),
            processors = Environment.ProcessorCount,
            peakBytes = process.PeakWorkingSet64,
            context = session.Latest.Context,
            inputCount = Target, outputRows = rows, producerRate, stalledCount,
            writerPeak = writer!.QueueHighWater,
            bare1000Ms = bare, logging1000Ms = logging,
            renderCount = renders.Count, renderP95Ms = P95(renders), renderMaxMs = renders[^1],
            commandCount = commands.Count, commandP95Ms = P95(commands), commandMaxMs = commands[^1],
            everyTenSessions = cycles.Select(c => new { handles = c.Item1, threads = c.Item2, workingSetBytes = c.Item3 })
        };
        string report = JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(run, "load.json"), report);
        Console.WriteLine(report);
        Check(rows == Target, "Unexpected CSV length");
        Check(producerRate >= 995 && producerRate <= 1005, "Underfed run. Repeat on an idle host.");
        Check(P95(renders) < 50, "UI refresh p95 exceeded the 50 ms target.");
    }
}
