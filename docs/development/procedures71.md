# Preview 71 · Reusable workshop procedures

A procedure pairs one stimulus with response windows. Use the same definition for a virtual rehearsal and for checks against independent observations. Running checks cannot start a physical transmitter.

## Rehearse a sequence

1. Open **Equipment tests…**, choose an engine panel, navigation and wind, power and tanks or J1939 preset, then adjust the steps. A start and end value define a ramp on a supported channel. A blank stimulus can represent a pause.
2. Open **Workshop procedure…** and choose **Use current steps**. Each existing step contributes one response check. Use **+ Signal**, **+ Camera** and **+ Sound** to add independent checks, including overlapping windows.
3. Set response times in milliseconds from test start. The start is included and the end excluded. A 2,000–3,000 ms window accepts observations at 2,000 ms and ignores a value first seen at 3,000 ms.
4. Choose **Rehearse**. The app encodes virtual packets, decodes them on an independent timeline and tests the checks against those packets. A signal check aimed at a separate instrument may be inconclusive. Camera and sound checks need separate authorized evidence.
5. Choose **Save as…** to keep a reusable JSON definition. **Open…** reloads it. **Save results…** saves the checks, observed values, recorded sequence numbers, UTC and a fingerprint of the prepared stimulus. **Add to report** sends findings to the current local report.

## Use a filtered recording

**Panel example** uses the generated boat incident. The replay stimulus keeps battery PGN 127508 on the Bridge network. A supply drop is visible at 12 seconds and recovery at 14.5 seconds. Use the synchronized incident recording in the main workspace to check a camera region, warning light or matching tone.

Use **Choose file…** to supply a separate stimulus recording and **Replay settings…** to select a network and interval. The offset is measured from the beginning of the complete recording. A source schedule of 2,000 ms at 2× speed becomes a 1,000 ms test. Checks are timed against the resulting schedule.

CAN filters accept `pgn=127508`, `src=36` and hexadecimal `id=09F21424`. Add `!` to exclude. Space-separated conditions all apply before changing the source address. Address overrides change the low identifier byte of extended CAN messages. Each byte patch targets one selected original sequence, starting at a zero-based payload offset. For example, `{"sequence":123,"offset":1,"hex":"9803"}` replaces two bytes at offsets 1 and 2. A missing sequence, duplicate patch or out-of-range replacement rejects the procedure. Check payload counters, checksums and multi-frame boundaries before using modified traffic. The editor cannot infer manufacturer-specific integrity fields.

## Verify the response

- **Check from cursor** uses the current workspace recording and UTC cursor as the test origin. **Observe live** listens to existing inputs over the test interval. Neither action transmits. Use an independently established start time and observe on a separate input or recording. An echoed stimulus can look like a response.
- A value passes when the target is reached within tolerance at least once in its window. Angular comparisons wrap at north. Alarm checks look for the selected state. Quiet intervals require an established source and continuing coverage for observed traffic. Missing, ambiguous, uncertain or incomplete observations are inconclusive. A failed check means the available valid observations contradict the expectation.
- Select an exact signal identifier and input when several sources share a metric. The optional unit filter matches the decoder unit exactly. Missing observations behind a privacy filter are unavailable for evaluation.
- Camera and sound checks use only the operator-selected evidence. Review the region, contrast, timing, frequency and reference values before interpreting a result. Incomplete media coverage can produce inconclusive checks.
- One failed check makes the combined outcome **Fail**. All checks must pass for **Pass**. Otherwise the outcome is **Inconclusive**. A manual observation is left inconclusive for operator review.

## Physical review and agent access

**Review output…** opens the normal local output studio on the prepared trace. The procedure contains no destination, hardware grant, client identity, media permission or path to an input recording. Select the destination locally and review the message bytes, schedule, framing and any pacing extensions. Leading silence is preserved. The last planned submission can precede the end of the observation window. Editing messages creates a separate manual plan. Rehearse and recheck modified schedules separately.

The existing isolated setup check, destination confirmation, time-limited one-use approval, stop button and connection conflict checks still apply. The studio enforces protocol compatibility and pacing. Configured Modbus reads use their existing dedicated path. A recorded Modbus response cannot be staged as a request. Submission does not establish delivery. Stopping prevents further submissions while messages already queued by an adapter may still leave it.

The MCP procedure tools prepare, rehearse and evaluate. Physical exchange continues through the separately approved local MCP session. Review the approved rows and their limits. An agent cannot obtain a transmit grant from a procedure file or a simulation result.

## Limits

Version 1 accepts a definition of up to 256 KiB, 1–64 response checks, up to 24 sequence steps and a scheduled duration of at most 120 seconds. Replays use speeds from 0.1× through 5× and at most 64 CAN byte patches. The stimulus limit is 50,000 messages. Replay allocation is limited to 32 MiB of estimated packet storage. Response decoding is limited to 120,000 packets and 300,000 selected measurements. Video checks span at most 30 seconds. Audio checks span 100 ms through 60 seconds.

The `ProcedureTests` suite uses encoded presets, synthetic replay, test-only response callbacks and unconnected output plans. It never opens a physical interface. Test timing, signal delivery and device behavior separately on the actual bench.
