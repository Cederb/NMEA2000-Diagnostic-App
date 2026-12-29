using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

public static class RecoveryTests
{
    private sealed class StartingSource : IFrameSource, IConfigurableSource
    {
        public readonly ManualResetEventSlim Entered = new();
        public readonly ManualResetEventSlim Release = new();
        public int Writes;
        public int Closed;
        public void Open(AdapterContext context)
        {
            Entered.Set();
            if (!Release.Wait(5000)) throw new TimeoutException();
        }
        public void Configure(CanMode mode) { Writes++; }
        public ReceiveStatus Query() => new(0);
        public int Read(byte[] buffer, int count) => 0;
        public void Close() { Closed++; }
        public void Dispose() { Entered.Dispose(); Release.Dispose(); }
    }

    public static Task Run() => Task.Run(VerifyAsync).WaitAsync(TimeSpan.FromSeconds(30));

    private static async Task VerifyAsync()
    {
        var clock = new CaptureClock();
        var policy = new ReconnectPolicy(clock.Frequency);
        Check(!policy.Start(null, 0), "Unidentified hardware automatically retried");
        Check(policy.Start("bridge", 0), "No retry schedule");
        long due = 0;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            due += 250 << attempt;
            Check(!policy.TryBegin(due - 1) && policy.TryBegin(due), "Retry delay not respected");
            Check(policy.Retry(due) == (attempt < 4), "Unbounded retry");
        }
        Check(!policy.Pending, "Retry loop did not retire");
        policy.Start("idle", 0);
        Check(policy.TryBegin(250), "No idle retry");
        policy.Reopened(250);
        policy.HealthyIdle(5249);
        Check(policy.Pending, "An immediate idle query reset the retry budget");
        policy.HealthyIdle(5250);
        Check(!policy.Pending, "Healthy idle interval did not restore retry budget");

        var source = new ScriptedSource();
        var session = new CaptureSession(() => source, clock, new CaptureProbe());
        try
        {
            Check(!session.AutoReconnect, "Recovery must be opt-in");
            session.AutoReconnect = true;
            Check((await session.ConnectAsync(new("TEST", Mode: CanMode.Normal))).Success, "No setup");
            Guid original = session.Latest.SessionId;
            source.FailQuery(1167);
            Until(() => session.Latest.State == CaptureState.Reconnecting, "No retry scheduled");
            source.FailOpen = "Unplugged";
            clock.Advance(250);
            Until(() => session.Latest.LastFault?.Contains("Unplugged") == true, "Missing failed reopen");
            source.FailOpen = null;
            clock.Advance(500);
            Until(() => session.Latest.State == CaptureState.Connected, "Reopen failed");
            Check(session.Latest.SessionId != original && session.Latest.Context.Mode == CanMode.Silent &&
                session.Latest.Sequence == 0 && source.Opens - source.Closes == 1 &&
                source.Configurations[^1] == CanMode.Silent, "Unsafe reconnect");

            source.Feed(Convert.FromHexString("AAE820FFEE18010203040506070855"));
            Until(() => session.Latest.Sequence == 1, "No valid frame after recovery");
            source.FailRead("Unplugged");
            Until(() => session.Latest.State == CaptureState.Reconnecting, "No retry after read fault");
            source.DeviceIdentity = "Wrong device";
            int writes = source.Configurations.Count;
            clock.Advance(250);
            Until(() => session.Latest.State == CaptureState.Faulted, "Unrecognized adapter accepted");
            Check(!source.IsOpen && source.Configurations.Count == writes &&
                session.Latest.LastFault!.Contains("ambiguous"), "Configured wrong adapter");

            Check((await session.ConnectAsync(new("TEST"))).Success, "Manual reconnect blocked");
            source.FailQuery(1167);
            Until(() => session.Latest.State == CaptureState.Reconnecting, "No retry during disconnect test");
            Check((await session.DisconnectAsync()).Success, "Cannot cancel backoff");
            int opens = source.Opens;
            clock.Advance(100000);
            Check((await session.ClearAsync()).Success && session.Latest.State == CaptureState.Disconnected &&
                source.Opens == opens, "Canceled retry ran");

            source.DeviceIdentity = null;
            Check((await session.ConnectAsync(new("TEST"))).Success, "Unidentified manual connect blocked");
            source.FailQuery(1167);
            Until(() => session.Latest.State == CaptureState.Faulted, "Unknown identity retried");
        }
        finally { await session.DisposeAsync(); }
        Check(source.Opens == source.Closes, "Handle leak after retries");

        var flapping = new ScriptedSource();
        await using (var repeated = new CaptureSession(() =>
        {
            flapping.FailQuery(1167);
            return flapping;
        }, clock, new CaptureProbe()) { AutoReconnect = true })
        {
            Check((await repeated.ConnectAsync(new("TEST"))).Success, "No setup for repeated failures");
            Until(() => repeated.Latest.State == CaptureState.Reconnecting, "No recovery on queue error");
            for (int attempt = 0; attempt < 5; attempt++)
            {
                clock.Advance(250 << attempt);
                Until(() => repeated.Latest.Analysis.Events.Count(e => e.Code == "ConnectFailed") == attempt + 1,
                    "Reopening an immediately failing port reset the retry limit");
            }
            Check(repeated.Latest.State == CaptureState.Faulted && flapping.Opens == 6 &&
                flapping.Closes == 6, "Repeated queue faults left a retry or handle alive");
        }

        var faultyRead = new ScriptedSource();
        await using (var repeated = new CaptureSession(() =>
        {
            faultyRead.FailRead("Read fails after successful query");
            return faultyRead;
        }, clock, new CaptureProbe()) { AutoReconnect = true })
        {
            Check((await repeated.ConnectAsync(new("TEST"))).Success, "No setup for repeated read failures");
            Until(() => repeated.Latest.State == CaptureState.Reconnecting, "No recovery on read error");
            for (int attempt = 0; attempt < 5; attempt++)
            {
                clock.Advance(250 << attempt);
                var target = attempt < 4 ? CaptureState.Reconnecting : CaptureState.Faulted;
                Until(() => faultyRead.Closes == attempt + 2 && repeated.Latest.State == target,
                    "Read failure bypassed backoff and retry limit");
            }
            clock.Advance(60000);
            Check((await repeated.ClearAsync()).Success && repeated.Latest.State == CaptureState.Faulted &&
                faultyRead.Opens == 6 && faultyRead.Closes == 6 && repeated.Latest.LastFault!.Contains("exhausted"),
                "Busy retry after repeated read failures");
        }

        var starting = new StartingSource();
        var opening = new CaptureSession(() => starting, clock, new CaptureProbe());
        var connectTask = opening.ConnectAsync(new("TEST"));
        Check(starting.Entered.Wait(3000), "Never started opening");
        var closing = opening.DisposeAsync();
        starting.Release.Set();
        await closing;
        Check(!(await connectTask).Success && starting.Writes == 0 && starting.Closed == 1,
            "Startup close leaked or configured a canceled source");
    }
}
