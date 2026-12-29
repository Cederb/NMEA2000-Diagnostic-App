# NMEA 2000 Diagnostics · UI review and development plan

**25 December 2026 · Windows C# preview 2.0.0-preview.1 · Proposed work**

**Implementation update** — [Preview 2 results](development/preview2-results.md) track delivered changes and open field checks. The findings and screenshots below describe the previous build.

[Current app guide](CSHARP_PREVIEW.md) · [Interactive Health concept](ui-review/incident-concept.html) · [Previous verification results](development/preview-results.md)

## Recommendation

Keep the WinForms shell, passive capture engine and nine expert views. Start with **safe resizing and readable tables**. Then make the common investigation a short round trip from a warning to the affected device, signal and original bytes. Use the resulting workflow to decide which new functions earn space on screen.

The preview already answers a hard question. It can tell that one heading source has gone quiet while another still sends the same PGN. Today the operator has to reconcile a healthy-looking source count, an internal warning name, multiple clocks and a shrinking table to establish that. Improving this path benefits live observation, Demo and replay at once.

## What was evaluated

I ran the production WinForms controls off screen with default settings, exercised all nine views, followed a Demo alert to its frame and decoded value, then exported the 500 retained frames and reopened them for playback. I reviewed the capture, diagnostic, display, report and comparison code. The screenshots use synthetic data only. There was no physical adapter, vessel trial or user study.

**Fully visible data rows** measured with `DataGridView.DisplayedRowCount(false)` after layout. Sizes are outer window pixels. The two processes used native 144 DPI and virtualized 96 DPI. Counts are snapshots, limited by available records. For example, the replay sample only had six streams at this point. It also omitted the early address claims.

| Window | DPI | Mode | Devices | Streams | Live data | Raw traffic |
| --- | ---: | --- | ---: | ---: | ---: | ---: |
| 950 × 640 | 144 | Demo | 0 | 2 | 0 | 0 |
| 1100 × 700 | 144 | Demo | 4 | 6 | 5 | 4 |
| 1100 × 700 | 144 | Replay | 2 | 4 | 2 | **1** |
| 1320 × 840 | 144 | Demo | 4 | 12 | 10 | 10 |
| 1320 × 840 | 144 | Replay | 4 | 6 | 8 | 8 |
| 1100 × 700 | 96 | Demo | 4 | 10 | 8 | 8 |
| 1100 × 700 | 96 | Replay | 4 | 6 | 6 | 6 |

### P0 · Health can throw at the supported minimum size

Reproduced twice in the review harness at 150% scaling. With Demo running, visit the views at 1100 × 700 and again at 1320 × 840, ending on Health. Shrink to 950 × 640. Visit Overview, Devices, Sources, PGNs, Streams, Live data, Graphs and Raw traffic, then return to Health.

`InvalidOperationException` reported “No room is available to display rows.” The call path was [DiagnosticViews.Navigate](../src/Views/Snapshots/DiagnosticViews.cs#L114) → [HealthPage.Render](../src/Views/Health/HealthPage.cs#L103) → [RecordPage.SetRows](../src/Views/Snapshots/RecordPage.cs#L205). The shared grid restores the scroll position when it has a handle and data, even when it lacks room to show a row. Check `SelectWhere` for the same risk. A packaged-process crash was not independently tested. **Use a larger window in the meantime.**

![At the minimum size, Tools, Graphs and Inspect device each take an extra line. Live data has sixteen records and zero complete rows.](ui-review/current-minimum.png)

### P1 · The action bars consume most of the working area

At 1100 × 700 in replay, the Raw traffic grid measures 1044 × 107 pixels. Its columns require 1218 pixels. The playback bar, a line for Reset alone, the action buttons, fixed inspector and two status lines leave one complete frame out of 54. Its payload is clipped. Devices needs 1418 pixels in the same width, with space for four of six inspector lines. Resizing by width alone misses both problems.

![Paused replay with a single complete row, truncated payload and partial second row](ui-review/current-replay.png)

### P1 · The right evidence exists, but it takes work to read

With the default profile, about 14 seconds into Demo, **Coastal GNSS at source 15** stops sending heading and position. Its streams exceed their 500 ms deadlines before the 10 s source inactivity timeout. Four active sources and two overdue streams can both be correct.

In this run, selecting PGN 127250 and using **Frame** found **#629**, with bytes `8B 85 7B FF 7F FF 7F FC`. **Value** showed the last valid heading of 181.174984° true. Source 35 sent **seven more headings** over the next 710 ms. Source 15's last position was #630 at the same displayed millisecond. That narrows the next check to traffic and address history for source 15. It cannot establish a hardware cause.

![Current Health selection showing two missed streams, a session event, the threshold and a separate duration](ui-review/current-heading.png)

The selected row shows local time while the detail pane uses UTC. The 710 ms since the last update and 109 ms since the finding started are different measurements. The list truncates both reasons, and Frame wraps onto a separate line. A new warning can leave the earlier Connected event selected. Keep that focus stability and provide a clear way to open the newest warning.

**Try the [interactive concept](ui-review/incident-concept.html)** using the local file. Choose Heading overdue, inspect #629, compare both sources, narrow to source 15, return to the finding and select Position overdue. Try the compact layout. The concept illustrates this one investigation with a fixed two-second excerpt. The script parsed and all 46 displayed frames matched the export. Browser rendering and keyboard behavior still need a visual check. The production implementation would use native controls and the existing diagnostic results.

## Functional assessment

| Task | Preserve | Main improvement |
| --- | --- | --- |
| Start a session | Disconnected start, Demo, Waveshare controls and offline CSV | Offer three clear entry actions. Show port settings only when relevant. Keep requested mode and verification status visible during capture. |
| Find trouble | Overview load and rates, per-stream deadlines, recovery and capture-gap handling | Make Overview findings selectable. Separate open issues from routine events. Use readable titles, a next check and an explicit unknown state during gaps. |
| Identify a sender | Device NAME and address history, product information, source and PGN statistics | Link **device → addresses → streams**. Explain missing identity when claims predate the recording. Keep anonymous sources separate until evidence supports a match. |
| Inspect measurements | Decoded units, validity, extrema and exact contributing bytes | Show a useful precision per field, freshness and reference together. Distinguish stale last-good values, unavailable fields and absent traffic. |
| Inspect packets | Filtering, pin, freeze, follow, copy, export and configurable columns | Label active filters, keep payload readable and restore investigation context after a jump. Surface retention and subset limits before export. |
| Compare and replay | Seek, step, Health time jump, plot markers and common-interval CSV comparison | Mark incidents on the replay bar. Limit automatic plot comparisons to compatible quantities and references. Show the measured interval and identity confidence in comparison results. |
| Collect evidence | Ordinary CSV, triggered archive, manual incident marker, printable report and default redaction | Make writer states and failures persistent. Replace the Yes/No privacy question with named choices and a preview of included content. |

The [catalog](../src/Catalog/README.md) provides 66 PGN labels and 13 sensor PGN decoders. Unrecognized payloads remain useful in Raw traffic. Graphs sample display updates. They retain up to 4096 samples for each of 128 series and can miss short changes. A replay seek starts a new display history. For exact evidence, use original frames.

## Proposed interface

### Give the data the available height

- **Session strip** — Keep the navy and teal identity. Replace the tall banner and duplicate status text with a compact source label, mode, recording state and primary session action. Reserve a persistent warning area for capture gaps and writer failures. Routine file or filter messages must leave faults visible.
- **Navigation** — Retain Ctrl+1–9 and the existing view order. Keep the active view and Health count visible. Move overflow into one keyboard-accessible menu before a second line forms. Keep **Disconnect**, **Stop recording** and **Pause replay** visible in their relevant modes.
- **Working area** — Measure available height after DPI scaling and font layout. Keep one search or filter line with explicit labels, a summary such as “Source 15 · PGN 127250”, and a way to clear it. Move secondary actions to a menu. Collapse the inspector to a summary when space runs low. Allow a resizable side inspector at larger widths.
- **Tables** — Prioritize time, source, PGN and payload for raw frames, and measurement, value, state, age and source for live values. Use tabular digits, right-align numeric cells, use fixed-width hex and keep units next to the value. Preserve saved widths, the column chooser and a reset-to-default action. Keep full precision in the inspector and export.
- **Visual language** — Use teal for selection and primary actions, amber for overdue data and red for faults that need immediate action. Pair each with a word or symbol. Respect system high contrast and dark mode. Keep selection distinct from severity. Use a single clearly labelled time basis per session across grids, details, graphs and reports. Offer local time or UTC. Preserve UTC in the CSV.

### Make a finding explain itself

1. **Overview** opens with Demo, Open CSV and Connect when idle. During capture it prioritizes outstanding issues and capture integrity. Make each issue a focusable link. Show the named source, signal, last update and limit. Keep rates, load estimates and busiest senders as supporting information.
2. **Health** opens the selected finding. Group open, resolved and indeterminate findings separately from session events. Keep a capture fault visible across filters. Display “Heading overdue · Coastal GNSS · Source 15”, the last valid value **181.2° true**, the update age **710 ms** and the limit **500 ms**. Put finding duration, PGN, rule and raw precision in details. Use actual timestamps for peer activity. Mark gaps as unknown.
3. **Inspect frame** temporarily locates the exact evidence. Show why filters or Follow changed. Let **Back** restore the page, selection, scroll, filter, pin, freeze and Follow state. If evidence aged out of the default 500-frame history, offer the matching recording where available. Never substitute a different frame silently.
4. **Replay** can jump to an issue today. Add previous/next finding, labelled gap markers and a visible seek-in-progress state. After a seek resolve by recording identity, time and row order. Discard stale selections when the session changes. Keep display freeze and playback pause independent.
5. **Share** offers **Redacted report** by default and **Private report** as an explicit choice. Preview the included identifiers, locations, free text and values by category. Explain that raw CSV and archive files can contain locations and identities even if the report is redacted.

## Delivery sequence

Each row is a proposed independently reviewable change. Estimates are engineering effort for the current team to calibrate after A1. They include focused automated tests. Hardware work and vessel trials are outside these estimates.

| Order | Work and ownership | Depends on | Acceptance criterion | Effort |
| --- | --- | --- | --- | ---: |
| A1 · P0 | Grid owner · [RecordPage](../src/Views/Snapshots/RecordPage.cs), [desktop tests](../tests/Integration/DesktopTests.cs) | Start here | Add the failing resize sequence first. Defer scroll/reveal until the viewport can display rows, then reselect by stable key. Repeat with no rows, active sorting and filtered replay. No exception or jump to an unrelated row. | 1–2 days |
| A2 · P1 | Shell owner · [MainForm](../src/App/MainForm.cs), [ReplayBar](../src/Views/Replay/ReplayBar.cs), [DiagnosticViews](../src/Views/Snapshots/DiagnosticViews.cs) | Parallel with A1 | Compact session and navigation controls. Keep the essential commands on screen. Show the active input, recording/archiving, playback, freeze and requested adapter mode accurately. | 2–3 days |
| A3 · P1 | Grid owner · RecordPage, [RawPage](../src/Views/Traffic/RawPage.cs), [NetworkPages](../src/Views/Inventory/NetworkPages.cs) | A1 and A2 layout contract | Collapse low-priority controls and apply sensible column defaults. Pass the row targets below with ordinary filters and default widths. Preserve custom layouts. | 2–3 days |
| B1 · P1 | Diagnostics UI owner · [OverviewPage](../src/Views/Health/OverviewPage.cs), [HealthPage](../src/Views/Health/HealthPage.cs) | Can prototype during A | Open an exact finding from Overview in one action. Identify the affected sender, continuing peer, last value and deadline. Handle missing peer data, recovery, capture gaps and unavailable claims. | 2–4 days |
| B2 · P1 | Navigation owner · DiagnosticViews, RawPage, NetworkPages | A3 and B1 target contract | Complete Overview → finding → evidence → Back with a previously filtered and frozen table. Test eviction, pin, reconnect, address reuse, clear and seek. | 2–3 days |
| C1 · P2 | Measurement owner · [ValuePage](../src/Views/Values/ValuePage.cs), [PlotPage](../src/Views/Plots/PlotPage.cs) | A3 | Format by field. Match quantity and reference as well as units. Label instances and sources. A wind angle cannot be offered as a heading peer, and magnetic and true headings remain distinct. | 2–3 days |
| C2 · P2 | Session owner · [PlaybackControls](../src/App/PlaybackControls.cs), ReplayBar, [DiagnosticReport](../src/Reports/DiagnosticReport.cs) | B2 | Navigate incidents in replay. Show coverage, writer status and privacy options. Verify redaction with known synthetic identifiers and coordinates. | 2–4 days |

**Parallel execution.** Start A1, A2 and B1 with three owners. Agree on a shared minimum table height, overflow behavior and a finding target carrying session, analysis generation, stream identity, time and sequence. One integrator owns shared navigation edits and runs [the existing verification gates](development/verification.md) after each wave. Complete A before merging the new Health layout. Start C1 alongside B2 and give the session owner C2 after navigation stabilizes.

## Functionality expansion, in priority order

| Priority | Candidate | Reuse and scope | Decision test |
| --- | --- | --- | --- |
| 1 | **Save traffic around this finding** | Start with replay. Offer an adjustable window, initially 15 s before and after the alert. Reuse [time-range export](../src/Replay/Compare/LogTools.cs) and the [archive manifest](../src/RecordingExtensions/EventArchive.cs). Show requested and available coverage, gaps, boundaries and privacy before saving. For live traffic, link to an existing archive or explain which history is missing. | Reopen the example and locate both sources. A cut-off capture identifies missing context. Damaged ranges stay blocked. A newly started archive cannot promise earlier data. |
| 2 | **Compare with a known-good trip** | Turn the existing two-CSV summary into a table of new, missing, moved and changed devices or streams. Group by confirmed NAME, PGN, destination, instance and reference. Show comparable duration, rate change and confidence. Allow a user-approved baseline per vessel. | An address change with the same NAME appears once. Missing claims, incompatible time spans and capture gaps yield an explicit uncertainty state. Prioritize if repeated service visits are common. |
| 3 | **Pinned signal watchlist and detailed replay** | Save a small set of profile-scoped signals. Display age, last good value, validity and a compact trend. For an incident, rebuild a bounded interval from recorded messages on a cancellable worker. Label sampled trends and exact replay separately. | A short excursion missed by display sampling appears in the recorded interval. Gaps remain broken lines. No capture slowdown or unbounded memory growth. |
| 4 | **Expand decoded coverage from actual logs** | Provide a local summary of unknown or label-only PGNs by frequency and device. Rank by diagnostic value and user demand. Add decoders in small batches with documented field definitions and fixtures. | Each addition has valid, unavailable, malformed and applicable multi-frame cases. Retain the original bytes. Seek representative recordings before choosing new PGNs. |

Do the first expansion after the core workflow passes. Defer the others until actual investigations demonstrate demand. Keep active discovery, CAN transmission, new physical interfaces and release qualification on the [existing hardware track](../src/Discovery/Review/README.md).

## How to decide whether the redesign works

These are **proposed targets**, separate from the measurements above.

- **Layout** — Use fixtures with at least 20 matching rows. With default compact controls, show at least **5 complete rows at 950 × 640** and **8 at 1100 × 700** in Raw traffic and Live data, including paused replay at 150%. Preserve legibility and keyboard focus. Test 100%, 125%, 150% and 200% where supported, resizing between monitors and switching views while data arrives. Check the smallest window before the large one.
- **Investigation** — Give five first-time testers the Demo without the walkthrough. Aim for four to identify the missing sender and continuing peer within 30 seconds of the first warning, reach the correct bytes within 60 seconds and return without reapplying a filter. Test at least one keyboard-only run. Use the actual frame identity in each run, since sequence numbers vary.
- **Trust** — Test anonymous devices, conflicting addresses, stale and unavailable values, recovery, an interrupted capture, a partial CSV and a failed recording. The UI must separate missing evidence from evidence of missing traffic. Validate dark mode, Windows high contrast, screen-reader names and focus order.
- **Regression** — Preserve Ctrl+1–9, Shift+F10, saved columns, profiles, report privacy and the legacy CSV round trip. Rerun the previous 523-row compatibility check and the 60,000-frame ordered-recording test with a forced UI stall. Compare refresh timings on the same host against the [previously measured 16.4 ms 95th percentile](development/preview-results.md). Include screenshots at each target size.

**First milestone** — Demonstrate the minimum-size resize regression passing, then reproduce the same heading investigation in Demo and replay at 1100 × 700. Record row counts, time to evidence, and any lost selection or filters before expanding scope.
