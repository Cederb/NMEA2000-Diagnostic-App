# Preview 42 · Single-bus inspection and recording

[Operator guide](../VESSEL_WORKSPACE.md#inspect-or-record-one-bus) · [Windows build](../CSHARP_PREVIEW.md)

## Workflow review

The previous Start page gave two of its eight large actions to simulations and repeated one in the toolbar. Connecting from the guided flow involved selecting a hardware family, saving a stopped input, starting the receiver and switching to Signals. The shorter toolbar path still opened Connections. An operator who wanted a file had to start receiving before choosing where to save it.

| Goal | Preview 42 |
| --- | --- |
| Inspect one local bus | Choose the protocol, adapter and channel on Start. **Inspect signals** opens Signals directly. **Inspect traffic** opens Traffic for raw CAN and serial streams. |
| Capture from startup | Choose **Record…** before connecting. Select a new `.marine` path. The app creates the file before starting the receiver. |
| Change timing or format | Choose **All settings…**. The editor carries over the protocol, interface and selected channel. Enable **Record from start** to save the run. |
| Use a network gateway, address-dependent profile or Modbus | Enter the endpoint, address or map in the existing editor. The action and warning identify active Modbus reads. |
| Repeat a passive capture | After stopping a single input, use **Restart input** or **Restart and record…**. A saved setup still opens stopped. |
| Configure several networks | Choose **Manage inputs** or **Connections**. Staging, editing and per-receiver control remain available. |
| Explore examples | Use **Vessel setup** or **Ctrl+K**. The specialist NMEA 2000 example is under **Tools**. The CAN analyzer has an **Examples** menu. |

The default protocol is NMEA 2000 / VE.Can. The first adapter in the list is a suggested starting point. The user must choose a channel. Port lists refresh when opened. No new persistent hardware preferences or automatic connections are introduced.

## Screens

![Single-bus start](../screenshots/preview42-start.png)

![Compact start](../screenshots/preview42-compact.png)

![NMEA 2000 specialist analyzer](../screenshots/preview42-analyzer.png)

## Verification

The workspace tests select a UDP endpoint through the new controls and inspect a local NMEA 0183 stream. They exercise cancellation, reopening one receiver, loading a single stopped input, refusing an existing destination and recording from the first datagram. The test reopens the file and verifies that the heading sentence is packet 1 and the operator stop is packet 2.

Local adapter checks construct settings without opening hardware. They cover NMEA 2000 on a Waveshare serial interface, J1939 on CANable, a 500 kbit/s battery profile, USB-RS422, USB-RS485 and rejection of shortcuts for profiles that need additional review.

### Release results

The Windows x64 release passed 57 suites with zero failures, no build warnings and no build errors. The isolated executable passed the startup smoke test and offline MCP workflows. The load test returned 60,000 rows for 60,000 inputs. An accelerated 30-minute test processed 178,800 rows. The legacy recording round trip preserved 523 rows and 15 columns.

The workspace was reviewed at 96 and 144 DPI. The compact view retains the protocol, adapter, channel and both primary actions. At reduced height the secondary tiles keep their titles while omitting long descriptions.

- Executable `NMEA2000Diagnostics-2.0.0-preview.42-win-x64.exe`
- Size 129,447,098 bytes
- SHA-256 `5A690601D56017CB51934A56654F4D9D3FB3B9F2478BF162B0EC56660E4F020C`

Run `.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -IncludeLoad -Legacy` to repeat the release checks.

Validation used simulated, recorded and local loopback data. Actual adapter behavior and onboard operation still require hardware testing. A file can be open before a receiver has received a valid packet. Confirm the packet count and check the receiver state in Connections.
