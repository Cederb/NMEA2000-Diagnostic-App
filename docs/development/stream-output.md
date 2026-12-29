# Active output for serial devices and gateways

Use **Active output…** only on an isolated bench with the correct electrical interface. A recording can contain control and configuration commands in either direction. Verify the destination, each message and the selected equipment's operating mode. A valid checksum establishes no permission or assurance that the command is appropriate. Keep a way to isolate power or disconnect the test equipment.

## Prepare a run

1. Stop other active operations and release the target channel. Choose **Active output…** and select a stopped configuration or **New target…**. Opening this editor leaves ports closed.
2. Select **Manual messages** or **From recording…**. For a recording choose one source network and a time window. Its protocol must match the target, with the CAN and Yacht Devices conversions described below. An active Modbus target uses its reviewed register map.
3. Put one message on each line. An optional `@milliseconds` prefix gives a start offset. The interval separates untimed messages and runs. For example, an NMEA 0183 heading simulation can use the following lines.

   ```text
   @0 $GPHDT,123.4,T
   @500 $GPHDT,125.0,T
   ```

4. **Review output** shows scheduled messages, including framing and generated checksums in the serialized bytes. **Edit messages** copies a short selection into the editor. Editing invalidates approval. Verify the remote endpoint or COM port, inspect all bytes, retype the destination and acknowledge isolation. **Arm for 30 s** makes **Start output** available.
5. **Stop output** cancels future submissions. Drivers, bridges, sockets and devices can still release queued bytes. A partial write can leave a receiver mid-frame. Check the isolated equipment before the next run. Use a separate input if you need to record observations.

## Transports

| Target | Output behavior |
| --- | --- |
| `Serial`, `USB-RS485`, `USB-RS422` | Opens one Windows COM handle with the selected baud and line format. Ordinary Serial streams default to 8N1. RS485 requires adapter-managed direction. The app does not toggle RTS or DTR for turnaround. USB-RS422 accepts NMEA 0183, Gill and raw serial. |
| `TCP` | Connects to the remote IPv4 address and port and writes the serialized byte stream. Configure the serial side on the bridge. TCP may split or combine writes. |
| `UDP` | Sends one message per datagram to an explicit remote unicast IPv4 address and port. A monitoring listener's local bind address may be the wrong destination. Check the IP, port, channel and peer direction. Delivery, order and duplication remain unconfirmed. |
| Waveshare 2-CH RS485 TO ETH, 4-CH RS485 TO ETH, 8-CH RS485 TO ETH (B) | Uses the TCP or UDP serial-server channel. Confirm the selected port and transparent framing on the server. No device reconfiguration is sent. |
| Yacht Devices YDWG-02, YDNR-02, YDEN-02 | Choose a bidirectional RAW or NMEA 0183 server. Verify source routing, filters and device permissions. Sending bytes to the server does not establish whether the CAN bus or downstream instrument accepted them. |

The editor enforces the same protocol and transport combinations as the input setup. A socket target requires numeric IPv4. Wildcard, multicast, reserved high addresses and addresses ending in 255 are rejected. Use a verified unicast destination on your network.

## Wire formats

- **NMEA 0183 and AIS** accept one printable ASCII sentence beginning with `$` or `!`. The editor computes a missing XOR checksum. A supplied checksum and each recorded sentence must verify. Each output sentence ends with one CRLF. Each AIS fragment needs its own row. The encoder checks the envelope, leaving payload semantics and fragment order to the operator.
- **Yacht Devices RAW** converts a recorded `R` line or an extended classic CAN frame into an eight-digit hexadecimal ID, one to eight hex bytes separated by spaces and CRLF. For example, enter `x:09F80115 A0 7D E6 18 C0 05 FB D5`. Gateway timestamps and direction are removed. A recorded `T` echo, FD frame, remote request, 11-bit frame or empty payload is rejected. This is frame conversion only. Check protocol, bitrate, source addressing and gateway compatibility independently. See the [YDWG-02 RAW appendix](https://www.yachtd.com/downloads/ydwg02.pdf#page=63), [YDNR-02 RAW appendix](https://www.yachtd.com/downloads/ydnr02.pdf#page=64) and [YDEN-02 bidirectional setup](https://www.yachtd.com/downloads/yden02.pdf#page=37).
- **Raw serial** accepts 1–4096 bytes of hexadecimal input, with optional spaces between bytes. Captured bytes pass through unchanged, including any delimiters. A 7-bit line rejects bytes above 7F. Raw mode cannot determine whether these bytes include commands, writes or several protocol frames. It does not apply the Modbus read restrictions to arbitrary raw bytes.
- **[Battery and Victron profiles](../SERIAL_POWER.md)** accept complete hex-encoded wire frames. Include the final carriage return for Pylontech, the line feed for VE.Direct HEX and the binary checksum for VE.Direct TEXT. JK legacy 4E57, JK-PB FC03 and MK2/MK3 host frames retain their framing. A valid JK-PB response can be replayed as a simulated device reply. The profile rejects other RTU functions. Use an appropriate host interface for VE.Bus.
- **[Marine instrument profiles](../SERIAL_INSTRUMENTS.md)** support Gill WindSonic, B&G Fastnet, J1587 via J1708, Torqeedo TQ Bus, Omnicomm LLS and Technoton DFM. Use complete hex frames including protocol checksums. Gill and ASCII fuel records restore one CRLF removed during capture. Binary packets preserve their bytes. The app does not implement bus arbitration or reconstruct original inter-byte timing. Use the appropriate interface.
- **DMX and RDM** send one complete frame per UDP datagram to a compatible frame bridge. Headers for Art-Net and sACN are unsupported. Direct serial requires 250000 baud, 8N2 and BREAK support. The app requests a 200 µs BREAK and 16 µs mark using [SetCommBreak](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-setcommbreak) and [ClearCommBreak](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-clearcommbreak). Windows and USB timing can exceed the [RDM timing limits](https://www.infineon.com/assets/row/public/documents/30/42/infineon-an56199-001-56199-0b-v-applicationnotes-en.pdf#page=4). Treat direct output as experimental. Use a hardware-timed bridge when timing matters. No discovery, automatic turnaround or continuous refresh is synthesized.

## Modbus reads

Choose an explicit active read profile on [USB-RS485](../USB_RS485.md), Modbus TCP or a transparent RTU-over-TCP tunnel. Listen only and Observe all cannot transmit. Use this on a line without another controller. A short preflight check for incoming RTU traffic cannot prove an idle line.

The output plan generates [FC01 through FC04](https://www.modbus.org/docs/Modbus_Application_Protocol_V1_1b3.pdf) requests from the configured [register map](../MODBUS.md). Each request must match an entire planned block byte for byte. Freeform writes and recorded request/reply pairs are rejected by the Modbus output profile. RTU includes a low-byte-first CRC. TCP uses the reviewed transaction identifier with one outstanding request. The next request waits for the previous reply and at least one second between scheduled starts.

The first short write, failed validation, exception response, timeout or mismatched response ends the run without retry. A USB adapter may return one exact, possibly fragmented, local echo. Each exchange uses the same reply framing as normal polling. Replies validate completion in the output runner. [MCP sessions](../MCP_OUTPUT.md) decode each request and response pair. Use the monitoring workflow for a recorded history.

## Verification and limits

[StreamOutputTests](../../tests/Integration/StreamOutputTests.cs) uses fake serial ports and local TCP and UDP sockets. It checks every profile in the synthetic serial workshop, network presets, RAW conversions, address changes, binary and text framing, invalid messages, Modbus read-only constraints, fragmented replies, CRC, partial writes and cancellation. [ActiveOutputTests](../../tests/Integration/ActiveOutputTests.cs) exercises review, arming and stopping against loopback.

Opening has a three-second budget. A late COM open is disposed without transmitting. Network writes have a one-second timeout and Modbus exchanges have a four-second reply budget. Serial output uses bounded chunks, a 500 ms driver write timeout and a transmit queue check. The app requests a transmit purge on interrupted serial writes. Driver and bridge behavior can still affect delivery and latency.

No electrical tests, gateway forwarding tests, physical lighting timing measurements or onboard validation have been performed.
