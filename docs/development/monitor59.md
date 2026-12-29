# Preview 59 · Incident monitor

This page describes the original single-input monitor. See [the current flight recorder](../FLIGHT_RECORDER.md) for multi-input triggers, synchronized media and recovery.

Start a live input and open **Tools → Incident monitor…**. Select one active input, choose an existing private local folder, review the recording settings and choose **Arm monitor**. Start an ordinary recording separately if you need continuous evidence. The monitor works with or without a continuous recording.

Keep the application running and the computer awake. You may minimize the monitor. **Stop monitor**, closing the monitor, or disconnecting that input disarms the watch and finishes any pending event. An intentional stop never requests reconnection. Closing the monitor leaves normal recording and the live input running. A new monitor session always requires local arming.

## What triggers a capture

- **Input interrupted** covers a receiver error, a parser gap or a reported display queue overflow. An operator stop is a boundary only.
- **No messages** uses time since the last packet or arming, including a connection that has never received anything.
- **Source disappears** watches sources actually observed after arming. NMEA 2000, Yacht Devices RAW and J1939 use CAN source addresses. Other decoders use the equipment or source of a measurement, up to 1,024 sources. Address changes and intermittent devices can also cause this trigger. Choose a quiet interval longer than the expected reporting period and a pre-trigger window longer than the quiet interval.
- **Signal threshold** checks fresh, valid, confirmed readings with the exact selected metric and unit. Choose **Below** or **Above**. The battery voltage, coolant temperature and battery temperature values in the picker are editable examples. Confirm them against your equipment. **Refresh** adds currently decoded metrics for the selected input. An excursion triggers once until the reading returns to the acceptable side of the limit.
- **Capture now** starts a manual event. An event already collecting, a busy writer, or the cooldown period suppresses later triggers. Check the counters to see how many were suppressed. Cooldown begins at the end of the post-trigger period.

The monitor consumes the workspace's bounded live display stream, including reported gaps. Signal thresholds run on published snapshots, so very brief transients can be missed. Monitoring does not alter the independent full recording path. Recording files contain raw bus traffic and can contain sensitive data. This feature never starts, records or shares a camera or microphone.

## Overnight review

A unique `Watch-…` folder is created on each arming. It contains ordinary `Event-….marine` files and their matching `.index.json` files. Open an event in Marine diagnostics to inspect packets or use the [diagnostic timeline](timeline56.md). No bus traffic is fabricated when the window is empty. The event then appears in the summary as **No packets**.

The session displays counts, UTC times, disk consumption, quiet sources and the most recent events. On a normal stop, `summary.json` records the settings, aggregate counters and a list of trigger times, causes, event filenames and shortened windows. A shortened capture can result from arming shortly before an event, a capacity limit or stopping early. If Windows closes unexpectedly, a pending in-memory window and the final summary can be lost. Completed event archives remain independent of the summary.

Each rolling window is bounded to 65,536 rows and a 16 MiB packet cost estimate. A collecting event holds up to twice those bounds including its pre-trigger rows. At most one immutable event is written at a time. The disk budget is per arming and has a 512 MiB free-space reserve. A preflight size check includes space for index and summary metadata. A write failure, the session budget or the 512-event limit halts new captures. No automatic pruning or overwrite occurs. Check the error and folder before arming another watch.

## Reconnection and agent access

**Reconnect on failure** defaults to off. Only a terminal receiver failure can trigger an attempt. A quiet device alone does not reopen a connection. Retries are limited to three per arming with delays of 2, 5 and 15 seconds. Only the original receive-only TCP, UDP or serial connection is eligible. CAN adapters, Modbus register sessions, polling, active output and manual stops are excluded. Starting a receiver clears any previous desktop share.

A desktop MCP client with an active share can read aggregate incident status in `marine_status`. The summary contains no raw packets, source labels or paths. It grants no monitor controls or file access.

## Tests

`IncidentMonitorTests` checks pre/post windows, suppression, packet order, empty sessions, device expiry, independent recording, loss markers, retry bounds, low disk space, the session budget and operator stop. The live test uses UDP loopback with generated headings. No physical input or output was exercised.
