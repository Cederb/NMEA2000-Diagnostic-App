# Marine diagnostics development plan · Previews 10–15

The deliverable is one cumulative Windows x64 build. Each milestone below has independently testable behavior. Retain the Preview 9 executable, the original 15-column CSV reader, the CAN profile extensions, vessel equipment files and the existing diagnostic views. Run entirely offline except for endpoints explicitly opened by the operator. ISO 14229 UDS, actuator control, automatic network scanning and undocumented proprietary commands are out of scope.

[Operator guide](../MARINE_DIAGNOSTICS.md) · [Test record and outstanding work](preview15-results.md) · [Onboard worksheet](../COMMISSIONING.md)

## Integration strategy

Build on [MarineValue](../../src/Contracts/MarineValue.cs). Each input has its own decoder state and sequence space. Prepend the network identity to the local signal and equipment keys before combining input snapshots. Preserve raw evidence, UTC, reported instance, units, validity, confidence and age. Use UTC for alignment, elapsed time for playback, and never assume independent clocks are synchronized. Keep raw traffic available alongside the system view. Separate recorded and live runs. Start a new analysis history when changing the time basis or rewinding.

The shared workspace owns finite input readers, bounded queues, cancellation and recording. The UI presents detached updates. A failed or silent input must remain visible and must not strand the other readers. The commissioning report is a snapshot of the run and its explicit checks. A successful software test cannot mark an onboard test as passed.

## Milestones and acceptance

| Preview | Implementation and dependencies | Acceptance checks |
| --- | --- | --- |
| 10 · Diagnostics | Use existing NMEA, J1939 and battery projections. Track raised, cleared and interrupted incidents. Add rules for device alarms, stale data, sensor disagreements, implausible changes and electrical anomalies. Provide severity, confidence, evidence, possible cause and next check. Add paired signal comparison and configurable limits. | Replay a failure followed by recovery. Verify invalid, stale and repeated observations do not fabricate recovery or extra samples. Check wraparound angles, multi-engine separation, missing data and bounded history. |
| 11 · Marine inputs | Add checksum-aware NMEA 0183 parsing, talker and proprietary sentence identification, AIS assembly and position decoding. Support passive serial, TCP client and UDP reception, additional CAN gateway formats, recording and replay. Feed the same signals into Preview 10. | Exercise fragmented lines, malformed and bad checksums, AIS parts, gaps, duplicate sources and known positions. Verify rejected messages remain inspectable. Check simulated input and local network readers. |
| 12 · Multiple networks | Run independent inputs concurrently. Route live CAN through isolated existing decoders. Share timestamped evidence and capture files, support replay and controlled synchronization. Compare explicitly matched gateway endpoints with units, freshness, latency and source checks. | Simultaneously observe two networks with overlapping addresses. Verify divergence, delay, missing data and recovery. Replay a recorded run and isolate a disconnected or rejected input. Stop all workers cleanly. |
| 13 · Electrical | Integrate VE.Direct and read-only Modbus TCP. Group bank, cell, converter, solar, generator and shore readings. Compute power and energy with explicit sign conventions. Show charging versus consumption, runtime where known, history and configurable warnings. | Reject invalid checksums, truncated replies, mismatched transactions and unknown scaling. Check charging, discharging, missing capacity, gaps and numerical integration. Verify no register writes. |
| 14 · Proprietary and switching | Reuse the installed CANboat, Victron and user definitions. Select vendor-specific variants with evidence and distinguish limited coverage. Decode digital bank state per source, bank and channel. Track transitions, label circuits and keep controls passive. | Check multiple manufacturers on one PGN, wrong or unknown variants, command versus status, unavailable states, bank isolation, transitions and replay. Unsupported data stays explicit. |
| 15 · Commissioning | Add vessel and job details, run evidence, operator checks, verification status, service notes, printable offline report, privacy controls and a field-validation procedure. Deliver a cumulative preview with examples and recorded results. | Verify untested hardware stays pending, failures are visible, reports escape hostile text and respect privacy. Open the published executable in isolation. Record actual hardware evidence separately when available. |

## Work order

1. Contract and input identity first. The diagnostics, input adapters and electrical decoders can then progress independently with fixtures.
2. Connect each decoder to live input and replay through the same normalization path. Add the network table, common timeline, comparison and fault views.
3. Build the electrical and switching pages, then the commissioning workflow. Expose all actions in the desktop app. Keep device actions opt-in and read-only.
4. Exercise each milestone with deterministic unit fixtures and end-to-end desktop tests. Review desktop renders at 96 and 144 DPI. Run legacy CSV compatibility, paced recording and accelerated soak tests. Verify the isolated publish and distribution copy. Link the final evidence from the guide.

## Execution record

The software milestones share one Preview 15 build. The automatic diagnostics, input and switching work ran in parallel with integration. Each workstream had a separate set of fixtures. The common run model, WinForms pages, commissioning workflow and end-to-end replay tests joined the workstreams. The user selected simulated and loopback verification. The physical gate remains open.

| Milestone | Implementation | Verification |
| --- | --- | --- |
| 10 | [Rules and paired history](../../src/Protocol/MarineDiagnostics.cs), [signal charts](../../src/App/MarinePlot.cs) | [Alarm, missing input, reference, correlation and history tests](../../tests/Decoders/MarineRuleTests.cs) |
| 11 | [Sentence and AIS decoding](../../src/Protocol/SentenceDecoder.cs), [serial, network and Waveshare readers](../../src/App/MarineReceiver.cs) | [Parser and loopback fixtures](../../tests/Integration/MarineInputTests.cs) |
| 12 | [Input contract](../../src/Contracts/MarineInputs.cs), [network isolation, tape and replay](../../src/Replay/MarineRun.cs), [demo](../../src/Replay/MarineExample.cs) | [Multi-input recording, gateway divergence and replay recovery](../../tests/Integration/MarineCentreTests.cs) |
| 13 | [VE.Direct, Modbus and energy integration](../../src/Protocol/Electrical.cs) | [Math and wire tests](../../tests/Decoders/MarineRuleTests.cs), [local Modbus responder](../../tests/Integration/MarineInputTests.cs) |
| 14 | [Proprietary layouts and circuit history](../../src/Protocol/MarineVendor.cs), [selection rules](../PROPRIETARY_MARINE.md) | [Catalog and independent payload fixtures](../../tests/Decoders/MarineVendorTests.cs) |
| 15 | [Inspection and HTML report](../../src/Reports/Commissioning.cs), [Marine workspace](../../src/App/MarineCentre.cs), [service actions](../../src/App/MarineActions.cs) | [Desktop, privacy and job round-trip tests](../../tests/Integration/MarineCentreTests.cs). Onboard validation remains pending. |

## Release and field gates

- Bound message sizes, partial messages, channels, recording buffers and in-memory history. Treat loss, corruption and missing clock alignment as uncertainty. Use separate source namespaces even if hardware identifiers coincide.
- Confirm new imports never silently reinterpret an existing CAN session. Never send steering, switch, charging or engine commands. Modbus reads require an explicit host, unit and register selection. Do not retain access secrets in captures or reports.
- Review missing hardware separately by interface, firmware, adapter, bitrate and transport. Confirm raw bytes against the device and independent reference instruments. Record observations during normal operation and controlled bench interruptions. No fault injection on operational networks.
- Roll back by closing the new workspace and launching Preview 9. New captures and reports have their own files. Do not overwrite existing logs, equipment databases or release executables.
