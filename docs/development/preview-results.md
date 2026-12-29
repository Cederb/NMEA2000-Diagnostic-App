# C# preview verification · 2026-12-25

[Quick start](../CSHARP_PREVIEW.md) · [Assignment board](board.md) · [Full acceptance criteria](verification.md) · [Hardware hold](../../src/Discovery/Review/README.md)

**Local software result**. The integration lead and three parallel workers implemented the passive desktop preview against the v1.1 checkout `cea2235`. The final cumulative run passed **22 suites with zero failures**, plus the cross-language CSV check and the isolated single-EXE launch. The integration test uses real WinForms controls with synthetic input. No physical adapter or marine network was accessed. Release qualification remains open.

## Reproduce

Run from the inner Git repository. The build host used Windows x64 build 26300, AMD64 Family 25 Model 80, 16 logical processors, SDK 11.0.101, .NET desktop runtime 11.0.1 and 144 DPI. See [runtime pack setup](verification.md#commands) for an uncached host.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\Baseline\Measure-Legacy.ps1
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -IncludeLoad -Legacy
.\docs\development\Get-NextTasks.ps1 -Forecast
```

A separate build of `Nmea.Diagnostics.slnx` passed with `-m:1` and its no-argument runner passed all 20 quick suites from the output directory. Parallel solution restore exited without a diagnostic inside the sandbox. The same offline solution built normally outside it with zero warnings and zero errors. The documented project scripts passed inside the sandbox without the single-worker switch. `-LogicalDpi` runs the test process in virtualized 96 DPI without changing the display settings. The 96 and 144 DPI quick runs each passed 20 suites. The combined `-Gate G07 -Mode Development -IncludeLoad -Legacy -LogicalDpi` run also passed all 22 suites, PowerShell round trip and framework-dependent smoke launch.

The self-contained G07 run took 149.7 seconds. Its local artifacts are in `.build\All\de3428bb44684ccba82c3f5ae75438ed`. Each rerun creates its own directory. The CSV and screenshot fixtures are synthetic. Test counters are in `test\load-*\load.json` and `soak.json`. The legacy baseline is in `.build\F03\b73e5dd0785f49d2b845b7291e77976d`. The binary in `dist` was copied from the tested isolated directory and independently smoke-tested again. File hashes refer to those exact local copies.

| Item | Result |
| --- | --- |
| Preview | `NMEA2000Diagnostics-2.0.0-preview-win-x64.exe` · product version 2.0.0-preview.1 · 123,376,824 bytes |
| Preview SHA-256 | `DB47B7BCE0F496136F1F83E91B7BB7F02A5594BB69591DA57CB7EE59BF23729F` |
| Preserved viewer | `NMEA2000Diagnostics.exe` · 1.1.0.0 · 63,488 bytes |
| Original EXE SHA-256 | `D73A328168B5FCCB4D87E0316ED1F2ED1DBCAA72237F0FE809481630503A3CDB` |
| Original script SHA-256 | `6A6CED011749F115E6E735781BD3FBEA97393965B555B9F3EF8E0672B2BB8B6D` |

## Coverage and behavior changes

| Checks | Outcome on this host |
| --- | --- |
| Q01–Q05 | Fake serial open, purge, query, mode, read and disconnect failures. Faults remain visible. Malformed frames, arbitrary chunk boundaries, noise and invalid claims have regression tests. Remote traffic cannot claim a device |
| Q06–Q08 | Monotonic rates restart at session boundaries. Inactive sources are separate from seen sources. Filters, display freeze, selection, stale generations and bounded history tested |
| Q09–Q10 | Windows PowerShell recorded 523 frames, including a partial clear, repeated claim, mode change and final standard remote frame. C# reimported and exported every row. PowerShell compared all 14 non-description columns exactly. The 15th field uses the current PGN catalog. Close, disconnect, header-only, saturation, blocked disk and flush errors tested |
| Q11 | Off-screen desktop workflow, settings and replay at 144 DPI and virtualized 96 DPI, including 1100×700, 1240×820 and 1320×840. Isolated EXE started in Demo and closed normally. Physical display checks at other settings and clean PC checks remain pending |
| Q12–Q15 | NAME changes, conflicting claims, transport loss and reconstruction, field validity, clock gaps and sensor deadlines tested. In a live-paced desktop Demo, source 15's heading warning opened and resolved while 35 continued |
| Q16–Q17 | Tied records, corrupt input, seek rebuilds, cancellation, comparison, exports, archives and report redaction exercised. The million-sample graph fixture reduced to 1,597 display points in 16.3 ms. Graph history is based on display samples |
| Q18 | Simulator-only state, retry, cancellation and interlock tests passed. Production project source lists exclude the discovery simulator and guard. A metadata string check on both application assemblies found no simulation class or PowerShell engine references |

## Local performance

**Timed synthetic capture** used a separately paced source, Silent configuration context, 2,000,000 serial baud, local CSV, a 500-frame view and a two-second UI stall. These tests measure software on this host. They cannot establish adapter throughput or physical bus completeness.

| Measure | Observed |
| --- | --- |
| 60-second run | 999.99 frames/s · 60,000 input · 60,000 accepted · 60,000 verified ordered CSV rows |
| During the forced UI stall | 2,060 additional frames visible in capture snapshots |
| Writer queue | Peak 40 of 16,384 · zero rejected frames |
| 543 full off-screen refreshes | 95th percentile 16.40 ms · max 61.98 ms |
| 59 session commands | 95th percentile 0.62 ms · max 1.00 ms |
| Process peak working set through timed test | 116,244,480 bytes including harness |
| 50 simulated connection and recording cycles | 347 retained handles and 19 threads at each ten-cycle sample after collection. Working set 91.8–95.3 MB |

**Accelerated mixed trace** exercised 30 minutes of virtual time in 1.49 seconds. Four streams produced 178,800 frames at 100 frames/s outside six two-second gaps. All six five-minute segments matched the input IDs, bytes and elapsed times. The archive queue peaked at 8,193 of 16,384 with producer pacing above 8,192. Process working set at virtual minutes 1, 5, 10, 15, 20, 25 and 30 was 104.7, 112.0, 113.8, 117.5, 118.8, 121.3 and 126.2 MB.

**Real-time mixed trace** passed in 1,800.54 seconds. `-Task All -PacedSoak -Legacy` verified all 178,800 rows, six gaps and six segments of 29,800 rows each. The queue peaked at 10 of 16,384. Process working set at minutes 1, 5, 10, 15, 20, 25 and 30 was 97.1, 97.5, 97.6, 97.8, 101.3, 101.7 and 101.7 MB. Sampled managed memory ranged from 1.4 to 9.6 MB. The run started on the earlier integration build before parallel review fixes to fault triggers, recovery, storage admission, analysis and playback. The final source passed the same accelerated trace, the one-minute timed producer and the new targeted regressions. Local paced evidence is in `.build\All\eb605ea3c15046109b33318c40a86ca8\soak.json`.

**Microbenchmarks** used three runs of 25 batches of 40 frames. The original viewer measured a median 668 frames/s with recording off (656–690) and 529 with a null stream (469–549). Its 500-row hidden refresh medians were 227 and 201 ms. C# mixed parsing and analysis took a median 2.25 ms per 1,000 frames (2.19–3.94) and 2.12 ms with null-writer admission (1.89–2.83). The mix, warm-up and asynchronous writer differ. Use the independent timed run for throughput expectations.

## Release decision

- **Ready for local evaluation** on this x64 Windows host. Self-contained distribution includes the runtime. Framework-dependent development builds require the installed .NET 11 desktop runtime. ARM64 and x86 have no verified build.
- **Pending before cutover**. Test clean Windows 10 and 11 x64 machines without .NET installed, check read-only launch and remaining DPI settings, and complete authorized physical adapter tests. Verify mode behavior, reception against an independent trace, remote-frame DLC behavior, unplug/recovery and sustained recording. The 150% off-screen renders do not cover the whole display matrix.
- **Discovery remains held**. The exact firmware, identity, mode verification, observer and isolated trial authorization remain unresolved. B01 and B02 are manual. A03 and GTX depend on those reviews. No bench provider or active discovery command is shipped.
- **Rollback**. Close the preview and run the preserved v1.1 EXE or PowerShell launcher. Keep any partial files and check their timestamps before relying on them. No release, installer, launcher switch or public upload occurred.
