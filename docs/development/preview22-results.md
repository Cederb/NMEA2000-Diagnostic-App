# Preview 22 verification · Waveshare

[Setup guide](../WAVESHARE.md) · [Integration tests](../../tests/Integration/WaveshareTests.cs) · [Local SDK setup](../../build/Install-WaveshareLibraries.ps1)

Windows x64, .NET SDK 11.0.101. Verification used simulated devices and local socket pairs. No physical CAN adapter, COM port, serial instrument or external gateway was opened. No Windows driver or firmware was installed. Calls into the two vendor DLLs and electrical behavior remain unverified.

## Release results

The G07 self-contained build passed 51 suites at 144 DPI with zero failures. The legacy round trip retained 523 rows and 15 columns. The isolated executable passed startup and MCP stdio checks with 23 offline tools. The final executable in `dist` passed the desktop MCP client tests, including navigation, virtual bench and gateway evidence.

Windows x64 EXE size was 128,964,794 bytes. SHA-256 was `99763B6CD17F0DECB64FBC97FA2E9F8BEEEB1ABD440BE69E346887A77E68A667`.

## Evidence

| Area | Checks |
| --- | --- |
| USB-CAN-B | Compared the [classic API manual](https://files.waveshare.com/upload/7/7d/Interface_Function_Library_User_Instruction.pdf) and SDK header with the VCI configuration and 24-byte record layout. Simulated all four timings, standard and extended identifiers, remote DLC, invalid lengths, receive errors and a 3,000-frame buffer. |
| USB-CAN-FD / FD-B | Compared the [CAN FD API manual](https://files.waveshare.com/wiki/USB-CAN-FD/Manual/USB-CAN-FD-B-API-Manual.pdf) and SDK header with the ZCAN initialization and 24/80-byte receive records. Simulated both queues, timestamp ordering inside one batch, FD length mapping, BRS, ESI, invalid flags and separation from classic profiles. |
| Dual channels | A fake device confirmed shared open, duplicate rejection, independent stop, last-channel close, failure cleanup and rejection of an unexpected channel count. |
| Network CAN | Real IPv4 loopback, split TCP records, mixed classic and FD streams, remote DLC, oversized or malformed headers, truncated EOF, UDP sender isolation, damaged datagram recovery and all 16 FD DLC codes. The classic example uses the vendor's documented identifier 0x12345678. CSV replay preserved gateway mode. |
| Serial servers | Split NMEA heading over UDP and passive TCP. On each RS485 preset, a local RTU simulator verified the exact eight-byte FC03 request, fragmented reply, scaling, rejection of changed request and response bytes, exception rejection and replay. Existing Modbus TCP and serial tests also ran. |
| Operator controls | Adapter manager, NMEA setup, Raw CAN and Marine input forms. Manual entries do not imply connected hardware. Separate gateway controls, FD opt-in, explicit Modbus polling action. The MCP gateway status omits endpoint details and makes no silent request. |

## Optional native files

Static x64 PE inspection found every bound export, 8 VCI and 14 ZCAN. These libraries are local optional dependencies, excluded from source and the self-contained EXE. The setup script was run with the two Waveshare archives, rerun against the installed files and checked against a mismatched archive and an unrelated pre-existing file.

| Library | SHA-256 |
| --- | --- |
| `ControlCAN.dll` | `EB34F679DDD8C0A71D902647E3982AC5DAB10B111B1EB8C2524B63F9C235FB65` |
| `ControlCANFD.dll` | `990276C7B922B6B40B16C264D198A2035DD5715309F40472760CBA8B64CFCF18` |

## Reproduce

```powershell
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -IncludeLoad -Legacy
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -LogicalDpi
.\build\Test-McpDesktop.ps1
```

The second command is the complete logical-DPI variant. This change used a focused 96 DPI pass covering Waveshare, CAN adapter, UCAN, Home, CAN workspace, Marine centre, Marine input and Marine rule suites. All eight passed. The general capture load test wrote 60,000 of 60,000 frames over 60 seconds. This is a pipeline test, independent of maximum device throughput.

## Pending physical checks

- Check driver installation, enumeration order, model and firmware on each board. Compare both CAN connectors against a known-good reference, including concurrent capture and closing one connector while the other stays open.
- On an isolated bench, use an independent monitor to check actual ACK and error behavior, both ID widths, remote frames, unplug/reconnect, FD rate combinations and status flags. Check for loss and cross-queue ordering under sustained load.
- Compare each gateway's TCP and UDP output against the same physical bus. Check channel mapping, unexpected registration or heartbeat records, and latency under batching. Verify that neither gateway nor controller settings change when capture starts or stops.
- Verify RS485 configuration per channel against the actual instrument. Confirm known register values in both Modbus configurations on a dedicated test network. Compare raw serial data to the saved recording.
