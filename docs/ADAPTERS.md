# CAN adapters

[Supported hardware](HARDWARE.md) · [Desktop guide](CSHARP_PREVIEW.md) · [UCAN setup](UCAN.md) · [Raw CAN and batteries](BATTERY_CAN.md) · [J1939](J1939.md) · [Multiple inputs](MARINE_DIAGNOSTICS.md) · [Waveshare USB and Ethernet](WAVESHARE.md) · [Verification](development/preview22-results.md)

For a [USB-RS485 adapter](USB_RS485.md) choose **Connections → USB-RS485**. The adapter manager below covers CAN devices.

## Choose a channel

In **Connect a bus**, choose the protocol, adapter and channel. Confirm the USB serial rate separately from the CAN bitrate. Use **Connection settings…** to adjust them. Choose **Connect & monitor** for live readings or **Connect & record…** to capture from the first packet. A network gateway opens its endpoint settings first. For a Yacht Devices gateway select **NMEA 2000 / VE.Can** and its model to use [Yacht Devices RAW](SERIAL_WORKSHOP.md).

Opening the interface list prioritizes detected UCAN, PEAK and Kvaser drivers. A COM port does not identify a board or its firmware. A saved passive configuration can restore the selected channel when the application recognizes the endpoint. Check the [identity rules](development/preview44-49-connection.md) before relying on a remembered choice.

### Separate adapter manager

1. From the standalone NMEA 2000 or CAN window, open **Adapters…**. The main vessel workspace also offers **Ctrl+K** to find hardware by driver name.
2. Select the USB interface, vendor channel, COM port or a manual [Waveshare USB or Ethernet endpoint](WAVESHARE.md). Manual rows do not indicate connected hardware. **Refresh** repeats discovery without opening serial ports or taking CAN channels online. A listed COM port may belong to unrelated equipment. Select the matching firmware yourself. The compact dropdown offers several driver choices for each COM port.
3. Check the serial speed if applicable. Choose **Use adapter**. This returns to the workspace without connecting. The status shows missing optional Windows runtimes separately.
4. Check the **CAN** bitrate and **Silent** setting. For Ethernet, configure the gateway itself. Choose **Connect**. Check traffic, timestamps and any gap events. Hover over the connected status to see details reported by the selected driver. Board model and firmware visibility depends on the device.
5. For simultaneous inputs, use [Connections → Add input…](VESSEL_WORKSPACE.md#connections). Choose the interface and a compatible protocol. Save stopped and start when ready. Each port or channel should be used once. Local CAN capture requests silent mode. Network gateways control their own CAN mode.

![Adapter picker with simulated interfaces](screenshots/preview21-adapters.png)

## Match the installed firmware

The name on a board alone cannot establish compatibility. [CANable](https://canable.io/) models including the original, Pro and 2.0 can run different firmware. [MKS](https://github.com/makerbase-mks/CANable-MKS) and other isolated variants may have different USB descriptors and command sets. The app does not flash firmware or install Windows drivers.

| Board or interface | Choose | Requirements and behavior |
| --- | --- | --- |
| CANable, CANable Pro, CANable 2.0 or compatible clones with stock serial firmware | **CANable** and its COM port | Start at 115200 baud. The [original](https://github.com/normaldotcom/canable-fw) and [2.0](https://github.com/normaldotcom/canable2-fw) firmware define `M1` for silent mode. The driver requires a `V` reply containing `canable` before it proceeds. A custom build with a different version string may be refused. |
| LAWICEL-style serial CAN interfaces | **SLCAN** and its COM port | Requires acknowledged speed commands, automatic frame delivery, and the [listen-only open command](https://www.canusb.com/files/can232_v3.pdf) `L`. Check the exact model and serial speed. Poll-only interfaces and dialects without `L` are outside this driver. |
| FYSETC UCAN, CANable, CANtact and compatible single-channel [candleLight](https://github.com/candle-usb/candleLight_fw) firmware | **UCAN** | WinUSB, recognized USB IDs, vendor interface 0 and the [supported gs_usb layout](UCAN.md). Manufacturer and product strings are read on connect when available. Hardware and software revisions refer to the adapter's reported protocol values. Classic frames only. |
| Waveshare USB-CAN-A | **Waveshare** or a **Wave** entry | Variable-length serial protocol. Default 2,000,000 baud. Optional verified serial reconnect in Silent mode. |
| Waveshare USB-CAN-B, USB-CAN-FD or USB-CAN-FD-B | **USB-CAN-B** or **USB-CAN-FD / FD-B** | Dual channels. Install the matching [Windows driver and optional x64 libraries](WAVESHARE.md#usb-setup). |
| Waveshare 2-CH-CAN-TO-ETH, CAN FD TO ETH or CAN FD ETH RS232/RS485 Converter | **2-CH-CAN-TO-ETH** or **CAN FD TO ETH** | Select [TCP client or UDP listener](WAVESHARE.md#can-over-ethernet). Configure CAN mode and bitrate externally. |
| Seeed Studio USB-CAN Analyzer | **Seeed** | [Variable-length protocol](https://github.com/hardbyte/python-can/blob/main/can/interfaces/seeedstudio/seeedstudio.py), 2,000,000 baud by default. Seeed uses a different silent-mode value from Waveshare. Confirm the adapter revision. |
| PEAK PCAN-USB family | **PCAN USB1** through **PCAN USB16** | Requires [PCAN-Basic for Windows](https://www.peak-system.com/products/software/development-packages/pcan-basic/) and the device driver. Lists available USB channels. Sets [listen-only before initialization](https://www.peak-system.com/produktcd/Develop/PC%20interfaces/Windows/PCAN-Basic%20API/PCAN-Parameter_Documentation.pdf#page=67) and checks the requested setting. |
| Kvaser physical CANlib channels | **Kvaser** and the eight-character code | Requires [Kvaser Windows drivers and CANlib](https://webhelp.kvaser.com/canlib/section_install_windows.html). The app requests exclusive initialization access. Silent capture requires the reported silent-mode capability. The code derives from the product ID, serial and connector because [enumeration can change channel numbers](https://webhelp.kvaser.com/canlib/group__can__general.htm). The handle identity and mode are checked before bus-on. |

PCAN-Basic and CANlib are optional. The x64 app looks in the Windows system directory for `PCANBasic.dll` and `canlib32.dll` respectively. Use the vendor installers. Disconnect other clients if a channel is occupied. No driver is selected by guessing from a COM number. With similar devices, attach one at a time to establish which label belongs to each. Refresh and reselect after removing or replacing equipment.

## Operating modes

- The main NMEA 2000 workspace uses 250 kbit/s. **Normal · ACK** can acknowledge traffic and signal bus errors. The CAN, engine and Marine workspaces request **Silent** on local adapters. Ethernet gateways may acknowledge frames. A successful configuration or API readback cannot establish the actual electrical behavior. Verify on an isolated bench with independent observation.
- With CANable the app sends the explicit mode command before opening. Some firmware versions do not positively acknowledge these settings. A detected rejection stops setup. The LAWICEL path requires the listen-only acknowledgement and never falls back to a normal open.
- Supported nominal rates are 125, 250, 500 and 1000 kbit/s. Serial baud controls the PC link only. Timestamps use host receipt time. The capture drivers do not send application frames. [Bench scenarios](TEST_BENCH.md) run virtually. [Active output](ACTIVE_OUTPUT.md) opens a separate transmit handle for one locally reviewed run. Consult [native adapters](development/native-output.md) or [serial CAN and Ethernet](development/framed-output.md) for supported modes and unverified behavior.
- [MCP](MCP.md) exposes the selected driver capabilities through `marine_status` for shared live Marine inputs. MCP cannot change channels or select Normal mode. An operator can grant [interactive output](MCP_OUTPUT.md) on a separate, free target. Driver capability flags describe software support. The board may expose fewer features.

## Raw CAN FD

To try replay offline, choose **Open CSV** and open the [simulated CANable 2.0 recording](samples/simulated-canable-fd.csv). The 18 records include all 16 FD DLC codes with bitrate switching, a classic frame and an FD frame without switching. The COM port and bytes are synthetic.

Choose **Battery / Raw CAN → Raw CAN**, select **CANable**, then choose the nominal rate and **FD 2 Mbit/s** or **FD 5 Mbit/s**. In Marine, choose **Raw CAN**, **CANable** and **Connection settings… → CAN data rate**. Classic CAN is the default. The CANable version reply must include `canable2` or `canable-2`. Check the firmware's supported bitrate combinations. For [Waveshare USB-CAN-FD, FD-B and CAN FD gateways](WAVESHARE.md), choose the matching interface and data rate.

![Raw CAN with a simulated CANable 2.0 selection](screenshots/preview21-fd.png)

A CAN FD log may contain both classic and FD frames. Standard and extended identifiers, frames with or without bitrate switching, DLC and payloads up to 64 bytes are retained. The [CANable 2.0 serial format](https://github.com/normaldotcom/canable2-fw/blob/main/src/slcan.c) uses `d/D` and `b/B`. This format does not supply an error state indicator. FD frames stay in Raw CAN and are excluded from battery decoding and test-bench replay as classic data.

CSV recordings of FD-enabled sessions add `can_data_kbps`, `can_fd`, `can_brs` and `can_esi`. The last three fields are per-frame flags. DLC is the wire code, so 9 represents 12 bytes and 15 represents 64. Classic-only headers are unchanged. Combined `.marine` recordings retain flags and bus settings. Use Preview 21 or later to replay FD data. Older software could misinterpret a short FD payload as classic CAN.

## If no data arrives

Check the installed firmware, driver, channel, bus bitrate and termination. Review reported controller faults and input gaps. A quiet device may require another participant. The receiver never sends a discovery request. If the device rejects silent setup or its version cannot be identified, confirm the protocol before retrying. Keep the original recording and record the board revision and driver version when reporting a problem.

**Hardware qualification is pending.** The [test record](development/preview22-results.md) distinguishes simulated checks from physical measurements.
