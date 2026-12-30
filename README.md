# NMEA2000 Diagnostics

**Monitor, record and troubleshoot marine electronics from a Windows laptop.** View NMEA 2000, J1939, battery CAN, NMEA 0183 and Modbus traffic together across **up to 16 inputs**. Compare what an engine controller sends with what reaches the helm, capture an intermittent fault or test a gauge without running the engine.

**[Download the Windows x64 app](https://github.com/Cederb/NMEA2000-Diagnostic-App/releases/download/v2.0.0-preview.72/NMEA2000Diagnostics-2.0.0-preview.72-win-x64.exe)** · [Supported hardware](docs/HARDWARE.md) · [Preview 72 release notes and checksums](https://github.com/Cederb/NMEA2000-Diagnostic-App/releases/tag/v2.0.0-preview.72)

The portable EXE runs offline without an installer or a separate .NET runtime. To [inspect one bus](docs/VESSEL_WORKSPACE.md#inspect-or-record-one-bus), select the interface, channel and protocol, then choose **Connect & monitor** or **Connect & record…**.

[Live diagnostics](#live-diagnostics) · [Protocols](#protocols-and-decoders) · [Recording and replay](#recording-and-replay) · [Bench testing](#bench-testing-and-active-output) · [AI integration](#ai-integration-with-mcp)

![Vessel overview with propulsion, transmission, electrical, batteries, tanks, navigation, weather, depth, steering, AIS, digital switching and generator readings](docs/screenshots/preview72-vessel-overview.png)

*The [vessel dashboard](docs/VESSEL_SYSTEMS.md) groups readings by system. Select a system to compare instruments, inspect a signal or find its source. Screenshots use simulated traffic.*

## Live diagnostics

- **Identify devices** from address claims, model, serial number and firmware when reported. The [vessel topology view](docs/development/topology69.md) shows address changes and the packets behind each proposed gateway link.
- **Monitor network health** with frame rates, estimated bus load, update intervals, jitter and the age of each reading. Distinguish an equipment alarm from a missing update or a gap in capture.
- **Compare instruments** by charting port and starboard engine readings or pairing the same signal across two networks. Check values, timing and source packets on both sides of a gateway.
- **Trace a reading to its source bytes** and bit positions. Filter CAN frames by PGN, source, destination, identifier or byte pattern. Freeze the view while recording continues.

| Gateway comparison | Packet inspection |
| --- | --- |
| [![Engine speed on J1939 and at the bridge diverges by 200 rpm](docs/screenshots/preview72-marine-gateways.png)](docs/screenshots/preview72-marine-gateways.png) | [![Timestamped CAN traffic with the packet behind an engine warning selected](docs/screenshots/preview72-workspace-onset.png)](docs/screenshots/preview72-workspace-onset.png) |

## Protocols and decoders

| Network or equipment | What you can inspect |
| --- | --- |
| [NMEA 2000](src/Catalog/README.md) | Navigation, GNSS, wind, depth, steering, propulsion, tanks, digital switching and electrical systems. Search the offline PGN catalog by number, field or manufacturer. |
| [SAE J1939 engines](docs/J1939.md) | Compare speed, load, coolant temperature, oil pressure and fuel rate by controller. Read active and previous faults (DM1/DM2), lamp states, SPN, FMI and occurrence counts. |
| [Battery CAN and BMS](docs/BATTERY_CAN.md) | Inspect pack voltage, current, state of charge, cell imbalance, temperatures, limits and alarms where reported. Profiles include JK, Daly, JBD, Pylontech and BYD. |
| [Victron VE.Can](docs/VICTRON.md) and [VE.Direct](docs/SERIAL_POWER.md) | Look up Victron register IDs, inspect charger and battery values and [track power and energy](docs/MARINE_DIAGNOSTICS.md#energy-and-switching) by meter. |
| [NMEA 0183 and AIS](docs/MARINE_DIAGNOSTICS.md#legacy-instruments-and-ais) | Decode serial, TCP and UDP traffic. Compare instrument readings with CAN sources and inspect the original sentences. |
| [Modbus RTU and TCP](docs/MODBUS.md) | Observe existing RTU exchanges, define register maps with units and scaling, or explicitly start read-only polling. |
| [Other serial instruments](docs/SERIAL_INSTRUMENTS.md) and raw traffic | Inspect Gill wind, B&G Fastnet, J1587 and other supported formats. Keep unknown data for byte-level analysis with raw serial, CAN or CAN FD. |

The NMEA 2000 catalog covers **347 distinct PGNs**. Of these, 310 have at least one interpretable layout and 37 are raw-only. Add [custom PGN definitions](docs/CUSTOM_PGNS.md) or import [J1939 DBC, Digital Annex and JSON data](docs/J1939_EXTENSIONS.md) for manufacturer-specific equipment.

| Engine faults and source frames | Individual cell voltages and pack health |
| --- | --- |
| [![J1939 active coolant and oil pressure faults beside the controller readings and original frame numbers](docs/screenshots/preview72-engine-faults.png)](docs/screenshots/preview72-engine-faults.png) | [![JK battery cell voltages, deviation from the lowest cell and CAN payloads](docs/screenshots/preview72-cells.png)](docs/screenshots/preview72-cells.png) |

## Recording and replay

Record all connected inputs to a timestamped `.marine` session. Display filters leave the recording intact. [Replay and bookmark](docs/VESSEL_WORKSPACE.md#review-a-recording) events, compare sessions or recover a copy of an interrupted recording.

- **Capture intermittent faults** with the [incident monitor](docs/FLIGHT_RECORDER.md). Keep the seconds before and after a threshold crossing, a missing message or a sequence of events.
- **Record unattended** with [background monitoring](docs/development/watch-window67.md), automatic file rotation, disk limits and optional reconnects.
- **Search [indexed recording history](docs/development/history68.md)** for voltage drops or pauses in a heading stream. Group [recurring faults](docs/development/operating70.md) and jump to the original packets.
- **Compare with a [healthy vessel baseline](docs/INVESTIGATIONS.md)** to spot changes in devices, firmware, update rates and readings.

### Synchronized video and audio

Record a [webcam or microphone](docs/MEDIA.md) alongside bus traffic. Review packets, charts, video and sound on one timeline. [Measure response times](docs/development/panel65.md) by tracking a dial, reading a numeric display or detecting a warning lamp or alarm tone.

![Synchronized timeline with battery voltage, packet activity, panel video, an audio waveform and two timing cursors](docs/screenshots/preview72-timeline.png)

## Bench testing and active output

Build [repeatable tests](docs/TEST_BENCH.md) for engine gauges, navigation displays, wind instruments, tanks and power systems. Combine ramps, warnings, missing updates and recovery. Define custom fields in standard or extended CAN frames.

- **Rehearse virtually** to check how the app encodes and decodes each step without transmitting.
- **Drive an isolated bench** with [reviewed messages, simulated traffic or a filtered recording](docs/ACTIVE_OUTPUT.md). Adjust replay speed, select PGNs or sources, and edit selected CAN payload bytes before transmission.
- **Verify the response** with [timed checks](docs/development/procedures71.md) against independent bus readings, camera images or sounds. Record passes, failures and inconclusive results.

| Navigation and wind signal editor | Timed equipment checks |
| --- | --- |
| [![Test bench editor for heading, position, course, speed and wind](docs/screenshots/preview72-bench-signals.png)](docs/screenshots/preview72-bench-signals.png) | [![Workshop procedure showing expected readings, measured values and response delays](docs/screenshots/preview71-procedure.png)](docs/screenshots/preview71-procedure.png) |

Physical output requires local approval. Keep the bench isolated from operational equipment. Check [transmission support](docs/ACTIVE_OUTPUT.md#compatibility) for your protocol, adapter and firmware.

## AI integration with MCP

The built-in [Model Context Protocol server](docs/MCP.md) lets an agent analyze saved recordings or follow a shared desktop session. It can trace a finding to individual packets, compare runs, inspect authorized live or recorded media, run virtual tests and [resume a saved investigation](docs/development/investigation72.md).

Sharing starts with read access. Camera and microphone permissions are separate. For a bench test, [one local approval](docs/MCP_OUTPUT.md) can let an agent transmit, read replies and adjust the next message within the message, rate and time limits you set.

## Commissioning and service reports

Save [vessel connection profiles](docs/VESSEL_WORKSPACE.md#save-a-boat-or-a-workshop-bench) for repeat visits. Keep a [commissioning checklist](docs/COMMISSIONING.md) with inspection methods, results and follow-up work. Export a [PDF or HTML service report](docs/development/report60.md) with a redacted summary or a private copy containing observations, signal charts and an optional camera still.

## Supported hardware

**[Find your adapter in the hardware guide](docs/HARDWARE.md)** to check the model, Windows driver, firmware, CAN FD support and available output modes.

- [USB CAN adapters](docs/HARDWARE.md#usb-can-adapters) include FYSETC UCAN, CANable, SLCAN, PEAK PCAN, Kvaser, Seeed and Waveshare.
- [Yacht Devices](docs/HARDWARE.md#yacht-devices-gateways) and [Waveshare gateways](docs/HARDWARE.md#waveshare-can-gateways) carry traffic over Wi-Fi or Ethernet.
- [Serial and network instruments](docs/HARDWARE.md#serial-and-network-instruments) connect through COM ports, USB-RS485, USB-RS422, TCP or UDP.

Preview 72 is a Windows x64 prerelease. Check your driver, board firmware and actual listen-only mode. [Verification used simulation and loopback](docs/development/previews67-72.md). Physical adapter and onboard validation remain pending.

## Documentation and downloads

[Desktop guide](docs/CSHARP_PREVIEW.md) · [Build and test](docs/CSHARP_PREVIEW.md#build-and-test) · [FFmpeg source and licensing](docs/FFMPEG.md) · [Preview history](docs/PREVIEW_HISTORY.md) · [Original PowerShell viewer](docs/POWERSHELL_VIEWER.md)

To explore the app without hardware, [download the workshop ZIP](https://github.com/Cederb/NMEA2000-Diagnostic-App/releases/download/v2.0.0-preview.72/Marine-Diagnostics-Preview-72-win-x64.zip) and follow the [guided examples](docs/WORKSHOP_EXAMPLES.md).
