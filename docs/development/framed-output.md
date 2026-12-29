# Active output for serial CAN adapters and Waveshare gateways

`FramedCanOutput` is a local bench output port. The software opens a new connection for a single reviewed schedule. The receive path keeps its own configuration rules and never sends scheduled data. Use a disconnected adapter or channel as the target and a separate receiver to observe responses.

[Interactive MCP sessions](../MCP_OUTPUT.md) keep the reviewed channel open. Serial decoding shares the transmit handle and retains incoming records found before a command acknowledgement. Gateway TCP and UDP responses use the connected socket. The operator can still record independently on another channel.

## Driver coverage

| Target in the application | Data frames | Classic remote requests | Configuration |
| --- | --- | --- | --- |
| Waveshare USB-CAN-A (`Waveshare`) | Classic | Yes | Fixed 20-byte protocol, normal mode, single attempt |
| Seeed Studio USB-CAN Analyzer (`Seeed`) | Classic | No | Variable-length protocol, normal mode, single attempt |
| LAWICEL (`SLCAN`) | Classic | Yes | Requires configuration and transmit replies |
| Stock serial `CANable` | Classic, plus FD and BRS on identified 2.0 firmware | Yes | Requires a recognizable version reply |
| `2-CH-CAN-TO-ETH` | Classic | Yes | 13-byte transparent mode |
| `CAN FD TO ETH` including the CAN FD ETH RS232/RS485 Converter in standard conversion mode | Classic, FD and BRS | Yes | Standard Protocol Conversion |

All six drivers encode standard and extended identifiers. The selected profile can impose additional restrictions such as requiring 29-bit identifiers. NMEA 2000 defaults to 250 kbit/s. Other supported nominal speeds are 125, 500 and 1,000 kbit/s. FD output requires Raw CAN with a 2,000 or 5,000 kbit/s data rate. Use an exact representable payload size of 0 through 8, 12, 16, 20, 24, 32, 48 or 64 bytes. Remote requests are classic-only, have a requested length of 0 through 8 and carry no data. The error state indicator cannot be set by the output plan.

## Before opening the target

- Verify bench isolation, adapter firmware, termination, channel, bitrates, and the receiving device. Normal-mode interfaces can participate in CAN acknowledgement from the moment they open. Use the vendor configuration utility to check gateway mode, CAN speeds, retransmission, enabled channel, and any automatic heartbeat or registration data.
- For both network transports, enter the **remote** IPv4 address and **remote** destination port for the selected CAN channel. A UDP capture uses a local listening port. Check the gateway's actual receive port when reusing an input configuration. The transmitter uses a fresh ephemeral local port. Choose TCP server or UDP reception on the gateway. The app connects as a client and never sends network configuration commands.
- For serial CAN, choose the actual COM endpoint and serial speed. These are independent of the CAN rate. Stock CANable firmware, LAWICEL firmware and candleLight/gs_usb on the same board require different drivers. There is no automatic firmware fallback or upload.

## Serial behavior

**Waveshare USB-CAN-A** uses configuration type `02` hex and fixed 20-byte records with a little-endian identifier, an explicit frame format, a separate DLC, eight data slots and a checksum. The host can request a remote frame with a nonzero DLC and all data slots zero. **Seeed** uses configuration type `12` hex and variable-length frames. This driver rejects remote frames because the required serial payload for a nonzero remote DLC is ambiguous. Both request single-attempt transmission and restore the variable receive format in silent mode on normal close. The silent mode byte differs between these products. See the [Waveshare command definitions](https://www.waveshare.com/wiki/Secondary_Development_Serial_Conversion_Definition_of_CAN_Protocol), [vendor USB frame examples](https://files.waveshare.com/wiki/USB-CAN-A/Demo/USB%20%28Serial%20port%29%20to%20CAN%20protocol%20defines.pdf#page=4) and the [python-can Seeed implementation](https://github.com/hardbyte/python-can/blob/main/can/interfaces/seeedstudio/seeedstudio.py).

**LAWICEL** closes the previous channel, sets the nominal rate and requests normal mode. It requires a response after each transmit command, accepting CR and the auto-poll `z` or `Z` reply. A bell rejects a command, except when the initial close finds the channel already closed. See the [CANUSB manual](https://www.canusb.com/files/canusb_manual.pdf).

**CANable** checks the version before opening. It requests normal mode and disables automatic retransmission. FD mode additionally configures the data rate. Both stock parsers consume DLC bytes for a remote request, so their serial command includes matching dummy zeros. The CAN remote frame remains payload-free. The stock firmware provides no positive per-frame confirmation. Explicit rejections and serial errors observed during a run fail the session. See the [original CANable parser](https://github.com/normaldotcom/canable-fw/blob/master/src/slcan.c), [CANable 2.0 commands](https://github.com/normaldotcom/canable2-fw/blob/main/README.md) and [CANable 2.0 parser](https://github.com/normaldotcom/canable2-fw/blob/main/src/slcan.c).

## Ethernet behavior

The header records IDE, RTR, FD, BRS and the DLC, followed by a four-byte big-endian identifier. The padded record size is 13 bytes for classic CAN and 69 for FD. UDP sends one record per datagram. TCP carries an ordered stream of whole records. The app does not implement alternate custom conversion, registration, transparent payload-only conversion or encryption. See [Waveshare 2-CH-CAN-TO-ETH](https://www.waveshare.com/wiki/2-CH-CAN-TO-ETH) and [Waveshare CAN FD TO ETH](https://www.waveshare.com/wiki/CAN_FD_TO_ETH).

## Stop, failures and validation

The worker checks cancellation before writes and during waiting. Network connection and write deadlines are 2 s and 500 ms. Serial writes use the Windows 500 ms timeout, a separate 500 ms output queue deadline and a 750 ms maximum reply wait. Serial cleanup requests cancellation of pending host writes and normally issues a close or silent configuration. After an incomplete write the software disconnects without appending a command that might accidentally terminate and submit a damaged frame. Any host or device failure can prevent shutdown from taking effect. Gateway configuration persists. Never rely on application stop to recall a submitted frame, suppress hardware retries, disable a gateway or prove silence. Disconnect the bench when device state is uncertain.

Counts describe submissions. A completed write or adapter reply provides no evidence of delivery, CAN acknowledgement or recipient behavior. There are no application retries or automatic reconnects. Incoming traffic on this dedicated output connection is not recorded.

`FramedCanOutputTests` checks vendor vectors, identifier and flag validation, DLC mapping, fake serial setup and cleanup, rejection, partial transfer, cancellation and IPv4 loopback transfers. No physical adapter or onboard device was exercised. Hardware confirmation of firmware versions, channel selection, silent transitions, timing, CAN error handling and gateway forwarding remains outstanding.
