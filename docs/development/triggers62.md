# Preview 62 · Advanced incident triggers

Use **Tools → Incident monitor… → Edit rule…**. Choose the active inputs in the monitor. The monitor can use one advanced rule alongside its simple interruption, silence, source and threshold checks. Each enabled simple check can also independently start a capture. To isolate an ordered test, deselect unrelated checks.

## Reproduce a voltage dip followed by lost heading

1. Choose **In sequence** and enter **900** in **Within (ms)**. The default first condition looks for a fall in `battery.voltage` of at least 2 V within 200 ms. Select the intended power network and signal when several batteries are present.
2. Select **+ Add** and change the second condition to **Missing PGN**. Enter PGN **127250**, window **500** and the heading network. Set the source address if known. This checks for a source that previously reported the selected PGN during monitoring.
3. Use **Validate**. **Test recent packets** runs the draft on a snapshot of up to 4,096 recent display packets across the workspace. It uses a fresh standard decoder, and excludes media, receiver selections, monitor cooldown and physical output. Gaps and rejected packets reset evidence. The test stops at the last packet. Sparse history, custom definitions and different input selections can affect results.
4. Choose **Save as…** to make a local JSON file. **Use rule** returns to the monitor. Confirm input selection, media permissions and recording limits before choosing **Arm monitor**. Choose a pre-trigger interval long enough to show both conditions and their preceding context.

These numbers are examples. Check reporting rates and tolerances against the installed devices. A missing PGN after a voltage drop warrants investigation. Confirm the cause independently.

## Match conditions

| Condition | Behavior |
| --- | --- |
| Below / Above | Strictly below or above a threshold in the stated unit. Hold requires a later matching observation. |
| Fall / Rise | Magnitude of change over any pair of samples of the same signal within the window. For 2 V over 200 ms enter 2 and 200. No interpolation. |
| Difference | Absolute difference between fresh readings with a common metric and unit. Set the maximum timestamp skew. Select network and signal IDs to compare two devices on one bus. Heading, course and wind angles in degrees wrap at north. |
| Missing PGN | Watch each established network and source for silence at or beyond the selected timeout. NMEA 2000, Yacht Devices RAW and J1939 extended frames are supported. |
| Repeated address claim | Detect an additional PGN 60928 with the same eight-byte NAME on the same network. A request or address change may cause this. |
| Sound or tone | Normalized peak from 0.001 to 1 in an authorized 100 ms microphone block. Require a dominant frequency within ±25 Hz of a target from 30 to 7,900 Hz, or enter zero for any sound. |
| Brightness change | Absolute change in average luminance across the center of the image from the first authorized frame after arming or a gap. Camera exposure changes can also trigger it. |

Metric, unit, network and signal ID are exact, case-sensitive matches. Leave network and signal ID blank for any source of a metric. With multiple senders on a difference input, the latest matching reading is used. Specific signal IDs remove that ambiguity. The signal picker uses currently decoded data. Invalid, stale and tentative measurements cannot satisfy numeric conditions. A media rule requires explicit capture of the corresponding active preview at arming.

- **Any condition** fires when a condition becomes true. A persistent condition does not mask a different condition.
- **All together** requires every condition to be active at the same time. A repeated address claim is active for one evaluation.
- **In sequence** requires distinct rising events in the listed order before the total sequence window expires. Use **Up** and **Down** to reorder. Late, corrected media timestamps cannot advance the sequence backwards.
- **Hold for** debounces numeric and media readings. **Fresh for** limits the permitted interval between observations. **Hysteresis** allows a triggered value to return toward normal by the specified margin before resetting. A 0.5 V margin with a below-11.5 V trigger resets at 12 V. **Rule cooldown** suppresses new matches within the chosen period after a match. The incident monitor separately limits overlapping events and applies its own cooldown.

## Portable JSON

A rule contains observations only. Importing it does not arm a receiver, share media or transmit. Review all conditions and sensitive network or signal names before use or sharing. The following file matches the example with no source restrictions.

```json
{
  "version": 1,
  "join": "sequence",
  "sequenceMs": 900,
  "cooldownMs": 0,
  "conditions": [
    {"kind":"fall","metric":"battery.voltage","unit":"V","limit":2,"windowMs":200},
    {"kind":"missing","pgn":127250,"windowMs":500}
  ]
}
```

Use `any`, `all` or `sequence` with 1–8 conditions, at least two for a sequence. Supported kinds are `below`, `above`, `fall`, `rise`, `difference`, `missing`, `claim`, `tone` and `light`. Optional strings `network`, `signal`, `peer` and `peerSignal` select inputs. A difference requires two distinct networks or two pinned signals. Optional `address` is 0–253 for a missing PGN or repeated claim. `frequencyHz` defaults to zero. `windowMs` defaults to 1,000, `sequenceMs` and `freshMs` to 2,000, and `holdMs`, `hysteresis` and `cooldownMs` to zero. All intervals are at most one hour. Unknown fields, duplicate keys and documents over 32 KiB are rejected.

Each condition tracks up to 128 numeric signals, 512 samples per rate history, 512 source timers or 1,024 claimed names. Pin inputs to reduce ambiguity on large networks. Recorder timestamps, dropped packets and media buffering can affect timing. Verify incidents against the original recordings. Automated `FlightTriggerTests` cover state transitions, ordering, gaps, mixed networks, generated microphone and camera samples, JSON validation and graphical editing.
