# Preview 9 verification

Windows x64, .NET SDK 11.0.101 and runtime 11.0.1. Checked on 25 December 2026.

[Vessel systems guide](../VESSEL_SYSTEMS.md) · [Vessel demo recording](../samples/vessel-demo.csv) · [Measurement tests](../../tests/Decoders/MarineMeasurementsTests.cs) · [Equipment tests](../../tests/Profiles/EquipmentRegisterTests.cs) · [Desktop tests](../../tests/Integration/VesselWorkspaceTests.cs)

| Check | Result |
| --- | --- |
| Marine signals | Tested NMEA 2000, Victron report routing, J1939, engine faults and JK battery data. Checked AC PGNs 65001–65030, source separation, invalid values, stale readings, alarms, unit conversion and precision. |
| Vessel demo | Generated the demo CSV through the synthetic USB source, Waveshare parser and CSV formatter. Strict replay accepted 2,572 frames. At 3, 17 and 27 seconds, all 11 devices, 12 systems and 139 signals were present. Only the port engine reported low oil pressure and over temperature at 17 seconds. Neither flag was active at 3 or 27 seconds. |
| Equipment | Verified claimed NAME identity by protocol, address changes, older recordings, memory-only observations, nickname and note persistence, invalid files, and editing through the searchable equipment tree. The final native run also checked an expired fault timestamp when merging controller history. |
| Desktop | Tested side-by-side engines, three tanks, the JK cell view, reverting to raw CAN, health warnings, limits, replay sampling, four-frame packet inspection, jumping back to traffic and returning to acquisition. Reviewed offscreen renders at 96 and 144 DPI. |
| Recording | The shared capture pipeline recorded all 60,000 paced frames at 999.88 frames per second. The accelerated 30-minute test verified 178,800 rows, six gaps and six segments. The PowerShell compatibility test checked 523 rows and 15 columns. |
| Portable app | Both self-contained publishes passed their isolated smoke tests. Verified the distribution copy against the final SHA-256 and launched its hidden smoke test successfully. |

The 96 DPI run passed all 39 suites. The 144 DPI run included both load suites and passed all 41. The portable copy from the latter run is `dist\NMEA2000Diagnostics-2.0.0-preview.9-win-x64.exe`, 127,670,968 bytes. SHA-256 `D906DCC288EE71DD5314B3A896DE81D8B9EF8A61F7965DAB3318EAF2E9CFBFB5`.

## Reproduce

```powershell
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -LogicalDpi -Legacy
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -IncludeLoad -Legacy
```

## Remaining checks

No physical adapter, engine, battery system or onboard network was used. Compare live readings, signal age, device identity and equipment-reported alarms against synchronized instrument readings before field use. The load checks exercise the shared capture pipeline. They do not measure dashboard responsiveness under sustained full-bus traffic. Live dashboard history is sampled and bounded. The dashboard follows one active session. ISO 14229 UDS remains deferred.
