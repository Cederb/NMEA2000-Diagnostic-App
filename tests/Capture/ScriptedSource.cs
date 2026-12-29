using System;
using System.Collections.Generic;
using System.IO;

namespace Nmea.Diagnostics;

/// <summary>Thread-safe synthetic port. Feed can be called by an independently paced producer.</summary>
public sealed class ScriptedSource : IFrameSource, IConfigurableSource, IVerifiedReconnect
{
    private readonly object _gate = new();
    private readonly Queue<byte> _bytes = new();
    private readonly List<CanMode> _modes = new();
    private int? _queryError;
    private string? _readError;
    private SerialErrors _errors;
    private bool _isOpen;
    private int _opens, _closes;
    public string? DeviceIdentity { get; set; } = "Synthetic device";
    public string? FailConfiguration { get; set; }
    public string? FailOpen { get; set; }
    public bool IsOpen { get { lock (_gate) return _isOpen; } }
    public int Opens { get { lock (_gate) return _opens; } }
    public int Closes { get { lock (_gate) return _closes; } }
    public IReadOnlyList<CanMode> Configurations { get { lock (_gate) return _modes.ToArray(); } }

    public void Open(AdapterContext context)
    {
        lock (_gate)
        {
            if (_isOpen) throw new InvalidOperationException("Already open.");
            if (FailOpen != null) throw new IOException(FailOpen);
            ++_opens;
            _isOpen = true;
        }
    }

    public void OpenVerified(AdapterContext context, string expectedIdentity)
    {
        if (DeviceIdentity != expectedIdentity) throw new AdapterIdentityException();
        Open(context);
    }

    public void Configure(CanMode mode)
    {
        lock (_gate)
        {
            if (!_isOpen) throw new InvalidOperationException("Closed.");
            _modes.Add(mode);
            if (FailConfiguration != null) throw new IOException(FailConfiguration);
        }
    }

    public void Feed(params byte[] bytes)
    {
        lock (_gate) foreach (byte value in bytes) _bytes.Enqueue(value);
    }

    public void FailQuery(int nativeError) { lock (_gate) _queryError = nativeError; }
    public void FailRead(string reason) { lock (_gate) _readError = reason; }
    public void Signal(SerialErrors errors) { lock (_gate) _errors |= errors; }

    public ReceiveStatus Query()
    {
        lock (_gate)
        {
            if (!_isOpen) throw new InvalidOperationException("Closed.");
            int count = _readError != null ? 1 : _bytes.Count;
            ReceiveStatus result = new(count, _errors, _queryError);
            _errors = SerialErrors.None;
            _queryError = null;
            return result;
        }
    }

    public int Read(byte[] buffer, int count)
    {
        lock (_gate)
        {
            if (!_isOpen) throw new InvalidOperationException("Closed.");
            if (_readError is string reason)
            {
                _readError = null;
                throw new IOException(reason);
            }
            int available = Math.Min(count, _bytes.Count);
            for (int i = 0; i < available; ++i) buffer[i] = _bytes.Dequeue();
            return available;
        }
    }

    public void Close()
    {
        lock (_gate)
        {
            if (!_isOpen) return;
            _isOpen = false;
            _bytes.Clear();
            ++_closes;
        }
    }

    public void Dispose() => Close();
}
