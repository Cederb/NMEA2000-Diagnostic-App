# FYSETC UCAN and candleLight on Windows

[Supported hardware](HARDWARE.md#usb-can-adapters) · [Desktop guide](CSHARP_PREVIEW.md) · [Test record](development/preview20-results.md) · [Battery and raw CAN](BATTERY_CAN.md) · [Engines](J1939.md) · [Marine inputs](MARINE_DIAGNOSTICS.md)

The C# desktop app can capture **classic CAN** from a single-channel [FYSETC UCAN](https://github.com/FYSETC/UCAN) or compatible board running [candleLight](https://github.com/candle-usb/candleLight_fw). The driver uses the gs_usb protocol directly through Windows WinUSB. Hardware checks are pending. The PowerShell viewer still uses Waveshare only.

## Check the board

- [FYSETC lists several firmware choices](https://www.fysetc.com/products/fysetc-ucan-board). Confirm your board runs candleLight. A board that presents only a serial port may have SLCAN firmware. For serial firmware, use the [CANable or SLCAN driver](ADAPTERS.md). The Klipper bridge and DFU bootloader use different protocols. Do not select a UCAN serial port as a Waveshare adapter.
- Current candleLight builds publish Windows compatible ID descriptors for WinUSB. Check the driver for the CAN interface in Device Manager. The app does not install drivers or change firmware. If the interface is missing, check the USB data cable, boot mode and firmware against the [board guide](https://github.com/FYSETC/UCAN#firmware).
- Review the [FYSETC termination jumper](https://github.com/FYSETC/UCAN#feature) before connecting the CAN side. FYSETC documents onboard termination as enabled by default. Check the termination already on the network. The app cannot detect or change a physical jumper.
- Start with an isolated bench and independent monitoring. **Silent** is the default. The app refuses a silent connection if the firmware does not advertise listen-only support. A successful USB configuration confirms the request only. Independently verify the actual bus behavior before relying on it.

## Connect

1. Plug in USB. On Home choose **Adapters…**, select the entry beginning with **UCAN**, then choose **Use adapter**. **Ctrl+K** also finds the adapter picker by `UCAN`, `FYSETC` or `gs_usb`.
2. Select the workspace for the attached network.

   | Network | What to select |
   | --- | --- |
   | NMEA 2000 / VE.Can at 250 kbit/s | Stay on Home. Check **WinUSB · 250 kbit/s** and **Silent**, then choose **Connect**. |
   | SAE J1939 | Open **J1939 engines**. Select the board and confirm the documented bus bitrate. |
   | Battery or other classic CAN | Open **Battery / Raw CAN**. Choose the decoder, rate and profile width, then the board. The available rates are 125, 250, 500 and 1000 kbit/s. |
   | Several independent buses | Open **Marine → Add live input…**. Select a CAN protocol, choose **UCAN** for **Interface**, then open the adapter list. It rescans each time. Use one board per bus and a distinct network name for each input. |

3. Check raw identifiers and packet counts before interpreting measurements. UCAN receives both 11-bit and 29-bit frames. The profile width is metadata and does not filter the USB input. Check any gap events before drawing conclusions from missing traffic.
4. Choose **Record…** to save CSV in the single-network workspaces. In Marine, record the combined inputs to a `.marine` file. [MCP](MCP.md) can inspect these files or an explicitly shared Marine session. Connect hardware locally.
5. Disconnect before moving the board. After unplugging, use **Adapters… → Refresh**, reselect and connect manually. Verify the mode, data and recording state again.

![Home with a simulated UCAN selection](screenshots/preview20-ucan.png)

The six hexadecimal characters identify an interface in the picker. They are derived from the Windows interface path. To identify several similar boards, plug them in one at a time and refresh. The example uses a simulated entry. The app never saves the full USB path in CSV. The `adapter_port` column holds the display name and `serial_baud` is `0` because no serial link is involved.

## Behavior and limitations

- The NMEA workspace also offers **Normal · ACK**. This mode may acknowledge received frames and signal CAN errors. Changing the mode resets the controller and records a gap. Other CAN workspaces always request Silent. A mode change failure closes the UCAN session.
- The USB receiver never transmits application frames. [Active output](ACTIVE_OUTPUT.md) has a separate [WinUSB transmit path](development/native-output.md) for compatible candleLight firmware. It requires a matching firmware echo. A board appearing in the capture picker does not qualify it for transmission.
- Capture uses host receipt times. Local transmit echoes are ignored. CAN error frames, reported overflows and malformed USB transfers create gaps. An overflow may accompany an otherwise valid measurement. Missing events cannot be reconstructed from a plain CSV.
- Discovery requires the [candleLight WinUSB interface](https://github.com/candle-usb/candleLight_fw/blob/master/src/usbd_gs_can.c) and a supported [USB ID](https://github.com/torvalds/linux/blob/master/drivers/net/can/usb/gs_usb.c) (`1D50:606F` or `1209:2323`). Preview 21 additionally recognizes `1CD2:606F`, `16D0:10B8`, `16D0:0F30` and `1209:CA01` with the same WinUSB interface descriptor. Only the CAN interface is eligible. Boards with custom descriptors, other driver bindings, multiple CAN channels or CAN FD frames are outside this preview.
- No serial baud setting or automatic reconnect applies to UCAN. Reconnect manually after a read failure. If Windows reports access denied, close other clients using the board. If you have an older firmware build that lacks the required interface or listen-only capability, check the board manufacturer's compatibility notes.

## Implementation references

The [adapter](../src/Adapters/Ucan/UcanSource.cs) implements the [gs_usb control messages and classic frame layout](https://gist.github.com/marckleinebudde/99f72d9db67accf08cc6efa367cfe54b). [Discovery](../src/Adapters/Ucan/UcanDevices.cs) uses [SetupAPI device interface details](https://learn.microsoft.com/en-us/windows/win32/api/setupapi/nf-setupapi-setupdigetdeviceinterfacedetailw). The [Windows transport](../src/Adapters/Ucan/WinUsbCan.cs) uses [WinUSB initialization](https://learn.microsoft.com/en-us/windows/win32/api/winusb/nf-winusb-winusb_initialize), [control transfers](https://learn.microsoft.com/en-us/windows/win32/api/winusb/nf-winusb-winusb_controltransfer) and [bulk input](https://learn.microsoft.com/en-us/windows/win32/api/winusb/nf-winusb-winusb_readpipe).
