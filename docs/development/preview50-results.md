# Previews 43–50 · Desktop interface and recording

[Operator guide](../VESSEL_WORKSPACE.md) · [Plan and T1–T14 exercises](previews-43-50-interface.md) · [Walkthrough](interface-walkthrough.html) · [Build guide](../CSHARP_PREVIEW.md)

The eight work packages were integrated into one Windows x64 preview. The later [Preview 51 output editor](../ACTIVE_OUTPUT.md) is a separate addition. Preview 50 supports deliberate Modbus polling and virtual simulations. It does not contain that output editor.

## Changes and evidence

| Preview | What changed | Reproduce or inspect |
| --- | --- | --- |
| 43 | Independent receiver, file, request and sharing status. Ordered writer cutoffs, flushed packet counts, part rotation, failure reporting and recovery. Stop recording leaves monitoring running. | [Storage contract and measurements](preview43-recording.md) · [Waiting](../screenshots/preview50-waiting.png) · [Failure](../screenshots/preview50-failed.png) |
| 44 | One-bus setup leads with monitor and record. Remembered choices require eligible passive settings. Ambiguous channels require selection. Examples are under Tools. | [First window](../screenshots/preview50-start.png) · [Compatibility and reuse](preview44-49-connection.md) |
| 45 | Grouped navigation, compact rail, focused search, Back, activity, permission and connection controls. Previous routes and the standalone launch option are retained. | [Compact live view](../screenshots/preview50-compact-live.png) · [Search](../screenshots/preview50-finder.png) · [Connections](../screenshots/preview50-connections.png) |
| 46 | Source-aware readings and packet evidence, display freeze, baseline, comparison charts, movable detail pane and local layout preferences. | [Signals and charts](preview46-48-inspection.md) · [Compact signals](../screenshots/preview50-compact-signals.png) · [Pinned charts](../screenshots/preview50-tiles.png) |
| 47 | Local history, selected-folder import, resume, bookmarks, interruptions, relinking, recovery into a copy, comparison and private or redacted export. | [Recording library](../VESSEL_WORKSPACE.md#review-a-recording) · [Tests](../../tests/Integration/RecordingLibraryTests.cs) |
| 48 | Read-only protocol tools and equipment views use the live or replay session. Legacy editors and independent archive operations remain under Separate session. | [Scope by protocol and known differences](preview46-48-inspection.md) · [Tests](../../tests/Integration/InspectionTests.cs) |
| 49 | Explicit read plans, one or all polling stops during recording, separate stop window for blocking dialogs and a clearly labeled virtual bench. | [Two loopback meters](../screenshots/preview50-polling.png) · [Review and stop behavior](preview44-49-connection.md) |
| 50 | Contrast, layout, focus, keyboard actions, state copy, migration and regression checks. Shared MCP recording status omits private file paths. | [Scope and findings](../screenshots/preview50-network-faults.png) · [No matches](../screenshots/preview50-empty.png) · [MCP guide](../MCP.md) |

## Verification on Windows

- The Preview 50 G07 self-contained check passed 63 suites with zero failures. It exercised the existing PowerShell recorder, the legacy 523-row, 15-column CSV exchange, offline replay and an isolated executable. The 60,000-row load retained all rows. The accelerated 30-minute trace processed 178,800 rows with six gaps across six segments.
- The connection, inspection, Marine centre, recording library and workspace suites passed together at 96 and 144 DPI. Agent integration used a local named pipe. Tests exercised simulated identities, loopback, frozen and expired evidence, queue pressure, failing storage, polling while recording, modal stop access and attached analysis views.
- A separate [paced storage test](preview43-recording.md) wrote and replayed 336,000 packets across five profiles. Default rotation was also exercised with 500,011 packets. Throughput figures apply to the generated workload and local storage.
- The original gate exposed a stale MCP version string. The corrected portable executable was rebuilt and passed the stdio run and input/output schema checks for 28 offline tools. Its SHA-256 is `A4F0A679ABDD5CF75DEFEC864D0FB97C1CA908D1D8443CF123CC106ACB5D79DC`.

## Remaining checks and migration

The release is a software preview. No physical adapter, onboard session, actual bus silence or power interruption has been qualified. The two moderated usability rounds, real glare, high contrast and screen-reader testing, the full 120/192 DPI and text scaling matrix, and end-to-end command latency targets remain open. Automated runs provide partial coverage of T1–T14. They cannot establish participant success rates or field readiness.

Keep each original recording with its numbered parts and index. Opening a saved setup leaves it stopped. To revert, finalize recordings and run the previous executable separately. Keep the new reader available for multi-part recordings and use a private export when an older tool requires one file. History removal leaves original recordings on disk. Existing standalone workflows remain available for functions outside the shared inspectors.
