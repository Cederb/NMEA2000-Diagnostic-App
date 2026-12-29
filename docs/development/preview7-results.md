# Preview 7 verification

Windows x64, .NET SDK 11.0.101 and runtime 11.0.1. Checked on 25 December 2026.

[J1939 guide](../J1939.md) · [Engine makes and sources](../j1939-engine-makes.csv) · [Synthetic recording](../samples/j1939-engines.csv) · [Protocol architecture](can-protocols.md)

| Check | Result |
| --- | --- |
| Catalog | All 68 telemetry PGNs produced the expected field counts across 283 fields. The tests exercise selected physical values and status patterns. They do not independently verify every conversion. The reference checks cover 28 makes, 1,652 NAME entries and 75 distinct model-specific fault references. |
| Identity and faults | Simulated two source addresses, address reuse, a NAME changing address, component and software identification, active and previous DTCs, explicit zero DTCs, large SPNs and legacy conversion flags. Confirmed matching and nonmatching OXE and Onan models. |
| Transport | Exercised single-frame, BAM and directed RTS/CTS data, waiting for acknowledgement, out-of-order sequences, timeout, gaps and EOF. |
| Desktop | 34 suites passed at 96 DPI. 36 suites including load and soak passed at 144 DPI. Both test builds reported zero warnings or errors. Offscreen checks used the make guide, supplier search, PGN and OEM indexes, both simulated engines, fault tabs, raw filtering and switching profiles at the current position. Both runs generated identical 510-frame CSV files. |
| Compatibility | The PowerShell compatibility test checked 523 rows and 15 columns through the original NMEA log format. The existing NMEA, Victron, battery, capture and replay suites passed. |
| Shared pipeline | The paced synthetic load test recorded 60,000 of 60,000 frames at 999.87 frames per second. The accelerated 30-minute test verified 178,800 rows, six gaps and six segments. These runs exercise the shared pipeline. |
| Packaging | Both isolated self-contained executables passed smoke testing. The 144 DPI run supplied the distribution copy. Its hash matched after copying and a second hidden smoke launch exited with code 0. |

The portable preview is `dist\NMEA2000Diagnostics-2.0.0-preview.7-win-x64.exe`. Size is 127,446,200 bytes. SHA-256 is `DAE13AA8746FF5B4ABD42325EA77A7EF36456D1528110B9A538BF8538D1E6663`.

## Reproduce

```powershell
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -LogicalDpi -Legacy
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -IncludeLoad -Legacy
```

## Pending checks

All engine tests were synthetic. No live engine, controller, gateway or adapter was tested. Confirm the adapter's silent behavior, received identifier widths and bitrate on a suitable bench. Compare timestamped RPM, fuel, pressure and temperature readings against the engine display. Check source identities, unknown PGNs and diagnostic reports against the exact engine and controller revisions. Prioritize a real twin-engine recording and field examples for each model-specific reference. Do not rely on the preview as a vessel alarm system.
