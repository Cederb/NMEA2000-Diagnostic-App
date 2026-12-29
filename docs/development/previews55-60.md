# From synchronized capture to equipment validation

## Delivery order

The first Windows build combines 55 and 56. The second includes all changes through 60. Both use the existing `.marine` bus format, replay cursor, per-track permissions, offline source package and separate local output approval. The capture and timeline package passed integration checks before work moved to equipment tests, agent evaluation, monitoring and reports.

| Preview | Operator outcome | Release checks |
| --- | --- | --- |
| 55 | Set camera quality and rate, adjust microphone level, recall device profiles, estimate delays and check for stalled or weak evidence. | Generate known frames and frequencies. Verify timing, loud and quiet input, clipping, gaps, cancellation and profile validation. Reopen older recordings. |
| 56 | Compare several signals, media, findings and packet evidence at one time. Mark events and measure elapsed time. | Move both ways, change speed, inspect a packet, reopen a bookmark, switch recordings and verify revoked media cannot be read. |
| 57 | Define timed stimuli and expected observations with tolerances. Run virtual tests and evaluate real evidence separately. | Check pass, fail, missed deadline, missing observation, gap and invalid configuration. Never turn a simulated match into a hardware verdict. |
| 58 | Give an agent a repeatable workflow to plan, observe, evaluate and document a test using authorized evidence. | Verify run references, bounds, stale data, read-only sharing, minimized packet access and the independent output approval. |
| 59 | Preserve evidence before and after a fault and summarize longer unattended sessions within chosen limits. | Simulate trigger edges, low disk space, missing input, interrupted operation, quiet periods and bounded retention. |
| 60 | Prepare a service report with equipment details, observations, test results, visual evidence and privacy controls. | Check safe export, embedded evidence, pagination, missing fields, redaction and offline readability. |

## Integration boundaries

- Capture, review and MCP use the same sample sequence and UTC. Never infer physical latency from a host timestamp alone. Hardware validation needs a reference event captured independently in each domain.
- Keep media access independent of bus data, device control, recording and physical output. Never send or open a new interface to satisfy an observation or report request.
- Use isolated build directories and generated data. The ordinary suite must not enumerate or enable local cameras, microphones or CAN devices. Exercise the portable MCP server over standard I/O and the desktop bridge over a local named pipe.
- Follow the main [Windows build instructions](../CSHARP_PREVIEW.md#build-and-test). Keep user captures, device IDs, private configurations, reports and session keys out of examples, screenshots and source control.

## What shipped

| Preview | Guide | Example |
| --- | --- | --- |
| 55 | [Device profiles and delay calibration](capture55.md) and [input quality](health55.md) | [Camera and audio health](../screenshots/preview55-health.png) |
| 56 | [Diagnostic timeline](timeline56.md) | [Compare two instants](../screenshots/preview56-timeline.png) and [review events](../screenshots/preview56-events.png) |
| 57 | [Equipment tests](equipment57.md) | [Engine panel sequence](../screenshots/preview57-equipment.png) |
| 58 | [Check responses with an agent](agent58.md) | [Reproduce the 300 ms delay](agent58.md#reproduce-the-heading-and-alarm-example) |
| 59 | [Incident monitor](monitor59.md) | [Arm one receiver](../screenshots/preview59-monitor.png) |
| 60 | [Service reports](report60.md) | [Review the redacted copy](../screenshots/preview60-report.png) |

## Release checks

Windows x64, .NET SDK 11.0.101. Open the latest executable in `dist`. The sample in `dist\Heading-delay` needs all three files. The portable builds contain the [static FFmpeg CLI and corresponding source](../FFMPEG.md). No system installation is needed.

| Local build | SHA-256 |
| --- | --- |
| `NMEA2000Diagnostics-2.0.0-preview.56-win-x64.exe` | `1FA71E023E86403C487B97C7799A563FFC15DD2C691B264670B2EDDE7FA5944A` |
| `NMEA2000Diagnostics-2.0.0-preview.60-win-x64.exe` | `16FBEA6B28985B75F7AD76D12DD52F39955FA90B90DCAE439F9191E18CD62273` |

Run the following checks in PowerShell from the application directory after building the portable executable.

```powershell
.\build\Test-Candidate.ps1 -Task All -IncludeLoad -Legacy
.\build\Test-FFmpegBundle.ps1 -Path .\dist\NMEA2000Diagnostics-2.0.0-preview.60-win-x64.exe
.\build\Test-Mcp.ps1 -ValidateSchemas
.\build\Test-McpDesktop.ps1
```

- The combined 55–56 build passed focused capture, storage, media health, profile, timeline and MCP tests. The cumulative build passed 80 suites with zero failures, including the 500,011-packet, two-part capture and an accelerated 30-minute traffic trace. A separate legacy CSV check read 523 rows and 15 columns.
- The packaged Preview 60 passed hidden startup, FFmpeg extraction and media generation, plus input and output schema checks for all 37 offline MCP tools. The desktop bridge passed the local output grant, UDP loopback, duplicate suppression, stop and virtual bench checks.
- The packaged server returned JPEG and PCM WAV evidence and identified the alarm 300 ms after the heading change in the generated recording. The same check passed against the distributed sample. A repeated log request yielded one redacted result.
- Focused interface checks used 96 and 144 DPI. The PDF checks used synthetic private and redacted reports, independent PDF readers and rendered page inspection. Search for non-Latin text can depend on the PDF viewer.

## Field validation still needed

Check driver modes and estimate timing against independent light, sound and bus references on the intended equipment. Compare a real instrument's indications with the packet trace. A virtual pass or detected tone cannot certify an installation. Physical outputs still use the existing isolated bench review. No physical transmission, camera or microphone was used for this release check.

Test a full unattended shift on the target PC, including a real input interruption. The incident monitor watches one receiver and saves packets only. It samples published signal thresholds, so brief excursions can be missed. Keep continuous recording enabled separately when every packet matters. The monitor needs a running, awake computer and a normal stop to complete its summary.
