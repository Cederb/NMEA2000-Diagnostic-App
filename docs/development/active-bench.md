# CAN bench and MCP test workflow

**Preview 19 update** · [Workshop guide](../TEST_BENCH.md) · [Agent commands](../MCP.md#test-bench-tools) · [Verification](preview19-results.md)

The virtual bench, discovery exchange, supervised scheduler and MCP workflow are implemented together. Physical operation is gated on an independently verified fixture. No adapter is registered. The original proposal and initial offline experiment follow.

Status · Design for the next previews. [Preview 16](../CSHARP_PREVIEW.md) can request normal CAN controller operation, replay recordings offline and analyze observations over [MCP](../MCP.md). It cannot originate CAN application messages. The new [gauge-panel example](../samples/gauge-panel-offline.csv) works offline today. No physical tests were run.

## Two jobs for a technician

**Find out why a single head unit appears silent.** Use a physically separate, correctly powered and terminated bench with only the intended test equipment. Follow the [network power](https://www8.garmin.com/manuals/webhelp/GUID-1415AAD0-FE63-42A6-8F8D-DB713D616122/EN-US/GUID-816FDA8B-B36A-4003-BDB6-D161F9020E15.html) and [termination](https://www8.garmin.com/manuals/webhelp/GUID-1415AAD0-FE63-42A6-8F8D-DB713D616122/EN-US/GUID-FABDEBBC-4930-4460-BC64-232E160406E3.html) instructions and the unit's own power requirements. Count the [adapter's switchable resistor](https://www.waveshare.com/wiki/USB-CAN-A) when fitted. A power injector alone does not provide both end terminations.

| Mode | What changes | What to look for |
| --- | --- | --- |
| Listen silently · existing | No intentional CAN participation. Default for installed networks. | Capture existing traffic. A lone transmitter can retry indefinitely without a [CAN acknowledgement](https://kvaser.com/can-protocol-tutorial/). |
| Receive with CAN acknowledgement · existing Normal | The controller may acknowledge good frames and signal errors. The application sends no PGNs. | On an isolated bench, select Normal before powering up the unit. Compare distinct PGNs, intervals, boot announcements and duplicates with a like-for-like baseline. Adapter configuration is unverified until independently observed. |
| Diagnostic node · proposed | Join with a dedicated test identity, claim a free address, handle conflicts and answer supported discovery requests. Permit a limited identity and capability inquiry. | Separate unsolicited traffic from responses. Record requests, timeouts, supported PGNs and product details. A device may need a specific source or configuration. Silence alone proves no cause. |
| Instrument simulator · proposed | Generate only the approved telemetry for the selected virtual instrument. | Check the device's output on a separate input or record what the operator saw. |

**Validate a gauge panel without an engine.** Choose **Bench → Engine → Recorded, Synthetic or Hybrid**. Select port, starboard or both. Preview an RPM staircase alongside oil pressure, coolant temperature, charging voltage and alarm flags. Give each step a dwell time and expected result. Include a telemetry gap and recovery test. Distinguish a missing update, a reported unavailable value and an explicit zero. Save expected and observed results with the run.

Use a distinct virtual test identity. Keep device identity, CAN source address and engine instance separate. Never import another unit's identity as the active node or assume every display maps instance zero to port. Record the panel's configured source selection. A gateway test can also use J1939 input and NMEA 2000 output once a separate J1939 simulator is available.

## Agent workflow

A technician could ask *Use the port engine from this recording. Hold the original temperatures and pressures from the trace, step RPM from 800 to 3,000 and back, check whether the gateway follows, and mark observations I must confirm on the panel.*

The agent should prepare the entire test, explain its outputs, monitor execution and investigate discrepancies. The local scheduler owns timing. Transport latency, model response time and MCP retries must never determine frame cadence.

| Proposed MCP tool | Contract |
| --- | --- |
| `bench_capabilities` | Report the selected target, supported templates and units, evidence channels, limits, permission level and reason a physical run is unavailable. No port selection. |
| `bench_prepare` | Accept a typed scenario, optional operator-selected recording reference, interval, source and instance selections, permitted field overrides, ramps, holds and expectations. Return a versioned plan ID. No file paths or arbitrary frames. |
| `bench_preview` | Run the exact plan on a virtual bus. Show message inventory, changes, excluded data, peak and average load, timing, test duration, output channels and checks that need human evidence. |
| `bench_run` | Execute virtually by default. An attached agent may start a specific physical plan only after a local operator grants one short-lived, single-use approval for that plan, bench and duration. Bind retries to one execution ID. |
| `bench_status` and `bench_stop` | Read progress, remaining time and drop or fault counters. Stop is idempotent and always reachable locally. No automatic resume. |
| `bench_results` | Return per-step outcomes, values, units, timing uncertainty, packet references, missing evidence and proposed follow-ups. Reuse `marine_signals`, `marine_history`, `marine_packet` and `marine_gateways` for inspection. |

Ordinary desktop sharing, replay control and private data access grant no physical output permission. The agent can run repeated virtual trials. For hardware, approve the complete sequence once, including any predeclared conditional steps. Editing the plan, changing hardware, losing the controller session or expiring consent invalidates approval. A follow-up test is a new plan. An offline MCP process has no hardware path. Never expose a raw-send, arm or permission-grant tool.

### What qualifies as a measured result

Keep four separate records for each step.

1. **Requested** holds the expected curve, tolerances, dwell and expected device behavior.
2. **Submitted** records what reached the adapter driver. Keep late or dropped frames visible.
3. **Observed on the bus** requires an independent observation or documented adapter confirmation with its exact meaning. Label local echoes separately. A [CAN ACK](https://kvaser.com/about-can/the-can-protocol/can-messages-13/) identifies neither the receiver nor the displayed value.
4. **Observed at the target** records the receiving gateway's output, a documented device response, a technician's reading or an optional timestamped camera observation. Store channel, attribution, time and confidence. Camera evidence needs a visible, calibrated gauge and human review when ambiguous.

Evaluate the agreed tolerance after the settling period. Report **Pass**, **Fail**, **Inconclusive** or **Awaiting visual check** per assertion. Reject stale, ambiguous, self-echoed or lost data as proof of a pass. Report latency only when the clocks and sampling resolution support it. If the panel sends nothing, offer a large **Observed value** entry beside the expected reading. Never infer needle movement from the generated trace.

## Reproducible offline examples

Open [gauge-panel-offline.csv](../samples/gauge-panel-offline.csv) via **Open CSV** or **Marine → Open files**. It is a filtered copy of [vessel-demo.csv](../samples/vessel-demo.csv). Of 2,572 input frames, 300 remain from source 70, engine instance 0. Sixty rapid readings had their RPM changed. The other 240 frames preserve 60 complete dynamic reports. The recorded half-second timing is a test fixture, unsuitable as a live scheduling specification. This exercises the gauges independently of engine physics.

| Elapsed time in seconds | Requested RPM | Expected recorded flags |
| --- | ---: | --- |
| 0 to <5 | 800 | Clear |
| 5 to <10 | 1,500 | Clear |
| 10 to <15 | 2,500 | Clear |
| 15 to <20 | 3,000 | Low oil pressure and overtemperature from 16 s |
| 20 to <25 | 1,500 | Both clear at 24 s |
| 25 through end | 800 | Clear |

On 25 December 2026 the packaged Preview 16 MCP server opened this CSV with `--capture`. Queries at 0, 5, 10, 15, 16, 20, 23, 24, 25 and 29 seconds verified the RPM and both flags. The oil alarm retained all four supporting frames. This validates software decoding only.

A separate run used the built-in six-input demo to check existing MCP comparison support. At 8 s, J1939 and NMEA 0183 both showed 1,410 rpm. At 17 s, J1939 packet 273 showed 1,590 rpm and NMEA 0183 packet 35 showed 1,390 rpm. Both showed 1,810 rpm at 28 s. These are prerecorded simulated observations independent of the gauge example.

## Delivery sequence and acceptance

1. **Preview 17 · Virtual bench.** Clarify Silent and Normal in the connection UI. Keep [WaveshareSource](../../src/Adapters/Waveshare/WaveshareSource.cs) receive-oriented. Create an independent scenario compiler, virtual clock, simulated gateway and evidence log. Reassemble complete messages before edits. Apply explicit unit, range and validity rules. Re-encode supported fields and regenerate transport sequences. Compare independent reference vectors with the [existing demo](../../src/Adapters/Conformance/DemoSource.cs) and decode the result through the current receiver. Test filtering, dual instances, missing fragments, late delivery, overrides, alarm recovery and cancellation. Expose virtual MCP tools and exercise them from a separate process.
2. **Preview 18 · Isolated diagnostic node.** Add a separate, exclusive interface owner and qualified adapter capabilities. Test address claim and conflict handling (60928), requests (59904), supported PGNs (126464), product information (126996) and heartbeat (126993) against a simulated peer first. Consult the [device library](https://ttlappalainen.github.io/NMEA2000/_n_m_e_a2000_8h.html) and verify identity allocation, licensing and release requirements with [NMEA](https://www.nmea.org/nmea-2000.html). Check actual controller mode, transmit status, retransmission, queuing and abort behavior on a disconnected bench with an independent monitor. The current [Waveshare configuration protocol](https://www.waveshare.com/wiki/Secondary_Development_Serial_Conversion_Definition_of_CAN_Protocol) distinguishes silent mode from automatic retry. A successful serial write is insufficient proof of delivery or shutdown.
3. **Preview 19 · Supervised physical simulation.** Begin with [engine telemetry](https://static.garmin.com/pumac/Volvo_MFD_A12_OM_SW25_EN-US.pdf#page=101) PGNs 127488 and 127489. Make a fully synthetic run, a filtered recording and a hybrid produce the same validated plan format. Discard unrelated identities, commands, unknown and proprietary traffic. Keep control, steering, throttle, gear commands and switching outside the output set. Add J1939 instrument profiles only after separate protocol and hardware checks.
4. **Release gate.** Test cancellation during a multipart burst, unknown nodes, address conflict, excess traffic, stale approval, replay retries, adapter faults, disconnect, process death and unexpected queued transmissions. Bound duration, bus load and outstanding sends. Skip late samples without catch-up bursts. Require a local stop control and independent physical means of isolation. Verify cessation externally, including any adapter retries, before enabling an adapter for supervised runs. Keep unqualified hardware virtual-only for generated data. Never reconnect armed or start from a saved profile.
