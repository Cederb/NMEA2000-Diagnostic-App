# Preview 15 verification · Previews 10–15

Windows x64, .NET SDK 11.0.101 and runtime 11.0.1. Checked on 25 December 2026.

[Implementation plan and source links](previews-10-15.md) · [Operator guide](../MARINE_DIAGNOSTICS.md) · [Six-input recording](../samples/six-input-simulation.marine) · [Field worksheet](../COMMISSIONING.md)

## Software evidence

| Check | Result |
| --- | --- |
| 10 · Diagnostics | Verified sampled alarms, loss of evidence, recovery, duplicate observations, stale data, wrapped angles, stable and alternating signals, level changes and battery rules. Historical engine fault counts and AIS identity fields no longer raise overdue warnings. Course, heading and wind comparisons check their reference. |
| 11 · Marine inputs | Verified parser framing, range and checksum handling, proprietary Garmin error estimates, NMEA 0183 RPM, AIS positions, fragmented names, references to both fragments, malformed and ambiguous parts, receive-only Yacht Devices RAW and rejection of transmit echoes. Serial and adapter coverage used fixtures. |
| 12 · Multiple networks | Concurrent local TCP and UDP inputs retained separate readings through a recording round trip. Closing TCP left UDP receiving. A stalled queue surfaced its loss marker. The six-input simulation saved and replayed all 3,268 packets. At 17 s, five engine speed sources remained distinct and the paired bridge was 200 rpm low. The discrepancy recovered. Rewinding discarded later observations and switch history. |
| 13 · Electrical | Exercised VE.Direct checksums, signed and scaled words, current convention, crossing zero, integration gaps and runtime. A localhost responder verified one FC03 request for one holding register at offset 840 on simulated unit 100. The signed response scaled to −1 A. Corrupted headers, function and length were rejected. These parameters are test data. |
| 14 · Switching | All 39 selected proprietary variants passed through the transport and snapshot pipeline. Separate wire fixtures exercised identity, manufacturer, industry, bank, page, unsupported messages and command exclusions. 37 layouts remain unverified. See [coverage](../PROPRIETARY_MARINE.md). |
| 15 · Jobs and reports | Verified ten pending checks, required evidence for completed checks, failed status, private JSON save and reopen, HTML escaping and redaction. Operator checks remain independent of analysis. No physical outcome was recorded. |
| Desktop | Exercised all nine Marine pages, filtering and evidence navigation, time-series display, input dialog, replay seek and minimum window size. Reviewed offscreen output at 96 and 144 DPI. |
| Compatibility | Imported legacy examples and read the C# export from PowerShell with 523 rows and 15 columns. Both self-contained publishes passed their isolated smoke tests. |
| Recording load | The shared capture path recorded 60,000 of 60,000 paced frames at 999.79 frames/s. The accelerated 30-minute test verified 178,800 rows, six gaps and six segments. These measurements do not establish sustained throughput for the multi-network UI or simultaneous hardware inputs. |

## Build record

The 96 DPI run passed all 43 suites. The 144 DPI run included both load suites and passed all 45. The self-contained distribution copy from the latter run passed a SHA-256 comparison and an additional hidden smoke launch. Preview 9 remains available separately.

- `dist\NMEA2000Diagnostics-2.0.0-preview.15-win-x64.exe` · 128,432,826 bytes
- Executable SHA-256 `DF01327594653E0CBBEFCC4A3E1A6529239EBB183D2F2052D1CF78FD6E5A0C21`
- Six-input sample SHA-256 `8B1CA14383F8543F62CA1FFA6F0FEB787EF5D27C69CC3861FF4BFAE0F12E48ED`

From the repository directory, run the following in PowerShell.

```powershell
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -LogicalDpi -Legacy
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -IncludeLoad -Legacy
```

Each test run creates a separate directory under `.build\All`. The runner writes offscreen images, a synthetic recording, example report, test job and load evidence there. The distribution hash identifies this specific local executable.

## Pending field validation

No physical serial port, onboard gateway, engine, battery, meter, switch bank or vessel network was used. The simulated and loopback tests cannot establish actual bus silence, field timing, wiring, electrical accuracy or proprietary layout correctness. Use the [field worksheet](../COMMISSIONING.md) to record observations separately. ISO 14229 UDS and actuator control remain outside these previews.
