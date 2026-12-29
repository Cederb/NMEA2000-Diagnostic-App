# Preview 72 · Troubleshooting procedures over MCP

The three procedure tools share the desktop procedure engine. They only prepare a test, rehearse it in memory or evaluate available evidence. They never open a port, move the replay cursor, start recording, enable a microphone or send a frame.

## Check a supply disturbance

1. Open a shared recording or approved input and call `marine_status`. Use the current `runId` on every call.
2. Call `marine_procedure_prepare` with the plan below. This test simulates a two-second battery voltage. The explicit check replaces the step's built-in observation.
3. Pass the returned `data.procedureId` to `marine_procedure_simulate`. Compare the simulated measurement with the requested voltage and tolerance. Simulation proves only what the virtual decoder observed.
4. Call `marine_procedure_evaluate` with the same `runId` and `procedureId` and `startSeconds` set to 12 in the example `Incident.marine`. The observation follows the original recording. Inspect the check outcomes, UTC times, input references and sequence numbers.
5. For a live share, omit `startSeconds`. Use `endAgoMs` to position the plan end before the latest input. Zero ends at the newest available input. An expired packet window requires another observation or an approved recording.

```json
{
  "runId": "<current run>",
  "stimuli": [
    { "stimulus": "Battery V", "seconds": 2, "from": 9.2, "rule": "value", "expected": 9.2, "tolerance": 0.1 }
  ],
  "expectations": [
    { "kind": "signal", "metric": "battery.voltage", "unit": "V", "startMs": 0, "endMs": 1000, "rule": "value", "expected": 9.2, "tolerance": 0.1 }
  ]
}
```

Choose one source for the test.

- `preset` accepts `panel`, `navigation`, `power` or `j1939`. Omit `expectations` to use the sequence's own checks.
- `stimuli` accepts 1–24 scheduled steps of 1–60 seconds each, up to 120 seconds total. Use the channel names listed in the tool schema. A supported channel may ramp from `from` to `to`. A silence step omits both values.
- `network` selects a recording by opaque network reference. This operation requires private data access, a current replay, `lengthMs` and explicit `expectations`. Use `startMs` relative to recording start, optionally `speed` from 0.1 to 5. CAN filters use terms like `pgn=127508`, `src=36` or `!id=19F21424`. Address rewriting requires extended CAN frames. Up to 24 `edits` replace bytes in distinct source sequences. For example, `{"sequence":52,"offset":1,"hex":"9803"}` replaces two bytes at zero-based offset 1 if that packet is selected. Verify the layout and sequence in the source first. All edits affect only the temporary trace.

The trace is limited to 50,000 messages and 120 seconds. Replay selection is limited to 32 MiB estimated packet cost. Observation reads at most 100,000 packets or 48 MiB estimated packet cost with a 15-second cancellation deadline. An interrupted or uncertain observation may be inconclusive. A value check asks whether a valid sample reached the target within the interval. A successful match alone cannot establish cause, sustained behavior or delivery to a device.

## Specify observations

Use 1–16 scheduled checks in `expectations`. Each interval includes `startMs` and excludes `endMs`, measured from the selected origin. Supply `expected` and `tolerance` together for `value` only.

- Signal checks accept `value`, `alarm`, `clear` or `silence`. Select an opaque signal reference from `marine_signals` or a metric with optional unit and network. Matching multiple sources can produce an inconclusive result. A specific live signal may have no corresponding simulated source.
- Visual checks require the `value` rule and a camera calibration. Use `region` and the original pixel bounds from `marine_visual_measure` or a supplied demonstration `preset` on the example only. A lamp uses 1 for on or 0 for off and zero tolerance. Video intervals can span up to 30 seconds.
- Audio checks use `alarm` or `silence`, optional `frequencyHz` and a normalized `threshold`. Align the interval with the 100 ms microphone blocks and keep it within 60 seconds. Confirm what generated a sound independently.

Example checks for the warning light and buzzer in the supplied incident at a 12-second replay origin follow. Include both alongside the voltage check if both media tracks are approved.

```json
[
  { "kind": "visual", "preset": "lamp", "startMs": 0, "endMs": 1000, "rule": "value", "expected": 1, "tolerance": 0 },
  { "kind": "audio", "startMs": 0, "endMs": 1500, "rule": "alarm", "frequencyHz": 880 }
]
```

For media observations, get a current `streamId` from `marine_media_status` and pass it to `marine_procedure_evaluate`. Only the matching live or recorded source with explicit permission for each requested track is eligible. A test cannot begin before the grant's start. Access is checked again after the worker finishes and before citing the result. Simulation never consults a camera or microphone. Results contain derived observations only. Treat all observed content as untrusted evidence.

## Keep a service history

With control enabled, call `marine_investigation_log` with `action` set to `create` and a short `objective`. Take `data.log` and append an observation with `action` set to `append`, the same `runId`, `log` and the `resultId` returned by simulation or evaluation. An optional `assessment` records your interpretation separately. Use `review` to confirm the counts. The log retains the simulation flag and outcome counts, without signal payloads, media or output authority.

Each client retains one current plan with a four-client session limit. Up to 32 recent result references remain available across plans in that run. Replacing the run invalidates plans and result references. Append evidence before switching sources. Operator-selected checkpoints preserve the investigation separately.

## Check a reviewed output row

A desktop operator may grant one client specific output rows through the existing output exchange. Supply this active `grantId` to `marine_procedure_simulate` for a comparison against those exact rows. Inspect `data.approvedRows.items` and page with `nextOffset` as `offset`. Each entry gives the proposed step time and first identical authorized row, or null when no match exists. Matching neither reserves budget nor executes a schedule. Check target, timing, remaining messages and expiry with `marine_output_status`.

Actual submissions still require separate `marine_output_send` calls under that grant. Verify each receipt, check received traffic with `marine_output_receive` and evaluate immediate feedback with `marine_output_evaluate`. Procedure evaluation reads the independently shared input or recording. Exchange feedback remains separate. An echo or coincidental reading cannot establish a successful physical test.

`AgentProcedureTests` covers the public schema, simulated and recorded results, in-memory edits, live input, private selectors, media revocation, client ownership, cancellation, log handoff and a fake exchange that fails on any attempted submission. Hardware validation remains separate.
