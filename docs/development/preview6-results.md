# Preview 6 verification

Windows x64, .NET SDK 11.0.101 and runtime 11.0.1. Checked on 25 December 2026.

[CAN workspace and sources](../BATTERY_CAN.md) · [Synthetic JK recording](../samples/jk-v21.csv) · [Protocol architecture](can-protocols.md) · [Preview guide](../CSHARP_PREVIEW.md)

| Check | Result |
| --- | --- |
| Battery decoding | Passed synthetic examples for all 11 profiles. Covered both JK current conventions using native signed values, cell padding, alarms, pack separation, invalid lengths, remote frames, CRC and checksum errors, staleness and gaps. |
| Capture and replay | A simulated adapter delivered standard and extended frames through the capture worker and CSV writer. Strict import recovered settings, raw bytes and decoded values. Selection and range export retained CAN metadata. A separate test assembler checked seek isolation and end-of-input handling. |
| Desktop | 33 suites passed at 96 DPI. 35 suites including load and soak passed at 144 DPI. Offscreen checks exercised profile changes, an unset and applied Orion ID, frame filters, step, start, end, tied timestamps and returning from a recording. |
| Compatibility | The PowerShell compatibility test checked 523 rows and 15 columns through the original NMEA log format. The existing marine decoder, replay, Victron and UI suites passed. |
| Shared pipeline | The paced synthetic load test recorded 60,000 of 60,000 frames at approximately 1,000 frames per second. The accelerated 30-minute test verified 178,800 rows, six gaps and six segments. These are shared pipeline tests, not battery-specific hardware benchmarks. |
| Packaging | The isolated self-contained executable passed its smoke test. The copy under `dist` matched the tested SHA-256 and passed a second hidden smoke launch. A test-only reference comparison was subsequently made explicit and the runner compiled with zero warnings and zero errors. |

The portable preview is `dist\NMEA2000Diagnostics-2.0.0-preview.6-win-x64.exe`. Size is 127,008,952 bytes. SHA-256 is `F65606CD64BDAC60967E49565FE6FEF78A226F4ABB525220D1D4664B5A37939C`.

## Reproduce

```powershell
.\build\Test-Candidate.ps1 -Task Protocol
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -LogicalDpi -Legacy
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -IncludeLoad -Legacy
```

## Pending checks

No physical adapter, battery or vehicle was used. Compare each profile against a capture with known current direction, voltage, SOC, enabled sensors and reported faults. Verify the configured CAN bitrate and which identifier widths the adapter actually delivers. Prioritize a mixed-width JK V2.1 capture, the JBD CRC byte order, Daly group numbering, Orion word order and community-derived BYD and Pytes variants. Unsupported fields and unrecognized messages remain available as raw bytes. ISO-TP and UDS are future work.
