# Supported hardware

[NMEA2000 Diagnostics](../README.md) · [Preview 72 for Windows x64](https://github.com/Cederb/NMEA2000-Diagnostic-App/releases/tag/v2.0.0-preview.72) · [Connect and record](VESSEL_WORKSPACE.md#inspect-or-record-one-bus) · [CAN modes](#can-modes-and-transmission) · [Troubleshooting](#troubleshooting)

Use this guide to match your adapter, firmware and Windows driver to the settings in **Connections**. For the messages the app can interpret, see [protocols and decoders](../README.md#protocols-and-decoders).

> **Before choosing hardware**, check the exact model and firmware. These tables describe software support in Preview 72. Testing used [simulated interfaces and loopback connections](#verification-and-reporting). Physical CAN adapters, serial instruments, gateways and onboard operation still need validation.

## Find your connection

| What connects to the PC | Where to start |
| --- | --- |
| A CAN adapter for NMEA 2000, Victron VE.Can, J1939, battery CAN or raw frames | [USB CAN](#usb-can-adapters) |
| A Waveshare CAN gateway | [CAN over Ethernet](#waveshare-can-gateways) |
| A Yacht Devices Wi-Fi or Ethernet gateway | [Yacht Devices](#yacht-devices-gateways) |
| A differential NMEA 0183, AIS or wind instrument | [USB-RS422](#serial-and-network-instruments) |
| A Modbus RTU meter, battery monitor or RS485 sensor | [USB-RS485](#serial-and-network-instruments) or [RS485 over Ethernet](#rs485-over-ethernet) |
| A COM port, VE.Direct cable or Victron MK interface | [Serial instrument](#serial-and-network-instruments) |
| A socket carrying instrument data or Modbus TCP | [TCP or UDP instrument](#serial-and-network-instruments) |
| A webcam or microphone | [Tools → Camera & microphone…](#cameras-and-microphones) |

For a single bus, **Connect a bus** on the start screen offers **Connect & monitor** and **Connect & record…**. Use **Connections → Add input…** for up to 16 inputs. Give each channel a distinct name. **Save stopped** lets you review the settings before opening it.

## USB CAN adapters

All rows support classic CAN capture and separately approved data frame output. **Classic + FD** adds CAN FD capture and output in **Raw CAN**. The modes below describe the app driver, even when the board itself offers more features.

| Hardware and firmware | Driver and modes | Windows setup |
| --- | --- | --- |
| [FYSETC UCAN](https://github.com/FYSETC/UCAN), CANable, CANtact or compatible single-channel candleLight | **UCAN**<br>Classic | WinUSB with a recognized [gs_usb interface and USB ID](UCAN.md#behavior-and-limitations). Select the six-character device code. |
| [CANable](https://canable.io/) original, Pro or isolated variant with stock serial firmware | **CANable**<br>Classic | COM port at 115200 baud by default. Firmware must identify itself as CANable. |
| CANable 2.0 with compatible serial firmware | **CANable**<br>Classic + FD | COM port at 115200 baud by default. The version reply must include `canable2` or `canable-2` for FD. |
| LAWICEL-compatible serial CAN interface | **SLCAN**<br>Classic | COM port with matching baud. Requires acknowledged speed commands, automatic frame delivery and `L` for listen-only capture. |
| [Waveshare USB-CAN-A](https://www.waveshare.com/wiki/USB-CAN-A) | **Waveshare** or **Wave**<br>Classic | Windows COM driver, variable-length protocol, 2,000,000 baud by default. |
| Seeed Studio USB-CAN Analyzer | **Seeed**<br>Classic | COM port, variable-length protocol, 2,000,000 baud by default. Seeed and Waveshare use different silent-mode commands. |
| [Waveshare USB-CAN-B](https://www.waveshare.com/wiki/USB-CAN-B) | **USB-CAN-B**<br>Classic | Windows driver and [classic x64 library](WAVESHARE.md#usb-setup). Select CAN1 or CAN2. |
| [Waveshare USB-CAN-FD or USB-CAN-FD-B](https://www.waveshare.com/wiki/USB-CAN-FD) | **USB-CAN-FD-B**<br>Classic + FD | Windows driver and [FD x64 library](WAVESHARE.md#usb-setup). Both models share this entry. |
| PEAK PCAN-USB family | **PCAN**<br>Classic | [PCAN-Basic](https://www.peak-system.com/support/software-information/development-kits/pcan-basic/) and device driver. Choose an available channel from `PCAN USB1` through `PCAN USB16`. |
| Kvaser physical CANlib channels | **Kvaser**<br>Classic | [Windows driver and x64 CANlib](https://webhelp.kvaser.com/canlib/section_install_windows.html). Choose the eight-character channel code. Exclusive access and silent capability are required for passive capture. |

**Which CANable entry should I use?** Check Device Manager and the installed firmware. Stock serial firmware uses **CANable**. A compatible candleLight build uses **UCAN**, even on CANable 2.0 hardware. Choose **SLCAN** only for the corresponding command set. A COM number, isolation option or board label alone cannot identify the firmware. [Firmware and adapter guide](ADAPTERS.md#match-the-installed-firmware)

<details>
<summary><strong>Driver installation, device IDs and channel numbering</strong></summary>

- **UCAN** requires one supported CAN channel and the candleLight WinUSB interface. Recognized VID/PID pairs are `1D50:606F`, `1209:2323`, `1CD2:606F`, `16D0:10B8`, `16D0:0F30` and `1209:CA01`. A matching ID alone is insufficient. DFU boot mode and Klipper bridge firmware use other protocols. [UCAN setup](UCAN.md)
- **Waveshare USB-CAN-B and FD models** need the vendor driver and a separate x64 library in the `Waveshare` folder beside the EXE. The B model uses `ControlCAN.dll` and the FD models use `ControlCANFD.dll`. The [setup script](../build/Install-WaveshareLibraries.ps1) checks the required x64 library hashes. It does not install a Windows driver. [Installation and offline archives](WAVESHARE.md#usb-setup)
- **Waveshare channel numbers** are manual selections. `CAN-B 0:1` means the first classic adapter, CAN1. `FD-B 0:2` means the first FD adapter, CAN2. Add both inputs separately to record both channels. Check indices again after replugging.
- **PEAK and Kvaser** use the Windows system copies of `PCANBasic.dll` and `canlib32.dll` respectively. Both must be 64-bit. Close any application holding the channel and refresh the adapter list.

![Adapter picker showing a COM port, WinUSB and vendor channels with simulated identifiers](screenshots/preview21-adapters.png)

</details>

## Waveshare CAN gateways

Choose **CAN over Ethernet** and configure one input per CAN channel. Set the CAN bitrate, mode, filters and network port on the gateway. The app records the configured bitrate as metadata.

| Gateway | App selection | Required Ethernet format |
| --- | --- | --- |
| [2-CH-CAN-TO-ETH](https://www.waveshare.com/wiki/2-CH-CAN-TO-ETH) | **2-CH-CAN-TO-ETH** | Transparent 13-byte classic CAN records. Use the port for the selected channel. |
| [CAN FD TO ETH](https://www.waveshare.com/wiki/CAN_FD_TO_ETH) | **CAN FD TO ETH** | **Standard Protocol Conversion** with 13-byte classic or 69-byte FD records. |
| [CAN FD ETH RS232/RS485 Converter](https://www.waveshare.com/wiki/CAN_FD_ETH_RS232/RS485_Converter) | **CAN FD TO ETH** | Same standard format over Ethernet. The serial terminals are outside this CAN driver. |

All three paths accept [TCP or UDP](#network-addresses-and-ports) for monitoring and reviewed output. Payload-only forwarding, added headers and Modbus conversion do not preserve the expected CAN record format. [Gateway settings](WAVESHARE.md#can-over-ethernet)

## Yacht Devices gateways

Select **Yacht Devices** and the model under **Connections**. For a single bus, selecting **NMEA 2000 / VE.Can** with a Yacht Devices model opens RAW setup. The app has profiles for the [YDWG-02 Wi-Fi Gateway](https://www.yachtd.com/downloads/ydwg02.pdf), [YDNR-02 Wi-Fi Router](https://www.yachtd.com/downloads/ydnr02.pdf) and [YDEN-02 Ethernet Gateway](https://www.yachtd.com/downloads/yden02.pdf).

- Choose **Yacht Devices RAW** for original NMEA 2000 frames, PGNs and source addresses. For monitoring, configure the gateway server for **RAW** and **Transmit Only** from the gateway to the PC.
- Choose **NMEA 0183 and AIS** for translated sentences. Translation can omit original CAN fields and source information.
- Match the server port to the configured format. The app suggests `1459` for RAW and `1456` for NMEA 0183. Confirm the actual settings. [Test the incoming format](SERIAL_WORKSHOP.md#yacht-devices-over-wi-fi-or-ethernet).
- Reviewed output requires a server that permits traffic back to the gateway. RAW output accepts extended classic CAN data frames with 1–8 payload bytes. [Gateway output formats](development/stream-output.md#wire-formats)

## Serial and network instruments

Choose the electrical interface first, then the protocol emitted by the instrument. A compatible Windows COM port can come from many manufacturers. The app uses standard serial drivers and cannot open a device that requires a proprietary USB API through this path.

| Interface | Compatible equipment and constraints |
| --- | --- |
| [USB-RS485](USB_RS485.md) | Direct COM connection for Modbus RTU, JK and Pylontech batteries, compatible sensors or raw bytes. Active half-duplex use requires automatic direction control. The app does not switch RTS for each message. |
| USB-RS422 | The dedicated profile accepts NMEA 0183 and AIS, Gill WindSonic ASCII and raw serial. |
| [Serial instrument](SERIAL_POWER.md) | Use the appropriate interface cable for Victron VE.Direct TEXT or HEX, or a Victron MK2/MK3 host interface for VE.Bus. A generic RS485 adapter cannot substitute for the MK interface. |
| [TCP or UDP instrument](SERIAL_WORKSHOP.md#choose-an-input) | Receive supported instrument streams from a compatible network source. Match the exact byte framing. Use TCP for Modbus TCP or transparent RTU over TCP. |
| [Specialized instruments](SERIAL_INSTRUMENTS.md) | Profiles include B&G Fastnet, J1587 via a J1708 interface, Torqeedo TQ Bus, Omnicomm LLS and Technoton DFM. Check the required interface and line format for each. |
| DMX512 and RDM | Use a BREAK-capable serial interface at 250000 baud, 8N2, or a UDP bridge carrying one complete frame per datagram. Direct serial output timing is experimental. Art-Net and sACN headers are unsupported. |

For local serial connections, match the baud rate, parity, data bits and stop bits. For a bridge, configure them on the bridge. If the format is unknown, use [Raw serial and Inspect bytes](SERIAL_WORKSHOP.md#identify-an-unknown-stream) before choosing a decoder.

### RS485 over Ethernet

The Waveshare presets are **2-CH RS485 TO ETH**, **4-CH RS485 TO ETH** and **8-CH RS485 TO ETH (B)**. Add each channel separately using its actual IP address and port. [Serial server setup](WAVESHARE.md#rs485-over-ethernet)

| Server configuration | App selection | Behavior |
| --- | --- | --- |
| Transparent TCP or UDP | Matching serial instrument profile | Preserve the complete byte stream, including delimiters and checksums. |
| Transparent TCP carrying Modbus RTU | **RTU over TCP** | Observe existing requests and responses, or explicitly start polling. |
| Modbus TCP to RTU conversion | **Modbus TCP** | Configure the unit and register map, then start polling. |

The [Modbus profile](MODBUS.md) supports reads with function codes 01–04. **Listen only** works on direct or transparent RTU. Polling sends requests. Check for an existing controller before enabling it.

## Network addresses and ports

| Connection | Address and port to enter |
| --- | --- |
| TCP client | Remote server address and port. The app initiates the connection. |
| UDP listener for a named gateway | Gateway IPv4 address and the **local destination port** receiving its traffic. Assign a different local port to each channel. |
| Generic UDP instrument | Local bind address and local port. |
| TCP or UDP active output | Explicit remote unicast IPv4 address and destination port. Recheck the destination when reusing a listening setup. |

## CAN modes and transmission

- **NMEA 2000 / VE.Can** uses 29-bit classic CAN at 250 kbit/s. Other CAN profiles offer 125, 250, 500 or 1,000 kbit/s. The USB serial baud rate is independent of the CAN bitrate.
- **Raw CAN FD** supports data rates of 2 or 5 Mbit/s with compatible CANable 2.0 serial firmware, Waveshare USB FD models and Waveshare FD Ethernet gateways. Choose **Raw CAN** for FD traffic. [FD capture and replay](ADAPTERS.md#raw-can-fd)
- **Silent** requests listen-only operation on local adapters. The separate NMEA analyzer also offers **Normal · ACK**, which can acknowledge traffic. Gateways control their own CAN mode and may acknowledge frames. Verify actual behavior independently when silence matters.
- **Active output** opens a separate channel after local review. Use an isolated bench. All 11 CAN drivers can submit classic data frames. All except Seeed also support classic remote requests where the selected protocol permits them. A successful submission does not prove receipt by the instrument. [Output compatibility](ACTIVE_OUTPUT.md#compatibility) · [Agent-controlled exchanges](MCP_OUTPUT.md)

## Cameras and microphones

Use **Tools → Camera & microphone… → Find devices** for Windows DirectShow sources. Each Marine window can use one camera and one microphone, together or separately. The app includes [FFmpeg](FFMPEG.md). Check framing, signal level and timing before recording. [Media setup](MEDIA.md#record-a-test)

## Troubleshooting

**If your model is missing**, check whether it exposes a listed protocol and interface. A generic COM or TCP stream can carry a supported serial protocol. A proprietary USB CAN interface needs a compatible driver in the app. A raw serial capture can help identify unknown bytes, but it does not add a CAN driver.

| Symptom | First check |
| --- | --- |
| The COM port appears several times | Each row is a driver choice. Confirm the firmware before connecting. |
| A CANable 2.0 has no FD option | Check for serial firmware, the **CANable** driver and **Raw CAN**. The UCAN driver handles classic frames only. |
| A Waveshare device is listed but will not open | Manual entries can appear without hardware. Verify the device index, channel, Windows driver and matching DLL. |
| Connected with zero packets | Check the selected bus, rate, channel, sender activity and gateway filters. A passive receiver sends no discovery requests. |
| Traffic is visible but values are missing | Inspect a raw packet. Check the decoder, CAN identifier width, serial framing or gateway conversion. Look for reported gaps. |
| Only one serial or gateway channel works | Give each input its own COM port, TCP endpoint or local UDP port. Check for other programs using the same channel. |

## Verification and reporting

The [CAN driver registry](../src/App/CanAdapters.cs) and [serial compatibility rules](../src/App/SerialInputs.cs) define software support. The test records describe which interfaces were simulated, including the vendor APIs.

- [UCAN](development/preview20-results.md) · [CANable, SLCAN, Seeed, PEAK and Kvaser](development/preview21-results.md) · [Waveshare](development/preview22-results.md) · [Serial instruments and Yacht Devices](development/previews-31-39.md)
- [Native CAN output](development/native-output.md) · [Serial CAN and gateway output](development/framed-output.md) · [Serial and network output](development/stream-output.md) · [Preview 72 verification](development/previews67-72.md)

An earlier [camera and microphone test](MEDIA.md#verification) used an integrated Windows camera and a Realtek microphone with simulated bus traffic. Absolute camera and audio timing still require independent measurement.

[Report a compatibility issue](https://github.com/Cederb/NMEA2000-Diagnostic-App/issues/new) with the app version, exact model and revision, firmware, Windows driver, selected profile, channel, rates, operating mode and observed error. Remove private addresses, device identifiers, positions and media before sharing evidence.
