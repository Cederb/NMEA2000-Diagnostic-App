using System;
using System.Collections.Generic;

namespace Nmea.Diagnostics.Discovery;

internal enum DiscoveryStage
{
    Disarmed, Claiming, Contested, Ready, Waiting, Acknowledged, Rejected, TimedOut, Cancelled
}

internal readonly record struct SimulatedQuery(int Peer, int Pgn, long AtMs, int Attempt);

// Deliberately sealed and concrete. There is no hook for a bus adapter here.
internal sealed class CountingBus
{
    internal int Count { get; private set; }
    internal SimulatedQuery Last { get; private set; }
    internal void Observe(SimulatedQuery request)
    {
        Last = request;
        Count++;
    }
}

internal sealed class DiscoverySimulation(CountingBus bus)
{
    private readonly SimulationInterlock interlock = new();
    private long now;
    private SimulatedQuery pending;
    internal DiscoveryStage Stage { get; private set; } = DiscoveryStage.Disarmed;

    internal void Update(SimulationInputs next)
    {
        var before = interlock.Inputs;
        interlock.Update(next);
        if (before == next) return;
        if (next.Conflict) Stage = DiscoveryStage.Contested;
        else if (Stage != DiscoveryStage.Disarmed) Stage = DiscoveryStage.Cancelled;
    }

    internal void Cancel()
    {
        interlock.Disarm();
        Stage = DiscoveryStage.Cancelled;
    }

    internal bool UserArm()
    {
        if (!interlock.Arm(now)) return false;
        Stage = DiscoveryStage.Claiming;
        return true;
    }

    internal void SimulatedClaimConfirmed()
    {
        if (Stage != DiscoveryStage.Claiming) return;
        interlock.ConfirmClaim(now);
        if (interlock.Claimed) Stage = DiscoveryStage.Ready;
    }

    internal bool Query(int peer, int pgn)
    {
        if (Stage is not (DiscoveryStage.Ready or DiscoveryStage.Acknowledged or DiscoveryStage.Rejected)
            || !interlock.Admit(peer, pgn, now)) return false;
        pending = new(peer, pgn, now, 1);
        Stage = DiscoveryStage.Waiting;
        bus.Observe(pending);
        return true;
    }

    internal void Reply(int peer, int pgn, bool accepted)
    {
        if (Stage != DiscoveryStage.Waiting || peer != pending.Peer || pgn != pending.Pgn ||
            !interlock.Armed(now)) return;
        Stage = accepted ? DiscoveryStage.Acknowledged : DiscoveryStage.Rejected;
    }

    internal void Advance(long atMs)
    {
        if (atMs < now) throw new ArgumentOutOfRangeException(nameof(atMs));
        now = atMs;
        if (Stage is DiscoveryStage.Disarmed or DiscoveryStage.Cancelled or DiscoveryStage.Contested
            or DiscoveryStage.TimedOut) return;
        if (!interlock.Armed(now)) { Cancel(); return; }
        if (Stage != DiscoveryStage.Waiting || now - pending.AtMs < 1000) return;
        if (pending.Attempt == 1 && now - pending.AtMs < 2000 &&
            interlock.Admit(pending.Peer, pending.Pgn, now))
        {
            pending = pending with { AtMs = now, Attempt = 2 };
            bus.Observe(pending);
            return;
        }
        interlock.Disarm();
        Stage = DiscoveryStage.TimedOut;
    }
}
