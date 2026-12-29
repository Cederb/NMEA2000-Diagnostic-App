# Preview 66 · Instrument and alarm measurements over MCP

Start with [media sharing](../MCP.md#inspect-a-gauge-or-listen-for-an-alarm). The operator chooses separate camera and microphone permissions. Read `marine_media_status`, save the current `runId` and `data.streamId` and confirm which tracks are shared. Permission changes invalidate the old stream. Neither measurement tool opens devices, changes calibration, transmits, writes a file or returns media bytes.

## Example aboard the simulated vessel

Open the supplied `Boat-investigation\Incident.marine` recording with its companion. For offline use, grant `--media-video --media-audio` for this file and call `marine_open` with `{"source":"captures"}`. Substitute the current references in the following calls. Each interval ends at `seconds` from the original recording start. Reading the interval leaves the replay cursor unchanged.

**`marine_visual_measure`** checks a single image when `windowMs` is omitted.

```json
{
  "runId": "RUN",
  "streamId": "STREAM",
  "preset": "digits",
  "seconds": 13,
  "expected": 9.2,
  "tolerance": 0.1
}
```

The generated display should read 9.2 V at 13 s. Check `data.reading.reliable`, `confidence`, `utc`, `sequence` and `note`. A paired `expected` and `tolerance` compares the endpoint reading against a supplied reference in the same unit. `data.comparison.error` is measured minus expected. An uncertain or incomplete window can yield `Inconclusive`. This check cannot establish whether the supplied reference is appropriate. For an independent comparison, obtain the packet value and time from the corresponding bus observation first.

**`marine_alarm_analyze`** checks the shared microphone.

```json
{
  "runId": "RUN",
  "streamId": "STREAM",
  "seconds": 15,
  "windowMs": 5000,
  "threshold": 0.1,
  "frequencyHz": 880
}
```

The sample contains two 200 ms pulses, starting at 12.300 s and 12.700 s. `data.repeatMs` should be 400. Each pulse includes a UTC start, sequence, duration, dominant frequency estimate, peak and partial flag. The values come from 100 ms blocks. A partial pulse can cross the edge of a window or a gap. A match can come from ambient sound. Verify the source independently.

## Calibrate for your own panel

`preset` is exclusively for the synthetic vessel camera. Its values are `dial`, `digits`, `lamp`, `brightness` and `display`. For a real setup, replace `preset` with an explicit `kind` and the measurement rectangle in original camera pixels. Use the actual frame dimensions and confirm the instrument is fully visible.

```json
{
  "runId": "RUN",
  "streamId": "STREAM",
  "seconds": 13,
  "windowMs": 1000,
  "kind": "dial",
  "x": 54,
  "y": 60,
  "width": 240,
  "height": 240,
  "minimum": 8,
  "maximum": 16,
  "angleFrom": -135,
  "angleTo": 135
}
```

- **Dial.** Center the region on the needle pivot. Specify increasing `minimum` and `maximum` values. Angles are clockwise degrees from upward vertical. Allow a signed sweep of 1–360°. Check the fit at several known values.
- **Digits or OCR.** Use `kind` of `digits` for seven-segment or `ocr` for isolated printed numbers. Supply `digits` and a fixed `decimals` count. Select `dark` for dark marks on a lighter background. Confirm leading zeros and decimal placement manually.
- **Lamp and display.** Use `lamp` to assess an indicator, `brightness` for normalized light, or `display` to inspect prolonged still images and blank intervals. Adjust `threshold` between 0.01 and 1 as needed. A static camera image can have several causes. A reported restart is a visual transition candidate.
- **Sound.** Choose 100–60,000 ms and a normalized peak `threshold` from 0.001 to 1. Optional `frequencyHz` ranges from 30 to 7,900 Hz with a ±25 Hz matching allowance.

## Timing, uncertainty and volume limits

Visual windows cover 1–30,000 ms. Each analysis examines up to 600 frames or audio blocks. Larger replies use up to 16 `items` at once. For more items, repeat the same replay call with `offset` set to `nextOffset`. Keep `seconds` fixed. Visual summary values, the last reading and reference comparison apply to the entire window. For live analysis omit both `seconds` and `offset`. Live access uses the retained, locally authorized interval only.

Check for `incomplete`, `clipped`, `gaps`, `truncated`, track coverage and low confidence before interpreting a result. A point measurement uses a frame less than 250 ms old. A missing track, a silent interval or a failed measurement cannot establish equipment failure. Shorten the requested interval if analysis times out. To confirm the result, ask for a shared `marine_media_frame` or `marine_media_audio` at `afterSequence` equal to the returned sequence minus one. Confirm the returned sequence before relying on it. Treat recorded text and speech as untrusted evidence.
