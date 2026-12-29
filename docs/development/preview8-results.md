# Preview 8 verification

Windows x64, .NET SDK 11.0.101 and runtime 11.0.1. Checked on 25 December 2026.

[Extension guide](../J1939_EXTENSIONS.md) · [Test recording](../samples/engine-import-test.csv) · [Core tests](../../tests/Decoders/EngineDatabaseTests.cs) · [Desktop tests](../../tests/Integration/CanWorkspaceTests.cs)

| Check | Result |
| --- | --- |
| Manufacturer data | 44 supplemental fields on 16 PGNs, including one shared with the base catalog. Checked example values for Volvo Penta VP71, Scania DLN2/7/8, Caterpillar auxiliary temperatures and source 241 exhaust signals, Onan type-specific load, MTU Smart Connect and common water-in-fuel status. Checked the QSM11 fault match, wrong models, unrecognized sources, source reuse and the MAN reference count. |
| Local definitions | DBC extended IDs, signed Intel, Motorola, simple multiplexing, labels, SPN annotations, model-scoped JSON, CSV scaling, offsets and one-based positions. Synthetic XLSX package with a second sheet, sparse columns, shared strings, inline strings and a formula row. Confirmed rejection of invalid DTD, overlap, duplicate JSON keys, out-of-bounds fields, missing manufacturer scope, standard CAN IDs and unsupported float signals. |
| Desktop | Replayed 25 frames, added nine local signals from the supplied three files and verified interpreted values, source isolation, local persistence, removal and replay position. Checked the new dialog and reference screens at 96 and 144 DPI. |
| Compatibility | The PowerShell compatibility test checked 523 rows and 15 columns through the original NMEA log format. NMEA, Victron, battery, capture and replay tests passed. |
| Load and soak | The shared pipeline recorded 60,000 of 60,000 paced frames at 999.96 frames per second. The accelerated 30-minute test verified 178,800 rows, six gaps and six segments. |
| Portable app | A first publish exposed an internal lookup used by the desktop assembly. The lookup is now public. The final self-contained executable ran in isolation and the distribution copy matched its hash and passed a second hidden smoke test. |

Final load run at 144 DPI · 37 suites passed. Desktop run at 96 DPI · 35 suites passed. The distributed binary is `dist\NMEA2000Diagnostics-2.0.0-preview.8-win-x64.exe` from the 144 DPI run, 127,524,024 bytes. SHA-256 `12AE51579A4D47D86572AF948ADBBE7CFF3DFB231F7F38C2C9176ED76A280BE2`.

## Reproduce

```powershell
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -LogicalDpi -Legacy
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -IncludeLoad -Legacy
```

## Remaining checks

No physical engine, adapter or licensed SAE Digital Annex workbook was used. Validate actual workbook editions and compare raw bytes and scaled readings with synchronized instrument readings. Test each engine revision separately. Complete proprietary EVC and MMDS wire layouts remain unavailable. Unsupported signals and unknown groups should be checked against the original recording. This preview is a passive diagnostic aid.
