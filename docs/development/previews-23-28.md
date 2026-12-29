# Vessel workspace development plan · Previews 23–28

Deliver one cumulative Windows build. Preserve existing file formats, single-bus tools, offline analysis and operator control. Validate using synthetic data, loopback and simulated devices. Physical qualification stays pending.

| Milestone | Work and acceptance |
| --- | --- |
| 23 · Connections | Separate a configured input from its running worker. Add a hardware-first setup path, fast editor, start, stop, retry, duplicate, edit, remove and scoped traffic. Two simultaneous loopback feeds must survive one restart with continuous recording, explicit gaps and monotonic sequence numbers. No automatic polling. |
| 24 · Vessel setups | Add versioned local files for channel settings, rules, signal comparisons, equipment names, dashboard and presentation preferences. Validate the entire file before replacement, reject conflicts, never store permission grants, restore stopped. Verify round trips, malformed files, duplicate channel handling and independent vessel copies. |
| 25 · Navigation | Use one multi-network workspace for day-to-day operations. Keep specialist analyzers accessible. Provide overview, connections, equipment, signals, diagnostics, raw evidence, recordings, commissioning, test bench, settings and AI. Keep Back, direct search and compact layouts usable. |
| 26 · Topology | Draw input and observed equipment paths with explicit provenance. Separate operator-defined comparisons from inferred relationships. Surface connection state, last valid data, traffic rate, rejection and recovery suggestions. Never infer physical cabling or verified silent operation from received packets. |
| 27 · Dashboard | Pin and reorder signals, label sources, save preferences, inspect synchronized history, detach a chart and navigate from a sample to retained traffic. Handle stale signals, discontinuities, missing history and replay seek. |
| 28 · Controls and polish | Make active reads and virtual operation visible throughout. Provide immediate stop, MCP activity, revocation and privacy-aware status, keyboard and context actions, day/night styling. Inspect 96 and 144 DPI layouts, run legacy, load, release and desktop MCP checks. |

## Invariants

- The operator starts each configured feed. A reconnect uses the same decoder contract and creates an evidence boundary. A different decoder or register requires a different lane or a fresh run.
- A saved vessel file contains local endpoints and may contain private names. Loading a setup does not open hardware, send traffic, restore AI permissions or start a scenario.
- Capture, replay and simulation are distinct. A gateway controls its own CAN mode. The virtual bench stays separate from live hardware. No additional physical transmission backend is enabled.
- Keep raw evidence accessible from interpreted views. Restrict UI work to retained history, avoid unbounded logs and preserve recording errors.

## Delivery and verification

[Operator guide and screenshots](../VESSEL_WORKSPACE.md) · [Workspace integration checks](../../tests/Integration/WorkspaceTests.cs) · [Agent tests](../../tests/Integration/AgentTests.cs)

The cumulative Windows x64 executable is `dist/NMEA2000Diagnostics-2.0.0-preview.28-win-x64.exe`. Size is 129,101,498 bytes. SHA-256 is `FD7D97FD57BE167134D73F6522AB6EE924FF2C146FF041859A9661DB2BF8FC47`. The original viewer, earlier portable builds and optional hardware libraries are separate.

### Milestone results

| Preview | Implementation and evidence |
| --- | --- |
| 23 | [Connection manager](../../src/App/MarineConnections.cs) and [input editor](../../src/App/MarineEditors.cs). The guided RS485 route restricted protocol choices, staged a channel and duplicated it. Two real UDP loopback sockets supplied compass and depth data. The compass restarted while depth and the writer continued. Replay retained both networks, three operator boundaries, monotonic sequences and stale final readings. Operator stops did not count as decoder errors. |
| 24 | [Vessel settings](../../src/App/ConnectionSetup.cs). Round-tripped UDP, Modbus RTU over TCP with an eight-channel serial preset, CAN FD Ethernet settings, thresholds, comparisons, labels, dashboard and presentation. Rejected duplicate endpoints, case-insensitive name conflicts, unsupported version, hidden-all column layout, unexpected start command and replacement while live. Switching setups left channels closed and isolated pins and labels. |
| 25 | [Desktop startup](../../src/App/Program.cs) opens the vessel workspace. The specialist analyzers remain available through Single bus. Startup smoke exercised the new shell and the existing diagnostic window. Existing CAN, navigation and marine demo suites passed. |
| 26 | [Topology](../../src/App/MarineTopology.cs) groups observed inputs and expands to individual sources. The six-input simulation exercised grouping, source expansion, exact equipment scope and gateway discrepancy. The example pair is distinct from compatibility suggestions. |
| 27 | [Dashboard](../../src/App/MarineDashboard.cs) and [chart](../../src/App/MarinePlot.cs). Exercised pin order, tiles, table, a detached chart, replay rewind, search, signal-to-packet navigation, Back and closing the detached chart on setup replacement. The history shows sampled readings. The live chart follows one signal at a time. |
| 28 | [Workspace actions](../../src/App/MarineWorkspace.cs) and [sharing](../../src/App/AgentEntry.cs). A local TCP peer observed one FC03 read after explicit start. The polling stop control closed that receiver while passive UDP continued. Tested minimized connection status, read-only denial, navigation on the new pages and revocation. The app logs tool names locally without their arguments. |

### Release checks

- .NET SDK 11.0.101. `.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -IncludeLoad -Legacy` passed 52 suites at native 144 DPI. Nine targeted suites passed at logical 96 DPI. Inspection included compact and full window layouts. The second pass corrected night grid contrast, prioritized exact metrics in search, grouped repeated topology paths and tightened narrow navigation.
- The paced capture test recorded 60,000 of 60,000 frames at about 1,000 per second. A separate accelerated 30-minute archive test produced 178,800 rows, six segments and all six injected gaps. The original PowerShell viewer read back 523 rows and 15 columns from the C# export.
- The isolated executable passed startup and MCP stdio checks with 23 offline tools. The final file in `dist` matched the tested SHA-256 and passed the portable client to desktop test, including virtual twin engines, permissions, navigation and gateway evidence.
- All hardware exercises used simulation or loopback. Onboard validation of adapter drivers, USB channel identity, gateway configuration, electrical silence, termination, meter behavior and sustained traffic remains pending. No new physical transmission backend is enabled.
