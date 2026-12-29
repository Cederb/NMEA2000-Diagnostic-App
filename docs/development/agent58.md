# Preview 58 · Measure equipment responses with an agent

Use [MCP setup](../MCP.md) to choose between an offline recording and a shared desktop. In a client with prompts, choose `validate_equipment`. The prompt describes how to plan an observation, evaluate a time window and document the uncertainty. It does not open a device, authorize output or start a test.

## Reproduce the heading and alarm example

The generated recording in `dist\Heading-delay` contains 12 seconds of heading packets, instrument images and sound. Keep the index and media companion beside `Heading.marine`. The desktop [timeline walkthrough](timeline56.md) covers the same observations.

For a local MCP client, choose the [Windows executable](../CSHARP_PREVIEW.md) as the command. Use absolute paths in these arguments. The last two arguments are optional and require an existing report directory.

```json
["--mcp", "--capture", "C:\\examples\\Heading-delay\\Heading.marine", "--media-video", "--media-audio", "--report-dir", "C:\\examples\\reports"]
```

1. Call `marine_open` with `{"source":"captures"}` and copy its `runId`. Call `marine_seek` with that ID and `seconds` set to 5.1. Use `marine_signals` with `{"metric":"navigation.heading"}` and keep the returned `signal` and `network`. Check the unit is degrees.
2. Call `marine_test_evaluate` with the first example below. Replace capitalized references with the IDs from this run. The first matching packet is 46 at 4.500 s. The reported `offsetMs` of 400 is relative to the window start at 4.100 s.
3. Call `marine_media_status` to check permission and copy `data.streamId`. Check `marine_media_health` and use `marine_media_at_packet` with both IDs, the network and packet 46. The covering audio and preceding video each start at the packet time.
4. Call `marine_media_event` with the second example. The first matching 880 Hz block is 49 at 4.800 s. Subtract the bus observation's `observedUtc` from the event's `sampleUtc`. The difference is **300 ms**. Bus and media sequences are independent. Compare UTC timestamps even when the sequence numbers happen to align.
5. For confirmation, call `marine_media_frame` or `marine_media_audio` with both IDs and `afterSequence` of 48. Check the returned sequence. Use one audio block to isolate the onset. At 4.500 s the instrument still shows 84°. At 4.800 s it shows 90°. These delays were generated for the example.
6. To retain the bus verdict, call `marine_test_log` with the first example plus `"requestId":"heading-90"` at the top level. `marine_test_results` lists the recorded check. With a report directory, `marine_report` includes one numbered result in its redacted HTML. The audio comparison is a separate observation. Add it to the private desktop report manually if needed.

```json
{
  "runId": "RUN",
  "checks": [
    { "signal": "HEADING", "rule": "value", "expected": 90, "tolerance": 0.1, "windowMs": 1000 }
  ]
}
```

```json
{
  "runId": "RUN", "streamId": "STREAM",
  "kind": "tone", "threshold": 0.1, "frequencyHz": 880, "windowMs": 1000, "seconds": 5.1
}
```

## Response rules

For a bus observation use 1–16 checks, each with a `signal` reference, `rule` and `windowMs` of 1–180,000. Optional `endAgoMs` of 0–180,000 moves the end back from the cursor. A check reads the retained packet history, up to 4,096 packets across all inputs. Reopen or seek closer to the event when coverage is incomplete.

| Rule | What qualifies |
| --- | --- |
| `value` | One valid reading within the absolute `tolerance` of `expected`, in the selected signal's unit. Use both numeric arguments only for this rule. |
| `alarm` or `clear` | At least one valid reading with the corresponding alert state. Select an alarm-capable signal. |
| `silence` | An established signal with no updates inside a covered interval and continuing traffic on its input. |

A value match only shows that the target was reached. It cannot establish stability or cause. Inspect `outcome`, `reason`, `samples` and timing. A gap, rejected packet or incomplete history may make the check inconclusive. Keep any known simulation origin with the result. Imported traces can contain generated data even when the source is labeled replay.

`marine_test_evaluate` works read-only. `marine_test_log` requires control and evaluates again, so keep replay paused. Reuse an identical request on retry. A different check needs a new request ID. Each run can hold up to 256 logged checks. Save results before switching runs. In a shared desktop, reopen [Service report](report60.md) after logging to refresh the snapshot.

## Media events and approved output

- A media event checks 200–5,000 ms of one authorized track, up to 128 samples. The threshold is 0.001–1. For `tone` it is normalized peak amplitude. Optional `frequencyHz` accepts 30–7,900 Hz with a ±25 Hz allowance. For `brightness` the threshold is the absolute change from the first center-region reading in a continuous segment. Verify the image or sound. Exposure shifts and unrelated tones can trigger a match.
- Inspect `gap` and `clipped` even on a detection. `waiting`, `incomplete` and `no_match` cannot establish a hardware failure. Timing reflects stored corrections, frame intervals, 100 ms audio blocks and host clocks. A measurement of physical latency needs independent calibration.
- For an [approved interactive output session](../MCP_OUTPUT.md), keep the same client and grant. Use `marine_output_receive` to obtain a response signal reference. Call `marine_output_evaluate` with `runId`, `grantId`, the latest submitted `requestId`, `signal`, `windowMs` of 1–60,000 and the rule fields at the top level. The window starts at submission. Wait for a complete result before sending a follow-up. Feedback is sampled. A possible echo or insufficient evidence can yield an inconclusive verdict. Output evaluation does not log, transmit or retry.

## Verify the portable build

Run `.\build\Test-McpDesktop.ps1` in the application directory. It creates synthetic recordings, checks the local desktop bridge and calls `Test-McpMedia.ps1 -Workshop` against the portable server. The checks include packet 46, audio block 49, the 300 ms difference and one numbered HTML outcome after an identical retry. No physical input or output is needed.
