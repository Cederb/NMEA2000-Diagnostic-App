using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

/// <summary>One worker owns the source, parser, analysis and recording boundaries.
/// UI consumers only read Latest or enqueue commands. Event subscribers run on the
/// worker and must hand off slow work. A subscriber failure never cancels capture.</summary>
public sealed class CaptureSession : IAsyncDisposable
{
    private enum Request { Connect, Disconnect, Mode, Clear, StartRecording, StopRecording }
    private sealed record Command(Request Kind, AdapterContext? Context, CanMode Mode, string Path, bool Overwrite,
        CancellationToken Cancellation)
    {
        public readonly TaskCompletionSource<CommandResult> Reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly Func<IFrameSource> _createSource;
    private readonly Func<string, bool, IRecorder>? _createRecorder;
    private readonly Func<int, string>? _describePgn;
    private sealed record Opening(Command Command, Guid SessionId, Task<RecordingDestination> Preparation);
    private Opening? _opening;
    private Task _abandoned = Task.CompletedTask;
    private readonly IClock _clock;
    private readonly IAnalysisSession _analysis;
    private readonly ReconnectPolicy _retry;
    private readonly WaveshareParser _parser = new();
    private readonly byte[] _input = new byte[1024];
    private readonly Queue<Command> _commands = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Task _worker;
    private readonly Action<ParsedPacket> _packetHandler;
    private readonly Action<ParserIssue> _issueHandler;
    private readonly Stopwatch _stopping = new();
    private readonly Stopwatch _refresh = Stopwatch.StartNew();
    private volatile SessionSnapshot _latest;
    private volatile bool _closing, _autoReconnect, _cancelOpen;
    private IFrameSource? _source;
    private IRecorder? _recorder;
    private Command? _pendingStop;
    private RecordingStatus _recording = RecordingStatus.Idle;
    private CaptureState _state = CaptureState.Disconnected;
    private AdapterContext _context = new("");
    private Guid _session;
    private long _generation, _sequence, _errors, _noise, _driverErrors;
    private int _queued;
    private double _batchMilliseconds;
    private string? _identity, _fault;
    private DateTime? _configured;
    private bool _modeFailed, _recordingReported, _analysisFailed, _slowAnalysis;

    public event Action<Frame>? FrameObserved;
    public event Action<Observation>? Incident;
    public SessionSnapshot Latest => _latest;

    public bool AutoReconnect
    {
        get => _autoReconnect;
        set
        {
            lock (_commands)
            {
                if (_closing) return;
                _autoReconnect = value;
                _wake.Set();
            }
        }
    }

    public CaptureSession(Func<IFrameSource> sourceFactory, IClock clock, IAnalysisSession analysis,
        Func<int, string>? describePgn = null, Func<string, bool, IRecorder>? recorderFactory = null)
    {
        _createSource = sourceFactory ?? throw new ArgumentNullException(nameof(sourceFactory));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _analysis = analysis ?? throw new ArgumentNullException(nameof(analysis));
        _createRecorder = recorderFactory;
        _describePgn = describePgn;
        _retry = new(clock.Frequency);
        _packetHandler = OnPacket;
        _issueHandler = OnIssue;
        _latest = new(Guid.Empty, 0, 0, clock.UtcNow, clock.Ticks, _context, _state,
            AnalysisSnapshot.Empty, _recording, null, 0, 0, 0, 0, false);
        _worker = Task.Factory.StartNew(Run, CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public Task<CommandResult> ConnectAsync(AdapterContext context) => Post(Request.Connect, context);
    public Task<CommandResult> DisconnectAsync() => Post(Request.Disconnect);
    public Task<CommandResult> ClearAsync() => Post(Request.Clear);
    public Task<CommandResult> SetModeAsync(CanMode mode) => Post(Request.Mode, mode: mode);
    public Task<CommandResult> StartRecordingAsync(string path, bool overwrite = false, CancellationToken cancellationToken = default) =>
        Post(Request.StartRecording, path: path, overwrite: overwrite, cancellation: cancellationToken);
    public Task<CommandResult> StopRecordingAsync() => Post(Request.StopRecording);

    private Task<CommandResult> Post(Request kind, AdapterContext? context = null, CanMode mode = CanMode.Silent,
        string path = "", bool overwrite = false, CancellationToken cancellation = default)
    {
        lock (_commands)
        {
            if (_closing || _commands.Count >= 128)
                return Task.FromResult(new CommandResult(false, _closing ? "Session is closing." : "Command queue full."));
            if (kind == Request.Disconnect) _cancelOpen = true;
            var command = new Command(kind, context, mode, path, overwrite, cancellation);
            _commands.Enqueue(command);
            _wake.Set();
            return command.Reply.Task;
        }
    }

    private void Run()
    {
        try
        {
            while (!_closing)
            {
                Command? command;
                lock (_commands) _commands.TryDequeue(out command);
                if (command != null) Process(command);
                RefreshOpening();
                RefreshRecording();
                Recover();
                bool busy = !_closing && _source != null && PumpOnce();
                if (_refresh.ElapsedMilliseconds >= 100) Publish();
                if (!busy && command == null)
                    _wake.WaitOne(_source == null ? 20 : 2);
            }
        }
        catch (Exception ex)
        {
            _fault = "Session worker stopped: " + ex.Message;
        }
        finally
        {
            lock (_commands)
            {
                _closing = true;
                while (_commands.TryDequeue(out var pending)) pending.Reply.TrySetResult(new(false, "Session closed."));
            }
            _retry.Cancel();
            Retire(CaptureState.Closing);
            Publish();
            while (_recorder != null)
            {
                RefreshRecording();
                if (_recorder == null) break;
                if (_stopping.ElapsedMilliseconds >= 3000)
                {
                    const string stalled = "Recording destination stalled on close. Treat the log as incomplete.";
                    _fault ??= stalled;
                    _recording = _recording with { State = RecordingState.Incomplete, Error = stalled };
                    _pendingStop?.Reply.TrySetResult(new(false, stalled));
                    _pendingStop = null;
                    // The writer still owns its stream. Never dispose it under a blocked write.
                    _ = DisposeWriterAsync(_recorder);
                    _recorder = null;
                    break;
                }
                Thread.Sleep(10);
            }
            _state = CaptureState.Closed;
            Publish();
            _wake.Dispose();
        }
    }

    private void Process(Command command)
    {
        CommandResult result;
        try
        {
            switch (command.Kind)
            {
                case Request.Connect:
                    if (_source != null) throw new InvalidOperationException("Already connected.");
                    _retry.Cancel();
                    result = Open(command.Context ?? throw new ArgumentNullException("context"), false);
                    break;
                case Request.Disconnect:
                    _retry.Cancel();
                    _cancelOpen = false;
                    Retire(CaptureState.Disconnected);
                    Emit(Severity.Info, "Disconnected", "Disconnected.");
                    result = new(true, "Disconnected.");
                    break;
                case Request.Mode:
                    result = ChangeMode(command.Mode);
                    break;
                case Request.Clear:
                    ResetDisplay(ResetReason.Clear);
                    Emit(Severity.Info, "CaptureCleared", "Capture cleared. Previous partial messages retired.");
                    result = new(true, "Capture cleared.");
                    break;
                case Request.StartRecording:
                    if (_source == null) throw new InvalidOperationException("Connect before recording.");
                    if (_recorder != null || _opening != null) throw new InvalidOperationException("Recorder opening, active or stopping.");
                    if (!_abandoned.IsCompleted) throw new InvalidOperationException("The previous destination is still closing.");
                    _opening = new(command, _session, RecordingDestination.PrepareAsync(
                        command.Path, command.Overwrite, _createRecorder, command.Cancellation));
                    return;
                case Request.StopRecording:
                    if (_opening != null)
                    {
                        CancelOpening();
                        result = new(true, "Pending recording canceled.");
                        break;
                    }
                    if (_recorder == null || _pendingStop != null)
                        throw new InvalidOperationException("No active recording or already stopping.");
                    StopIntake();
                    _pendingStop = command;
                    Publish();
                    return; // Finish the command when the writer has drained, without blocking capture.
                default:
                    throw new InvalidOperationException("Unknown command.");
            }
        }
        catch (Exception ex)
        {
            result = new(false, ex.Message);
            Emit(Severity.Error, "CommandFailed", ex.Message);
        }
        Publish();
        command.Reply.TrySetResult(result);
    }

    private CommandResult Open(AdapterContext context, bool retry)
    {
        _state = retry ? CaptureState.Reconnecting : CaptureState.Connecting;
        Publish();
        IFrameSource? candidate = null;
        try
        {
            if (!Enum.IsDefined(context.Mode)) throw new ArgumentException("Unsupported CAN mode.");
            candidate = _createSource();
            CheckCancellation(retry);
            if (retry)
            {
                if (candidate is not IVerifiedReconnect verified) throw new AdapterIdentityException();
                verified.OpenVerified(context, _retry.ExpectedIdentity);
                if (!_retry.Matches(candidate.DeviceIdentity)) throw new AdapterIdentityException();
            }
            else candidate.Open(context);
            CheckCancellation(retry);
            if (candidate is not IConfigurableSource configurable)
                throw new IOException("Source does not support adapter configuration.");
            configurable.Configure(context.Mode);
            // A successful open/write with an immediately failing receive queue must
            // consume a retry, otherwise each failure would reset the backoff forever.
            ReceiveStatus? firstStatus = retry ? QueryStatus(candidate) : null;
            CheckCancellation(retry);
            _identity = candidate.DeviceIdentity;
            _configured = _clock.UtcNow;
            _modeFailed = false;
            _context = context;
            _session = Guid.NewGuid();
            _sequence = 0;
            _fault = null;
            _parser.Reset();
            if (retry) _retry.Reopened(_clock.Ticks);
            else _retry.Cancel();
            _source = candidate;
            candidate = null;
            _state = CaptureState.Connected;
            ResetDisplay(ResetReason.Connect);
            if (firstStatus is ReceiveStatus status && status.Errors != SerialErrors.None)
                DriverGap(status.Errors);
            string message = context.Mode==CanMode.Gateway ? $"Receiving from {context.Port}. Gateway controls CAN mode and bitrate." :
                $"{(retry ? "Reconnected" : "Connected")} to {context.Port}. {context.Mode} requested, unverified.";
            Emit(Severity.Info, "Connected", message);
            return new(true, message);
        }
        catch (Exception ex)
        {
            _fault = $"Connect to {context.Port} failed: {ex.Message}";
            if (ex is AdapterIdentityException) _retry.Cancel();
            _state = retry && _autoReconnect && _retry.Retry(_clock.Ticks)
                ? CaptureState.Reconnecting : CaptureState.Faulted;
            Emit(Severity.Error, "ConnectFailed", _fault, native: (ex as Win32Exception)?.NativeErrorCode);
            return new(false, _fault);
        }
        finally { Release(candidate); }
    }

    private void CheckCancellation(bool retry)
    {
        if (_closing || _cancelOpen || (retry && !_autoReconnect)) throw new OperationCanceledException("Opening canceled.");
    }

    private CommandResult ChangeMode(CanMode mode)
    {
        if (_context.Mode==CanMode.Gateway || mode==CanMode.Gateway)return new(false,"CAN mode is controlled on the gateway.");
        if (_source is not IConfigurableSource port) return new(false, "Connect before changing mode.");
        try
        {
            if (!Enum.IsDefined(mode)) throw new ArgumentException("Unsupported CAN mode.");
            port.Configure(mode);
            _context = _context with { Mode = mode };
            if (_source is IControllerSource)
                Emit(Severity.Warning, "ControllerReset", "Controller reset during mode change. Input may be incomplete.", gap: true);
            _configured = _clock.UtcNow;
            if (_modeFailed) _fault = null;
            _modeFailed = false;
            Emit(Severity.Info, "ModeRequested", $"{mode} requested, unverified.");
            return new(true, $"{mode} requested, unverified.");
        }
        catch (Exception ex)
        {
            _modeFailed = true;
            _fault = $"Mode change failed: {ex.Message}";
            if (_source is IControllerSource) Retire(CaptureState.Faulted);
            Emit(Severity.Error, "ModeFailed", _fault, native: (ex as Win32Exception)?.NativeErrorCode);
            return new(false, _fault);
        }
    }

    private static ReceiveStatus QueryStatus(IFrameSource source)
    {
        ReceiveStatus status = source.Query();
        if (status.NativeError is int code)
            throw new Win32Exception(code, $"Receive queue query failed ({code}): {new Win32Exception(code).Message}");
        if (status.QueuedBytes < 0) throw new IOException("Negative receive queue length.");
        return status;
    }

    private bool PumpOnce()
    {
        long started = Stopwatch.GetTimestamp();
        try
        {
            if (_source is IDirectCanSource direct)
            {
                bool active = direct.Poll(_packetHandler, _issueHandler);
                _batchMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                return active;
            }
            ReceiveStatus result = QueryStatus(_source!);
            if (result.Errors != SerialErrors.None) DriverGap(result.Errors);
            _queued = result.QueuedBytes;
            if (_queued == 0)
            {
                if (result.Errors == SerialErrors.None) _retry.HealthyIdle(_clock.Ticks);
                return false;
            }
            int requested = Math.Min(_queued, _input.Length);
            int read = _source!.Read(_input, requested);
            if ((uint)read > requested) throw new IOException("Invalid receive byte count.");
            _queued -= read;
            if (_source is IPacketSource packets)
                packets.Decode(_input.AsSpan(0, read), _packetHandler, _issueHandler);
            else _parser.Feed(_input.AsSpan(0, read), _packetHandler, _issueHandler);
            _batchMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (_batchMilliseconds >= 200 && !_slowAnalysis)
            {
                _slowAnalysis = true;
                Emit(Severity.Warning, "SlowBatch", $"Processing a receive batch took {_batchMilliseconds:F0} ms.");
            }
            // A packet source fetches its next transfer on Query. Drain busy buses without a wait per frame.
            return read > 0 && (_queued > 0 || _source is IPacketSource);
        }
        catch (Exception ex)
        {
            _fault = $"Adapter input failed: {ex.Message}";
            bool retry = _autoReconnect && !_cancelOpen && !_closing &&
                (_retry.Pending ? _retry.Retry(_clock.Ticks) : _retry.Start(_identity, _clock.Ticks));
            if (_autoReconnect && !retry && !_cancelOpen && !_closing)
                _fault += string.IsNullOrWhiteSpace(_identity) ? " Unknown adapter identity. Reconnect manually."
                    : " Reconnect attempts exhausted.";
            Retire(retry ? CaptureState.Reconnecting : CaptureState.Faulted);
            Emit(Severity.Error, "SourceFault", _fault, gap: true, native: (ex as Win32Exception)?.NativeErrorCode);
            Publish();
            return false;
        }
    }

    private void OnPacket(ParsedPacket packet)
    {
        if (_retry.Pending) _retry.Cancel();
        var frame = new Frame(_session, ++_sequence, _clock.UtcNow, _clock.Ticks, _context,
            packet.CanId, packet.Extended, packet.Remote, packet.Dlc, packet.Data, packet.Flags);
        if (_recorder != null && !_stopping.IsRunning)
        {
            try
            {
                if (!_recorder.TryEnqueue(frame)) StopIntake();
            }
            catch (Exception ex)
            {
                ReportRecorderError(ex.Message);
                StopIntake();
            }
        }
        try { FrameObserved?.Invoke(frame); }
        catch (Exception ex) { Emit(Severity.Error, "SubscriberFailure", ex.Message); }
        try { _analysis.Accept(frame); }
        catch (Exception ex) { AnalysisFailure(ex); }
    }

    private void OnIssue(ParserIssue issue)
    {
        if (issue.Code == "Noise") _noise += issue.SkippedBytes;
        else ++_errors;
        Emit(Severity.Warning, "Parser." + issue.Code, issue.Reason, issue.SkippedBytes, true);
    }

    private void DriverGap(SerialErrors mask)
    {
        _parser.Reset();
        (_source as IPacketSource)?.ResetDecoder();
        foreach (var flag in Enum.GetValues<SerialErrors>())
        {
            if (flag == 0 || !mask.HasFlag(flag)) continue;
            ++_driverErrors;
            Emit(Severity.Warning, "Serial." + flag, $"Serial driver reported {flag}. Input may be incomplete.", gap: true);
        }
    }

    private void Recover()
    {
        if (_state != CaptureState.Reconnecting) return;
        if (!_autoReconnect || _cancelOpen)
        {
            _retry.Cancel();
            _state = CaptureState.Faulted;
            Publish();
        }
        else if (_retry.TryBegin(_clock.Ticks))
        {
            Open(_context with { Mode = CanMode.Silent }, true);
            Publish();
        }
    }

    private void ResetDisplay(ResetReason reason)
    {
        ++_generation;
        _errors = _noise = _driverErrors = 0;
        _slowAnalysis = _analysisFailed = false;
        _batchMilliseconds = 0;
        try { _analysis.Reset(reason); }
        catch (Exception ex) { AnalysisFailure(ex); }
    }

    private void Retire(CaptureState state)
    {
        _state = state;
        CancelOpening();
        StopIntake();
        var source = _source;
        _source = null;
        _queued = 0;
        _parser.Reset();
        Release(source);
        if (source != null)
        {
            try { _analysis.Reset(ResetReason.Disconnect); }
            catch (Exception ex) { AnalysisFailure(ex); }
        }
    }

    private void Release(IFrameSource? source)
    {
        if (source == null) return;
        try { source.Close(); }
        catch (Exception ex) { Emit(Severity.Warning, "CloseFailed", ex.Message); }
        try { source.Dispose(); }
        catch (Exception ex) { Emit(Severity.Warning, "DisposeFailed", ex.Message); }
    }

    private void CancelOpening()
    {
        if (_opening == null) return;
        var opening = _opening;
        _opening = null;
        _abandoned = RecordingDestination.AbandonAsync(opening.Preparation);
        opening.Command.Reply.TrySetResult(new(false, "Recording canceled before capture started."));
    }

    private void RefreshOpening()
    {
        if (_opening is not { } opening) return;
        if (_closing || _cancelOpen || _source == null || _session != opening.SessionId ||
            opening.Command.Cancellation.IsCancellationRequested)
        {
            CancelOpening();
            return;
        }
        if (!opening.Preparation.IsCompleted) return;
        _opening = null;
        CommandResult result;
        try
        {
            var prepared = opening.Preparation.GetAwaiter().GetResult();
                _recorder = prepared.Commit(_clock, _describePgn, _context.Can);
            _recordingReported = false;
            _stopping.Reset();
            _recording = _recorder.Status;
            Emit(Severity.Info, "RecordingStarted", "Recording started.");
            result = new(true, "Recording started.");
        }
        catch (Exception ex)
        {
            result = new(false, "Cannot start recording. " + ex.Message);
            Emit(Severity.Error, "RecordingOpenFailed", result.Message);
        }
        Publish();
        opening.Command.Reply.TrySetResult(result);
    }

    private void StopIntake()
    {
        if (_recorder == null || _stopping.IsRunning) return;
        _stopping.Restart();
        try
        {
            _recorder.RequestStop();
            _recording = _recorder.Status;
        }
        catch (Exception ex) { ReportRecorderError(ex.Message); }
    }

    private void RefreshRecording()
    {
        if (_recorder == null) return;
        var writer = _recorder;
        try
        {
            if (!writer.Completion.IsCompleted)
            {
                if (_stopping.ElapsedMilliseconds >= 3000)
                {
                    const string warning = "Recorder is still draining. Treat the log as incomplete until confirmed.";
                    ReportRecorderError(warning);
                    _pendingStop?.Reply.TrySetResult(new(false, warning));
                    _pendingStop = null;
                }
                return;
            }
            _recording = writer.Completion.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _recording = _recording with { State = RecordingState.Failed, Error = ex.Message };
        }
        _recorder = null;
        _stopping.Reset();
        _ = DisposeWriterAsync(writer);
        bool success = _recording.State == RecordingState.Saved;
        string message = success ? $"Saved {_recording.Written} frames." : _recording.Error ?? "Incomplete recording.";
        if (!success) ReportRecorderError(message);
        else Emit(Severity.Info, "RecordingSaved", message);
        Publish();
        _pendingStop?.Reply.TrySetResult(new(success, message));
        _pendingStop = null;
    }

    private static async Task DisposeWriterAsync(IRecorder recorder)
    {
        try { await recorder.DisposeAsync().ConfigureAwait(false); }
        catch { /* Completion is the authoritative flush and disposal outcome. */ }
    }

    private void ReportRecorderError(string message)
    {
        if (_recordingReported) return;
        _recordingReported = true;
        Emit(Severity.Error, "RecordingFailure", message);
    }

    private void AnalysisFailure(Exception ex)
    {
        if (_analysisFailed) return;
        _analysisFailed = true;
        string message = "Analysis failed. Raw capture continues. " + ex.Message;
        _fault ??= message;
        Emit(Severity.Error, "AnalysisFailure", message, gap: true);
    }

    private void Emit(Severity severity, string code, string reason, long? count = null, bool gap = false, int? native = null)
    {
        var observation = new Observation(_session, _clock.UtcNow, _clock.Ticks, severity, code, reason,
            _sequence == 0 ? null : _sequence, count, gap, native);
        try { _analysis.Observe(observation); }
        catch (Exception ex) { AnalysisFailure(ex); }
        try { Incident?.Invoke(observation); }
        catch (Exception ex) { _fault ??= "Observation subscriber failed. " + ex.Message; }
    }

    private void Publish()
    {
        _refresh.Restart();
        if (_recorder != null)
        {
            _recording = _recorder.Status;
            if (_recording.Error != null) ReportRecorderError(_recording.Error);
            else if (_stopping.ElapsedMilliseconds >= 3000)
                _recording = _recording with { Error = "Slow destination. Awaiting final flush." };
        }
        AnalysisSnapshot analysis;
        try
        {
            if (_source != null) _analysis.Tick(_clock.Ticks);
            analysis = _analysis.Snapshot();
        }
        catch (Exception ex)
        {
            AnalysisFailure(ex);
            analysis = _latest.Generation == _generation ? _latest.Analysis : AnalysisSnapshot.Empty;
        }
        int backlog;
        lock (_commands) backlog = _commands.Count;
        _latest = new(_session, _generation, _sequence, _clock.UtcNow, _clock.Ticks, _context, _state,
            analysis, _recording, _fault, _errors, _noise, _driverErrors, (_source as IPacketSource)?.BufferedBytes ?? _parser.BufferedBytes, _modeFailed)
        {
            DeviceIdentity = _identity,
            AdapterDetails = _source?.AdapterDetails,
            LastConfigurationUtc = _configured,
            QueuedBytes = _queued,
            CommandBacklog = backlog,
            LastBatchMilliseconds = _batchMilliseconds
        };
    }

    public ValueTask DisposeAsync()
    {
        lock (_commands)
        {
            if (!_closing)
            {
                _closing = true;
                _wake.Set();
            }
        }
        return new ValueTask(_worker);
    }
}
