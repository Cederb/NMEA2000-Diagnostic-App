# Preview 19 verification · CAN test bench

Windows x64, .NET SDK 11.0.101 and runtime 11.0.1. Checked on 25 December 2026.

[Workshop guide](../TEST_BENCH.md) · [Design](active-bench.md) · [MCP guide](../MCP.md#test-bench-tools) · [Mixed-instrument scenario](../samples/mixed-instruments.json)

This package combines the software from the planned Previews 17–19. The active node and supervised output paths were exercised with virtual peers and simulated links. **Physical transmission is unavailable.** No port was opened for testing. There is no qualified adapter or external monitor binding in this build.

## Reproduce the checks

```powershell
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -IncludeLoad -Legacy
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -LogicalDpi -Legacy
.\build\Test-Mcp.ps1
.\build\Test-McpDesktop.ps1
```

The first command ran the full final suite. At 96 DPI the final runner was also invoked directly for `BenchTests`, `HomeTests` and `MarineCentreTests`. The second command above repeats the entire candidate gate at 96 DPI. The last two commands default to the package under `dist`. A separate invocation of `AgentTests` used that published EXE as `--agent-client`. The desktop tests require access to the current user's local named pipe. These ran outside the restricted sandbox. The application does not require elevation.

## Results

| Check | Evidence |
| --- | --- |
| Release | 48 suites passed, zero failures at native 144 DPI. No build warnings. The isolated Windows x64 single-file executable passed startup and redirected stdio checks. Legacy PowerShell read all 523 rows and 15 CSV columns. |
| Layout | The three targeted 96 DPI suites passed. Inspected light and dark bench forms, steps, result grids, signal editing and compact layouts. The initial handoff check stalled during teardown. Running it with an explicit WinForms message loop verified the transition from bench to Marine and opening a recording. |
| Acquisition | Recorded 60,000 of 60,000 frames at 999.79 frames per second. Accelerated 30-minute test processed 178,800 frames with six gaps and six segments in 1.50 seconds. These measure acquisition and replay, not hardware transmission capacity. |
| Engines | Verified synthetic and twin ramps, missing and unavailable readings, simulated gateway divergence, alarm retention across a hybrid edit, rejection of partial fast packets and manual panel checks. |
| General signals | Verified heading through north, COG cadence, SOG, position, wind, J1939 RPM, signed big-endian and overlapping fields, raw identifiers, custom 223-byte fast packets, recorded waveform overlay and nonmutation of the original. Check values and definitions against each device's own data before interpreting them. |
| MCP | 23 tools in each mode. The packaged process selected two engine tracks, applied an override, detected a −200 rpm simulated translation error and read the original low oil warning. The navigation preset produced heading, course, speed and wind. Default Marine queries withheld positions. The mixed JSON scenario completed 42 checks across three steps, including result pagination and reopening four virtual sources. |
| Desktop control | A separate client launched the distribution EXE, connected to a shared offscreen Marine window, read diagnostics, navigated to Energy flow and Gateways, prepared and ran a virtual twin-engine scenario and fetched two results. No client configuration was installed. |
| Interlocks | Tested stale and revoked approvals, request retries, no authorization through offline MCP or ordinary sharing, conflict, unknown nodes, excessive traffic, unhealthy link, missing observer confirmation, ignored echoes, late bursts and cancellation during a multipart transfer. The simulated independent monitor confirmed 38 submitted frames in a two-second engine test. |

## Physical validation remains open

[BenchHardware.cs](../../src/App/BenchHardware.cs) defines a separate fixture boundary and a Waveshare transport. The local qualification list is empty. The serial adapter alone supplies neither an independent observer nor a verified cutoff. A real binding must verify the exact hardware, firmware, controller mode, identity, bus status, bounded queues, retries, confirmation timestamps and independent stop mechanism. Test external cessation on loss of power, process, owner, lease and adapter before registering any station. Verify network management and identity requirements against the applicable specifications. The diagnostic peer is a test implementation with a fixed test address and fail-stop conflict handling.

Only the isolated virtual network accepts general user-defined channels. The physical scheduler also rejects custom channels. The current simulated gateway checks engine speed. The signal editor's general checks cover numeric encoding and resolution. A test cannot establish gauge movement, autopilot behavior or electrical performance without independent equipment observations.

## Package

- `dist\NMEA2000Diagnostics-2.0.0-preview.19-win-x64.exe`, 128,859,322 bytes.
- SHA-256 `65FEA6E0E32BB7FBEF068232690DCDEB20725322E273271FB5A389A81A75671F`, matching the isolated release.
- `dist\marine-bench.toml` and `dist\marine-bench.json` reference the local EXE and the offline gauge sample. Preview 16 and its existing configuration remain separate.
