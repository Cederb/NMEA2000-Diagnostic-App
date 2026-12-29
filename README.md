# NMEA2000 Diagnostics

Monitor **NMEA 2000, J1939, NMEA 0183 and Modbus** traffic on your boat. Record video and sound alongside the data, replay an alarm and trace a gauge reading back to its original packet.

**[Download the workshop ZIP](https://github.com/Cederb/NMEA2000-Diagnostic-App/releases/download/v2.0.0-preview.72/Marine-Diagnostics-Preview-72-win-x64.zip)** · **[Download the standalone EXE](https://github.com/Cederb/NMEA2000-Diagnostic-App/releases/download/v2.0.0-preview.72/NMEA2000Diagnostics-2.0.0-preview.72-win-x64.exe)** · [Release notes and checksums](https://github.com/Cederb/NMEA2000-Diagnostic-App/releases/tag/v2.0.0-preview.72)

**Preview 72 for Windows x64** runs offline without an installer. Choose the ZIP to try the examples. It includes the same EXE, two simulated recordings with video and sound, and a healthy baseline.

![Diagnostic timeline showing a drop from 12.6 to 9.2 volts, the simulated instrument panel and two alarm pulses. Markers A and B are 300 milliseconds apart.](docs/screenshots/preview72-timeline.png)

*In this simulation, the voltage drops from 12.6 to 9.2 V. The display changes after 200 ms. The lamp and alarm respond after 300 ms.*

## Reproduce the fault without hardware

1. Extract the **workshop ZIP**, run the EXE and choose **Open recording…**. Open `Boat-investigation/Incident.marine`. Keep the companion files beside it.
2. Pause replay and open **Timeline… → Signals…**. Select **Voltage** for the test battery on **Bridge**.
3. Mark the drop at 12 seconds with **Set A**. Step forward with **+100 ms** until the lamp comes on. Choose **Set B** to measure the delay.
4. Choose **Listen 2 s** to hear both alarm pulses. Use **Inspect packet** to see the traffic at the cursor.

<details>
<summary><strong>Check the gauge, lamp and alarm automatically</strong></summary>

Return to the beginning of the recording and pause. Open **Tools → Equipment tests… → Workshop procedure…** and select **Panel example**. Choose **Rehearse** to simulate the bus traffic. The camera and sound checks remain inconclusive until you select **Check camera / mic** and **Check from cursor** to use the recorded media.

The example passes all eight checks, including the return to 12.6 V and the alarm going quiet.

![Eight passing checks with measured delays for voltage, display digits, warning lamp, alarm and recovery](docs/screenshots/preview71-procedure.png)

To see how the display was read, go to 14 seconds and open **Tools → Inspect instrument panel…**. Select **Seven-segment display → Use boat example** and analyze the last five seconds. The first two images after the drop still show 12.6 V.

![Panel inspector comparing a seven-segment reading with the bus voltage and highlighting the first matching frame](docs/screenshots/preview65-panel.png)

[Workshop walkthrough](docs/development/workshop71.md) · [Calibrate your own instrument](docs/development/panel65.md)

</details>

## Two more simulations to try

Both examples are built into the app. You can run them without an adapter or sample files.

| Does the engine reach 3,000 rpm in time? | Which battery reading changed? |
| --- | --- |
| [![Engine simulation with six passes and one missed RPM deadline](docs/screenshots/preview72-deadline.png)](docs/screenshots/preview72-deadline.png) | [![Gateway comparison showing a battery monitor at 72% and a VE.Direct meter at 75%](docs/screenshots/preview72-serial.png)](docs/screenshots/preview72-serial.png) |
| Open **Tools → Equipment tests…**. Select **Engine panel → Use preset** and **Run simulation**. Change **By (ms)** on step 3 to `1000` and run again. The ramp now misses its deadline. The other six checks pass. | Open **Tools → Examples → Serial workshop**. At seven seconds the battery monitor reads 72% and the VE.Direct meter reads 75%. Compare their source packets, then press **Play**. The readings agree again at ten seconds. |
| [Try navigation, wind, tanks or J1939](docs/development/equipment57.md) | [Explore the serial workshop](docs/SERIAL_WORKSHOP.md) |

## Connect to your boat

Under **Connect a bus**, choose the adapter, channel and protocol. Select **Connect & monitor** for live readings or **Connect & record…** to save traffic from the start. Use **Connections** for additional inputs.

| Equipment | Where to start |
| --- | --- |
| NMEA 2000 instruments and gateways | [CAN adapters](docs/ADAPTERS.md) · [Yacht Devices Wi-Fi and Ethernet](docs/SERIAL_WORKSHOP.md#yacht-devices-over-wi-fi-or-ethernet) · [PGN catalog](src/Catalog/README.md) |
| Engines and control units | [J1939 fault codes](docs/J1939.md) · [Manufacturer data and DBC imports](docs/J1939_EXTENSIONS.md) |
| Batteries, chargers and inverters | [Battery CAN and JK BMS](docs/BATTERY_CAN.md) · [Victron VE.Can](docs/VICTRON.md) · [Serial power systems](docs/SERIAL_POWER.md) |
| NMEA 0183, AIS and serial instruments | [Serial inputs](docs/SERIAL_INSTRUMENTS.md) · [USB-RS485](docs/USB_RS485.md) · [Modbus RTU](docs/MODBUS.md) |
| A gauge, lamp or audible alarm | [Synchronize a webcam or microphone with a recording](docs/MEDIA.md) |

Check the driver, firmware and listen-only mode for your hardware. See the setup guides for [FYSETC UCAN](docs/UCAN.md), [CANable, PCAN and Kvaser](docs/ADAPTERS.md) and [Waveshare USB and Ethernet](docs/WAVESHARE.md).

**Testing a physical instrument?** On an isolated bench, you can [simulate a sender or replay selected messages](docs/ACTIVE_OUTPUT.md). Review the frames and approve transmission locally. Opening a recording or rehearsing a test sends no traffic.

## Track down an intermittent fault

- **Capture the moments before and after a missed update** with the [incident monitor](docs/FLIGHT_RECORDER.md), or [record in the background](docs/development/watch-window67.md) across multiple inputs.
- **Find each voltage drop** by [searching both workshop recordings](docs/development/history68.md) for readings below 10.5 V. Choose **First per episode** to group 25 low readings into one event.
- **Trace the source** through [device identities and address changes](docs/development/topology69.md). Compare [recurring faults](docs/development/operating70.md) with a healthy run and [export a service report](docs/development/report60.md) as PDF or HTML.

<details>
<summary><strong>See the simulated equipment map and recurring faults</strong></summary>

![Vessel topology showing the test heading source, a possible gateway and supporting address claims](docs/screenshots/preview69-topology.png)

*Select a source to inspect its address claims. A proposed gateway link is a lead to investigate.*

![Recurring voltage drops, alerts and pauses in heading updates grouped across three simulated recordings](docs/screenshots/preview70-faults.png)

*In this separate three-recording example, a voltage drop and interrupted heading updates appear together. Select a row to inspect the packets behind it.*

</details>

## Investigate with an AI agent

Use the built-in [Model Context Protocol (MCP) server](docs/MCP.md) to review saved recordings or follow a shared live session. Open **Tools → AI sharing…** to copy the [offline demo configuration](docs/MCP.md#start-with-the-offline-demo). For the example below, [configure the workshop recording](docs/development/investigation72.md) with its simulated video and audio.

> Find the first voltage drop below 10.5 V. How long did the display and alarm take to respond? Show the packet numbers and timestamps, check recovery and tell me what the recording leaves uncertain.

Camera and microphone access are separate choices. An agent needs a [locally approved output session](docs/MCP_OUTPUT.md) to transmit, inspect replies and adjust the next test.

## Guides and source

Preview 72 is a prerelease. The examples use synthetic data. [Verification results and pending hardware checks](docs/development/previews67-72.md) describe what has been tested.

[Desktop guide](docs/CSHARP_PREVIEW.md) · [Build and test](docs/CSHARP_PREVIEW.md#build-and-test) · [FFmpeg source and licensing](docs/FFMPEG.md) · [Preview history](docs/PREVIEW_HISTORY.md) · [Original PowerShell viewer](docs/POWERSHELL_VIEWER.md)
