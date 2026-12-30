# USB-RS485

[Supported hardware](HARDWARE.md#serial-and-network-instruments) · [Instrument profiles](SERIAL_INSTRUMENTS.md) · [Modbus setup](MODBUS.md)

A local USB-RS485 adapter can feed the [vessel workspace](VESSEL_WORKSPACE.md) directly. Choose a device that exposes a Windows COM port. For active reads it must handle transmit and receive direction automatically. The app does not switch RTS for each message. Hardware that requires a vendor-specific USB API is outside this mode. For an IP-based serial server use [RS485 over Ethernet](WAVESHARE.md#rs485-over-ethernet).

## Try the decoder offline

Select **Tools → Examples → Serial workshop** to [investigate 16 simulated inputs](SERIAL_WORKSHOP.md).

Choose **Open recording…** and select the [simulated meter recording](samples/usb-rs485.marine). In **Signals**, look for `battery.voltage` on **Simulated RS485 meter**. The 20-second trace starts at 12.7 V, dips to 12.4 V at five seconds and ends at 13.8 V. In **Traffic**, inspect the alternating single-register and three-register reads. Both report unit 1, register 1 after applying the multiplier. Replaying a recording opens no port.

## Connect an instrument

1. Open **Connections → USB-RS485**. If an input already exists, use **Connections → Add input… → Hardware → USB-RS485**. Confirm the interface with **Next**.
2. Give the input a distinct name. Choose the protocol the instrument actually sends. Choose or type the Windows COM port. A listed port can belong to another device. The app does not probe it.
3. Match **Serial baud** and **Serial format** to the instrument. For example, `8E1` means eight data bits, even parity and one stop bit. The other parity options are `N` for none and `O` for odd. One and two stop bits are available. You can enter a custom rate between 300 and 3,000,000 baud if the driver supports it.
4. For Modbus, use the device's register map as described below. Choose **Save stopped**, check the row in **Connections**, then start that input. Use **Tools → Save vessel setup…** to save the configuration for later. Reopening it leaves every port closed.
5. Select the connection to inspect its status. Open **Signals** for decoded readings or **Traffic** for the captured packets. **Start recording…** includes all live inputs. **Stop recording** keeps monitoring. **Disconnect** releases the COM port.

For one device, choose the protocol and **USB-RS485** in [Connect a bus](VESSEL_WORKSPACE.md#inspect-or-record-one-bus). Check baud and format before choosing **Connect & monitor** or **Connect & record…**. Modbus opens its configuration dialog.

![Direct USB-RS485 alongside Ethernet serial servers](screenshots/preview39-connections.png)

### Instrument streams

Choose [raw serial](SERIAL_WORKSHOP.md#identify-an-unknown-stream) if the format is unknown. Use **Traffic → Inspect bytes…** for hex, changes and an offline decoder check. For a known device see [batteries and Victron](SERIAL_POWER.md) or [marine instruments](SERIAL_INSTRUMENTS.md).

Monitoring NMEA 0183 and AIS, Yacht Devices RAW and Victron VE.Direct TEXT is passive. Use these choices only if the corresponding byte stream is available through a compatible interface. A protocol name alone says nothing about the connector or electrical levels. In particular, VE.Direct TEXT requires a suitable interface or bridge that preserves its binary checksum. For isolated tests, see [Active output](development/stream-output.md) for transmit requirements and limitations.

## Modbus RTU

Choose **Modbus RTU · read**. **Listen only** observes an existing controller's requests and replies. Use **Register map → Edit map… → Observe all units** to see read exchanges. To extract measurements, define the fields or import a CSV. [Modbus setup and profile guide](MODBUS.md)

For a simple meter choose **Use single register**. Enter the unit from 1 to 247, a zero-based FC03 holding register address, metric, scale and word type. For example, choose `battery.voltage` and a multiplier of `0.1` for tenths of a volt. A raw word of 127 reads 12.7 V.

**Poll** requires a bus without another controller. Select it deliberately. Check the displayed endpoint, unit IDs, functions, zero-based addresses and timing in the [request review](development/preview44-49-connection.md). Choose **Start polling** to approve the requests. The app checks queued serial traffic first. This cannot prove that the bus has no other controller. It requests one block at a time and waits a second after each reply. **Stop polling** leaves passive inputs running. Use **Stop all polling** to stop several pollers. A separate stop window stays available while a dialog blocks the main controls.

Both modes check unit, function, length and RTU checksums. The recording holds the complete matched request and response. One input owns each COM port. The app does not scan addresses or write registers.

## If readings are missing

| Symptom | Check |
| --- | --- |
| The port is absent or fails to open | Verify its Windows COM number and driver, then close any other software using the port. Reopen the editor after plugging in a new adapter. |
| **Waiting** in Listen only | Verify that a controller reads the selected unit and address using the selected function (FC01–04). The receiver needs both sides of the exchange. A silent meter will produce no reading. |
| **Invalid data** | Check baud, parity, stop bits, protocol and the device's register map. Review CRC failures or exception codes in Traffic. |
| Polling stops | Inspect the connection message. Preexisting traffic, an incomplete request, serial errors, an unexpected reply or four seconds without a response can stop the receiver. Check for another master before retrying. |
| Values look wrong | Verify zero-based addressing, function, signedness, word and byte order, scale and offset. |

## Validation

Automated tests use a simulated port and local loopback. Physical adapters, driver behavior and onboard wiring still need bench verification. Windows line settings follow the [DCB reference](https://learn.microsoft.com/en-us/windows/win32/api/winbase/ns-winbase-dcb).
