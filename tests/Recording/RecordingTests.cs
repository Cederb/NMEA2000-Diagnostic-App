using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

public static class RecordingTests
{
    private sealed class Clock : IClock
    {
        public DateTime UtcNow => DateTime.UnixEpoch;
        public long Ticks { get; set; }
        public long Frequency => 1_000_000;
    }

    private sealed class FailingFlush : MemoryStream
    {
        private int _calls;
        public override void Flush()
        {
            if (++_calls > 1) throw new IOException("Synthetic flush failure");
            base.Flush();
        }
    }

    private sealed class BlockedHeader : MemoryStream
    {
        public readonly ManualResetEventSlim Waiting = new();
        public readonly ManualResetEventSlim Release = new();

        public override void Flush()
        {
            Waiting.Set();
            if (!Release.Wait(5000)) throw new TimeoutException("Test did not release writer");
            base.Flush();
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) { Waiting.Dispose(); Release.Dispose(); }
        }
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    public static async Task Run()
    {
        var clock = new Clock();
        var context = new AdapterContext("TEST");
        var id = Guid.NewGuid();
        var bytes = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        Frame Claim(long seq) => new(id, seq, clock.UtcNow, seq * 1234, context, 0x18EEFF20, true, false, 8, bytes);

        var output = new MemoryStream();
        var previous = CultureInfo.CurrentCulture;
        CsvRecorder recorder;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            recorder = new(output, "buffer", clock, _ => "Address, \"claim\"");
            Check(recorder.TryEnqueue(Claim(1)) && recorder.TryEnqueue(Claim(2)), "Failed to queue claim");
            for (int i = 3; i <= 522; i++)
            {
                var frame = new Frame(id, i, clock.UtcNow, i * 1234, context with { Mode = CanMode.Normal },
                    0x18F1122A, true, false, 4, [0, 0xFF, 0xAA, 0x55]);
                Check(recorder.TryEnqueue(frame), "Failed to queue PDU2 frame");
            }
            Check(recorder.TryEnqueue(new(id, 523, clock.UtcNow, 523 * 1234, context, 0x123, false, true, 0, [])),
                "Failed to queue remote");
            clock.Ticks = 1_000_000;
            recorder.RequestStop();
        }
        finally { CultureInfo.CurrentCulture = previous; }

        var saved = await recorder.Completion.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        Check(saved.State == RecordingState.Saved && saved.Written == 523 && saved.Accepted == 523 &&
            saved.Pending == 0 && saved.ElapsedSeconds == 1, "Recording count or clock");
        var rows = Encoding.UTF8.GetString(output.ToArray()).Split("\r\n");
        Check(rows.Length == 525 && rows[0] == CsvRecorder.HeaderLine && rows[^1] == "", "CSV header / CRLF / BOM");
        Check(rows[1] == "\"1970-01-01T00:00:00.0000000Z\",\"0.001234\",\"TEST\",\"2000000\",\"Silent\",\"0x18EEFF20\",\"extended\",\"0\",\"6\",\"60928\",\"Address, \"\"claim\"\"\",\"32\",\"255\",\"8\",\"01 02 03 04 05 06 07 08\"", "Quoted PDU1 record: " + rows[1]);
        Check(rows[3].Contains("\"Normal\",\"0x18F1122A\",\"extended\",\"0\",\"6\",\"61714\"") &&
            rows[3].EndsWith("\"42\",\"global\",\"4\",\"00 FF AA 55\""), "PDU2 formatting");
        Check(rows[^2].EndsWith("\"standard\",\"1\",\"\",\"\",\"\",\"\",\"\",\"0\",\"\""), "Standard / remote formatting");
        Check(!recorder.TryEnqueue(Claim(524)), "Admitted frame after stop");
        await recorder.DisposeAsync().ConfigureAwait(false);

        var failure = new CsvRecorder(new FailingFlush(), "bad", clock);
        Check(failure.TryEnqueue(Claim(1)), "Admission failed before flush");
        failure.RequestStop();
        var failed = await failure.Completion.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        Check(failed.State == RecordingState.Failed && failed.Error!.Contains("Synthetic flush"), "Missed flush failure");

        var stream = new BlockedHeader();
        var full = new CsvRecorder(stream, "blocked", clock, capacity: 2);
        try
        {
            Check(stream.Waiting.Wait(3000), "No worker");
            Check(full.TryEnqueue(Claim(1)) && full.TryEnqueue(Claim(2)) && !full.TryEnqueue(Claim(3)) &&
                full.Status.Pending == 2 && full.Status.Rejected == 1 && full.Status.Error != null,
                "Bounded worker overflow");
        }
        finally { stream.Release.Set(); }
        var partial = await full.Completion.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        Check(partial.State == RecordingState.Incomplete && partial.Written == 2 && partial.Pending == 0,
            "Incomplete file was reported complete or not drained");

        string folder = Path.Combine(AppContext.BaseDirectory, "recordings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "log.csv");
        var disk = new CsvRecorder(file, clock);
        Check(disk.TryEnqueue(Claim(5)), "File unavailable");
        Check(SpinWait.SpinUntil(() => new FileInfo(file).Length > CsvRecorder.HeaderLine.Length + 2, 5000),
            "No periodic flush");
        using (var read = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            Check(read.Length > 0, "Active log cannot be read");
        await disk.DisposeAsync().ConfigureAwait(false);
        foreach (var existing in new[] { file, Path.Combine(folder, "missing", "no.csv") })
        {
            try
            {
                var unexpected = new CsvRecorder(existing, clock);
                await unexpected.DisposeAsync().ConfigureAwait(false);
                throw new InvalidOperationException("Unexpected file creation or overwrite");
            }
            catch (IOException) { }
        }
        Check(File.ReadLines(file).Count() == 2, "Unconfirmed overwrite");
        var empty = new CsvRecorder(file, clock, overwrite: true);
        await empty.DisposeAsync().ConfigureAwait(false);
        Check(File.ReadLines(file).Single() == CsvRecorder.HeaderLine, "Header-only file");
    }
}
