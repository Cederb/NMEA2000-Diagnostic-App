# Preview 29 · Workspace UI review

[Operator guide](../VESSEL_WORKSPACE.md) · [Previous release](previews-23-28.md) · [Workflow tests](../../tests/Integration/WorkspaceTests.cs)

## Scope and method

This review followed the main Windows workspace from a disconnected start, then a workshop setup with two local UDP receivers, a simulated Modbus server and a six-network replay. It also checked the handoff to the specialist analyzers and the bench. It used the real WinForms controls and rendered their windows off screen. No usability study with operators or onboard testing was conducted.

## First pass

| Task | Observation in Preview 28 | Change |
| --- | --- | --- |
| Start without a capture | Search required evidence, the landing page used only four rows and paths to the catalog and saved vessels were buried in menus. | The start page now has eight keyboard-accessible tasks. Ctrl+K includes tools before any packets arrive. A numeric PGN opens its catalog definitions. |
| Tell simulation from live data | A long footer was easy to miss when switching from a demo to recording. | A text badge in the header identifies the current mode. The footer retains recording counts, sharing controls and errors. The badge describes the workspace, not the electrical state of a CAN controller. |
| Add the first adapter | Empty connection tables offered several disabled row actions. Choosing another hardware family meant cancelling the wizard. | Choose a family from Connections or load a saved setup. Change hardware returns to the previous model selection. Guided saves stay stopped, including after rescanning USB channels. |
| Follow a network problem | Check faults showed the whole vessel. Similar overdue streams had identical names. | The selected network scopes signals, equipment, faults and traffic. Cross-network comparisons include the selected side. Overdue streams show their PGN and source. Follow a finding to the reading, equipment or packet. |
| Work on a small screen | The welcome screen reserved space for evidence, and the header could reserve an unused second line. Disabled dark buttons were difficult to read. | The evidence panel disappears when empty and collapses with Ctrl+E. The header drops its title at small widths. Shorter descriptions and clearer disabled captions retain the task names. |
| Review moving traffic | Incoming frames could move the selected packet off screen while its detail remained visible. | Hold view takes a bounded snapshot of the traffic list. Capture, recording and replay continue. Resume view returns to the newest matches. |

## Second pass

The first walkthrough found that typing on Start could save the query against an empty network page. Back now restores Start, while returning from a result restores its search. Minimum-size renders also revealed truncated descriptions and an unnecessary header row. Both were corrected. The second pass added network selection and quick filters to the existing Filter menu. Copy details copies the selected text, or the full detail if nothing is selected. The clipboard can contain private information.

### Screens from the release checks

- [Start at the minimum window size](../screenshots/preview29-small-start.png)
- [Choose an input family](../screenshots/preview29-empty.png)
- [Find a field definition before capture](../screenshots/preview29-catalog.png)
- [Investigate a network fault](../screenshots/preview29-network-faults.png)
- [Hold traffic during a recording](../screenshots/preview29-held.png)
- [Compact night layout](../screenshots/preview29-compact-connections.png)

### Limits

The catalog shortcut is read-only. Custom definitions remain managed in the NMEA 2000 specialist window. Only one traffic snapshot is held, with up to 4,096 packets. It is local to the current page and clears on navigation or a replay seek. A recording is needed to retain a longer interval. The review did not change adapter drivers, protocol decoders, MCP permissions or hardware output eligibility.

## Release checks

The Windows x64 self-contained build is `dist/NMEA2000Diagnostics-2.0.0-preview.29-win-x64.exe`. Size is 129,126,074 bytes. SHA-256 is `0274EB5140D56B6C83B0DE6C1B97DFC9A003A157FAFB69FEDB0FF573F8D14F2F`.

- Ten targeted suites passed at 96 DPI, covering the workspace, specialist analyzers, bench, adapters and input processing. The full `.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -IncludeLoad -Legacy` run passed all 52 suites at 144 DPI.
- Before any input opened, searching for Waveshare reached Connections. Searching for 127488 opened the populated catalog without editing controls. Returning to Start restored the launcher. The hardware picker retained its family and model on a change of hardware.
- The six-input simulation exercised navigation from one network to its findings, a reading and equipment, then back to the original network. The compact rendering retained all eight launch actions. Hiding details increased the available table height.
- Two loopback UDP receivers supplied a depth reading and a heading. During Hold view the display remained at two entries while a stop boundary and another reading reached the recording. Resume view displayed all four entries. The restart and replay test preserved both sources.
- The paced capture test retained 60,000 of 60,000 frames. A separate accelerated 30-minute test retained 178,800 rows and all six injected gaps. The legacy CSV round trip preserved 523 rows and 15 columns.
- Startup and the 23-tool offline MCP check passed. The file copied into `dist` matched the tested hash. It also passed the local client-to-desktop exercise with simulation, status, navigation and gateway evidence. Physical validation remains pending.
