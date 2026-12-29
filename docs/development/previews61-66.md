# Marine fault investigation · Previews 61–66

The three phases build on the same UTC evidence. A recording keeps its original timestamps and source identity. A time match provides a lead to investigate. Confirm causes against independent observations. The default agent projection must withhold vessel names, free text, raw bytes, file paths and unapproved media.

| Phase | Delivery | Integration criteria |
| --- | --- | --- |
| A · 61–62 | Multi-input incident recording, optional camera and microphone, recovery and advanced triggers | Capture a brief event across two local receivers without the display queue, verify coverage and retention, exercise compound rules, confirm the normal recorder remains independent and review saved packets. |
| B · 63–64 | Fault correlation and vessel baselines | Link observations to packets across protocols, report uncertainty and alternatives, compare healthy and changed recordings, test incomplete input and avoid reporting unsupported diagnoses. |
| C · 65–66 | Calibrated instrument measurements and agent investigations | Measure generated reference indicators, distinguish low confidence and missing evidence, exercise authorized media and read-only access, investigate an incident and prepare a reviewable report. |

## Development sequence

In phase A the receiver, storage, rule engine and desktop integration can proceed in parallel. In phase B the analysis and baseline comparison use a shared observation model with a separate desktop review surface. In phase C image and audio measurement, calibration, MCP and reporting use the previous phases' evidence references. Run integrated checks at each boundary. Preserve compatibility with ordinary recordings and earlier test sessions.

Use generated signals and images, isolated UDP loopback, disposable test directories and the packaged Windows server. Keep monitor arming, media access and physical output under independent operator control. Test real vessel timing, physical calibration, receiver disconnects and uninterrupted overnight operation separately.

## What shipped

The Windows builds are cumulative. The application opens disconnected. Use the Preview 66 ZIP for a portable copy of the executable, the generated boat investigation, its healthy baseline and the quick-start instructions. Extract the full directory. The old previews are preserved.

| Preview | Operator guide | Implementation and checks |
| --- | --- | --- |
| 61 | [Set up a flight recorder](../FLIGHT_RECORDER.md) | [Pre-display receiver tap](flight61.md), [media and recovery](storage61.md) |
| 62 | [Edit a compound trigger](triggers62.md) | [Trigger editor](../screenshots/preview62-trigger.png), [event review](../screenshots/preview62-review.png) |
| 63 | [Investigate a fault](../INVESTIGATIONS.md) | [Correlation rules](correlation63.md), [synthetic boat](example63.md) |
| 64 | [Create and load a baseline](baselines64.md) | [Comparison view](../screenshots/preview64-baseline.png) |
| 65 | [Inspect a panel](panel65.md) | [Calibration, OCR and alarm limits](instrument65.md) |
| 66 | [Guide an agent through an investigation](agent66.md) | [Authorized media calls](media66.md), [MCP tool reference](../MCP.md#tool-reference) |

### Phase A

The focused Windows integration run passed the recorder, storage, advanced trigger, incident monitor, review and synchronized media suites. A generated 8,302-packet stream saturated the display queue while a one-packet heading excursion occurred. Both the continuous recording and triggered recording retained every original packet. Two UDP receivers also contributed to a disagreement trigger and replayed together. Recovery checks exercised interrupted media, incomplete packets and summary reconstruction.

### Phase B

Five integrated suites covered correlation, baseline comparison, event review, the investigation window and the vessel example. The synthetic healthy run has 1,667 packets. The incident run has 1,330 packets. Both have three inputs and 30 seconds of video and audio. The healthy example produced no correlation findings. The fault example showed the battery and alternator voltage drops, lost heading updates, an alert, recovery and a repeated claim. The reference comparison detected a change in reported firmware, a heading interval change from 100 to 200 ms and a change in matched reading offset from 30 to 150 ms.

### Phase C

The panel check paired 51 images with battery readings. Two samples fell outside the configured tolerance during the known 200 ms display delay. The microphone check identified two 200 ms, 880 Hz pulses starting 400 ms apart. Both the 96 and 144 DPI instrument workflows passed. Printed digit and seven-segment tests include low contrast or unreadable data. The camera, audio, grant revocation and no-hardware controls are tested separately.

The packaged MCP server passed all 47 offline tool schema checks. Desktop discovery exposes 51 tools. An independent run against the distributed sample confirmed the 9.2 V reading, two alarm pulses, baseline comparison, two bus findings and two linked measurement references in a redacted case. The automated test never changes the real system camera, microphone or adapter configuration.

### Final regression

The final Windows run passed all 92 suites with zero build warnings or errors. Load checks included 500,011 packets across two parts and an accelerated 30-minute trace. The legacy CSV round trip preserved 523 rows and 15 columns. The portable client also staged a trigger and prepared a pending case through the local desktop bridge without arming the monitor or submitting the case. The extracted ZIP passed the complete three-input MCP example.

## Reproduce the checks

Run in PowerShell from the application directory, after following the [build instructions](../CSHARP_PREVIEW.md#build-and-test).

```powershell
.\build\Test-Candidate.ps1 -Task All -IncludeLoad -Legacy
.\build\Test-FFmpegBundle.ps1
.\build\Test-Mcp.ps1 -ValidateSchemas
.\build\Test-McpDesktop.ps1
```

The full test run creates `Boat-investigation` and `Boat-reference.baseline.json` in its output directory. To recreate the ZIP with new generated fixtures, copy that JSON file to the generated folder as `Healthy.baseline.json`. Run `.\build\Pack-Workshop.ps1 -Samples <generated-folder> -Destination <new-zip>`. Use only the synthetic fixtures. The packer explicitly lists the seven sample files and verifies every entry against the original. The executable includes the [FFmpeg CLI, corresponding source and notices](../FFMPEG.md).

## Local release hashes

| File in `dist` | SHA-256 |
| --- | --- |
| `NMEA2000Diagnostics-2.0.0-preview.62-win-x64.exe` | `BC8DD78B3298C2B4CEB87986623A76227F4DD147F8A066BA146691BC8DBFE828` |
| `NMEA2000Diagnostics-2.0.0-preview.64-win-x64.exe` | `FC7D24A1AF23782D2810C009C88D4A05A05E1A2D4D743CA1534B78E950420433` |
| `NMEA2000Diagnostics-2.0.0-preview.66-win-x64.exe` | `E305C4D6C514B8A95EC89D71AAD229A2C6F585E11B40F5C0DB92BD89E65ED06E` |
| `Marine-Diagnostics-Preview-66-win-x64.zip` | `82CFDBCC8525E2772A8659B90C781FE63DB7143D8D5EC99F5C9E342643FD9244` |

## Field checks still needed

Run a representative unattended shift and a multi-day watch on the intended PC. Exercise receiver failures and disk pressure. Compare host timing to independent references on each network, microphone and camera. Check the actual panel under vibration, glare, dimming and background noise. Record behavior at startup and under known changes in electrical load. The generated examples cannot validate installed equipment or establish a cause from coincident events.
