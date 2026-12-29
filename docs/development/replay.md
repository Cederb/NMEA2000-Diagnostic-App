# M6 · Record, replay and compare

[Board](board.md) · [Interfaces](contracts.md) · [Verification](verification.md)

The user should be able to diagnose a captured event on a disconnected PC. Replay uses the same analysis pipeline, with a different clock and no hardware access. Original recordings are always opened read-only. Keep raw source, derived interpretations and imported session history distinguishable.

### R01

**Stream legacy CSV.** Start from the [v1.1 recording format](contracts.md#v11-csv-contract). Parse quoted fields, doubled quotes, embedded line breaks, UTC times, invariant numbers, both frame types and empty fields. Read by column name. Use raw ID, flags, DLC and payload for decoding. Preserve input order for ties. Never treat descriptions as executable content or as a decoder selection.

Report bad headers, malformed fields, truncation, impossible lengths and contradictions with row numbers. If row boundaries are uncertain, stop at the last trustworthy row. If skipping a known bad row, emit a gap. Offer a strict mode. Mark backward elapsed time and clamp to the previous virtual time with a warning. A missing usable time requires an explicit fallback or rejection. Bound row size and index growth.

**Pass** header-only, the legacy 523-frame example, extra optional columns, mixed cultures, quotes, repeated timestamps, damaged row, final partial row and large generated logs. Detect a misleading PGN column and derive the correct value from its raw ID. Verify the input file hash is unchanged.

### R02

**Implement virtual time and seeking.** Construct a fresh analysis session with no adapter or automatic writer. Play, pause, step one record, change speed, cancel, stop and reach EOF. Schedule using elapsed recording time. Speed changes alter wall-clock pacing only. Feed ticks across gaps so stale events match linear analysis. Stop aging when paused or at EOF.

- For the first correct implementation, seek by resetting and rebuilding the prefix to the requested row or time. Advance generation and discard late updates. Define time seek to include every row at or before that time. Keep record step precise for ties.
- Compare event order, device bindings, partially assembled messages and measurements against a linear run. Only add bounded checkpoints after a correctness test proves the complete state can be restored.
- Document limits of reconstruction. A legacy log lacks prior claims, port errors, capture clears and omitted traffic. Regenerated health findings are conditional on what was recorded and the selected profile.

**Pass** Q16. Seek into a transfer, resume to one completion, seek backward and forward, cancel a long seek, pause during an outage and compare normal, slow and fast playback. Instrument a port factory that fails the test if reached.

### R03

**Build recording and replay controls.** Use a fake timeline to implement open, progress, play, pause, step, seek, speed, jump to event, cancel, EOF, close and export range. Show file path, virtual position, recording date, partial-input warnings and active profile. Display separate labels for pause display and pause playback. Live and replay sessions are mutually exclusive.

**Pass** users can open a log without a COM port, review a warning and close it without opening hardware. Prevent a live recording from being silently interrupted. Confirm a stopped file cannot be overwritten by an export to the same path.

### R04

**Plot bounded time series.** Accept any decoded numeric field, bus-load estimate, source/PGN rates and event markers. Add zoom, cursor readout, source comparison, units and a device-availability timeline. Preserve gaps, extrema and one-sample spikes when reducing a series to display width. Avoid interpolation across outages, reconnects and invalid samples. Keep raw storage limits explicit.

**Pass** a generated million-sample trace with a single spike, one gap and one invalid value. Render at most a small constant number of points per horizontal pixel per visible series, with a specified bounded cache. Demonstrate memory stability, comparative pan/zoom latency and proper reset after seek.

### R05

**Compare two sessions and export evidence.** Align sessions by elapsed time or a selected event. Match stable NAME with stream, instance and reference. Flag ambiguous address-only comparisons. Show added or missing devices, rate changes, highest load contributors and differences in health findings where both files contain sufficient evidence.

Preserve order in a raw time-range or filtered CSV export. Keep the original timestamps and elapsed context, document any explicit rebasing option and note partial transfers at range boundaries. Keep user-facing tabular exports safe for spreadsheet import. Never mutate the input.

**Pass** two logs with a moved device, one missing source, one timing regression and unrelated start times. Re-open the selected exported subset with R01 and verify the included frames byte for byte. Unknown identities are not silently joined.

### R06

**Add optional file rotation and fault windows.** Keep basic v1.1 recording available. Add time or size rotation, unique filenames, explicit disk limits, header on each segment and a session manifest describing sequence and known gaps. Implement an optional bounded pre-event ring with post-event capture, duplicate-trigger policy and visible truncation if history has expired. Use the same writer semantics as C01.

**Pass** split a known sequence at a boundary, join it and compare with the original. Trigger during rotation, overlap two triggers, then simulate disk full. No unexplained duplicates or missing accepted frames. If a post-event window is shortened, record why. No automatic deletion of previous logs.

### G06

**Deliver the offline workflow.** Wire play controls, plots, exports, comparisons and recording extensions. Run Q16–Q17 and the D05 scenarios with equal event inputs through live-shaped and replay sessions. Explicitly document irrecoverable v1.1 context. Demonstrate an intermittent source, jump to the incident, compare the plot and export supporting evidence. Proof must include zero driver access during replay and a responsive cancellation path on large files.
