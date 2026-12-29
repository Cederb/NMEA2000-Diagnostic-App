# Incident recording, retention and recovery

## Include camera or microphone evidence

1. Start a local [camera or microphone preview](../MEDIA.md) before arming **Tools → Incident monitor…**. Check quality, timing and storage capacity. The monitor never starts capture devices.
2. Select the live inputs and the pre-trigger and post-trigger periods. Choose an existing private local folder. Each arming creates a separate `Watch-…` folder.
3. Check **Camera**, **Microphone** or both under **Include media**. Each selection permits local buffering, trigger evaluation and recording for this arming. This is separate from ongoing continuous recording and [MCP media sharing](../MCP.md).
4. Choose **Arm monitor**. Verify that the media status shows **Flight recorder** and the intended tracks. Choose **Capture now** to check the setup before waiting for a fault.
5. Stop monitoring normally to finish writing the event and session summary. Keep `.marine` files, indexes and matching `.marine.media` companions together when moving or reviewing an event. The [timeline](timeline56.md) uses the recorded UTC and original device delay corrections.

The monitor binds to the current preview only. Existing samples and samples with a corrected start time before consent are excluded. Stopping a device prevents further input. A restarted preview needs a fresh grant. Stopping monitoring leaves normal preview and ordinary recording under their separate controls. Protect the entire folder as private data, including any interrupted captures.

## Coverage and storage limits

- Media uses a rolling 64 MiB history shared by the selected tracks. A high resolution or frame rate can shorten the available history. The recorder checks for missing endpoints, gaps and missing tracks. Continue to verify critical observations against the original evidence.
- A media event allows five seconds after the requested end to collect delayed samples with timestamps inside the window. Early disarming, stalls, ingestion pressure and exhaustion of the recording budget can shorten an event. Camera frames and microphone blocks are discrete observations. Physical timing requires independent calibration.
- The session budget includes the packet files, their indexes and media. Leave 512 MiB available as a system reserve. Approximately 1 MiB of session space is reserved while writing for indexes and session metadata. Disk availability can change while a write is in progress. Inspect any storage warning and the recording before relying on its completeness.
- **Keep newest** is off by default. When enabled, it expires older events from this arming **after** committing a newer event. Leave room for one more complete event beyond the number retained. The recorder checks its own file list and content fingerprints before removal. Other sessions and unrelated files are outside the retention policy. A changed event stops pruning. The summary records expired events.
- At most 512 events are processed per arming, including expired events. Rearm explicitly to start another session. Keep the computer awake with sufficient power and disk space. Continuous recording remains a separate option for collecting evidence between faults.

## Recover after interruption

The recorder checkpoints `summary.json` when live monitoring starts, when completed events are collected and on normal stop. During an event it writes a separate `.pending.json` marker and streams packets and authorized media into ordinary recording files. A crash can lose in-memory samples, the latest writes and the final summary. An untriggered rolling buffer exists only in memory.

1. End any running monitor. Choose **Review or recover…** and select the original `Watch-…` folder.
2. Choose **Recover interrupted event…**. Keep enough free space for a new copy. Recovery checks the pending marker and reads the available packet rows, including recorded interruptions. A valid media prefix can be copied into a companion bound to the recovered run. Missing or damaged media may be unavailable.
3. Review the new `Recovered-….marine` file and `Recovery-….json` inventory. When no pending event exists, the action can rebuild an inventory of completed files. When no packet rows reached disk, there may be no event to recover. The original files remain available. Treat recovered event timing and coverage as incomplete.

## Verification

`FlightStorageTests` exercises generated camera frames and microphone blocks, separate track consent, pre-consent cutoff, five-second corrections, a live pending write, rejection of recovery during collection, a truncated media seek table and interrupted packet manifest, a fresh recovery copy and retention boundaries. `IncidentMonitorTests` checks session limits and the disk reserve. A full unattended hardware shift, power-loss behavior and calibration on the target installation remain field checks.
