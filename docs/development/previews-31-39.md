# Previews 31–39 · Serial and gateway diagnostics

All nine milestones ship together in the [Preview 39 Windows x64 build](../CSHARP_PREVIEW.md). The [workshop](../SERIAL_WORKSHOP.md) and [recording](../samples/serial-workshop.marine) provide reproducible examples without hardware.

## Milestones and acceptance checks

| Preview | Delivered | Check |
| --- | --- | --- |
| 31 | Yacht Devices YDWG-02, YDNR-02 and YDEN-02 presets, TCP or UDP, optional six-second test, RAW or 0183, gateway intervals and arrival evidence | Distinguish translated and RAW feeds. Filter senders, reject transmit echoes, cross midnight and recover from clock jumps. Search received frames by PGN. |
| 32 | USB-RS422, raw serial on compatible local and remote inputs, six packet boundaries, custom rates, byte comparison and offline decoder trials | Split and coalesce reads, preserve partial tails, edit a saved nonstandard baud and inspect a raw position frame offline. |
| 33 | [Modbus](../MODBUS.md) FC01–04, RTU observer, mapped polling, CSV and register editor, typed fields, alarms, latency and replay | Observe multiple units, plan contiguous blocks, validate replies, reject invalid maps and replay the recorded definitions. |
| 34 | [Pylontech LV, JK 4E57 and JK-PB](../SERIAL_POWER.md) | Validate checksums and require correlated requests for profiles that depend on them. Clear pending replies at gaps. |
| 35 | [Gill WindSonic and B&G Fastnet](../SERIAL_INSTRUMENTS.md#wind-and-sailing) | Decode polar and vector wind reports and supported sailing broadcasts. Reject corrupt or incomplete data. |
| 36 | [J1587 with a J1708 receiver](../SERIAL_INSTRUMENTS.md#diesel-engines) | Verify MID, PID, diagnostic evidence, packet length and checksums. Preserve unknown data in Traffic. |
| 37 | [Torqeedo TQ Bus](../SERIAL_INSTRUMENTS.md#electric-propulsion) | Decode display telemetry and correlated responses with escaping and checksum validation. |
| 38 | [LLS and DFM COM](../SERIAL_INSTRUMENTS.md#fuel-sensors), [DMX512 and RDM](../SERIAL_INSTRUMENTS.md#lighting) | Exercise tank and flow formats, lighting frame boundaries and fixture messages. Require explicit equipment choice where wire formats overlap. |
| 39 | [VE.Direct HEX and VE.Bus MK2/MK3 host traffic](../SERIAL_POWER.md#victron-coverage), 16-input workshop and [MCP](../MCP.md) | Retain uncalibrated counts, apply observed calibration, seek across a battery discrepancy and recover its source packets. |

The Modbus, power and instrument implementations were developed in parallel. Shared integration covers the connection editor, per-input framing, timestamps, replay, signals, diagnostics, packet details, saved setups and agent queries. The workshop uses the same packet and replay path as a recording.

## Verification

Tested on Windows x64 with .NET 11.0.1. Tests use synthetic traffic, published examples, simulated serial adapters, loopback sockets and local same-user desktop IPC. No equipment or boat was connected.

| Check | Result |
| --- | --- |
| `.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -IncludeLoad -Legacy` | 57 suites passed, zero failures. Runner build had zero warnings and errors. Includes 144 DPI desktop layout checks. |
| Focused suite rerun at 96 logical DPI | All 15 suites passed, including the connection manager, saved setup, editor, serial inspector and workshop. |
| Serial regression suites | `SerialWorkspaceTests`, `ModbusMapTests`, `MarineSerialTests` and `PowerSerialTests` passed. Separate CSV import checks confirmed 15 simulated readings across six read blocks for the EPEVER and Renogy examples. |
| Sustained capture and accelerated replay | 60,000 input frames produced 60,000 rows. The separate accelerated 30-minute test passed with 178,800 rows, six gaps and six segments. |
| Earlier recording compatibility | PowerShell read all 523 rows and 15 columns of the legacy export. |
| Isolated portable launch and MCP standard I/O | Passed. The serial scenario returned 16 inputs, filtered PGN 129025, reported the three-point difference and showed recovery. |
| Packaged executable as MCP client | `AgentTests` passed against the copied executable, including local desktop navigation, evidence and a simulated twin-engine test. |

The initial custom-baud edit check exposed a reset to a suggested rate. The editor now restores the saved selection, including a nonstandard 12,600 baud value. The regression check passed at both display scales.

The local portable file `dist/NMEA2000Diagnostics-2.0.0-preview.39-win-x64.exe` is 129,291,450 bytes. SHA-256 verified after copying.

`115BA50E9F7721AD3E581CB93E3ADF812B6892989ED27D73BB4BC4178CA07C6A`

## Pending equipment validation

- Compare YDWG-02, YDNR-02 and YDEN-02 feeds to a simultaneous CAN capture, including server filters, arrival times, burst behavior and reconnects.
- Confirm real COM drivers, isolation, parity, custom rates and direction handling on the installed interfaces. Verify J1708 message boundaries and DMX BREAK delivery independently. Each requires appropriate hardware.
- Check every register map against the installed device and firmware. DSE and MCS are templates. Enter installation-specific MCS addresses. Use passive observation on occupied RTU buses.
- Verify battery, engine and propulsion measurements against displays. MK electrical values need observed calibration. Validate DFM COM binary byte order before relying on tentative fields.
- Native Volvo Penta KAD and Cummins KCM-II decoding awaits verified field layouts or reference captures. Capture those streams as raw bytes. The J1587 profile handles the documented standard subset.

The serial workshop does not transmit on a physical bus. Of these workflows only explicitly selected Modbus polling originates application-level read requests. No register writes or equipment commands are implemented.
