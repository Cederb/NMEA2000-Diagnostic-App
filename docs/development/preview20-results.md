# Preview 20 verification · UCAN capture

[Operator guide](../UCAN.md) · [Receiver](../../src/Adapters/Ucan/UcanSource.cs) · [UCAN suite](../../tests/Integration/UcanTests.cs)

Checked on Windows x64 on 25 December 2026 using .NET SDK 11.0.101. No physical CAN or serial connection was opened. No board firmware, driver binding, network termination or MCP client configuration was changed.

## Reproduce the checks

```powershell
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -IncludeLoad -Legacy
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -LogicalDpi
.\build\Test-McpDesktop.ps1
```

The first command runs the candidate checks, including load, PowerShell compatibility, packaged startup and stdio MCP. The second runs the entire 96 DPI gate. For this release the four affected suites ran separately at 96 DPI from the same runner. The last command checks a published EXE against a local shared session. The named pipe checks require access to the current user's desktop session.

## Coverage

| Check | Evidence |
| --- | --- |
| Discovery | Ran SetupAPI enumeration without opening devices. Checked the WinUSB imports against Windows system DLL exports. Synthetic paths exercise both supported USB IDs, case folding, duplicate discovery, the DFU interface, a foreign GUID, an absent device, ambiguous selection and path injection rejection. |
| Configuration | Simulated the USB handshake and verified byte ordering, exact timing at 125, 250, 500 and 1000 kbit/s with 36 and 48 MHz clocks, invalid clocks and limits, short control responses, missing listen-only capability, Normal by explicit request in NMEA and reset on close. |
| Capture | Fed classic 20-byte and timestamped 24-byte transfers, echo, overflow, controller error, wrong channel, bad length, CAN FD flag and invalid DLC or identifier. Checked a heading PGN, 11-bit data and remote DLC through strict CSV replay. Simulated failed reconfiguration and removal. |
| Workspaces | A mixed-width JK V2.1 stream produced seven readings including 27.5 V. A simulated J1939 input went through the Marine receiver at 500 kbit/s. Checked adapter selection and serial setting visibility, task search, disabled implicit hardware selection and returning to serial input. |
| Release | 49 suites passed at native 144 DPI. `UcanTests`, `CanWorkspaceTests`, `MarineCentreTests` and `HomeTests` passed at 96 DPI. Inspected the rendered adapter selection and Marine editor. |
| Regression | The PowerShell round trip preserved 523 rows and 15 columns. The paced simulation recorded 60,000 of 60,000 frames at 999.97 frames/s. The accelerated 30-minute test processed 178,800 frames, six gaps and six segments. These are software measurements. USB throughput remains unmeasured. |

## Physical verification still pending

Use an isolated, correctly terminated bench with independent CAN observation. Record the board revision, firmware build, Windows driver, USB IDs and bitrate. Check that the selected interface belongs to the intended board before starting.

1. Verify that only the CAN interface appears, that serial baud disappears on selection and that disconnect releases the interface.
2. With known traffic and an independent monitor, verify the requested listen-only behavior. Compare identifiers, DLCs, order, mixed 11/29-bit data and counts against the observer. Check representative rates, quiet intervals and higher loads. Check controller overflow reporting.
3. Save and reopen a recording. Confirm removal interrupts the session and no automatic restart occurs. Repeat after reconnect, then check two distinct inputs in Marine.
4. Evaluate Normal acknowledgement separately on the bench before relying on it. This capture check does not qualify active test-bench transmission.

## Windows package

The self-contained executable passed isolated startup and stdio MCP checks, including 23 offline tools and a mixed-instrument test with 42 comparisons. The final package also passed the desktop MCP test using the release runner with `--suite=AgentTests` and `--agent-client` pointing to the copy under `dist`. The copied file matched the isolated build.

- `dist\NMEA2000Diagnostics-2.0.0-preview.20-win-x64.exe`
- 128,876,218 bytes
- SHA-256 `93427BD6A75F5595CDD2EE7C60C3F0FDFE0ACBB9C095B66E9194C55641359440`
