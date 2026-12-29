# Investigate a fault and compare with a healthy vessel

Use [recording history](development/history68.md) to locate a disturbance in a large recording or [review repeated patterns](development/operating70.md) across segments. Use [Vessel topology](development/topology69.md) to trace a source or examine address changes.

Choose **Tools → Investigate faults…** with an open recording or recent live traffic. From **Review incidents…**, choose **Investigate event** to open a saved recording at its trigger time and analyze it. The scan runs on a separate decoder and leaves the replay cursor in place.

## Try a supply disturbance

The [generated boat example](development/example63.md) has three inputs and synthetic instrument footage. In the Windows distribution, keep the index and media companion next to each `.marine` file.

1. Open `Boat-investigation\Healthy.marine`. Choose **Investigate faults…**, select **Whole recording** and choose **Analyze**. Confirm that coverage and conditions are suitable for comparison. Choose **Save scan as baseline…** and select a new private file. The distribution also includes a prepared `Healthy.baseline.json` for a quicker comparison.
2. Open `Boat-investigation\Incident.marine`. Choose **Investigate faults…**. Select the voltage finding. Read the observations, possible alternative explanations and independent checks.
3. Choose a packet in **Packet evidence** and **Locate on timeline**. Check the value, voltage warning, heading interruption and the address announcement. Compare when the recorded panel changes against the packet times.
4. Choose **Compare to baseline…** and select the healthy baseline. Inspect the changes in transmission rates and signal behavior. Use **Show** to switch between possible faults, baseline changes and the combined list.

![Correlated events with packet evidence](screenshots/preview63-investigation.png)

## Interpret coverage

A replay defaults to the whole recording when it fits the packet limit. For a longer file, place the cursor near the symptom and select a window extending 10 seconds, one minute or five minutes on either side. **Analyze** takes a new snapshot. Live analysis uses up to 4,096 recent display packets. The [flight recorder](FLIGHT_RECORDER.md) collects event evidence independently.

A scan stops at 100,000 packets, roughly 300,000 decoded signal observations or a 48 MiB estimate for packet storage. **Partial scan** means some input is outside the available history or limits. Narrow the interval when necessary. Check the gap, rejected packet and uncertain timestamp counters. A narrow interval can exclude startup announcements and multi-packet message boundaries. Capture at the same operating point and with corresponding input labels where possible.

Confidence describes the observed pattern. Timing, a repeated address claim or an alert alone cannot establish cause. A network segment, device or sensor that was never observed may simply have been outside the captured interval.

![Comparison with a known healthy run](screenshots/preview64-baseline.png)

## Keep the reference useful

- Save separate baselines for startup, idle and underway operation. Record when equipment, software or signal routing changes.
- A saved reference can contain device identities, local network labels and sensor data. Store it privately. Use a new filename to preserve the original.
- Selecting a baseline compares it to the last completed scan. Reanalyze to include fresh traffic. **Clear baseline** removes the selection for the current workspace. Changing recordings also clears it.
- Recheck a difference on physical equipment before recommending a repair.

[Correlation rules and limitations](development/correlation63.md) · [Baseline comparison](development/baselines64.md) · [Diagnostic timeline](development/timeline56.md)
