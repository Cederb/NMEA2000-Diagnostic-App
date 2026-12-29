# NMEA 2000 Diagnostics 2.0.0-preview.2 · Desktop results

25 December 2026 · [Try it](../CSHARP_PREVIEW.md) · [Review and plan](../UI_REFINEMENT_PLAN.md) · [Preview 1 baseline](preview-results.md)

The Windows x64 preview is built locally from the C# source. The desktop tests use actual WinForms controls on an off-screen window with synthetic packets and files. No physical adapter, vessel or online service was used.

## Investigation workflow

Select **Heading overdue** on Overview. In the example below, source 15 stopped sending heading while source 35 sent seven more matching frames. The last good heading is 181.2° true. The display distinguishes the update age from the 500 ms deadline and the duration of the warning. **Frame** opens #629 in this run. **Back** returns to the finding. Sequence numbers and elapsed times vary with the run.

![Heading finding, peer activity, next check and original field value](../screenshots/preview2-health.png)

## Layout results

Fully visible rows at default widths are measured with `DisplayedRowCount(false)`. Replay uses a 48-frame battery fixture with 36 decoded values. The previous review used a Demo excerpt with 54 frames and 16 values. Both fixtures contain more rows than fit at 1100 × 700. Desktop tests navigate all nine views and run the original resize sequence before repeating it in replay.

| Outer size | DPI | Replay Raw traffic | Replay Live data | Target per table |
| --- | ---: | ---: | ---: | ---: |
| 950 × 640 | 144 | 8 | 7 | 5 |
| 1100 × 700 | 144 | 8 | 8 | 8 |
| 950 × 640 | 96 | 11 | 9 | 5 |
| 1100 × 700 | 96 | 14 | 11 | 8 |

At 1100 × 700 and 150% scaling the [previous preview](../ui-review/current-replay.png) showed one complete traffic row. The compact toolbar leaves the payload visible. A [resizable side inspector](../screenshots/preview2-wide.png) opens at wide sizes. The details area moves below the table or collapses on smaller screens. At the minimum width some long measurement labels and optional columns still require details or horizontal scrolling.

![Replay traffic at 1100 by 700 on a 144 DPI desktop](../screenshots/preview2-traffic.png)

## Implemented changes

| Plan item | Delivered and exercised |
| --- | --- |
| A1–A3 · Layout | Delay selection and scrolling during zero-height transitions. Retain the selected record across sorts. Single navigation row with overflow and shortcuts. Compact actions, labelled filters, adjustable details, column reset and clock preferences. |
| B1–B2 · Diagnosis | Focusable findings open the exact Health row. Capture gaps suppress peer conclusions. Back restores filters, selection, scroll, pin, freeze and Follow. Replacing a session or seeking discards stale references. Expired replay frames can be read from the open CSV. |
| C1–C2 · Measurements and replay | Field-specific precision, stale and unavailable states, compatible plot comparisons, indexed finding and gap jumps, tied timestamp tests, report privacy preview and writer status. |
| Incident window | Adjustable before/after interval with coverage review. Damaged ranges stay blocked. An archive manifest with a gap of unknown location blocks interval export for that archive. |
| Vessel baseline | User-selected reference path, common elapsed window, NAME-based movement and rate differences, explicit uncertainty for unidentified devices and gaps. |
| Watchlist and recorded samples | Up to 24 pins. NAME-backed selections follow devices. Exact sample inspection uses an independent replay pass and keeps invalid readings and discontinuities visible. |
| Decoder coverage | Ranks unknown and label-only PGNs by source address and observed count. The current binding is labelled separately. The catalog still decodes 13 sensor PGNs. No representative vessel log was supplied to choose new fields. |

![A short battery voltage excursion inspected at the recorded sample level](../screenshots/preview2-samples.png)

## Verification

Run the following commands in the inner repository after [SDK setup](verification.md).

```powershell
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -IncludeLoad -Legacy
.\build\Test-Candidate.ps1 -Task All -LogicalDpi
```

The 144 DPI full run passed all 27 suites. An additional process ran the same Runner.dll at virtualized 96 DPI with `--logical-dpi` and passed all 25 quick suites. The self-contained G07 launch check used an isolated directory. The working copy keeps the previous preview and the PowerShell executable alongside the new version.

| Check | Observed |
| --- | --- |
| Timed software source | 60,000 input frames at 999.93 frames/s and 60,000 ordered CSV rows verified. During the forced two-second UI stall, capture advanced by 1,980 frames. |
| Desktop refresh | 540 off-screen refreshes at 500 retained rows, 13.49 ms p95 and 26.36 ms maximum. The target is below 50 ms p95. Preview 1 recorded 16.40 ms. A separate intermediate run measured 30.77 ms, so the timings should be treated as host-dependent samples. |
| Legacy interoperability | 523 rows, 15 columns, matching the original PowerShell recording in every column except the regenerated PGN label. |
| Accelerated 30-minute trace | 178,800 rows, six gaps and six segments. The separate real-time 30-minute soak was not repeated for this preview. |
| Local build | Windows x64, SDK 11.0.101, .NET desktop 11.0.1. Final test directory `.build/All/207c82c873fc4d8e9fdd98c1f53ee265`. |

**Portable executable**  `dist/NMEA2000Diagnostics-2.0.0-preview.2-win-x64.exe`

**SHA-256**  `48588E5C91CC26FC88B788063B71ACA9478C810792DA723F7787D51346DFA331`

## Remaining checks

- The Windows tests covered native 144 DPI and virtualized 96 DPI. Verify 125%, 200%, moving between monitors, screen-reader announcements and actual system high contrast on appropriate displays. The five-person timed usability study remains open.
- No live mode, adapter firmware, electrical bus health or CAN transmission capability was tested or added. The [hardware review](../../src/Discovery/Review/README.md) remains in force.
- Assess new decoder candidates with representative vessel logs and documented field definitions. The coverage table counts frames by address. It cannot prove which device held an address earlier in a recording.
