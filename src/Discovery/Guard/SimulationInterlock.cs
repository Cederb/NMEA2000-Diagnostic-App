using System;

namespace Nmea.Diagnostics.Discovery;

/// <summary>Fictional inputs only. No driver, device identifier, port or wire representation.</summary>
internal readonly record struct SimulationInputs(int Session, bool Live, bool Connected,
    bool Normal, bool Verified, bool Supported, int? FictionalIdentity, bool Conflict)
{
    internal bool Eligible => Session > 0 && Live && Connected && Normal && Verified &&
        Supported && FictionalIdentity > 0 && !Conflict;
}

internal sealed class SimulationInterlock
{
    internal SimulationInputs Inputs { get; private set; }
    private long? armedAt, lastRequest;
    internal bool Claimed { get; private set; }

    internal void Update(SimulationInputs next)
    {
        if (next != Inputs) Disarm();
        Inputs = next;
    }

    internal bool Arm(long now)
    {
        if (!Inputs.Eligible || Armed(now)) return false;
        armedAt = now;
        return true;
    }

    internal bool Armed(long now) => Inputs.Eligible && armedAt.HasValue && now >= armedAt &&
        now - armedAt.Value < 10000;

    internal void ConfirmClaim(long now)
    {
        if (Armed(now)) Claimed = true;
    }

    internal void Disarm()
    {
        armedAt = null;
        Claimed = false;
    }

    internal bool Admit(int peer, int pgn, long now)
    {
        if (!Armed(now) || !Claimed || peer is < 0 or > 251 ||
            pgn is not (126996 or 126998 or 126464) ||
            lastRequest.HasValue && now - lastRequest.Value < 500)
            return false;
        lastRequest = now;
        return true;
    }
}
