using System;

namespace Nmea.Diagnostics;

// Both callbacks are wired once before connection. At start or stop one
// operation switches the destination for raw frames and all incident types.
public sealed class ArchiveSubscription
{
    readonly object gate=new();
    EventArchive? target;
    Guid session;
    public void Start(EventArchive archive,Guid sessionId)
    {
        lock (gate)
        {
            if (target!=null) throw new InvalidOperationException("An archive is already running.");
            target=archive;
            session=sessionId;
        }
    }
    public void Stop(string reason)
    {
        lock (gate)
        {
            target?.StopIntake(reason);
            target=null;
        }
    }
    public void Observe(Frame frame)
    {
        lock (gate)
        {
            if (frame.SessionId!=session) return;
            target?.Observe(frame);
        }
    }
    public void Incident(Observation e)
    {
        lock (gate)
        {
            if (e.SessionId==session) target?.Incident(e);
        }
    }
    public void FindingOpened(Finding finding)
    {
        // A raw gap already supplies a timestamped marker in Incident().
        if (finding.Code=="CaptureGap") return;
        lock (gate) target?.Trigger(finding.Code);
    }
    public void Mark()
    {
        lock (gate) target?.Trigger("Manual");
    }
}
