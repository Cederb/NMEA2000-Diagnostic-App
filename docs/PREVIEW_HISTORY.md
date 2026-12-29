# Desktop preview history

[Current downloads and examples](../README.md) · [Desktop guide](CSHARP_PREVIEW.md) · [Original PowerShell viewer](POWERSHELL_VIEWER.md)

These notes describe the controls and sample files available when each preview shipped. Follow the desktop guide for current menu names.

**[Preview 72 · From overnight monitoring to repair verification](development/previews67-72.md)** · Set up a [passive background watch](development/watch-window67.md), [search long recordings](development/history68.md), trace [equipment relationships](development/topology69.md) and review [recurring faults](development/operating70.md). [Workshop procedures](development/procedures71.md) check bus, instrument and alarm responses. Agents can [save an investigation](development/investigation72.md) across recordings.

**[Previews 65–66 · Inspect instruments and investigate with an agent](development/agent66.md)** · Calibrate a dial, numeric display or lamp, compare it with a bus signal and analyze alarm pulses. Agents can review incidents, compare a baseline and assemble packet and media references in one case. [Instrument guide](development/panel65.md) · [Windows build](CSHARP_PREVIEW.md) · [Release checks](development/previews61-66.md)

**[Previews 63–64 · Investigate faults and compare a healthy vessel](INVESTIGATIONS.md)** · Trace possible causes to packets, compare signal behavior and equipment versions, then inspect synchronized footage. [Try the generated boat example](development/example63.md)

**[Previews 61–62 · Marine flight recorder](FLIGHT_RECORDER.md)** · Select live inputs in **Tools → Incident monitor…**. Trigger synchronized packet and optional media capture on changes, missing messages or a sequence of conditions. **Review incidents…** opens saved events at their trigger times and can recover interrupted recordings.

**[Preview 60 · Test equipment and document the results](CSHARP_PREVIEW.md#test-and-document-equipment)** · Run a timed [equipment test](development/equipment57.md), ask an [MCP agent to measure a response](development/agent58.md), capture intermittent faults with the [incident monitor](development/monitor59.md) and prepare a [PDF or HTML service report](development/report60.md). [Previews 55–60 and verification](development/previews55-60.md)

**[Previews 55–56 · Capture quality and diagnostic timeline](MEDIA.md)** · Set camera resolution, frame rate and microphone gain, check timing and spectrum, measure device delays, then use **Timeline…** to compare signals, faults and media. [Match a packet to an observation with MCP](MCP.md#match-a-packet-to-a-camera-frame-or-sound)

**[Preview 54.1 · Offline camera and microphone capture](MEDIA.md)** · Select **Tools → Camera & microphone… → Find devices**. The single Windows executable includes a static [FFmpeg](https://ffmpeg.org/) 9.1 CLI under [LGPL 2.1 or later](https://spdx.org/licenses/LGPL-2.1-or-later.html). [Corresponding source, licenses and rebuild instructions](../third_party/ffmpeg-9.1-lgpl-win-x64.zip) · [Distribution notes](FFMPEG.md) · [Windows x64 build](CSHARP_PREVIEW.md)

**[Preview 53 · Camera and microphone troubleshooting](MEDIA.md)** · Use **Tools → Camera & microphone…** to record either track or both alongside a bus capture. Review images and audio at the replay cursor, or explicitly share selected live or recorded tracks with an agent. [Windows x64 build](CSHARP_PREVIEW.md) · [MCP guide](MCP.md) · [Implementation plan and reviews](development/preview53-media.md)

**[Preview 52 · Interactive MCP output](MCP_OUTPUT.md)** · Approve one attached desktop client for a bounded bench session. The agent can send, decode replies and choose follow-up messages within your limits. Use **Tools → Active output… → Review output → MCP session…**. [Windows x64 build](CSHARP_PREVIEW.md) · [MCP guide](MCP.md)

**[Preview 51 · Active output on an isolated bench](ACTIVE_OUTPUT.md)** · Use **Tools → Active output…** to prepare a timed sequence from a recording, manual messages or a simulated instrument. Review the target and messages locally before each run. Monitoring and virtual simulation work independently. [Windows x64 build](CSHARP_PREVIEW.md) · [Hardware limits and verification](ACTIVE_OUTPUT.md#verification)

**[Preview 50 · Monitor, record and investigate marine networks](VESSEL_WORKSPACE.md)** · Choose **Connect & monitor** or **Connect & record…**. Inspect file progress and active requests independently, compare signals, replay multi-part recordings and use protocol tools during a live session. [Windows x64 build](CSHARP_PREVIEW.md) · [Changes and verification](development/preview50-results.md)

**[Preview 41 · Investigate with an AI agent](MCP.md)** · Open **Tools → AI sharing…** to copy a configuration and starter prompt. Trace a finding to packets, compare both sides of a gateway or scan a recording without moving playback. [Windows x64 build](CSHARP_PREVIEW.md) · [MCP review and verification](development/preview41-mcp-review.md)

**[Preview 40 · Find equipment and trace faults](VESSEL_WORKSPACE.md)** · Search for your device with **Ctrl+K**, review the setup before starting, then open a finding and jump to its first observation. Both offline examples are under **Tools → Examples**. [Windows x64 build](CSHARP_PREVIEW.md) · [Interface review and verification](development/preview40-ui-review.md)

**[Preview 39 · Marine gateways and serial workshop](SERIAL_WORKSHOP.md)** · Choose **Tools → Examples → Serial workshop** to compare 16 simulated inputs. Connect Yacht Devices gateways, identify unknown serial traffic and inspect batteries, wind instruments, engines and auxiliaries. [Modbus maps](MODBUS.md) · [Windows x64 build](CSHARP_PREVIEW.md) · [Previews 31–39 and verification](development/previews-31-39.md)

**[Preview 30 · USB-RS485](USB_RS485.md)** · Connect an instrument through a Windows COM port. Listen to existing Modbus RTU reads or explicitly start polling one holding register. [Windows x64 build](CSHARP_PREVIEW.md)

**[Preview 29 · Find tools and trace faults](VESSEL_WORKSPACE.md)** · Search for a tool or PGN before connecting. Follow a selected network to its findings, readings, equipment and raw traffic. Hold a packet list while recording continues. [Windows x64 build](CSHARP_PREVIEW.md) · [UI review and verification](development/preview29-ui-review.md)

**[Preview 28 · Vessel workspace](VESSEL_WORKSPACE.md)** · Choose **Manage inputs** or **Open recordings** on Start. Manage USB, Ethernet and RS485 sources independently, save a stopped vessel setup, trace sources in **Topology** and pin instruments to **Dashboard**. **Single bus** opens the specialist analyzers. [Windows x64 build](CSHARP_PREVIEW.md) · [Previews 23–28 and verification](development/previews-23-28.md)

**[Preview 22 · Waveshare USB and Ethernet](WAVESHARE.md)** · Choose **Adapters…** for dual-channel USB-CAN-B, USB-CAN-FD / FD-B, 2-CH-CAN-TO-ETH and both CAN FD Ethernet converters. Add 2-, 4- or 8-channel RS485 servers in **Marine** for serial streams, Modbus TCP or RTU over TCP. [Verification and pending hardware checks](development/preview22-results.md)

**[Preview 21 · CAN adapter manager](ADAPTERS.md)** · Select **Adapters…** to choose CANable serial firmware, LAWICEL-style SLCAN, Seeed Studio, Waveshare, candleLight / gs_usb, PEAK PCAN-USB or Kvaser CANlib. Raw CAN supports CANable 2.0 FD capture and replay. [Verification and hardware checks](development/preview21-results.md)

**[Preview 20 · FYSETC UCAN and candleLight](UCAN.md)** · In the current C# desktop app, click **Adapters…**, select **UCAN** and check **Silent** before connecting. Capture NMEA 2000, J1939, battery or raw CAN using WinUSB. [Simulation results and pending hardware checks](development/preview20-results.md)

**[Preview 19 · CAN test bench](TEST_BENCH.md)** · Choose **Test bench** from Home. Combine simulated instruments, navigation and wind, replay selected reports or define custom NMEA 2000, J1939 and raw CAN signals. [Seven bench tools](MCP.md#test-bench-tools) support agent-driven scenarios. Preview 19 supported virtual operation only. [Verification](development/preview19-results.md)

**[Try the C# desktop preview](CSHARP_PREVIEW.md)** · Windows x64 · Run Demo without an adapter, open a v1.1 recording, inspect devices and live values, investigate missing streams or export a redacted report. The preview is built locally. The download below still supplies the PowerShell release.

**[Preview 16 · Desktop workflows and AI access](CSHARP_PREVIEW.md)** · Press **Ctrl+K** to find a task or PGN. Choose **Vessel setup → Gateway demo** to trace a translation error. [AI sharing](MCP.md) provides a local MCP server for recordings and an optional connection to a shared Marine window.

[UI review](development/preview16-ui-review.md) · [MCP design and review](development/mcp-plan.md) · [Preview 16 verification](development/preview16-results.md)

**[Preview 15 · Marine diagnostics](MARINE_DIAGNOSTICS.md)** · Open **Vessel setup → Gateway demo** to compare a J1939 engine with its NMEA 0183 translation. Explore six synchronized inputs, fault history, power and switch changes. Prepare a service report from **Commissioning**.

[Previews 10–15 plan](development/previews-10-15.md) · [Verification and pending hardware checks](development/preview15-results.md) · [Proprietary marine coverage](PROPRIETARY_MARINE.md)

**[Preview 9 · Vessel systems](VESSEL_SYSTEMS.md)** · Choose **Vessel → Vessel demo** to explore 11 simulated devices, compare port and starboard engines, trace readings to CAN frames and build an equipment register. Try the [30-second demo recording](samples/vessel-demo.csv).

**[J1939 marine engines](J1939.md)** · Explore two simulated engines, inspect active and previous faults, search the 28-make guide or open the [twin-engine recording](samples/j1939-engines.csv).

**[J1939 manufacturer extensions and database imports](J1939_EXTENSIONS.md)** · 327 built-in field definitions, local DBC and Digital Annex imports, and a [25-frame import exercise](samples/engine-import-test.csv).

**[Battery / Raw CAN](BATTERY_CAN.md)** · 11 battery profiles, passive capture, matching IDs and a [mixed-width JK recording](samples/jk-v21.csv). See the [multi-protocol architecture and UDS roadmap](development/can-protocols.md).

[PGN catalog](../src/Catalog/README.md) · [Victron VE.Can registers](VICTRON.md) · [Custom databases](CUSTOM_PGNS.md) · [Example recording](samples/extension-tour.csv) · [Preview 9 verification](development/preview9-results.md) · [Development plan](DEVELOPMENT_PLAN.md) · [UI review and roadmap](UI_REFINEMENT_PLAN.md)
