# Monitoring, investigation and verification · Previews 67–72

The same packet can appear in the foreground monitor, a background recording, a history search and a technician's report. Keep the recording identifier, network, sequence and original UTC together. Track gaps and time uncertainty. Treat an association as a lead until independently checked.

## Release sequence

| Phase | Deliverables | Acceptance checks |
| --- | --- | --- |
| A · 67–68 | Independent passive recording, configurable recovery, desktop watch, indexed history and MCP search | Exercise loopback, interruption, deliberate stop, retention, multiple files, cancellation, pagination, protected data and lookup by original evidence. |
| B · 69–70 | Equipment and network relationships, recurring disturbances and operating conditions | Compare healthy and incident recordings. Keep observed, inferred and operator-entered relationships distinct. Expose ambiguous identities, partial coverage and alternatives. |
| C · 71–72 | Repeatable bench procedures and MCP investigations | Rehearse on generated traffic, honor local grants, handle missing observations, and reproduce an investigation with the distributed executable. |

Use an isolated application build and synthetic files at each boundary. No setup step requires a physical adapter. Do not start automatic monitoring, capture media or change Windows settings during automated checks.

## Phase A

The [watch dashboard](watch-window67.md) manages the [passive recording runtime](watch67.md). From **Tools → Unattended monitoring…**, select stopped inputs, choose a local destination and review rotation, available disk and opt-ins. The dashboard can close. The application stays running. Exit stops the watch after finalizing the active segment. The tray icon can restore the window or stop the watch.

Automatic sign-in startup is optional and applies to the current Windows user. It registers the published executable with `--watch-signin`. Keep it at the same path or disable startup before moving it. This runs at interactive sign-in, so a locked machine awaiting sign-in after reboot still has a gap. Resume after interruption is separate. An interrupted watch with this option restarts on the next normal launch, using a fresh folder. An intentional stop clears the interruption marker. Recover old segments from the previous folder. No camera, microphone, output, polling or agent grant is restored.

Choose **Tools → Search recording history…** and select individual `.marine` files or the watch folder. Searches cover completed segments. Use a message, signal and unit, optional UTC bounds and an exclusive threshold. **First per episode** groups consecutive matching readings. **Resumed after silence** finds the first matching point following a pause at least as long as the chosen milliseconds. A message that never returns will not produce a resumption. Gaps and recording boundaries reset continuity. Check original timestamps before interpreting results. **Open at packet** verifies the hit and loads its recording at the packet time. Stop foreground inputs before replay.

The [history index](history68.md) is a derived local copy. Protect `%LOCALAPPDATA%\NMEA2000Diagnostics\History` like the recordings. A cache can contain decoded measurements even after a recording is moved. With the app and MCP servers stopped the derived files can be removed and rebuilt from originals. The interactive **Investigate faults** window keeps its existing bounded snapshot for detailed review.

For MCP launch with approved `--capture` files or `--watch-folder` and a local session directory. The folder option takes a snapshot of completed segment paths at launch. Open source `history` for consecutive recordings with repeated network labels. Use `captures` for a synchronized replay of separate networks. Run `marine_search_history` with `action=streams`, then `action=search` with a returned key. Keep the current `runId` and repeat identical arguments when indexing or searching is in progress. Cancel pending work with `action=cancel`. The desktop can search the current shared UTC recording. **Share watch health** separately enables counters for the selected watch in `marine_monitor_status`. It cannot grant access to recordings or enable control of the watch.

## Phase B

Use [Vessel topology](topology69.md) for a bounded investigation of sources, changing addresses, firmware, observed traffic and manually documented connections. Select a numeric stream in recording history and choose **Signal trend…** to view the lowest and highest reading per UTC interval. Select a recording and network, choose a resolution, hover over a time bin for its values or click it to zoom. **List interval** returns the observations for that interval. The chart combines reporting sources on the selected network for this metric and unit. Confirm source identity before attributing a change to an individual device.

**Recurring faults & conditions…** groups [repeated patterns](recurring70.md) and compares [operating conditions](operating70.md). Choose a reference interval for the matching equipment and operating state. In the packaged incident example use a minimum occurrence count of one. Reports keep counts and a bounded set of representative examples. Time coincidence alone cannot establish cause.

For agents, use `marine_topology` with the current `scanId` from `marine_correlate`. Use `marine_recurring` with `action=patterns` on indexed recordings, then `action=occurrences` and a pattern reference to retrieve packet evidence. Use `marine_search_history` with `action=trend` and an exact recording, network, key and unit to inspect low and high readings. Optional `--conditions-dir` exposes local baseline choices in `marine_status`. Select an opaque `condition` in `marine_correlate` and review `marine_baseline_compare`. Optional `--index-dir` chooses an existing local directory for the cache.

## Phase C

Choose **Tools → Equipment tests… → Workshop procedure…** for [reusable checks](procedures71.md). The [panel exercise](workshop71.md) demonstrates separate timed windows for a signal change, the display, a warning light and a tone. An independently observed response and a successful rehearsal answer different questions. Review every proposed output against the selected local target. A matching message can be an echo.

The [MCP procedure tools](agent-procedures72.md) can generate a plan, run a virtual rehearsal and evaluate observations. An existing locally approved output session can map reviewed rows to the procedure. Only the separate output tools can submit those rows. The [investigation log](investigation72.md) collects case, pattern, procedure and coverage evidence, supports explicit checkpoints and exports a separate redacted report. It never restores permission to access a device or recording.

## Checks

The watch tests use simulated storage, a fake sign-in registration callback, and isolated TCP and UDP loopback. Windows logon, actual sleep inhibition, physical listen-only operation, onboard electrical disturbances and multi-day unattended running require separate field checks. The benchmark compresses seven days of timestamped synthetic data into a short test. Its working set concerns the isolated index process, excluding the desktop and media.

### Results on the development PC

The Windows regression run passed all 105 suites with zero build warnings or errors. The load checks included continuous capture of 500,011 packets across two parts. The legacy CSV round trip preserved 523 rows and 15 columns. The final focused run passed 12 suites at 96 DPI after fixes to evidence selection and silence handling. The portable client passed ten desktop integration suites, including named-pipe access, a virtual procedure and a local log, with loopback for active output. All 54 offline tool schemas passed validation and desktop discovery exposed 58 tools.

The [optional load test](history68.md#reproduce-the-load-check) generated 100,000,000 packets across seven days of synthetic UTC time. It used four workers on seven archives. The first run exposed a slow voltage search. The revised index stores exact value counts for low-cardinality pages. For other pages or partial time intervals it falls back to reading individual measurements. The second run reused the same source archives and built a fresh index.

| Measurement | First run | Revised index |
| --- | ---: | ---: |
| Reopen and verify 12,397 cached pages | 98.587 s | 76.319 s |
| Count 10,000,004 RPM readings and return the first 50 | 210 ms | 193 ms |
| Count 5,005 battery readings below 10.5 V and return the first 100 | 9,182 ms | 259 ms |
| Query the last five minutes and return ten packets | 112 ms | 63 ms |
| Resolve a selected packet against its original bytes | 19 ms | 13 ms |
| Peak process working set | 211 MB | 188 MB |
| Derived cache size | 1.82 GB | 1.87 GB |

Cold indexing of the existing archives took about 425 seconds with other builds running. The search figures start after the index has opened. Repeated payloads and few distinct values favor this workload. These results do not set a two-second guarantee for arbitrary captures, whole-history correlation, multi-frame messages or cache verification.

### Reproduce the release checks

Use the [Windows build instructions](../CSHARP_PREVIEW.md#build-and-test) and run these checks in PowerShell from the inner repository directory. The desktop bridge needs a normal Windows user session with local named pipe support.

```powershell
.\build\Test-Candidate.ps1 -Task All -IncludeLoad -Legacy
.\build\Test-Mcp.ps1 -ValidateSchemas
.\build\Test-McpDesktop.ps1
.\build\Test-McpWorkshop.ps1
.\build\Test-FFmpegBundle.ps1
```

The [workshop package](../../build/Pack-Workshop.ps1) contains the executable, [quick start](../Preview72-Start.txt), two generated boat recordings with index and media companions, and the healthy baseline. The packer verifies the contents of all nine entries. Both the executable and a fresh extraction passed the two-process investigation exercise. The generated incident produced a single 9.2 V excursion. The desktop panel procedure passed all eight checks, including the 200 ms display delay and 300 ms lamp and alarm delays. The MCP example checked five independent signal, visual and sound conditions, resumed three entries in a new process and exported a redacted report without opening the recording again.

### Local releases

| Windows x64 file under `dist` | SHA-256 |
| --- | --- |
| `NMEA2000Diagnostics-2.0.0-preview.68-win-x64.exe` | `3945BDBBA46DD888761AB948F6F2C429C0274D3834ECBDF23CB17CEE4E8C1C02` |
| `NMEA2000Diagnostics-2.0.0-preview.70-win-x64.exe` | `ABAAA266167F4933067DBC0D7917F183809FC971D4027ACB5FE1FBEC6401DC26` |
| `NMEA2000Diagnostics-2.0.0-preview.72-win-x64.exe` | `ABB95F35392708218C149696CF6912107C3B5A32E3CCD89661BB9B2098694BF1` |
| `Marine-Diagnostics-Preview-72-win-x64.zip` | `325F0295D50BCCD46059E2484FBF5ED8E1876030215D1278BD6B092B8963553F` |
