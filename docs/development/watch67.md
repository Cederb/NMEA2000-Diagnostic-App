# Preview 67 · Background recording and recovery

Use the [unattended monitoring dashboard](watch-window67.md) to create a dedicated watch. One worker manages one to sixteen independent passive receivers. It remains active while the dashboard is closed or the application is in the tray. It runs inside the Windows application and ends when the application exits.

## Recording boundaries

Each session uses a fresh `LongWatch-…` folder on a local disk. The worker takes packets from its own receivers before chart rendering or analysis. It never uses the foreground recording writer or a shared MCP grant. It cannot issue diagnostic requests, poll Modbus registers, transmit simulations or enable a camera or microphone. Use the [incident monitor](storage61.md) for event-triggered media.

The supported paths are passive serial, TCP and UDP inputs, monitor-only Modbus, receive-only CAN gateways and CAN drivers that support a silent request. USB CAN configuration may send setup commands to the adapter itself. Verify the actual firmware and gateway mode independently. The application's silent request cannot certify electrical behavior.

Each receiver uses a bounded queue. During sustained overload a queue can overflow even while the application is minimized. The receiver reports dropped packets and records a gap when it can write again. Review the gap markers and input counts before relying on any interval.

| Dashboard value | Meaning |
| --- | --- |
| Received / saved | Counts for this arming. Saved packets remain counted after an older file expires. Finalization closes outstanding writes. |
| Files / expired | Closed segments and segments removed under the opt-in retention policy. The open segment becomes available for replay after it closes. |
| Bytes | Retained recording data and closed-file indexes. A recently queued packet can still be waiting for disk. |
| Gaps / dropped | Interruption markers and packets lost at a receive queue or rejected after a recording failure. One marker can cover multiple packets. Check any final discrepancy between received and saved. |
| Time remaining | Estimate from recent serialized packet throughput, space beyond the system reserve and the remaining session budget. A sustainable rolling set or insufficient data can leave this estimate unavailable. |
| Quiet | No packets for the configured interval. Silence does not cause a reconnect. |
| Retries | Reopen attempts for a receiver that reported a terminal failure. A successful reopen still needs fresh data to establish recovery. |

Timestamps use UTC. Local elapsed-time counters drive rotations and retries independently of wall-clock changes. A gateway can supply its own timestamps. Check packet clock notes and corroborating data before interpreting differences between inputs. The summary keeps the latest 128 closed interruption intervals and any active intervals. The background health counters remain separate from the desktop's foreground analysis.

## Segment and storage policy

- Time rotation starts at the first row in a segment. A quiet receiver does not generate empty recordings. Rotation happens at the first of the configured duration, the byte limit or 500,000 rows. Each closed `Segment-….marine` file has a matching `.index.json` and independent run identity. A fast-packet message can straddle two files. Inspect adjacent segments when investigating a boundary.
- A session reserves 512 MiB of free disk space and budgets 1 MiB for metadata. It checks free space periodically, accounting for queued bytes. Unexpected changes by other programs can still interrupt writes. A low reserve, a reached budget or a failed write stops recording. Inspect the error and the saved prefix.
- **Keep latest** permits retirement only of file pairs committed during this arming. The worker closes a new segment before checking the previous pair's length, index fingerprint and packet digest. A changed pair stops pruning. Leave room for the retained set plus the next segment. Independent copies of critical recordings belong outside this session folder.
- `summary.json` is replaced atomically about every five seconds and at normal stop. `health.jsonl` records starts, opens, commits, periodic counts and stops. It retains a rolling journal up to 384 KiB. Network names, traffic, gateway messages, configuration files and local paths can be sensitive.

## Interruptions and recovery

Only a receiver failure starts the selected bounded reconnect policy. The delay and maximum attempts apply per input and arming. Other receivers continue when one fails. A deliberate stop cancels pending retries, requests receiver shutdown, drains queued packets and closes the last segment. A watch ends if all inputs are offline with no retries remaining.

**Keep the computer awake while recording** requests system wakefulness for this worker thread only. It releases that request at shutdown. The display can turn off normally. Power loss, OS shutdown, forced sleep, lid behavior and device power management still require field tests.

After an interruption, automatic resumption uses a new folder. To recover the previous folder, stop any watch there and choose **Recover session…**. The worker checks the journal lock and the most recent segment. If packet rows reached an unclosed segment, recovery writes a new `Recovered-….marine` and index and keeps the original files. Review interruption markers and timestamps. A crash can lose queued data or the final writes. The completed-segment listing returns up to 4,096 recent entries.

## Verification

`LongWatchTests` uses generated packet rows, temporary folders, a simulated storage clock, TCP and UDP loopback. It checks passive input validation, time and size rotation, disk forecasts, reserve and budget enforcement, scoped retention, protection of changed files, recovery of a partial segment, rejection of recovery while running, quiet intervals, a closed TCP connection, a successful retry and cancellation of a pending retry. No physical devices, Windows startup changes or sleep settings are required. Validate the final PC, storage device, silent modes, retry behavior and a full overnight shift before unattended use.
