using System;
using System.IO;

namespace Nmea.Diagnostics;

/// <summary>Automatic reopening requires a live identity check before any serial
/// configuration and again with the candidate handle held.</summary>
public interface IVerifiedReconnect
{
    void OpenVerified(AdapterContext context, string expectedIdentity);
}

public sealed class AdapterIdentityException() :
    IOException("Adapter identity changed or ambiguous. Select the device manually.");

/// <summary>Single-owner retry schedule. No scheduling thread or callback can outlive a session.
/// Delays default to 250, 500, 1000, 2000, 4000 ms. Unknown identity requires manual selection.</summary>
public sealed class ReconnectPolicy
{
    private readonly int _limit;
    private readonly long _delayTicks;
    private readonly long _stableTicks;
    private long _nextTicks;
    private long? _connectedAt;
    private string? _identity;
    internal string ExpectedIdentity => _identity ?? throw new InvalidOperationException("No retry scheduled.");
    public bool Pending => _identity != null;
    public int Attempts { get; private set; }

    public ReconnectPolicy(long frequency, int maxAttempts = 5, int initialDelayMs = 250)
    {
        if (frequency <= 0) throw new ArgumentOutOfRangeException(nameof(frequency));
        if (maxAttempts is < 1 or > 10) throw new ArgumentOutOfRangeException(nameof(maxAttempts));
        if (initialDelayMs is < 1 or > 10000) throw new ArgumentOutOfRangeException(nameof(initialDelayMs));
        _limit = maxAttempts;
        _delayTicks = Math.Max(1L, checked(frequency * initialDelayMs) / 1000);
        _stableTicks = checked(5 * frequency);
    }

    public bool Start(string? identity, long now)
    {
        Cancel();
        if (string.IsNullOrWhiteSpace(identity)) return false;
        _identity = identity;
        _nextTicks = now + _delayTicks;
        return true;
    }

    public bool TryBegin(long now)
    {
        if (!Pending || _connectedAt.HasValue || now < _nextTicks || Attempts >= _limit) return false;
        ++Attempts;
        return true;
    }

    // A successful configuration and queue query cannot prove that ReadFile works.
    // Keep the current retry budget until a valid frame or five healthy idle seconds.
    internal void Reopened(long now) => _connectedAt = now;
    internal void HealthyIdle(long now)
    {
        if (_connectedAt is long start && now - start >= _stableTicks) Cancel();
    }

    public bool Retry(long now)
    {
        if (!Pending || Attempts >= _limit)
        {
            Cancel();
            return false;
        }
        _connectedAt = null;
        _nextTicks = now + (_delayTicks << Attempts);
        return true;
    }

    public bool Matches(string? identity) => Pending &&
        string.Equals(identity, _identity, StringComparison.OrdinalIgnoreCase);

    public void Cancel()
    {
        _identity = null;
        _connectedAt = null;
        Attempts = 0;
    }
}
