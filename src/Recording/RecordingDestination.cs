using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

/// <summary>Opening a remote path can block for an arbitrary time. Prepare it independently,
/// without truncating an existing log. The capture owner alone commits a recording boundary.</summary>
internal sealed class RecordingDestination
{
    private readonly FileStream? _file;
    private readonly bool _replace;
    private readonly IRecorder? _custom;

    private RecordingDestination(string path, bool replace, Func<string, bool, IRecorder>? custom)
    {
        if (custom != null)
        {
            _custom = custom(path, replace);
            return;
        }

        _replace = replace;
        _file = new FileStream(Path.GetFullPath(path), replace ? FileMode.OpenOrCreate : FileMode.CreateNew,
            FileAccess.Write, FileShare.Read, 65536, FileOptions.SequentialScan);
    }

    internal static Task<RecordingDestination> PrepareAsync(string path, bool replace,
        Func<string, bool, IRecorder>? custom, CancellationToken cancellation) =>
        Task.Factory.StartNew(() => new RecordingDestination(path, replace, custom), cancellation,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);

    // Called exactly once on the capture thread after the session and cancellation checks.
    internal IRecorder Commit(IClock clock, Func<int, string>? describe, CanSettings? can = null)
    {
        if (_custom is CsvRecorder csv) csv.BeginInterval();
        return _custom ?? new CsvRecorder(_file!, clock, describe, _replace, can);
    }

    // Cancellation cannot interrupt a native file open. Its owner closes the eventual
    // result separately and never attaches it to the next adapter session.
    internal static Task AbandonAsync(Task<RecordingDestination> pending) => Task.Run(async () =>
    {
        try
        {
            var destination = await pending.ConfigureAwait(false);
            if (destination._custom != null) await destination._custom.DisposeAsync().ConfigureAwait(false);
            if (destination._file != null) await destination._file.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception) { /* Canceled destinations were never admitted as recordings. */ }
    });
}
