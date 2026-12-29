# Preview 64 · Vessel baselines

A baseline describes the traffic observed during a selected scan. Choose a healthy period that represents the conditions you want to compare. For troubleshooting a fault during engine starting, include a complete normal start. Save separate profiles for materially different operating modes.

1. Open a healthy recording and choose **Tools → Investigate faults…**. Scan an interval covering all expected senders and at least several reporting periods. Review gaps, invalid packets, timing and truncation.
2. Choose **Save scan as baseline…** and select a new private `.baseline.json` file. Give it a meaningful operating mode and equipment date. Keep the original recording for independent review.
3. Open the problem recording. Scan a comparable interval with the same network names and protocol choices. Select **Compare to baseline…**. Select a finding and inspect the evidence on the current recording. **Clear baseline** removes the reference from the workspace.
4. Repeat a comparison with an independent reference instrument or known operating state before concluding a device is faulty.

## What changes can be observed

- **Inputs and equipment.** The reference stores the protocol and local network label, observed addresses or serial sources, reported identities, models, serial numbers and firmware where available. A repeated reported identity at a new address suggests reassignment. An unclaimed source, a talker name or an address alone cannot establish physical identity. An input without a matching name and protocol is reported separately.
- **Traffic.** The baseline stores counts, median positive packet intervals, the 95th percentile of absolute deviation from that median, and observed ranges of confirmed numeric signals. Message keys include PGNs, CAN identifiers, NMEA 0183 sentences or other serial families. Decoded signal keys preserve PGN, SPN, instance and field where available. A multi-frame PGN has several frames per delivered reading, so packet timing can differ from update timing.
- **Load.** Classic extended CAN traffic uses a bit-count estimate, elapsed time and the configured nominal bitrate, defaulting to 250 kbit/s when unavailable. The estimate excludes unobserved errors, retransmissions and traffic hidden by a gateway. Other inputs use packet rates. Confirm against a bus analyzer for absolute load.
- **Relationships.** Existing explicit signal pairs are considered first. A metric and unit with exactly two reporting streams on separate inputs can also suggest a pair. Three distinct matching changes within two seconds of their counterparts are required. The display reports the signed median time difference and one matched pair of packets. Heading values are rounded to tenths of a degree, RPM to integers and other quantities to two decimals. Check the actual forwarding configuration. A matched value can also arise independently.
- **Startup or shutdown.** A reversal of the first observed source order or final source order with at least 250 ms separation can be reported. Recording boundaries and power transitions may differ. Use comparable start and stop intervals.

## Interpreting a result

Examples of review thresholds are a 25% median period change of at least 5 ms, a matched-reading skew change of at least 50 ms, or a load change of at least three percentage points and 25% of previous load. Range comparisons allow a margin based on the greater of 10% of observed span and 2% of magnitude. These are comparison heuristics. They do not define safe operating limits.

Gaps, rejected packets or truncation reduce confidence and suppress absent-source and absent-message conclusions. Absence checks need the same protocol and input and a current observation span of at least two seconds and 70% of the reference span. Missing metadata alone produces no firmware verdict. A clean comparison only covers the observations in both windows.

## Privacy and bounds

The baseline is private. It can contain identifiers, readings, positions and local network labels. No packet bytes, media or paths to recordings are required. The loader accepts versioned JSON up to 8 MiB with at most 16 inputs, 2,048 sources, 4,096 streams and 128 matched relationships. A comparison displays up to 256 findings. Use smaller matching intervals or fewer sources if a scan reaches the limits.

`VesselBaselineTests` uses generated healthy and changed vessel traffic, checks a saved reference against itself, then verifies changed firmware, heading cadence, battery range, gateway skew and absent-source handling. It checks every packet reference against the current recording and exercises cancellation, incomplete input, version validation and file collision protection.
