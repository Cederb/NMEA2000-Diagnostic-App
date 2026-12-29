# Preview 16 verification

Windows x64, .NET SDK 11.0.101 and runtime 11.0.1. Checked on 25 December 2026.

[UI review](preview16-ui-review.md) · [MCP plan and reviews](mcp-plan.md) · [MCP guide](../MCP.md) · [Six-input recording](../samples/six-input-simulation.marine)

## Results

| Check | Result |
| --- | --- |
| Desktop at 96 DPI | All 45 suites passed. Inspected light and dark views and compact layouts down to a 950 × 640 window. Checked the launcher, PGN lookup, controller evidence, filter recovery, chart access, vessel search, input selection and report privacy. |
| Desktop at native 144 DPI | All 47 suites passed with load tests enabled. Both release builds completed without warnings and both isolated self-contained executables passed startup and MCP checks. |
| Compatibility | Imported the 523-row legacy recording and additional close, disconnect and empty fixtures. PowerShell read all 523 rows and 15 columns of the C# export in both runs. |
| Acquisition | The paced test recorded 60,000 of 60,000 frames at 999.87 frames per second. The accelerated 30-minute test processed 178,800 frames with six gaps and six segments in 1.48 seconds of wall time. These measure the shared acquisition path. Multi-network desktop throughput and onboard endurance remain unmeasured. |
| MCP contract | Checked modern requests and legacy negotiation, discovery, validation, notification silence, malformed and oversized message recovery, cancellation before seek, privacy filtering, redacted reports, startup file restrictions, stale run IDs, revoked access, source changes and a disabled owner. Each mode exposes 16 tools. Fourteen are shared. |
| Offline process | A client launched the portable executable with redirected streams. It opened the six-input demo, measured the −200 rpm gateway difference at 17 seconds, verified recovery at 28 seconds, reopened the sample recording, found five speed signals and closed the server cleanly at end of input. |
| Desktop process | A separate client drove the packaged executable over stdio, connected to a shared offscreen WinForms window through a current-user Windows named pipe, read status, moved to Energy flow and Gateways, and verified the gateway evidence. The test passed with the distribution copy. |

## Repeat the checks

Run in PowerShell from the application repository. The first two commands publish to separate build folders. The last two use the local distribution copy by default and accept `-Path` to test another published executable.

```powershell
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -LogicalDpi -Legacy
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -IncludeLoad -Legacy
.\build\Test-Mcp.ps1
.\build\Test-McpDesktop.ps1
```

The restricted test sandbox denied access to the desktop pipe. The desktop process test passed outside that sandbox with the same current-user restriction in place. Offline stdio worked in the sandbox. An MCP client's sandbox may independently limit local pipe access.

## Local package

- `dist\NMEA2000Diagnostics-2.0.0-preview.16-win-x64.exe`, product version `2.0.0-preview.16`, 128,670,394 bytes.
- SHA-256 `C2473897F5BD4055743FB8C6044087ED094A33D15DC6AE42526090DD997A4D8B` matches the isolated self-contained release used for the native DPI checks.
- Preview 15 remains available alongside this build. The local `marine-offline.toml` and `marine-offline.json` examples use the executable's absolute path. Copy a new configuration from **AI sharing…** if you move it.

## Outstanding validation

All verification used simulation, saved recordings or local loopback. No onboard interface was opened. Testing a third-party client's settings UI, observing technicians using the revised workflows and validating real hardware remain pending. Compact CAN tables may require horizontal scrolling to inspect secondary columns.
