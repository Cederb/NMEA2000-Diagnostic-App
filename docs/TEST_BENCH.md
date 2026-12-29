# Marine instruments and CAN test bench

For repeatable steps with deadlines, pass criteria and service results, open [Tools → Equipment tests…](development/equipment57.md). An agent can also [check captured responses](development/agent58.md). Physical output uses a separate local approval.

[Desktop guide](CSHARP_PREVIEW.md) · [MCP guide](MCP.md) · [Design](development/active-bench.md) · [Test record](development/preview19-results.md)

The test bench runs on a **virtual** network. The header reads **Simulation · No hardware output**. Start with a preset or design numeric fields for NMEA 2000, J1939 or 11-bit and 29-bit CAN. Combine instruments in the same test. For a separate physical run, finish the simulation and choose **Active output…** to [review the trace, adapter and timing](ACTIVE_OUTPUT.md). Normal mode on the separate USB capture toolbar can acknowledge CAN traffic. It does not start the test bench or send application PGNs.

## Try navigation and wind

With live inputs stopped, choose **Tools → Test bench · simulation…**, then **Navigation & wind**. This 15-second example combines true heading (127250), rapid position (129025), true course and ground speed (129026) and apparent wind (130306). Heading and course cross north from 350° to 25°. Wind speed and angle oscillate independently. The synthetic positions are illustrative. This is a set of input signals, with no steering commands, vessel dynamics or physical autopilot feedback.

Choose **Preview** after edits and **Run simulation** to check field encoding. A virtual field check compares the requested number with its packed value after quantization. It cannot verify another device. Choose **Inspect in Marine** to decode the trace through the normal Marine receiver. Review Signals and Traffic. The [CANboat field reference](https://canboat.github.io/canboat/canboat.html) provides the field resolutions and nominal intervals used by the NMEA presets.

![Navigation and wind signal editor](screenshots/preview19-signals.png)

## Try a mixed network

Choose **Load test…** and select [mixed-instruments.json](samples/mixed-instruments.json). The 20-second example combines twin engines, heading, course, ground speed, wind, depth, J1939 speed and two fields on an 11-bit CAN frame. Choose **Run simulation** to check all 42 rows across three steps. **Inspect in Marine** shows the four virtual feeds.

## Design custom messages

**Edit signals** opens the signal table. **Use preset** replaces the test with a 15-second signal-only scenario. **Add to test** appends the chosen instrument group to the existing test. This also lets you combine the engine scenario with navigation, wind, depth, water speed, battery voltage and tank level. A J1939 speed preset and an 11-bit CAN example are included. Remove duplicate fields before mixing overlapping presets.

1. Choose **Signals** as the source for a custom-only scenario. In **Steps**, set durations. Use **Gap** for silence or **N/A** for the selected fields' all-ones value, using the positive maximum for signed fields. Check your protocol's conventions. A custom device may interpret this differently.
2. In **Signals**, choose **+ Field**. Each row defines one numeric field. Select `n2k` or `j1939` for a PGN and source address. Select `can11` or `can29` for a complete CAN identifier. Enter decimal IDs or prefix hexadecimal IDs with `0x`. Virtual NMEA addresses 82 and 200 are reserved for the simulated peers.
3. Enter **From**, **To** and units. Blank **To** holds a constant. **Ramp** interpolates, **step** switches at halfway, **sine** rises and falls and **bearing** takes the short route across north. **Cycle ms** repeats the curve. Zero stretches it over the whole test. Gaps do not rewind the curve.
4. Scroll right to edit period, field start, width, resolution, sign, byte order, payload size and PGN addressing. Little-endian bit 0 is the first byte's low bit. Big-endian bit 0 is the high bit, with linear MSB-first numbering. Use `measurement = raw × scale + offset`. Big-endian numbering differs from DBC Motorola start-bit notation. Use the final **±** column for manual comparison tolerance in the field's units.
5. Give every field a unique label. Fields on the same virtual bus with matching source, destination and PGN or CAN ID share a payload. Their priority, length and period must agree. Validation rejects overlaps, out-of-range values and excessive frame counts. Unassigned bits default to ones, with signed unavailable defaults for selected NMEA fields. Specify reserved bits, reference and instance fields when needed.
6. **Save evidence → JSON** retains the scenario and results. **Load test** restores the scenario for a fresh preview. For recorded data open the same capture first and confirm its source details. A report contains settings and potentially sensitive measurements. Save the private `.marine` trace separately to preserve individual packets.

### Follow a recorded signal

Open the recording, choose **Signals** as the source and match the original protocol, identifier, PGN source, destination and length. Set one field's **Wave** to **recorded**, clear **To** and set **Start** to the desired offset. Complete matching payloads become the base for that message. Other fields can overlay the recorded bytes using their own curves. Recorded timestamps take precedence over the configured period. Specify the nominal period for freshness checks. For multi-network files, isolate one input if identifiers are ambiguous. Missing fast-packet fragments block the preview.

### Limits

Up to 32 fields, 1–32 bits each, with classic CAN payloads up to 8 bytes and NMEA fast packets up to 223 bytes. Periods range from 20 to 60,000 ms. Scenarios last up to 180 seconds. Custom scheduling is bounded to 32,000 generated frames and 32,000 selected recorded frames. Network load is an aggregate estimate. Secondary fields may need horizontal scrolling. The chart previews two signals. Virtual field checks do not infer proprietary application checksums, validity conventions, challenge responses, CAN FD or arbitrary transport protocols. Application-level simulation for these needs a dedicated model. All custom signals remain virtual even if a future adapter qualifies for engine testing.

## Try an engine panel

1. Press **Ctrl+K**, type **Test bench** and press Enter. Alternatively choose **Tools → Test bench · simulation…**. Stop live Marine inputs before opening a bench.
2. Keep **Synthetic**, **Port** and **Simulated gateway**. The preloaded 30-second test starts at 800 rpm, rises to 3,000 and returns to idle. At the fourth step it sets low oil pressure and overtemperature flags. These switches are independent of the numeric measurements.
3. Choose **Run simulation**. The six RPM checks should pass. **Real time** shows progress and releases each row at the end of its dwell. A normal run uses an accelerated clock. The half-second setup period precedes the first engine sample.
4. Set **Gateway error** to −200 rpm and leave the tolerance at 50. Preview, run and inspect the six failed checks. Each row gives the last settled values and the largest absolute error across the sampled interval. Hover over the evidence column for packet numbers.
5. Choose **Save evidence** before replacing the test. Save JSON for settings and results or a new private `.marine` file for trace analysis. **Inspect in Marine** loads the trace in place of the previous Marine session, ending any sharing. Use **Traffic** for raw evidence and **Signals** for the reassembled readings.

![Editable test scenario](screenshots/preview19-scenario.png)

## Build a test

| Choice | Behavior |
| --- | --- |
| Synthetic | Generate rapid engine data every 100 ms and dynamic reports every 500 ms. Each hold lasts 1–60 s. Up to 24 steps and 180 s per test. |
| Recorded | Choose **Open recording** and load the [gauge-panel sample](samples/gauge-panel-offline.csv) or a `.marine` or NMEA 2000 CSV recording. Select the input track by network, source and engine instance. **Start** is measured from the beginning of the recording. Only complete engine reports within the selected steps are used. Select the output instance separately. |
| Hybrid | Keep the selected recording's timing. Edit individual fields in each step. Blank cells preserve their original readings. Missing reports are never invented. For example, load the sample, select Hybrid and enter 2,100 rpm to keep the warning flags and change speed. |
| Discovery | Use a single 4–60 second step to exchange address claims, heartbeats, ISO requests, product information and supported PGNs between simulated peers. Inspect the trace for requests and replies. |
| Both engines | Synthetic mode generates port instance 0 and starboard instance 1. Set **2nd rpm** to hold starboard steady, default 800. Dynamic fields and flags apply to both. The labels describe the simulated assignment. Verify the panel's own instance mapping separately. |
| Ramp + gap | A sweep from 800 to 2,500 rpm, 3 seconds of silence from the engine, 3 seconds of RPM unavailable, then a return to 800 rpm. The node stays present. Gaps and unavailable readings remain inconclusive. |

Each row takes a duration, initial RPM, optional ramp endpoint, second RPM, oil pressure in kPa, coolant temperature in °C, alternator voltage and the two independent alarm flags. Use 1 for on and 0 for off. For synthetic data, blank measurements default to 800 rpm, 400 kPa, 82 °C and 13.8 V. These examples test indications without modelling engine physics.

For a **Gap**, leave all overrides blank. For **N/A**, leave the RPM cells blank. Use **Expect rpm** for a fixed acceptance target, otherwise the expected speed follows the generated curve. **Settle** excludes samples at the start of each dwell. The simulation includes the selected response delay and checks responses received before the end of that step. A 100 ms sliding window estimates peak bus load including the simulated peer. The estimate uses 160 bits per CAN frame at 250 kbit/s.

![Virtual comparison results](screenshots/preview19-results.png)

## Interpret evidence

A simulated gateway response is a software check. **Panel check** leaves the result pending until the technician selects the row, enters a reading and chooses **Record reading**. Virtual panel readings are tagged as rehearsals. No camera or physical gauge was used. Missing, stale or incomplete evidence cannot confirm a gauge. Alarm flags are available in Marine signals. The NMEA 0183 gateway comparison covers RPM. The separate field checks validate encoding for general signals.

**Stop simulation** beside the status cancels a real-time test. The status and stop control remain available on every bench tab. Changing the plan discards its approval. A second execution requires a fresh plan. Never treat a completed simulation as a hardware commissioning result.

## Use an agent

Use [offline MCP](MCP.md) or open **Tools → AI sharing…** and grant control of virtual tests. Keep the bench open to see a shared agent's plan. For an offline example, ask the agent to do the following.

> Run a virtual twin-engine check. Hold starboard at 800 rpm and ramp port from 800 to 2,500 over five seconds. Add a −200 rpm simulated gateway error. Preview the plan, run it once, inspect both results, then open the bench trace in Marine and verify the source and output packets. Label all findings simulated.

The [bench tools](MCP.md#test-bench-tools) accept typed measurements and short-lived plan references. They cannot choose a COM port, supply raw frames, grant themselves hardware access or approve a gauge observation.

To run a physical exchange after preparing a simulation, choose **Active output…**, select up to 64 messages and use [MCP session…](MCP_OUTPUT.md). An agent can choose among approved rows and use decoded responses to select follow-ups. This path remains separate from `bench_run`.

See [connection and active operation checks](development/preview44-49-connection.md) for the polling and simulation boundaries.

## Hardware status

The [local output editor](ACTIVE_OUTPUT.md) accepts reviewed messages from the virtual trace. It reports submissions. It cannot certify delivery, a safe stop or a physical gauge reading.

The supervised, independently observed fixture scheduler remains separate. The [fixture list](../src/App/BenchHardware.cs) is empty. The [CAN capture drivers](ADAPTERS.md) cannot establish independent bus delivery, controller health or a bounded stop. Qualification requires the exact adapter and firmware, an appropriate test identity, an independent observer and a verified stop mechanism. See the [acceptance checks](development/active-bench.md#delivery-sequence-and-acceptance). No configuration switch or MCP request can bypass this release gate.
