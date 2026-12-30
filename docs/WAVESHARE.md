# Waveshare USB, CAN Ethernet and RS485 gateways

[Supported hardware](HARDWARE.md) · [Desktop guide](CSHARP_PREVIEW.md) · [Other CAN adapters](ADAPTERS.md) · [Marine inputs](MARINE_DIAGNOSTICS.md) · [Test record](development/preview22-results.md)

For a direct serial connection, choose [USB-RS485](USB_RS485.md) in the vessel workspace. This uses a local COM port and supports Modbus RTU.

Choose the connection path and protocol configured on your device. **Physical validation is pending.** The Windows x64 tests used simulated USB devices and local network sockets.

| Device | Where to select it | What the app receives |
| --- | --- | --- |
| USB-CAN-A | **Adapters… → COM port → Waveshare** | Classic CAN using the existing variable-length serial mode |
| [USB-CAN-B](https://www.waveshare.com/wiki/USB-CAN-B) | **Adapters… → USB-CAN-B** | Dual classic CAN via ControlCAN |
| [USB-CAN-FD and USB-CAN-FD-B](https://www.waveshare.com/wiki/USB-CAN-FD) | **Adapters… → USB-CAN-FD / FD-B** or **USB-CAN-FD-B** in Marine | Dual classic and ISO CAN FD via ControlCANFD |
| [2-CH-CAN-TO-ETH](https://www.waveshare.com/wiki/2-CH-CAN-TO-ETH) | **Adapters… → 2-CH-CAN-TO-ETH** | Classic CAN over TCP or UDP |
| [CAN FD TO ETH](https://www.waveshare.com/wiki/CAN_FD_TO_ETH) and [CAN FD ETH RS232/RS485 Converter](https://www.waveshare.com/wiki/CAN_FD_ETH_RS232/RS485_Converter) | **Adapters… → CAN FD TO ETH** | Classic CAN and CAN FD through the Ethernet interface using **Standard Protocol Conversion** |
| [2-CH](https://www.waveshare.com/wiki/2-CH_RS485_TO_ETH_%28B%29), [4-CH](https://www.waveshare.com/4-ch-rs485-to-eth-b.htm) and [8-CH RS485 TO ETH (B)](https://www.waveshare.com/8-ch-rs485-to-eth-b.htm) | **Connections → Add input… → RS485 over Ethernet** | Transparent serial streams or explicitly started Modbus reads |

## USB setup

1. Install the Windows driver for your model from Waveshare's USB device page above. The app does not install drivers or replace USB firmware. Keep the vendor analyzer closed during capture.
2. Keep the `Waveshare` folder next to the executable. For another installation, run the [setup script](../build/Install-WaveshareLibraries.ps1) from the source directory. Use `-Family Classic` or `-Family FD` for one family. The default installs both optional libraries into `dist\Waveshare`. The script and app require the reviewed file hashes. A changed SDK needs a compatibility review.
3. Choose **Adapters…**, select your model, then choose a device index and **CAN1** or **CAN2**. The first device of each family has index 0. For example, `FD-B 0:2` selects CAN2 on the first FD adapter. Check indices again after unplugging a device. These entries are manual choices. The selection screen checks local files without calling into either SDK.
4. Choose **Use adapter**, check the bitrate and choose **Connect**. To capture both channels, add two independently named inputs in Marine. The same channel cannot be opened twice. Both channels share one device handle.
5. The app requests silent mode by default. In the NMEA workspace, **Normal · ACK** allows controller participation. Test the actual behavior on an isolated bench before relying on silent operation. Capture does not send application frames. [Active output](ACTIVE_OUTPUT.md) uses a separate handle. See [USB-CAN-B and FD-B](development/native-output.md) and [USB-CAN-A, Seeed and CAN gateways](development/framed-output.md).

```powershell
.\build\Install-WaveshareLibraries.ps1 -AppDirectory .\dist
```

For an offline installation, give the script `-ClassicZip` and `-FdZip` pointing to the [classic Windows archive](https://files.waveshare.com/wiki/USB-CAN-B/Demo/lib/Secondary-lib-dll.zip) and [FD Windows archive](https://files.waveshare.com/wiki/USB-CAN-FD/Demo/USB-CAN-FD_%20Library.zip). Keep those vendor files local. Copying an unrelated DLL with the same filename will fail verification.

## CAN over Ethernet

Set up the gateway separately on a trusted network. Match the physical CAN rate, identifier filters and termination to the installation. **The gateway controls the CAN bus and may acknowledge frames.** A receive-only network client cannot establish electrical silence. While monitoring, the app sends no gateway configuration, registration, heartbeat, test or CAN data. TCP establishes a connection. UDP waits for the configured peer. In **Active output**, both protocols use the remote destination. Verify its IP address and channel port.

- **2-CH-CAN-TO-ETH** uses transparent CAN records of 13 bytes. Choose the port mapped to your CAN channel. The vendor example connects to `192.168.0.7` on TCP port `20001` for CAN1 and `20005` for CAN2. Add both endpoints separately in Marine. Turn off CAN relay and extra network headers or messages.
- **Both FD converters** require **Standard Protocol Conversion**. Use the actual IP and port. The vendor example uses `192.168.0.7` and port `502`. Configure the converter for CAN records, even when using that port. Modbus, payload-only forwarding, custom layouts and transparent conversion with ID use different formats. The app consumes 13-byte classic and 69-byte FD records. The serial terminals of the combined CAN FD converter have no separate native CAN driver here.
- Choose **TCP client** when the gateway is a TCP server. Enter the remote port. The parser reassembles split records and handles multiple frames per read. An invalid stream stops capture because there is no reliable sync marker.
- Choose **UDP listener** when the gateway sends to a fixed target. Set that target to this PC and the selected local port. Enter the gateway's source IPv4 address in the app. Each channel needs its own local port. The listener accepts one sending endpoint. A malformed datagram is discarded as a unit. UDP loss and reordering can occur without a detectable gap.

![Ethernet endpoint controls](screenshots/preview22-gateway.png)

**NMEA 2000 / VE.Can** expects classic 29-bit traffic at 250 kbit/s. In the CAN workspace select the appropriate engine, battery or raw profile. On gateways, bitrate choices are recording metadata. To capture CAN FD, choose **Raw CAN** and match the data rate to **FD 2 Mbit/s** or **FD 5 Mbit/s**. Otherwise FD records are flagged and skipped. A mixed capture retains classic traffic, FD lengths, identifiers and bitrate switching. The Ethernet record has no ESI flag. Host timestamps include transport delay. The USB FD driver merges both receive queues by device timestamp within each poll.

Ordinary CSV recordings include the endpoint, which may contain a private IP address. Review captures before sharing. Gateway CSV files use `Gateway` in the mode column and require Preview 22 or later. [MCP](MCP.md) reports driver capabilities for shared Marine inputs without the endpoint or a silent-mode claim.

## RS485 over Ethernet

Each channel is an independent serial server. Use the channel's actual IP address and port, which may differ even within one enclosure. Add one named **Marine** input per channel. Configure serial speed, parity, stop bits and the correct physical interface on the server. Confirm the attached instrument's electrical interface and protocol. A model selection alone cannot identify or translate an unknown serial protocol.

| Instrument data | Gateway configuration | App selection |
| --- | --- | --- |
| [Raw serial](SERIAL_WORKSHOP.md#identify-an-unknown-stream), compatible serial instruments, NMEA 0183 / AIS, Yacht Devices RAW or VE.Direct TEXT | Transparent serial forwarding, with all bytes preserved | Select the matching protocol, the RS485 server model and **TCP client** or **UDP listener**. |
| Modbus RTU instrument behind a converting gateway | Enable Modbus TCP to RTU conversion | **Modbus TCP / RTU · read → Modbus TCP · gateway conversion**. Confirm the remote TCP port, often 502. |
| Modbus RTU instrument behind a transparent server | Transparent TCP, conversion disabled | **Modbus TCP / RTU · read → RTU over TCP · transparent**. Verify the configured remote port. 4196 is a starting example only. |

For transparent RTU, **Listen only** observes existing reads and replies. Use [**Edit map…**](MODBUS.md) to observe all units or configure up to 64 fields. A converting Modbus TCP gateway requires explicit polling. Use **Start polling** only when authorized and after checking for another client. The app reads FC01–04 blocks with a one-second pause after each response. There is no address scan, broadcast or register write. Both the request and response are saved, including RTU CRC bytes. See the [Modbus serial specification](https://www.modbus.org/file/secure/modbusoverseriallegacy.pdf#page=39).

![Earlier single-register setup in Preview 22](screenshots/preview22-rs485.png)

For transparent serial UDP, use a unique local port per channel, an explicit source IPv4 address and complete stream delimiters. TCP is preferable when loss or reordering would damage serial framing. The app does not configure the server, listen as a TCP server or implement arbitrary RS485 protocols.
