# Preview 3 verification

Windows x64, .NET SDK 11.0.101, runtime 11.0.1, 25 December 2026.

[PGN catalog and licensing](../../src/Catalog/README.md) · [Synthetic decoder recording](../samples/decoder-tour.csv) · [Preview guide](../CSHARP_PREVIEW.md)

![Catalog filtered to PGN 130824 with three manufacturer layouts and the first layout’s fields](../screenshots/preview3-catalog.png)

## Automated checks

| Check | Result |
| --- | --- |
| Catalog integrity | 654 entries from CANboat 10.1.0, including 646 definitions of 346 PGNs. Eight range fallbacks are excluded from dispatch. |
| Structural checks | For each specific definition, exercise its match values with synthetic zero, all-ones and alternating-bit bodies, short inputs and empty input. Each fixed-length layout must resolve with a correctly sized zero-filled body and its discriminator bits set. |
| Independent byte examples | Signed angles, turn rate, navigation coordinates, clock, humidity, temperature, DC status, charger, switch bank, gear, satellite identities, GNSS station details, AIS text, ISO transfer, group parameters, key/value fields, nested repeats and float decoding. |
| Replay | 27 synthetic CAN frames, 17 completed messages, 15 PGNs. Strict import, seek, field equivalence, missing capacity sample and AIS report redaction checked. |
| Desktop | Searched the disconnected catalog by PGN and field, checked empty results, exercised the four new Demo PGNs and rendered narrow and wide layouts. |
| Load and legacy gate | 29 suites passed at 144 DPI. 60,000 frames supplied at 999.86 frames/s, 60,000 ordered CSV rows, 2,100 received during a two-second UI stall. UI refresh p95 was 13.36 ms across 538 samples. PGN 127257 accounted for one quarter of the paced input after the initial address claims. |
| Archive and CSV | Accelerated 30-minute input with 178,800 rows, six gaps and six segments. The PowerShell round trip retained 523 rows and 15 columns, regenerating PGN descriptions. |
| Final packaging | After disabling Plot for text values, 27 suites passed at 96 DPI, including the text-to-numeric selection test. Self-contained single-file launch and isolated smoke test passed. |

The full load and legacy run preceded the final Plot button change. Both runs were software-only. No vessel recording, physical adapter, live bus, or real-time 30-minute soak was used. The tests verify specific meanings and defensive handling of malformed data. They do not establish that every vendor variant is correct in the field.

## Reproduce

```powershell
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -IncludeLoad -Legacy
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -LogicalDpi
```

The local portable build is `dist\NMEA2000Diagnostics-2.0.0-preview.3-win-x64.exe`. Its SHA-256 is `C40E1733B33E1A11FC07425A94452351C789EBC956689F89402B77AA03B0B616`.
