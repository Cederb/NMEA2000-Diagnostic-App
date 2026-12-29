# NMEA 2000 Diagnostics development plan

**Previews 67–72** · [Long-duration monitoring, equipment relationships, workshop verification and MCP](development/previews67-72.md)

**Previews 61–66** · [Marine fault investigation, phased plan and verification](development/previews61-66.md)

**Previews 55–60** · [Integrated development and release plan](development/previews55-60.md)

**Preview 54** · [Offline static FFmpeg CLI, licensing and release checks](FFMPEG.md) · [Media workflow](MEDIA.md)

**Preview 53** · [Synchronized media plan and review decisions](development/preview53-media.md) · [Operator guide](MEDIA.md) · [MCP](MCP.md)

**Preview 52** · [Interactive MCP output](MCP_OUTPUT.md) · [Call sequence and limits](MCP_OUTPUT.md#mcp-call-sequence) · [Verification](MCP_OUTPUT.md#verification)

**Preview 51** · [Local active output and verification](ACTIVE_OUTPUT.md) · [Native CAN](development/native-output.md) · [Serial CAN and gateways](development/framed-output.md) · [Stream protocols](development/stream-output.md)

**Previews 43–50** · [Implementation, evidence and limitations](development/preview50-results.md) · [Interface redesign and acceptance criteria](development/previews-43-50-interface.md) · [Offline design walkthrough](development/interface-walkthrough.html)

**Preview 42** · [Single-bus workflow and verification](development/preview42-single-bus.md) · [Operator guide](VESSEL_WORKSPACE.md#inspect-or-record-one-bus)

**Preview 41** · [MCP review, implementation and verification](development/preview41-mcp-review.md) · [Using AI tools](MCP.md)

**Preview 40** · [Interface review, implementation and verification](development/preview40-ui-review.md) · [Workspace guide](VESSEL_WORKSPACE.md)

**Previews 31–39** · [Delivery, limits and verification](development/previews-31-39.md) · [Serial workshop](SERIAL_WORKSHOP.md) · [Modbus profiles](MODBUS.md) · [BMS and Victron](SERIAL_POWER.md) · [Marine instruments](SERIAL_INSTRUMENTS.md)

**Preview 30** · [Direct USB-RS485 setup and validation](USB_RS485.md) · Windows COM ports, passive instrument capture, observed FC03 reads and optional single-register polling.

**Preview 29** · [UI review, implementation and verification](development/preview29-ui-review.md) · [Updated operator guide](VESSEL_WORKSPACE.md)

**Previews 23–28** · [Vessel workspace, milestones and verification](development/previews-23-28.md) · [Operator guide](VESSEL_WORKSPACE.md) · [Connection and adapter coverage](ADAPTERS.md)

**Previews 17–19** · [CAN bench design](development/active-bench.md) · [Workshop guide](TEST_BENCH.md) · [Verification and hardware limits](development/preview19-results.md) · [Gauge-panel example](samples/gauge-panel-offline.csv)

**Preview 16** · [Desktop review and two revision passes](development/preview16-ui-review.md) · [MCP design and review decisions](development/mcp-plan.md) · [Agent access](MCP.md) · [Verification](development/preview16-results.md)

**Marine expansion through Preview 15** · [Milestones 10–15, implementation and acceptance checks](development/previews-10-15.md) · [Software verification](development/preview15-results.md) · [Marine workspace guide](MARINE_DIAGNOSTICS.md) · [Pending field checks](COMMISSIONING.md)

## Original C# migration

**Implementation status · 2026-12-25.** The [C# preview](CSHARP_PREVIEW.md) implements the passive application through M7. The [verification record](development/preview-results.md) separates local software results from outstanding release checks. The v1.1 PowerShell viewer remains available. Optional discovery runs only in the isolated test harness. The manual hardware holds still apply.

[Assignment board](development/board.md) · [Data contracts](development/contracts.md) · [Verification and cutover](development/verification.md) · [Read-only task selector](development/Get-NextTasks.ps1)

## Why start here

At revision `cea2235`, `NMEA2000Diagnostics.ps1` combines Win32 I/O, two embedded C# classes, packet parsing, application state, UI and CSV formatting in 1,621 lines. The 40 ms poll timer and one-second full grid refresh run on the same thread. In the review, parsing synthetic eight-byte frames took about 777–903 frames/s without logging and 547–565 with CSV formatting into a null stream. Refreshing 500 rows took 148–199 ms. These measurements provide a local baseline, with no claim about physical bus capacity.

The serial layer also drops the error mask, a failing queue query can leave the UI connected, and a reconnect can count old frames against a new time window. Fix these once in C#. Keep the old binary and tests as independent comparison tools. Port and test the useful native serial and bounded recorder code. Leave the PowerShell UI frozen.

### Proposed technical choices

- **Application** · Pure C# WinForms with a single STA entry point. Keep the existing Windows desktop interaction model. Extract device-independent modules under `src/` and use in-process calls. No PowerShell engine in the new EXE.
- **Build** · Use the installed .NET 11 SDK, SDK-style projects and stable C# defaults. Target `net11.0` for the core and `net11.0-windows` for WinForms and native adapters. [global.json](../global.json) selects stable 11.0 SDKs. The [desktop probe](../build/EnvironmentProbe/EnvironmentProbe.csproj) was tested with SDK 11.0.101 and Windows Desktop runtime 11.0.1 on x64. No additional compiler is needed.
- **Distribution** · Target a self-contained, untrimmed `win-x64` single EXE with ordinary user privileges and no installer or downloads on the boat. Keep build artifacts separate from the current release. [Microsoft distinguishes single-file bundling from carrying the runtime](https://learn.microsoft.com/en-us/dotnet/core/deploying/single-file/overview). Verify self-contained packaging separately before cutover. Add other architectures only with an explicit target and tests. No release upload is part of this plan.
- **Evidence** · Keep the raw frames, known capture gaps and decoded values distinguishable. Errors in analytics must leave raw recording available where I/O still works. Passive observation is the default. Active discovery has a separate decision and bench track.

## Start the team

Use the Git repository **NMEA2000-Diagnostic-App** inside the workspace. Its `main` branch at the time of review was `cea2235abbdfc79e0fdf4bf374581cda243966e2`. The parent contains a duplicate script, a separate empty Git history and an older default EXE. Run every command below from the inner repository. Check local changes before editing and keep any user work.

```powershell
git rev-parse --show-toplevel
git status --short --branch
git rev-parse HEAD
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build\Test-CSharpEnvironment.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\docs\development\Get-NextTasks.ps1
```

The [environment test](../build/Test-CSharpEnvironment.ps1) locates the SDK even if a running shell has a stale PATH. Both the installed-runtime and `-SelfContained` probes passed with SDK 11.0.101. Microsoft runtime packs are cached under `.build/` for offline builds on this host. See [verification](development/verification.md) for the application commands. The following dispatch instructions describe the original work breakdown and how to resume development.

### First dispatch

Use one hands-on coordinator and three concurrent workers. Each row is an independent starting point. With fewer slots, keep the same dependencies and release workers as soon as evidence is accepted.

| Who | Open | First handoff |
| --- | --- | --- |
| Coordinator | [L01](development/capture.md#l01) | Empty C# window, isolated smoke test, named views, explicit source selection and test command |
| Worker 1 | [F01](development/capture.md#f01) | Compile-tested contracts for capture, observations, UI and simulated inputs |
| Worker 2 | [F02](development/capture.md#f02) | Raw bytes, CSVs, expected observations and deterministic fault schedules independent of production code |
| Worker 3 | [F03](development/capture.md#f03) | Reproducible v1.1 baseline, known-bug report and timing measurements |

After F01 and F02, start [serial I/O](development/capture.md#f04), [framing](development/capture.md#f05) and [statistics](development/capture.md#f06) concurrently. The next free slot takes [traffic inspection](development/capture.md#f07). Start the writer, catalog or replay reader when their inputs exist. The lead can assemble the first demonstration while workers build independent components for later milestones.

### Example schedule through G02

The first 15 assignments produce the replacement candidate. The selector predicts these six groups with three workers. They illustrate dependencies. Dispatch the next ready assignment as soon as its prerequisites are accepted. Reassign workers across columns to keep work moving.

| Group | Lead | Worker A | Worker B | Worker C |
| --- | --- | --- | --- | --- |
| 1 | L01 shell and test runner | F01 contracts | F02 fixtures | F03 v1.1 measurements |
| 2 | Review interfaces and example integrations | F04 adapter | F05 parser | F06 timing |
| 3 | Wire the first synthetic session | F07 traffic view | C01 writer | Review capture loss cases |
| 4 | G01 verify the demo | C02 session worker | C03 presentation | Review recorder ordering |
| 5 | Integrate the live-capable shell | C04 load tests | C05 recovery | Repeat regression cases |
| 6 | G02 compare and accept | Investigate failures | Review portability | Verify the final evidence |

Review and integration entries without an ID are supporting work within the existing assignments. Reviews are read-only. With room for later milestones, P01, P02 and P03 can replace spare review slots. G02 remains the priority.

### Milestones and exit criteria

These labels describe internal builds. Assign public versions when preparing a release.

| Gate | User outcome | Required demonstration |
| --- | --- | --- |
| [M1 · G01](development/capture.md#g01) | First standalone C# viewer | Simulated adapter, four familiar views, correct rates after clear and reconnect, persistent failures, pause and filters |
| [M2 · G02](development/capture.md#g02) | Portable capture and CSV parity | Independent capture worker, fault recovery, ordered recording, clean shutdown, parity and load tests |
| [M3 · G03](development/protocol.md#g03) | Identify devices | Reassemble traffic, decode management data, track address changes and identify incomplete transfers |
| [M4 · G04](development/protocol.md#g04) | Inspect live measurements | Decode 13 initial sensor PGNs with units, validity, instances and source bytes |
| [M5 · G05](development/analysis.md#g05) | Troubleshoot the network | Detect one disappearing source among several, explain the finding and show recovery |
| [M6 · G06](development/replay.md#g06) | Investigate away from the boat | Replay v1.1 CSVs, seek, graph, compare, export and capture a fault window |
| [M7 · G07](development/expansion.md#g07) | Share findings and extend inputs | Redacted report, adapter conformance tests and clean-machine passive qualification |
| [Separate TX track](development/expansion.md#a01) | Evaluate optional active discovery | Simulator first, explicit isolated-bench review before physical transmission, independent release decision |

The longest early dependency chain runs through F01/F02, the serial, framing, statistics and recorder modules, C02, the stress and recovery checks, then G02. Protect those assignments if resources are scarce. G01, the catalog, transport logic, display modules and CSV reader can progress alongside it. Avoid starting every future module while current integration failures wait for a fix.

## Ownership

**One writer per area.** Use the [board](development/board.md) as the current assignment list. All paths are relative to the inner repository.

- The lead owns `src/App/`, `tests/Integration/`, `build/`, the root launch and build files, version metadata, product README, screenshot generation, packaging inclusion lists and these planning documents. The lead registers views, injects components and integrates each gate. Keep `NMEA2000Diagnostics.ps1` and its v1.1 tests frozen during the rewrite.
- A worker owns only `src/<Area>/` and `tests/<Area>/`. Examples include `src/Transport/Iso/` and `tests/Transport/Iso/` for P03. A tests-only brief creates nothing under `src/`. Private outputs go under `.build/<ID>/<unique-run>/`. No competing edits to global project files, checked-in screenshots or `dist/`.
- F01 owns shared definitions initially. After acceptance, the lead owns changes to them. Request a change by giving the lead a failing example, minimal signature change, affected modules and compatibility impact. Producers and consumers can use local fakes until a shared update lands.
- In a shared checkout, agents work directly in their assigned directories. They do not switch branches or stage other agents' changes. If isolated worktrees are available, give each the accepted baseline and plan, merge only tested changes and refresh dependent worktrees before dispatch. Do not mix the two approaches for one assignment.
- Each worker provides an explicit file and reference list. The lead builds from accepted sources and the gate's selected features. An unfinished module anywhere else in the checkout must be unable to break another worker's test or enter an unrelated EXE.

## Dispatch and handoff

The [selector](development/Get-NextTasks.ps1) reads the board and brief headings, checks dependency cycles, missing prerequisites, overlapping worker paths and role capacity, then prints available assignments. It does not modify the board or start agents. Run again whenever a slot frees up. Use the forecast for planning only. It assumes equal-duration batches, excludes holds and ignores manual steps.

```powershell
.\docs\development\Get-NextTasks.ps1 -Workers 3 -Through G02 | Format-Table -AutoSize
.\docs\development\Get-NextTasks.ps1 -Workers 3 -Forecast | Format-Table Round,ID,Target,Role,Area
```

1. The coordinator marks the chosen rows `active` and logs the assigned agents and base revision before dispatch. With one coordinator and three workers, never assign four workers. A gate can run alongside workers on isolated modules.
2. Give each worker the assignment below, replacing bracketed fields. Workers inspect the current checkout and their prerequisites first. If a dependency is wrong, report it and work on independent fixtures. The lead records the hold, fixes the board and reassigns free capacity.
3. Accept the worker's bounded changes and tests in the integration checkout. Rerun its checks and one relevant adjacent scenario. Only then mark `done`. Code on an unmerged branch does not satisfy a dependency. Keep the handoff and evidence in the board log.
4. A gate must pass its linked criteria and all previous applicable checks. On failure, isolate the smallest failing case, return it to the relevant owner and hold the gate. If an accepted contract breaks, reopen affected dependents in reverse order before reassigning it.
5. The coordinator can assign a free worker a read-only review of another area's tests. Prioritize capture integrity, state transitions and proof that playback cannot access hardware. Report findings to the owner.

### Coordinator prompt

```text
Execute the C# development plan in NMEA2000-Diagnostic-App through [gate].
Read docs/DEVELOPMENT_PLAN.md, the board, contracts and verification guide.
Use up to three concurrent worker subagents plus yourself as integration lead.
Choose ready assignments using Get-NextTasks.ps1, reserve them on the board,
and give each worker its brief and exclusive area. Limit assignments to the
requested gate and its transitive prerequisites. Refill slots as work finishes.
Keep the legacy viewer available. Integrate and verify each handoff, record
evidence and finish the requested gate. Use synthetic data only. Do not
contact hardware, publish, or proceed through manual holds. Report verified
outcomes, remaining risks and the next ready assignments.
```

### Worker prompt

```text
Implement [ID] from docs/development/[brief] at [accepted revision].
Read the relevant contracts and verification cases. Your only write areas are
[production path if applicable], [test path] and .build/[ID]/<run>/.
Use accepted dependencies [IDs]. Start with the specified failing case.
Keep the existing PowerShell implementation unchanged. Use explicit sources,
independent expected results, an injected clock and fake I/O where applicable.
No hardware, releases, shared files, board edits or additional delegation.
Send the lead the smallest reproducible blocker if a contract must change.
Return your files, public entry points, integration instructions, exact commands,
results, evidence paths, remaining risks and one case the lead should rerun.
```

### First useful stopping point

For a trial execution, request **G01**. For a usable replacement candidate, request **G02**. G02 is the first point to compare on a passive hardware setup with separate authorization. Continue offline features without waiting for equipment. Keep the legacy executable available until the [cutover checklist](development/verification.md#cutover) passes.
