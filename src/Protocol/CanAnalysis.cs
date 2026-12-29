using System;
using System.Collections.Generic;
using System.Linq;

namespace Nmea.Diagnostics;

// Raw capture and single-frame battery formats. No NMEA addresses, PGNs or
// fast-packet heuristics participate, even when reinterpreting a legacy CSV.
public sealed class CanAnalysis(IClock clock, CanSettings options) : IAnalysisSession
{
    readonly Queue<Frame> raw = new();
    readonly Dictionary<(string Device,string Name),CanReading> latest = new();
    readonly HashSet<(uint Id,bool Extended)> matched = new();
    readonly Dictionary<string,int> votes = new();
    long frames, decoded, rejected, gaps, now;
    string? issue;

    public void Accept(Frame frame)
    {
        frames++;
        now = frame.Ticks;
        if (raw.Count == 500) raw.Dequeue();
        raw.Enqueue(frame);
        if (frame.IsFd || frame.Remote || frame.Dlc == 0) return;
        var id = (frame.CanId,frame.Extended);
        if (matched.Count < 512 && !matched.Contains(id))
        {
            foreach (var profile in CanProfiles.All)
            {
                if (profile == CanProfiles.Raw || profile.RequiresAddress) continue;
                if (profile == CanProfiles.Marine ? !J1939Catalog.IsEngineFrame(frame)
                    : !BatteryFrame.Matches(profile.Key,frame,null)) continue;
                matched.Add(id);
                votes[profile.Key] = votes.GetValueOrDefault(profile.Key)+1;
            }
        }
        if (!BatteryFrame.Matches(options.Profile,frame,options.Address)) return;
        var message = new BatteryFrame(frame);
        message.Decode(options.Profile);
        if (message.Error != null)
        {
            rejected++;
            issue = $"#{frame.Sequence} · 0x{frame.CanId:X} · {message.Error}";
            return;
        }
        if (message.Fields.Count == 0) return;
        decoded++;
        foreach (var reading in message.Fields)
        {
            var key = (reading.Device,reading.Name);
            if (!latest.TryGetValue(key,out var old) && latest.Count >= 4096)
            {
                issue = "Signal limit reached. Additional signals are only available in raw frames.";
                continue;
            }
            latest[key] = reading with
            {
                Minimum = reading.Value is double v ? Math.Min(old?.Minimum ?? v,v) : old?.Minimum,
                Maximum = reading.Value is double w ? Math.Max(old?.Maximum ?? w,w) : old?.Maximum
            };
        }
    }

    public void Observe(Observation observation)
    {
        if (observation.IsGap) Reset(ResetReason.Gap);
        if (observation.Severity != Severity.Info) issue = observation.Reason;
    }

    public void Reset(ResetReason reason)
    {
        if (reason == ResetReason.Disconnect) return;
        latest.Clear();
        matched.Clear();
        votes.Clear();
        if (reason == ResetReason.Gap)
        {
            if (frames != lastGapFrame) gaps++;
            lastGapFrame = frames;
            return;
        }
        raw.Clear();
        lastGapFrame = -1;
        frames = decoded = rejected = gaps = now = 0;
        issue = null;
    }
    long lastGapFrame = -1;

    public void Tick(long ticks) => now = ticks;

    public AnalysisSnapshot Snapshot()
    {
        var ticks = Math.Max(now,clock.Ticks);
        var readings = latest.Values.Select(r => r with
        {
            AgeSeconds = Math.Max(0,ticks-r.Evidence.Ticks)/(double)clock.Frequency
        }).ToArray();
        var suggestions = votes.OrderByDescending(x => x.Value)
            .Select(x => new CanMatch(x.Key,CanProfiles.Find(x.Key).Name,x.Value)).ToArray();
        return AnalysisSnapshot.Empty with
        {
            TotalFrames = frames, CompletedMessages = decoded, RawFrames = raw.Reverse().ToArray(),
            Can = new(readings,suggestions,rejected,issue,gaps)
        };
    }
}
