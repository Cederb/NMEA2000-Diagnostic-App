# Interfaces for parallel development

[Plan](../DEVELOPMENT_PLAN.md) · [Board](board.md) · [Tests](verification.md)

F01 converts the proposed names below to C# under `src/Contracts/`. Document exact method signatures alongside the types. Workers can implement consumers against fixture objects without waiting for the producer. Keep the shared library small. Its first tests cover ownership, ordering, time, identity and fault propagation. Define stable envelopes for future work, defer optional details until the relevant gate.

## Data flow

```text
Live   Waveshare -> byte parser -> validated frame ──┬─> ordered recorder -> CSV
                                                    │
Replay CSV -> validated frame, no device access ─────┴─> single analysis session
                                                        ├─> frame statistics and raw ring
                                                        ├─> transport -> message -> fields
                                                        ├─> identities, stream rates and alerts
                                                        └─> immutable snapshots -> WinForms
```

The replay branch joins at analysis only. The session worker reads and orders frames. It first offers every valid CAN frame to the independent writer if enabled, then advances analysis. Avoid two consumers competing for items from one queue. Run analysis in order on the session worker initially. If measurements require another worker, give it its own bounded queue, explicit gaps and shutdown tests. WinForms alone updates controls.

## Boundary types

| Contract | Minimum shape and invariants | Provider and consumers |
| --- | --- | --- |
| `IClock` | `UtcNow`, monotonic `Ticks` and `Frequency`. Convert ticks to durations in one place. A virtual clock advances through silence. | F01, F02 fakes, C02, R02 |
| `SessionInfo` | Session ID, input kind, device identity if available, port, serial baud, requested mode, last successful configuration write, verification state, window start | F04 and C02 → UI and recorder |
| `IFrameSource` | Open, read bounded batch with cancellation or finite timeout, close, dispose. Query returns a typed result carrying queued bytes, driver flags and native error. Configure is a separate capability. | F04, X02 → C02 |
| `Frame` | Session ID, strictly increasing sequence, UTC receipt, monotonic timestamp, immutable adapter context, unsigned CAN ID, extended and remote flags, DLC, owned payload | F05 or R01 → C01 and analysis |
| `Header` | Priority, PGN, source and destination kind with optional numeric address. Preserve addressed 255 and global as distinct representations. No invented PGN on standard frames. | F05 → recorder and P07 |
| `Observation` | Kind, time, session, severity, code, detailed reason, affected stream, evidence sequence or range, exact count if known | F04–F06, C01, P07, D02 → UI, reports |
| `Message` | Transport, header, source binding epoch, first and last frame references, contributor references for interleaved streams, completion time, owned assembled bytes | P02/P03/P07 → decoders and rates |
| `FieldValue` | Stable field key, instance, raw bits, signedness, canonical value, unit, validity, reference type and bit span within message | V01–V04 → D02, V05, R04 |
| `DeviceSnapshot` | Identity and manufacturer, current address, bounded address history, binding epoch, last claim, last traffic, liveness, model, observed and advertised PGNs | P05 → P06, D01 |
| `Finding` | Rule and stream key, first and last occurrence, active/resolved/indeterminate state, severity, threshold and observation with units, count, evidence references, next check | D02 → D03, R06, X01 |
| `SessionSnapshot` | Session, generation, latest sequence, clock, counters, queue depths, capture health, recording, view rows and recent events. Immutable or copied, with bounded histories. | C02 and P07 → all views |
| `IAnalysisSession` | `Accept(Frame)`, `Observe(Observation)`, `Tick(time)`, `Reset(reason)` and `Snapshot()`. Same ordering for live and replay. | F06 and P07 → C02 and R02 |
| `IRecorder` | Start, nonblocking try-enqueue, request stop, completion result. Counters for accepted, written, pending and rejected. Distinguish flushed, incomplete and failed outcomes. | C01 → C02, R06 |
| `IView` | Stable ID, factory, apply snapshot, issue typed UI commands and dispose. Put WinForms-specific types in the UI layer. | L01 → F07, C03, P06, V05, D03, R03, R04 |

Separate port configuration writes from application transmissions. Keep transmission outside every passive interface. Use values and read-only copies across threads. Reusing the receive buffer must never change a queued frame, selected row, report or chart. Keep canonical values culture independent and format only at presentation.

## Session decisions

| Event | Required behavior |
| --- | --- |
| Start and connect | Begin disconnected with Silent selected. Open, configure and release partial resources on failure. Start a new session only on success. Report port open, configuration requested, traffic observed and verified settings separately. |
| Change mode | Serialize with frame handling. Save a new context only after a complete write. On failure roll back the selector without another write, keep the previous successful request and show an unverified state. Do not imply a CAN controller acknowledged a serial write. |
| Clear Capture | Increment display generation, reset live histories, counters, liveness, analysis and rate epoch. Keep the connection, incomplete serial packet, monotonic session sequence, recording queue and recording clock. Discard partial higher-level transfers and mark their boundary. |
| Start and stop recording | Place ordered boundaries between fully parsed frames. A partial packet belongs to the interval in which parsing completes. Stop intake into that recording, drain accepted rows, flush, then report completion. Retain the original fault even if saving succeeds. |
| Driver overflow or lost input | Emit an explicit gap with bounded evidence. Invalidate partial serial and transport state if continuity is lost. Count known losses separately from uncertain loss. Suspend device blame until a new healthy observation window. |
| Failed read or unplug | Preserve fault reason and native details. Cancel reading, stop recording, drain, dispose once and retire the session. A later connection starts fresh timing, device bindings and transport buffers. Keep prior history visibly separate. |
| Pause display | Freeze the presented snapshot. Continue capture, analysis, recording and loss indicators. Resume with the newest snapshot, showing if the selected frame expired. |
| Reset or seek replay | Cancel old work, increment generation, reset and rebuild state to the target. Reject late snapshots from a different session or generation. No adapter construction or implicit recording. |
| Close window | Reject new commands, request cancellation, close resources in order and await completion without blocking UI dispatch. A stalled destination must expose a timed warning and incomplete-log status. |

Use monotonic time for rate windows, age, timeout, elapsed recording and scheduling. Use UTC for audit timestamps. UI timers render the latest state. UI delay never changes the event order. Preserve the observed resolution of PC receipt timestamps in timing claims.

## Evidence and bounds

- The raw key is `(session, sequence)`. The stream key is `(session, binding epoch, source, PGN, destination kind/address, instance, reference where applicable)`. Multiple battery instances and true versus magnetic headings must stay separate.
- Identity starts as a provisional address binding. The same 64-bit NAME may move to another address. Retire the old binding and preserve its history. A new NAME at a reused address starts a new epoch. Unobserved metadata stays unknown. Do not attach stale product details to a new device.
- Initial proposed limits are 500 raw frames for display and 16,384 queued writer entries, matching v1.1. Each owner must document and test maximum active transfers, events, identities, graph samples and replay indexes. Report evictions. Unknown PGNs stay available without unbounded growth.
- Transport produces complete messages or explicit incomplete-transfer observations. A short known payload, unknown PGN or remote frame can remain valid raw evidence without producing a value or claim.
- Keep loss at the driver, serial parsing, transport and recording stages distinct. Recorder overflow can end logging while capture continues. Never count coalesced screen repaints as data loss.

## v1.1 CSV contract

```text
timestamp_utc,elapsed_seconds,adapter_port,serial_baud,mode,can_id,frame_type,remote,priority,pgn,pgn_description,source,destination,dlc,data
```

The line above lists column order. Emit quoted CSV fields, doubled embedded quotes, CRLF, UTF-8 without BOM, invariant decimals, UTC round-trip timestamps and six fractional digits for elapsed seconds. Preserve eight-digit hexadecimal CAN IDs with `0x` and uppercase, space-separated payload bytes. Follow [the existing CSV examples](../POWERSHELL_VIEWER.md#csv-format) and run the [legacy tests](../../build/Test-Recording.ps1).

Raw IDs, flags and bytes are authoritative for replay. Warn on disagreements with derived columns. Do not rely on translated labels. Keep standard and remote frames, unknown PGNs and short claims in the raw log. Blank fields and numeric zero differ. Repeat the header for each rotated file. A later optional versioned sidecar can preserve gap or clear events. Legacy CSV alone cannot reconstruct events that were never logged.
