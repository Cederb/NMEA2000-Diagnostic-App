# Preview 5 verification

Windows x64, .NET SDK 11.0.101, runtime 11.0.1, 25 December 2026.

[Victron source references and walkthrough](../VICTRON.md) · [Test recording](../samples/victron-tour.csv) · [Preview guide](../CSHARP_PREVIEW.md)

## Coverage and results

| Check | Result |
| --- | --- |
| Catalog | 717 PGN entries covering 347 distinct PGNs. The register index contains 245 IDs, including 174 previously present as CANboat scalars. One legacy layout, 0xDF04, is opaque. |
| Protocol | Exercised all 245 IDs through assembly with synthetic messages. Independent examples cover firmware, requests, signed values, input limits, charger errors, unavailable readings, 12-bit limits, exponents, switch banks, unknown IDs, source replacement, capture gaps and malformed lengths. |
| Replay | 48 frames, 25 completed messages, 97 fields. Checked signed channel extrema and two frame references per measurement, repeated seek, two separate cells, a negative acknowledgement and serial number redaction. |
| Desktop | The 96 DPI run passed 31 suites. After refining the catalog and cell labels, the final 144 DPI run passed all 33 suites including both load tests. The desktop tests search by register, play the CSV, locate the two cells and render the views. Both runs generated identical CSVs. |
| Load | 60,000 ordered CSV rows from 60,000 inputs at 999.99 frames/s. The receiver took in 2,070 frames during a two-second UI stall. Refresh p95 was 13.12 ms over 542 samples. |
| Archive and compatibility | Accelerated 30-minute input with 178,800 rows, six gaps and six segments. The PowerShell compatibility check verified 523 rows and 15 columns. |
| Packaging | The self-contained single file launched in isolation. Its copy in `dist` matched the tested checksum and passed a second smoke launch. |

These are software-only checks. They use simulated CAN data and no physical Victron hardware. Register formats can vary by device and firmware. The tests do not establish hardware interoperability or certification. The app remains a passive monitor.

## Reproduce

```powershell
.\build\Test-Candidate.ps1 -Task Protocol
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -LogicalDpi -Legacy
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -IncludeLoad -Legacy
```

The local Windows build is `dist\NMEA2000Diagnostics-2.0.0-preview.5-win-x64.exe`. Its SHA-256 is `C953B9D2F2B204FA1EA46B9BF9E1B481B537CA5F80F6C70B8DDF78BC484250A0`.
