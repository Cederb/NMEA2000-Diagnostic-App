# Marine diagnostics · Interface plan for Previews 43–50

**Proposed roadmap** · Baseline [Preview 42](preview42-single-bus.md) · [Interactive design walkthrough](interface-walkthrough.html) · [Current operating guide](../VESSEL_WORKSPACE.md)

A technician at a helm should be able to connect one adapter, tell whether useful data is arriving and leave with a recording they can account for. A technician on a workshop bench should be able to tell immediately whether the app is sending anything. These two outcomes determine the release order.

The preview numbers below are proposed delivery milestones. The walkthrough uses invented readings and local screen transitions. It illustrates the hierarchy and failure states for design review. It does not open devices, write captures, or grant access.

## 1. Decisions and review coverage

Keep Windows Forms, the existing decoders, the stopped-on-launch policy and the Preview 42 shortcut for a single bus. Pause unrelated protocol additions during the redesign. Introduce a shared session model behind the existing workspace first. Ship incremental improvements while specialist views move across individually. A visual refresh alone cannot resolve unreliable recording feedback.

| Review finding | Product decision | Where it ships | Required proof |
| --- | --- | --- | --- |
| **Critical** · A file can be open while the receiver is offline. Even a gap can increase the displayed packet total. | Separate source, traffic, decoding, file progress and integrity. Preserve the last failure until explicitly reviewed. | 43 | T2–T5 |
| **Critical** · Recording can end at a limit or omit a queued tail. | Ordered start and stop boundaries, disk forecast, automatic part rotation, recoverable session index and bounded replay. | 43 | T3–T6 |
| **Critical** · Polling can be obscured by a mode or recording badge. | A persistent operation strip and immediate stop for existing requests, with a separate bench workflow later. | 43, 49 | T7, T12 |
| Several setup routes require users to understand drivers and protocols first. | One connection editor with recent, hardware, device and protocol entry points. Show the evidence behind every suggestion. | 44 | T1, T8 |
| Too many destinations, repeated actions and large secondary tiles precede the first useful reading. | Two paired live actions, compact recent items, grouped navigation and contextual commands. Keep examples under Tools. | 44–45 | T1, T9 |
| The active screen hides the next diagnostic step. | Contextual empty states, one search, source-aware readings, charts and linked packet evidence. | 45–46 | T2, T9–T10 |
| Dense tables, weak type hierarchy, poor use of space and ambiguous colors slow scanning. | Shared layout and typography, measured contrast, compact variants and keyboard access. | Foundations in 43, rollout in 45–46, audit in 50 | T13–T14 |
| Labels describe software internals and stop actions have unclear scope. | Adopt the action vocabulary in section 5 and show consequences beside the control. | 43–46 | T1, T3, T7, T14 |
| Finding and trusting a previous recording depends on remembering filenames. | Local recording library with outcome, gaps, recovery, notes and comparison. | 43, 47 | T5–T6, T11 |
| Specialist screens require ending the current session. | Shared read models, one receiver owner, reusable protocol views and staged migration. | Contract in 43, migration in 48 | T10, T12 |
| AI sharing and optional tools compete with everyday work. | Put setup in Tools. While access is granted keep its scope and revoke control visible. | 43, 45, 48 | T12 |

## 2. Success criteria

Collect a baseline with Preview 42 on the same display and fixture before the first change. Treat these targets as hypotheses until measured. Count deliberate commands separately from choosing hardware, typing text or confirming a file.

| Task | Acceptance target |
| --- | --- |
| Return to a known passive input | One **Connect & monitor** action from Start when identity and settings are unambiguous. No wizard, editor or automatic connection. |
| Capture a known input from startup | One **Connect & record…** action plus file choice. The destination is ready before the first accepted packet. Cancel opens nothing. |
| First use with one identifiable USB adapter | Select hardware/channel, confirm settings inline and monitor without visiting Connections. For ambiguous ports require an explicit choice. |
| Know what is happening | Within five seconds, identify open or offline, incoming packets, decoded readings, file progress or error and any active requests. No navigation required. |
| Investigate an engine or wind reading | One search and selection, then one action to chart or inspect the supplying packet. Back restores the exact row, filter and scroll. |
| Finish work | One action to stop writing while monitoring continues. One distinct action to disconnect and finalize the last recording. A clear outcome survives navigation. |
| Stop active operation | One visible, keyboard-accessible action on every applicable surface, including compact view. No confirmation to stop requests or revoke sharing. |
| Resume an investigation | Open a recent capture in one action. Reach an interruption or saved bookmark from the timeline in one more action. |

## 3. Screen map and entry points

### Disconnected

Use a thin title and command row, a single setup surface, then a short list of recent work. Collapse the session navigation until data or configured inputs exist. Use the same connection form at first launch and on return. A remembered selection can be shown only with its origin and current availability.

```text
Marine diagnostics                    Search   Ctrl+K     Recordings    Tools
Connect a bus                                          Open recording…
[ Interface or device     ▾ ] [ Port / channel   ▾ ] [ Protocol        ▾ ]
USB serial 2 Mbaud · CAN 250 kbit/s        Listen-only requested · Unverified
[ Connect & monitor ]  [ Connect & record… ]           Connection settings…
Connections · Set up several inputs                    Open vessel setup…
Recent
  Helm · Last used input       Check channel            Choose channel
  Sea trial · 24 Sep           18 min · 1 interruption   Replay
```

- Give both outcomes the same height, placement and readable weight. Fill the monitor button and use a strong outlined record button with a record icon. Use **Open recording…** as the next route. Avoid a second row of competing primary buttons.
- Fresh install starts with a suggested NMEA 2000 / VE.Can profile. Show an adapter placeholder if the model is unknown. A generic COM port supplies no model evidence. If the required field is missing, show the next selection beside the disabled action.
- Show at most three compact recent rows with type, time, identity and availability. Hide the section when empty. A saved vessel setup opens with inputs stopped. Never silently replace a session or start a remembered polling configuration.
- Keep **Tools → Examples** and search available for Gateway demo and Serial workshop. No demo action on Start. Keep setup for MCP, commissioning, catalogs and bench off the primary path.

### Connected, replaying or simulating

| Destination | Content and migration from Preview 42 |
| --- | --- |
| **Overview** | Networks, per-input health, actionable warnings, expected but missing readings, and shortcuts to the affected rows. |
| **Signals** | Decoded readings and the selected reading's source, chart and evidence. Default for a decoded connection. |
| **Devices** | Equipment by network and reported identity, local labels and links to its readings. |
| **Traffic** | Raw packets, decode outcome and payload. Default for raw CAN or serial. |
| **Faults** | Fault history, active versus historical faults, acknowledgements and linked evidence. |
| **Charts** | Dashboard pins, trends, comparisons and the live chart on a shared time cursor. |
| **Analysis** | Expand to Topology, Gateways, Energy flow, Energy history and Switching. Preserve their deep links. |
| **Recordings** | Recent files, saved sessions, recovery, replay, bookmarks, comparison and export. |
| **Tools** | Protocol tools, PGN catalog and custom definitions, commissioning, test bench, examples, activity, AI sharing and settings. |

**Connections** is always reachable from the input summary and the command menu. A single **Search** command replaces the permanent Search destination. Preserve the old names as aliases. Recordings, Tools and Analysis each get a single grouped entry point. Put vessel actions in the workspace menu. Keep the current vessel visible when one is loaded.

One command row owns connection, recording and navigation actions. A narrow health row remains visible across pages. When polling or sharing is active, reserve space for its stop control before laying out lower-priority actions. The table keeps its own contextual tools.

```text
Helm ▾   Live · NMEA 2000   Connections    Search     Stop recording   Disconnect & save
CAN 1 · 250 kbit/s     421 pkt/s · last 0.1 s     REC  05:12 · 131,352 packets · 32 MiB
Overview  │ Signals      [ Filter this page… ]                  2 of 38    Clear filters
Signals   │ Signal          Value Unit    Source          Rate     Age     Trend   Status
Devices   │ Engine speed    1,840 rpm     Helm / Port     10 Hz    0.1 s    ─╮─    Live
Traffic   │ Engine speed    1,810 rpm     Helm / Stbd     10 Hz    0.1 s    ─╯─    Live
Faults    │ Port · PGN 127488   [ Pin ] [ Chart ] [ Show packet ] [ Source ]
Charts    │ Packet details ▸
```

**Compact layout** · Below the measured width for text navigation, switch to a collapsible icon rail with accessible names, keyboard focus and tooltips. At the existing 875 × 560 logical minimum, stack the connection selectors, wrap health into two short lines and move optional tools into More. Put evidence in a bottom drawer. Preserve the selected network, signal, value, unit, source and age. Keep errors, active operation, stop controls and recording outcome visible even if the table shows fewer rows. Use actual measured text and available working area to adapt at high DPI.

## 4. Session behavior and trust

### Independent facts

Replace the single priority badge with a snapshot that answers five questions independently. The operator can expand the health row for details without leaving the current view.

| Question | Always visible when relevant | Details and rules |
| --- | --- | --- |
| Where did this come from? | Live, Replay, Simulation or Stopped · frozen | Vessel, network, protocol, adapter, channel and configured rate. Replay has a distinct clock and file name. Frozen values keep their capture time. |
| Is the input working? | Opening, waiting, receiving, interrupted, offline or failed | Per-input packet rate, last received time, rejections, queue drops and last error. Show “2 of 3 receiving” with the failing input named. Expose estimated bus load only with sufficient frame and timing information. |
| Is it useful? | Raw only, decoding, no matches or stale | Device and signal counts, last valid decode, stale count, expected readings and faults. Apply known signal cadences or user expectations. Unknown cadence gets an age without a false stale verdict. |
| Is it being saved? | Destination opening, ready · waiting for data, REC with advancing saved count, interrupted, finalizing, saved, saved with gaps, empty or partial | Scoped inputs, elapsed time, last confirmed flush, pending packets, bytes, remaining space, part, last successful write and interruption intervals. A click opens the record detail. |
| Can anything send requests or control this view? | Listen-only requested · Unverified where applicable, **Polling** with target and Stop, **Sharing** with scope and Stop | Show requesting inputs individually, adapter capability and evidence. Keep controller mode, software requests and AI permissions distinct. Simulation is labeled offline. |

“REC” requires actual packet progress confirmed by the writer. Show an open file awaiting its first packet as **Ready · 0 packets**. If all inputs stop progressing unexpectedly, show **Waiting for data** or **Input interrupted** with last saved count and time. When one source fails, keep progress visible for the others and flag the missing source. Update from the same snapshot in the shell, details, library and permitted MCP responses.

### Recording contract

The current [receiver and writer](../../src/App/MarineReceiver.cs) bound a receiver queue at 8,192 records, flush every 64 records and stop at 500,000 records or about 255 MiB. At 1,000 records/s the count alone lasts 8 min 20 s. [MarineCentre](../../src/App/MarineCentre.cs) drains up to 2,048 per input on a normal UI tick. [Stopping an input](../../src/App/ConnectionSetup.cs) drains its tail and can add an operator marker. [Delivery](../../src/App/MarineConnections.cs) currently writes markers as records. These differences require changes below the view.

1. **Start.** Reserve a new exclusive destination before starting receivers for startup capture. On failure keep them stopped and offer a new location. For an already live session set an ordered start boundary per input. Disclose the default scope as **All live inputs, including inputs connected later**. Record joins, restarts and departures. Filtering or freezing the view never changes this scope.
2. **Count.** Keep per-input sequence and session identity. Track received data packets, rejects, decoded readings, queued data, data confirmed by a successful flush, known losses, unknown gaps and operator events separately. A gap or stop marker never increases the packet count. Distinguish application-observed loss from unknown hardware loss. Display when a flush is pending. A flush acknowledgment alone cannot promise recovery after power loss.
3. **Isolate.** Move ordered ingest and writing off the form timer. Keep one sequencer per input, a bounded writer queue and coalesced display updates. Use explicit control boundaries independent of queue capacity. If overload forces loss, persist a gap where possible and keep the affected interval visible. A stalled disk or grid must leave stop controls usable.
4. **Stop.** On **Stop recording** take an ordered cutoff at each input, drain all accepted records through that cutoff exactly once, keep later packets available to monitoring, flush, close and confirm the outcome. On **Disconnect & save** stop acquisition first and include the final drain. Serialize simultaneous stop, retry, close and rotation requests. Show **Finalizing** while pending and **Partial** on failure. Closing the app waits for the outcome or explains the consequences of abandoning recovery.
5. **Rotate.** Before the next encoded line would exceed either part limit, open the next uniquely named part. Preserve ordinary single-file `.marine` compatibility. Use numbered sibling parts and a versioned local manifest with run ID, relative filenames, per-input sequence ranges, times, byte and packet counts, gaps and finalization state. Update the index via a temporary file and atomic replacement where supported. No overwrite or automatic deletion. Show space remaining and estimated time using recent throughput, with “Estimating…” when uncertain. Begin testing low-space warnings at 15 and 5 minutes. Distinguish time until rotation from time until disk exhaustion.
6. **Recover and replay.** Reopen a set as one recording with a lazy time index, bounded read windows and continuity across parts. [MarineTape](../../src/Replay/MarineRun.cs) limits a merged run, so simply joining arrays fails for long recordings. Preserve decoder state across boundaries, including multi-packet messages. Use validated checkpoints or sequential replay to rebuild state after seeking. Ignore untrusted paths outside the set. Detect missing parts, invalid lines, stale indexes and unfinished tails. Offer read-only recovery of valid ranges into a new set, keeping the originals. If the disk cannot store the failure marker, retain a visible session error and infer incomplete state on reopening.

### Operator decisions and recovery

| Condition | Message or primary action | Expected consequence |
| --- | --- | --- |
| Opening succeeded, no data yet | **Connected · Waiting for incoming messages** → Check connection | Show selected channel, adapter, rates and last error. Leave the receiver open. |
| Frames arrive, no decoded readings | **Receiving 84 packets/s · No matching decoder** → Inspect traffic | Show raw evidence, rejections and compatible profiles. A deliberate raw session says **Raw traffic**. |
| Wind missing while other data arrives | **No wind updates for 12 s** → View source | Identify the expected reading and the last known source. Mark old values stale. |
| Only filters hide the data | **0 of 38 shown** → Clear filters | Remove scope and text filters together, with Back to restore them. |
| Cable removed during recording | **Helm offline · Last saved 14:32:08** → Review connection or finish file | Keep interruption visible on every page. An explicit retry records a gap. Never resume polling automatically. |
| Disk fills, access is lost or close fails | **Recording incomplete · 12,480 packets saved** → Review file / Record to new location… | Keep monitoring if available. Preserve partial evidence and link any continuation with a disclosed gap. No transient success message. |
| An input leaves a multi-input recording | **Disconnect Helm** | Show which other inputs will continue recording. Only disconnecting the last input or all inputs finalizes the file automatically. |
| Finalization completes | **Saved**, **Saved with gaps** or **No packets captured** → Show recording | Include filename, count, duration and interruptions. Allow the operator to locate the file. Retain the outcome in history. |

## 5. Interaction and language

### Connection chooser

Use the same selection model for Start, Connections, search, setup files and specialist tools. Preserve compatible choices on edits. Explain incompatible settings before clearing them. **Save stopped** stays available in Connections.

- **Hardware first.** List available endpoints and recently used interfaces before the catalog. Show the transport, driver/firmware, channel and supported formats. Keep manual channels and network endpoints available. Only reuse a saved selection when stable identity and applicable settings still match. If a port has changed or is ambiguous, ask for a channel. Provide Forget and Clear history.
- **Device or protocol first.** Searching for NMEA 2000 must expose both direct CAN adapters and compatible Yacht Devices RAW gateways. Searching for YDWG-02 should lead to the same gateway configuration. Show USB-RS485 alongside serial-over-Ethernet for compatible instruments. Keep bus protocol, transport, framing, channel and decoder profile as separate choices. Explain why an option is unavailable.
- **Unknown source.** Offer a passive inspection path only after the user picks a supported interface and rate. Report evidence such as observed identifiers, matching messages and alternatives. State uncertainty and allow manual choice. No automatic port opens, bitrate sweeps, trial requests or unsolicited polling.
- **Provenance.** Use Detected for enumerated endpoints, Remembered for local settings, Suggested for a compatible default and Manual for entries. Verification is separate. Only show Verified for a property supported by explicit evidence. Explain how to check a requested listen-only mode with the adapter. If the gateway controls the bus rate, label it accordingly.

### Action vocabulary

| Existing label or pattern | Proposed wording and behavior |
| --- | --- |
| Inspect signals / Inspect traffic | **Connect & monitor** opens Signals or Traffic, with the destination named beside the action. |
| Record… | **Connect & record…** when disconnected, **Start recording…** when live. If more information is required, use **Set up connection…** and preserve the chosen intent. |
| Finish recording | **Stop recording** with “Monitoring continues”. During finalization prevent duplicate commands. |
| Stop input | **Disconnect** when idle, **Disconnect & save** for the last recording input, **Disconnect [name]** for one of several. |
| All settings… / Manage inputs | **Connection settings…** for one input, **Connections** for the list. |
| Analyzers | **Protocol tools**. During migration label independent windows “Separate session” and explain when they require stopping. |
| Choose a device or protocol | **Search supported devices and protocols**. Use **Filter signals** or **Filter traffic** for local search. |
| 2,000,000 baud · 250 kbit/s | **USB serial 2 Mbaud · CAN 250 kbit/s** for the applicable adapter. Show serial framing, network address or CAN FD rates only where relevant. |
| Silent mode requested. Verify on the adapter. | **Listen-only requested · Unverified** with a keyboard-accessible explanation. |

Preserve **Ctrl+K** for global search, **Ctrl+F** for filtering, **Alt+Left** for Back and **Esc** for clearing scope or closing a drawer. Give **Ctrl+R** a context-specific recording action and a matching visible label. Ignore key repeat during state changes. Enter never starts polling or physical output from a search result. Search by model, device label, PGN, SPN, metric, fault, file, alias or feature. Rank current matching data first during a session. Restore the query, input scope, scroll, selection and time cursor on Back.

## 6. Inspection, replay and specialist workflows

### Signals and Traffic

- **Default table.** Signal, value, unit, source, update rate, age, trend and status. Add min, max, network, system, PGN/SPN and change since baseline via column presets. Keep network identity in the source cell when more than one network exists. Use numeric sorting, right-aligned values, stable precision and stable row order while updating. Never substitute zero for missing data.
- **Investigate.** Select a row to show Pin, Chart, Show packet and Source. Use a short-lived change indicator plus a signed delta. **Freeze display** fixes the time cursor, announces “Display frozen · capture continues” and offers **Return to live**. **Set baseline** stores values and timestamps independently. Show time scope for min/max, clear the baseline on source replacement and expose a reset.
- **Evidence.** Default to a collapsed packet summary with resizable right or bottom details. Show network, protocol, source, timestamp, sequence, decoded fields and grouped bytes. Link a derived reading to each contributing packet when available. Resolve by session, input and sequence. When outside the retained 4,096-packet window, offer the matching recording or explain the evidence expired. Never jump to a nearby unrelated frame.
- **Comparison.** Pin readings from several sources, use synchronized cursors and label units, ranges and sampling. Keep raw values accessible without relying on color. Preserve dashboard pins and existing charts. Save column widths, order, filters on request, pane position and per-view presets locally. Provide Reset layout. Restored filters always show a count and Clear filters.
- **Example acceptance task.** Search for `127488`, compare both engines, freeze at a disagreement, follow the port reading to the frame, inspect its device, then return to the same chart position. Separately test wind angle, battery voltage and raw serial to avoid an engine-specific interface.

### Recordings

The library indexes only files the user creates or opens and folders they explicitly add. Store the index per user and allow history to be cleared independently of files. Do not scan unrelated drives or place private paths in shared status.

- Show vessel or job, start time with zone, duration, networks, protocols, equipment, packet count, size, part count, quality and file availability. Show **Unknown** for legacy quality without evidence. Distinguish an intentional stop from a lost interval.
- A session detail opens with Play, Resume at last position, Timeline, Add note, Compare, Show in folder and Export. Keep notes and bookmarks in a versioned sidecar keyed to stable packet/time references. Display gaps, faults, reconnects and operator marks on the same timeline. Compare runs using a chosen alignment and clearly disclose time offsets.
- Explain missing or moved files. Offer Locate, validate identity and then relink. Offer Remove from history separately. Keep source files unchanged. List metadata and payload privacy risks before sharing. Offer a redacted report with a preview. Separate raw export explicitly.
- During live work the library can show metadata. A request to replace the current session must explain the affected inputs and recording. Offer Cancel or a deliberate finish-and-open path. Never silently disconnect, discard changes, grant sharing or transmit on replay.

### Active operations and AI

1. **Now.** A configured polling input reads **Polling off**. Opening its setup or a saved vessel sends nothing. Show protocol, endpoint, unit, address range, function, interval and the fact that requests will be sent before an explicit **Start polling**. Disallow the generic passive shortcut for that configuration.
2. **While sending.** Use a fixed amber strip with a send icon, “Polling · [network] · [interval]” and **Stop polling**. For several inputs show a count, **Stop all polling** and individual controls in Connections. Keep passive readers alive. Cancel scheduling immediately, expose any in-flight request until settled, and surface timeout or failure. Never cover this strip with REC, a modal editor, an overflow menu or a busy overlay. Disable or redesign blocking dialogs while sending.
3. **Bench.** Show **Simulation · No hardware output** above offline scenario design, edited replay and generated engine, wind, navigation and custom data. Physical output stays unavailable. Any future hardware release needs independent qualification, explicit local arming, target and rate review, a persistent transmit indicator, an immediate stop and separate validation. None of these previews enables it.
4. **AI.** Keep access off on launch. When shared, show read, navigation/replay and private evidence permissions as applicable, expiry and **Stop sharing**. Revoke on session/source changes and reject stale commands. Keep current tool names, page aliases, run guards and privacy defaults. Any new status fields are additive and redacted. A UI redesign grants no new connect, poll, transmit, file or permission controls to MCP.

## 7. Visual system

Use shared Windows Forms styles and one set of semantic state colors. Introduce these rules with the first status components and replace local overrides as each page migrates.

| Area | Design specification |
| --- | --- |
| Hierarchy | Thin neutral header, one action row, one health summary. Reserve dominant color for the task. Use section headings and whitespace instead of panels within panels. Limit secondary shortcuts to 56–64 logical px and recent items to one or two lines. |
| Spacing | 4 px base, 8 px related controls, 12–16 px between groups, 16–24 px page inset. Target 36 px actions and 30–34 px data rows. Allow a comfortable density preset. Measure at runtime and grow for text scaling. |
| Type | Segoe UI 16 pt semibold page title, 11–12 pt semibold section titles and key measurements, 10 pt body, 9–10 pt metadata. Sentence case. Use tabular numerals where supported, right-align numeric cells and keep units adjacent. Use Cascadia Mono with Consolas fallback for payloads and identifiers needing fixed width. |
| Table | Allocate widths by content. Reserve numeric, unit and status widths, then give remaining space to signal and source. Collapse optional columns before truncating identity. Provide full accessible values, an explicit column chooser and a visible focus marker. |
| Color | Start day text at ink `#10283D` on white, secondary `#50687B`, selected text `#066165` on `#E0F5F2`. The current `#087F83` on that tint is about 4.2:1. Use the darker teal for small text and filled actions. Verify each hover, focus and selected pair in both themes. |
| State | Red dot plus REC for active file progress. Use a labeled error icon and persistent fault panel for failures. Amber send strip for active requests. Pair all states with language and shape. Respect Windows high contrast and system colors. |
| Actions | One filled primary per group, strong outlined secondary and borderless tertiary. Keep both startup outcomes adjacent and equally legible. Give stop and revoke controls priority over low-frequency commands. |

Target 4.5:1 for normal text and 3:1 for large text, focus and meaningful non-text boundaries. Test day, night and Windows high contrast. Provide accessible names, roles, logical tab order, shortcuts and visible focus. Announce state changes once, suppress per-packet announcements and preserve focus during refresh. Include keyboard-only and screen-reader testing, realistic daylight glare and night use in the validation plan.

## 8. Implementation sequence

### Work that must start together

- **Session and capture owner.** Define a session ID, per-input ID and generation, packet reference, snapshot, recording outcome and ordered commands. Separate monitoring, recording and presentation lifetimes. Start with [MarineCentre](../../src/App/MarineCentre.cs), [connections](../../src/App/MarineConnections.cs) and [MarineRun](../../src/Replay/MarineRun.cs). Reuse worker, command and snapshot patterns from [CaptureSession](../../src/Capture/CaptureSession.cs). Preserve existing format-specific parsers.
- **Desktop owner.** Build a small state gallery from simulated snapshots before connecting the new controls. Prototype startup, healthy capture, offline input, write failure, polling with recording and compact layout. Validate key tasks with users before replacing navigation. Keep [ViewStyle](../../src/Views/Snapshots/ViewStyle.cs) and shared controls authoritative.
- **Compatibility and test owner.** Capture current file fixtures, old navigation IDs, CLI options, MCP schemas, baseline load and screenshots. Create deterministic clocks, delayed writers, disconnect and loss injection, and a recorded comparison corpus. Agree the shared contract before developing views in parallel.

### Release backlog and dependencies

Effort is relative. High-risk changes have a separate proof step before integration. Hold a milestone if its exit test fails. Each release includes its own tests, screenshots, help, accessible names and migration notes.

| Preview | Work packages and owner | Depends on | Exit gate | Effort |
| --- | --- | --- | --- | --- |
| **43 · Trust the capture** | **43a** Session snapshot, independent status, permission and polling strips, explicit stop semantics. **43b** Ordered writer, queue accounting, finalization and disk faults. **43c** Rotation, index, recovery and replay across parts. Capture and desktop owners pair on the API. | Baseline and contract. Build 43a against fixtures while 43b starts. | T2–T7 and T12. Release urgent status/stop corrections separately if the longer storage work slips. Keep existing limits explicit until complete sets can be reopened. | High |
| **44 · Connect one bus** | Connection owner unifies [single bus](../../src/App/MarineSingleBus.cs), [finder](../../src/App/MarineFinder.cs) and [editors](../../src/App/MarineEditors.cs). Add remembered passive choices, compatibility matrix, provenance, gateway routes and unknown-source guidance. | 43a for integration. Prototype in parallel with storage. | T1, T7–T8. No launch, search, restore or cancel side effects. | Medium–high |
| **45 · Simplify navigation** | Desktop owner delivers Start, grouped rail, Overview, compact toolbar, search and Back. Migrate [routes](../../src/App/MarineNavigation.cs), preserve aliases and consolidate activity and sharing. | Tested 44 connection component and 43 health controls. | T1–T2, T9, T12–T14. All old destinations accounted for. | Medium |
| **46 · Investigate readings** | Inspection owner builds common grids, devices, faults, evidence drawer, freeze, baseline, chart comparison and layout persistence. Start with [investigation](../../src/App/MarineInvestigation.cs) and [dashboard](../../src/App/MarineDashboard.cs). | Snapshot identities in 43 and page host in 45. | T9–T10, T13–T14. No selection drift or unsafe link to expired evidence. | Medium–high |
| **47 · Find and reuse recordings** | Storage owner adds local library, availability, sidecars, recovery UI, bookmarks, timeline and comparison. Start indexing and recovery fixtures after 43c. | 43c format and 45 routes. Share 46 time cursor. | T5–T6, T10–T12. Replay mixed legacy files and a recording larger than one part. | High |
| **48 · One session across tools** | Integration owner extracts read-only protocol views from [MainForm](../../src/App/MainForm.cs), [CanForm](../../src/App/CanForm.cs) and [VesselDashboard](../../src/App/VesselDashboard.cs). Migrate one family at a time and verify report and export parity. | Session contracts from 43, host in 45, evidence and replay in 46–47. Begin one read-only pilot in 43. | T10–T13. Inspect a specialist page mid-capture without reopening any port or interrupting the file. | Very high |
| **49 · Active workspace** | Operations owner consolidates explicit request setup, targets, activity audit and virtual [bench](../../src/App/BenchWorkspace.cs) scenarios. Keep the 43 stop controls everywhere. | 43 guards and 48 session ownership. | T7, T12–T14. Simulation and replay produce zero physical writes. | High |
| **50 · Field readiness** | Test and desktop owners close remaining consistency, accessibility, performance and migration issues. Publish updated [guide](../VESSEL_WORKSPACE.md), [MCP guide](../MCP.md), evidence and known limitations. | All previous gates. | Repeat T1–T14 and release checks. Record onboard and physical-adapter checks separately as pending. | Medium |

**Integration rules.** Only one component owns a physical channel. Views subscribe to snapshots, request actions through the owner and dispose subscriptions on close. A standalone legacy launch owns a separate session and cannot attach the same endpoint concurrently. Keep `--single-bus` and existing automation identifiers during transition. Avoid embedding whole legacy forms into the new shell. Use a shared route registry and map historical IDs to new destinations. Extract data adapters before removing old navigation.

**Rollback.** Introduce the new host, inspector and library behind independent internal switches. Retain legacy readers and a read-only export of individual parts. Migrate layouts and recents by version, preserve an untouched copy of old preferences and fall back to stopped defaults on invalid settings. Never roll back fixes to stop behavior, privacy or truthful status. If a specialist view loses parity, keep its labeled standalone route until retested.

## 9. Verification and release criteria

Start with scripted state transitions and loopback streams. Use a fixed test clock for interruption windows and replay, and real elapsed time for responsiveness and sustained loads. Save fixture, screenshot, observed counts, operator actions and any deviations for each milestone.

| ID | Exercise | Required result |
| --- | --- | --- |
| T1 | Clean install, remembered adapter, two generic COM ports, swapped adapter, cancelled file, existing filename, saved vessel | Correct action counts from section 2. No implicit open. No overwrite. First datagram captured. |
| T2 | Opening, quiet channel, valid raw frames, decoder mismatch, delayed wind, hidden results and one failed input among three | Each state has distinct language and a useful next action. Other inputs and recording progress stay visible. |
| T3 | More than 2,048 queued packets at stop, racing stop/close, late join, departure and restart | Reconcile accepted packets to file through the cutoff. Each appears once or has an explicit loss outcome. No marker increases packet count. Monitoring continues only where promised. |
| T4 | Slow disk and queue overflow, unplug, reconnect, only markers, lost final flush, permission denial and disk full | Persistent, correctly scoped error. No false Saved or REC. Show last confirmed progress and allow recovery. |
| T5 | Force rotation by count and byte limits, including a multi-packet message crossing a boundary. Replay more than 500,000 records. | Continuous ordered playback and accurate seek match an equivalent uninterrupted decode. Bounded memory and no overwritten part. |
| T6 | Crash during rotation, stale index, missing middle part, truncated last line, moved folder and untrusted manifest paths | Recover valid ranges read-only, signal gaps and preserve original files. No reads outside the chosen recording set. |
| T7 | Load polling profile, try shortcut and Enter, explicitly start two loopback pollers during recording, change pages, stop one and then all | No unsolicited requests. Stop stays reachable. No newly scheduled requests after stop. Passive receiver and file continue. |
| T8 | Find NMEA 2000 via YDWG-02, direct CAN, USB-RS485, serial gateway, unknown device and unavailable driver | Correct compatible paths, clear evidence and manual fallback. Detecting a port never asserts a model or verified listen-only. |
| T9 | Search a metric, model, old page name and PGN. Filter away all rows. Use Back with keyboard only. | Correct scope, clear action, focus, selection and scroll restored. No edit or receiver side effects. |
| T10 | Same address and sequence on two networks, freeze, compare, inspect packet and return. Expire evidence. | Correct identity and time cursor. Capture advances while frozen. Never substitute another packet. |
| T11 | Open prior `.marine`, CSV, NMEA text, vessel setup and new recording sets. Bookmark, relink, export and remove history. | Files remain intact. Private metadata stays local. Setup opens stopped. Report and legacy export remain compatible. |
| T12 | Open protocol tools while recording, change session under MCP, try stale actions, revoke sharing, start virtual wind and engine scenarios | One receiver owner, continuous evidence, correct access and revocation. No new hardware authority. |
| T13 | Exercise every surface at 875 × 560 and 1220 × 770 logical sizes, 96/120/144/192 DPI, constrained working area, text scaling, both themes and high contrast | No clipped critical state, obscured stop, overlap or focus loss. Verify contrast and keyboard/screen-reader labels. |
| T14 | Moderated usability and performance checks below | Meet action, comprehension and responsiveness targets or hold the affected release. |

### Two rounds of usability testing

1. **Before committing to the shell.** Use the [walkthrough](interface-walkthrough.html) to compare hierarchy and wording with the [existing Start](../screenshots/preview42-start.png) and [compact view](../screenshots/preview42-compact.png). Recruit at least five participants covering a first-time owner, field technicians and an experienced analyst. Ask them to point to the next action and explain the current status without hints. Record wrong turns, elapsed time, misread states and the words they use. Revise any repeatedly missed action before building the host.
2. **Before release.** Repeat on the working build with a mix of returning and new participants. Give them a quiet adapter, a failed recording while data continues, a polling input, two engines with similar readings and a prior trip with a gap. Aim for at least 4 of 5 unaided completions per routine task. Require every participant to recognize active polling and an incomplete file and find the corresponding stop or recovery control within five seconds. Any critical misread triggers redesign and a repeat test. Record simulator results separately from future onboard observations.

### Performance and regression

Run steady and burst profiles at 100, 500, 1,000 and 2,000 packets/s, plus uneven multi-input traffic, for long enough to cross both storage boundaries. Add a separate accelerated soak, a deliberately blocked writer, and a real-time test over at least one rotation. Define a reference PC and log CPU, memory, queue depth, file counts, stop latency and UI refresh latency. Set initial targets of under 200 ms at the 95th percentile for local command feedback, health updates within one second and zero unexplained capture discrepancies. Measure stop command acknowledgement separately from disk completion. Document the validated throughput envelope.

Extend the existing workspace, receiver, replay, agent, bench and desktop suites. Keep the legacy CSV round trip and schema checks. From the repository root, test the actual candidate, overriding any script default that still points to an earlier preview.

```powershell
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -IncludeLoad -Legacy
# Set $candidate to the path of the new self-contained executable.
.\build\Test-Mcp.ps1 -Path $candidate -ValidateSchemas
.\build\Test-McpDesktop.ps1 -Path $candidate
```

**Release decision.** Block shipment for silent loss, a false successful capture, obscured active requests, stale grants, a wrong-source evidence link or an implicit hardware operation. Document remaining noncritical differences with owners and retest dates. Use simulations, recorded fixtures and local loopback for this roadmap. Real adapter behavior, verified listen-only operation, onboard visibility and physical transmission qualification remain pending separate hardware validation.

## 10. First implementation handoff

Begin with one end-to-end change in the current window. Connect a loopback receiver, reserve a file, wait with zero packets, receive a known burst, remove the source and force a failed flush. Drive the status row from the resulting snapshot. Repeat with polling enabled on a second loopback input and verify the stop path. Save these fixtures as the shared design and test reference. Establish this behavior before replacing Start or adding a new specialist screen.
