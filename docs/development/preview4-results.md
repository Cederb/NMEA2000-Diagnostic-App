# Preview 4 verification

Windows x64, .NET SDK 11.0.101, runtime 11.0.1, 25 December 2026.

[Preview guide](../CSHARP_PREVIEW.md) · [Catalog sources](../../src/Catalog/README.md) · [Custom database guide](../CUSTOM_PGNS.md) · [Example JSON](../samples/custom-pgn-example.json) · [Example recording](../samples/extension-tour.csv)

## Decoder and desktop checks

| Check | Result |
| --- | --- |
| Built-in catalog | 716 entries across 347 distinct PGNs including 37 with raw layouts only. The original 654 CANboat entries remain intact. |
| Candidate variants | All 61 resolved through frame assembly with synthetic selectors. The tests check for collisions with other definitions, preserve the original bytes and require the experimental label. Two carry opaque data after the selectors. |
| Byte examples | Garmin keepalive and 12.5 V motor supply, negative Fusion RSSI, Fusion strings, Mercury docking mode and repeated fault records, Navico alert ID and opaque Garmin data. A truncated alarm record is rejected. |
| PGN 128793 | Search by illumination field, verify the unverified status and original frames, assert no inferred measurements. A synthetic custom definition can supply a layout and removing it returns to the reference. |
| Database | Validate signed scaling with offset, text, float, labels, sentinels, single and multi-frame messages, and stream keys. Reject conflicting selectors, specialized PGNs, duplicate keys, invalid bounds, unknown options and oversized input. Check failed imports, restart loading, restore and version isolation. |
| Replay | The 20-frame sample produces seven completed messages with built-ins and nine with the example database. Zone 2 reaches 23.6 °C and the fan is on. Seek reproduces the fields. Restore returns to seven messages. The redacted report includes the catalog revision and omits the custom ID and description. |
| Desktop | Filter the catalog by source, validate and apply the example, refuse a conflicting layout, search for the installed definition and block changes while the demo runs. |

![Community variants in the PGN browser](../screenshots/preview4-community.png)

![Backlight reference found by searching for the illumination level](../screenshots/preview4-backlight.png)

## Build and load checks

- The full run at 144 DPI passed 31 suites. A paced source delivered 60,000 frames at 999.90 frames/s. The writer retained 60,000 rows in order. It received 2,100 frames during a two-second UI stall. The 95th percentile refresh time was 13.51 ms across 536 samples.
- The accelerated 30-minute input produced 178,800 rows, six gaps and six segments. The PowerShell round trip retained 523 rows and 15 columns.
- After refining the catalog field list and the database confirmation text, the final 96 DPI run passed all 29 suites with the two load suites omitted. Both runs produced identical sample files and passed the isolated executable check. The copy in `dist` also passed the launch check.

Both runs used software-generated input. There was no physical adapter, vessel capture or real-time 30-minute soak. Synthetic selectors test dispatch and assembly. Manufacturer-specific field meanings still need independent validation with actual hardware. The [public field list](https://continuouswave.com/whaler/reference/NMEA2000/NMEA_PGN_Listv3.002.pdf#page=35) does not give the bit layout for PGN 128793.

## Reproduce

```powershell
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -IncludeLoad -Legacy
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -LogicalDpi -Legacy
```

The local portable build is `dist\NMEA2000Diagnostics-2.0.0-preview.4-win-x64.exe`. Its SHA-256 is `7C703FC519AFD2FF3384F60510F2E607870C0C07CEE0DBB395568F45CA0A9F05`.
