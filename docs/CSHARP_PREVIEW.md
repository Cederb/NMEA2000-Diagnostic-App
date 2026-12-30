# NMEA 2000 Diagnostics 2.0.0-preview.72

The C# preview is a portable Windows x64 application. It runs offline and opens disconnected unless the operator has explicitly enabled automatic passive monitoring. The original viewer and its launcher remain available. No installer or PowerShell session is needed to run the self-contained preview.

Download the [standalone EXE or workshop ZIP](https://github.com/Cederb/NMEA2000-Diagnostic-App/releases/tag/v2.0.0-preview.72). The ZIP includes the same application, a [walkthrough](Preview72-Start.txt) and two simulated recordings. Extract the whole folder before opening `NMEA2000Diagnostics-2.0.0-preview.72-win-x64.exe`. To compile a local copy, follow the [build instructions](#build-and-test).

To add a webcam or microphone, see [recording and replay with synchronized media](MEDIA.md). The executable includes the [FFmpeg](https://ffmpeg.org/) 9.1 command-line helper under [LGPL 2.1 or later](https://spdx.org/licenses/LGPL-2.1-or-later.html). Select **Find devices** to use it offline. [Corresponding source and notices](../third_party/ffmpeg-9.1-lgpl-win-x64.zip) · [Rebuild and replacement guide](FFMPEG.md)

For a physical test on an isolated bench, use **Tools → Active output…**. [Check supported interfaces, output formats and limitations](ACTIVE_OUTPUT.md) before opening the target. Use **MCP session…** in the message review to [authorize a sequence of agent-driven exchanges](MCP_OUTPUT.md). The Preview 50 build remains available locally for monitoring without this output editor.

## Test and document equipment

Start with **Tools → Equipment tests… → Run simulation**. The engine preset takes the panel from idle through a ramp, warnings, lost updates and recovery. You can also try navigation and wind, power and tanks or a J1939 engine. A simulation checks the encoded messages and their decoding. Use separate observations to verify an instrument.

| What you need | Where to go |
| --- | --- |
| Monitor several passive receivers while the window is closed | [Unattended monitoring…](development/watch-window67.md) |
| Find a voltage drop across multiple recordings or segments | [Search recording history…](development/history68.md) |
| Trace equipment and address changes | [Vessel topology…](development/topology69.md) |
| Group repeated events or compare operating conditions | [Recurring faults & conditions…](development/operating70.md) |
| Check an instrument or alarm against a scheduled stimulus | [Workshop procedure…](development/procedures71.md) |
| Preserve an agent investigation across sessions | [Investigation log](development/investigation72.md) |
| Verify camera quality, microphone level and offsets | [Camera & microphone…](MEDIA.md) |
| Compare a response against a packet, chart or recording | [Timeline…](development/timeline56.md) |
| Configure steps, deadlines and expected measurements | [Equipment tests…](development/equipment57.md) |
| Ask an agent to check a response and record the result | [AI sharing… and the `validate_equipment` prompt](development/agent58.md) |
| Keep packets and optional media before and after a fault | [Incident monitor… and Review incidents…](FLIGHT_RECORDER.md) |
| Trace a disturbance or compare with a saved vessel baseline | [Investigate faults…](INVESTIGATIONS.md) |
| Read a calibrated gauge, numeric display or indicator and check alarm timing | [Inspect instrument panel…](development/panel65.md) |
| Ask an agent to correlate events and prepare a case | [AI sharing… and the `investigate_incident` prompt](development/agent66.md) |
| Export a redacted or private PDF or HTML file | [Service report…](development/report60.md) |

![Engine test with a ramp, warnings and a quiet interval](screenshots/preview57-equipment.png)

[Incident monitor](screenshots/preview59-monitor.png) · [Report preview](screenshots/preview60-report.png) · [Release checks and limits](development/previews55-60.md)

## Inspect or record one bus

Choose an adapter, channel and protocol. **Connect & monitor** opens the live readings. **Connect & record…** reserves a file before opening the input. **Connection settings…** lets you change defaults. [Single-bus guide](VESSEL_WORKSPACE.md#inspect-or-record-one-bus) · [Previews 43–50](development/preview50-results.md)

![Choose a bus to inspect or record](screenshots/preview50-start.png)

Use **Tools → AI sharing…** to set up an offline or operator-shared [MCP session](MCP.md). Preview 41 adds guided prompts, equipment lookup, packet evidence, gateway candidates and recording scans. [Review and verification](development/preview41-mcp-review.md)

Use **Tools → Examples → Serial workshop** for 16 simulated inputs. [Serial workshop and gateway setup](SERIAL_WORKSHOP.md) · [Previews 31–39 and test record](development/previews-31-39.md)

[Supported hardware](HARDWARE.md) · [CAN adapter setup](ADAPTERS.md) · [FYSETC UCAN setup](UCAN.md) · [Direct USB-RS485](USB_RS485.md) · [Waveshare and Ethernet setup](WAVESHARE.md) · [Preview 22 verification](development/preview22-results.md)

## Find a task

The [vessel workspace](VESSEL_WORKSPACE.md) is the default desktop. Use **Connections** to manage multiple inputs. **Tools → Protocol tools** inspects current evidence. Separate analyzers remain available with live inputs stopped. Use `--single-bus` to launch the independent NMEA 2000 window.

Choose **Tools → Test bench** to simulate marine instruments, define custom CAN fields or try a discovery exchange. [Try the bench workflow](TEST_BENCH.md), [run it over MCP](MCP.md#test-bench-tools) or inspect the [verification record](development/preview19-results.md). Simulation runs offline. You can separately review a trace for manual or MCP output.

Choose **Open recording…** to synchronize saved inputs. For examples, use **Tools → Examples → Gateway demo** or **Tools → Protocol tools → NMEA 2000 → Tools → NMEA 2000 demo**.

Press **Ctrl+K** to find tools, PGN definitions and evidence. Use **Ctrl+F** to filter a page and **Ctrl+E** to hide or restore the details. In the NMEA 2000 specialist window, **Find** searches tasks, protocols and PGNs.

![NMEA 2000 specialist analyzer](screenshots/preview42-analyzer.png)

**Tools → AI sharing…** gives you a copyable MCP configuration. The default opens an independent offline server. To let an agent follow your Marine session, explicitly start sharing in that window. See the [MCP operator guide](MCP.md), [workflow review](development/preview16-ui-review.md) and [verification record](development/preview19-results.md).

## Marine diagnostics

Choose **Tools → Examples → Gateway demo**. The J1939 engine reports 1,590 rpm at 17 seconds and its simulated NMEA 0183 gateway reports 1,390 rpm. Press **Play** to watch the difference clear. Use **Fault history**, **Energy flow**, **Switching** and **Commissioning** to review the same run. Open **Marine** from either the main or CAN workspace.

[Marine guide](MARINE_DIAGNOSTICS.md) · [Preview 10–15 plan](development/previews-10-15.md) · [Proprietary coverage](PROPRIETARY_MARINE.md) · [Validation results](development/preview19-results.md)

![Engine and gateway readings during a simulated error](screenshots/preview16-gateways.png)

## Vessel systems

In the NMEA 2000 analyzer, choose **Vessel → Vessel demo** while disconnected. Select **Propulsion** to compare the two engines, then select an oil pressure reading and choose **Inspect signal**. Open **Equipment** to see instrument identities, reported signals and maintenance notes. **Back to diagnostics** returns to the current session.

The [Vessel systems guide](VESSEL_SYSTEMS.md) covers the 12 systems, limits, sampled history, equipment storage and replay behavior. **Vessel** is also available in the battery and J1939 workspaces. Each dashboard follows its current session.

![Vessel overview with simulated marine systems](screenshots/preview9-vessel-overview.png)

## J1939 marine engines

While disconnected, choose **Tools → J1939 engines…**. Search the **Reference** tab for a controller family, NAME code, SPN or model-specific fault reference. **Examples → Engine demo** opens a [synthetic twin-engine recording](samples/j1939-engines.csv). Compare the two source addresses in **Faults**, then seek back to 23 seconds to see the port engine before the alarms. The [J1939 guide](J1939.md) explains the 28 makes, the distinction between an engine and a controller supplier, and the sources behind the decoder.

Choose **Database…** to add manufacturer definitions, a J1939 DBC or a local SAE Digital Annex worksheet. Use **Reference → ECU coverage** to compare signals from the selected engine with the controller guide. Follow the [import exercise](J1939_EXTENSIONS.md) for a synthetic recording and sample files.

## Battery / BMS and raw CAN

Choose **Battery / Raw CAN…** next to the adapter settings while disconnected. **Examples → Battery demo** opens a 30-second synthetic recording. Inspect the cells, seek to 14 seconds to see a temporary MOS fault, or choose **Raw CAN** to see frame IDs and matching profiles. Read the [CAN workspace guide](BATTERY_CAN.md) for all eleven battery profiles, capture settings and limitations. The [protocol roadmap](development/can-protocols.md) describes how ISO-TP and UDS fit the session model.

The remaining sections describe the NMEA 2000 workspace.

## Try a disappearing heading sensor

1. In the NMEA 2000 analyzer, choose **Tools → NMEA 2000 demo**. The app supplies synthetic USB packets to the same parser used for the Waveshare adapter. Four fictional devices announce themselves. No serial port is opened.
2. Open **Streams** and look for PGN 127250. Both sources 15 and 35 supply heading. After 14 seconds, source 15 stops sending heading and position. Source 35 continues.
3. In **Overview**, select **Heading overdue** to open the finding in Health. Inspect the last good heading, time since update and matching frames received from the other source. Choose **Frame**, **Value** or **Stream** (under **More** on smaller displays). Use **Back** or **Alt+Left** to return with your previous filters, sort, selection, frozen traffic, pin and Follow setting. A new session, clear or replay seek starts a fresh history. The stream can miss its 500 ms deadline well before the device passes the default 10-second inactivity threshold. The PGN as a whole continues to update.
4. Source 15 returns at 26 seconds. Look for the resolved warning after fresh data has arrived. The demonstration repeats every 30 seconds. Custom expected-stream settings can change alert timing.
5. For a replayable example, start **Record…**, let the demo run for at least 45 seconds, then **Stop recording**, **Stop demo** and **Open CSV**. The next 30-second cycle includes the identity and product announcements.

![Demo during the interrupted heading and position streams](screenshots/preview2-overview.png)

## Investigate a capture

**Ctrl+1** through **Ctrl+9** select the views in order. **Views** lists tabs that no longer fit. Open **More** on a page for its additional commands and **Details** for the selected row. On wide displays drag the divider to adjust the side inspector. **Settings → Monitoring** offers UTC (default) or local time. Use **Refresh** beside the port list before connecting. At narrow window widths look under **Tools** for **Clear capture**, **Report…** and **Settings…**. Right-click a column header or press **Shift+F10** in a grid to choose visible columns or **Reset widths and columns**.

| View | What to check |
| --- | --- |
| Overview | Frame rate, estimated load, active and seen sources, recent incidents and busiest senders |
| Health | State, evidence, possible cause and next check. A capture gap can leave equipment conclusions indeterminate |
| Devices | Address claims, NAME, address history, model and firmware when observed. An unannounced device can remain unidentified |
| Sources | Traffic by address, current activity and last traffic time |
| PGNs | Raw frame counts, complete message counts and senders |
| Streams | Cadence, intervals, jitter and estimated load by source, PGN, destination, instance and reference |
| Live data | Decoded values, validity, units, extrema, bit positions and source bytes |
| Raw traffic | Filter by PGN, source, destination, ID, type or byte pattern. Freeze, pin, copy or export the rows still in view |
| Graphs | Compare numeric traces, rates and availability. The graph samples display updates, so fast changes between updates can be absent |

The default raw history holds 500 frames. **Freeze** in Raw traffic leaves capture and recording running. **Clear** resets the analysis while the ordinary recording continues. Graphs retain up to 4,096 samples per trace for up to 128 traces. Use the original CSV for frame-level investigation. Timing uses host receipt times. Estimated load depends on received traffic and a bit-stuffing allowance. It cannot measure electrical bus health.

### Browse and extend the PGN catalog

Open **Tools → PGN catalog** to look up fields and **Tools → Protocol tools → NMEA 2000 → Tools → PGN catalog…** to manage custom definitions. The [offline catalog](../src/Catalog/README.md) includes all 654 entries from CANboat v10.1.0, 61 experimental variants, a Victron fast-packet layout and a reference for PGN 128793. The 717 entries cover 347 distinct PGNs, of which 37 have only raw layouts. Eight entries are range fallbacks. Search **130824** to see how three manufacturers use the same PGN, or **Peukert** to find the battery configuration field.

Filter by **Victron** to browse the separate index of 245 VE.Can register IDs. Search **EDDA** for the charger error code or **0381** for individual cell voltages. Open the [48-frame example](samples/victron-tour.csv) and follow the [Victron guide](VICTRON.md) to compare reports with observed requests and commands.

Filter by **Community** for the Garmin, Mercury, Fusion and Navico additions. Filter by **Reference** for the documented backlight controls. The app marks their wire positions unverified and keeps the original frames available in **Raw traffic**.

Select **Custom database…** in the catalog to open, edit and validate local definitions. Apply them between sessions. Follow the [custom database guide](CUSTOM_PGNS.md) to try the [example JSON](samples/custom-pgn-example.json) and [20-frame recording](samples/extension-tour.csv).

In **Tools → NMEA 2000 demo**, search Live data for **Roll**, **State of Charge**, **Actual Humidity** or **130316**. For a broader example, open the [synthetic decoder recording](samples/decoder-tour.csv) and go to the end. Search **TEST SHIP**, **Reverse**, **Galileo** or **Rudder Angle**. Select **Remaining capacity** and open **Recorded detail…** to see a break where a shorter DC message omitted the field. This recording uses a single fictional source for 15 PGNs.

CANboat field interpretation and alerts have only been exercised on simulated input and software-generated recordings. Unsupported data remain visible in raw traffic.

### Follow a signal

- Select a Live data row and choose **Pin**, then check **Watchlist**. Pin up to 24 signals. **Remove pin…** also lets you remove a signal while its source is absent. Pins for a confirmed NAME can follow address changes. Save the profile to keep them across launches. Pins without a NAME or with an identifier longer than 240 characters last until the analysis resets.
- The trend shows recent display samples. **Plot** opens Graphs, where compatible peers share the field, PGN, units, destination and reference. Sources and instances are identified in the selectors.
- In replay, **Recorded detail…** in Live data or Graphs reads the original log around the cursor, up to 15 seconds either side. The worker reconstructs earlier address claims and multi-frame traffic. Replay pauses in place. Select a point or row to inspect the raw field, validity and timestamp. The window shows up to 20,000 matching samples and reports any additional samples omitted. Large files can take time. **Esc** cancels the read.
- **Tools → Decoder coverage…** ranks traffic by PGN and source address. Clear **Only partial or undecoded PGNs** for the full list. **Limited** includes raw messages and partially interpreted messages. Choose **PGN catalog…** to look up the selected number. The current device name is a hint because addresses can change owners. Select a row to filter the retained frames.

## Connect and record

The [adapter manager](ADAPTERS.md) supports serial CAN, candleLight / gs_usb over WinUSB, PEAK PCAN-USB, Kvaser CANlib and [Waveshare USB and Ethernet adapters](WAVESHARE.md). Physical compatibility and actual mode on the connected firmware remain unverified. Only connect to equipment you are authorized to observe.

- Choose **Adapters…**. Select a channel. For serial devices, choose the installed firmware and check the baud rate. **Use adapter** returns to the workspace. Review **Silent** on local adapters. For Ethernet, confirm the bitrate and controller mode at the gateway. Select **Connect**. Hover over the connected status for driver details.
- NMEA 2000 uses 250 kbit/s. For local adapters the app starts with **Silent** selected. A successful configuration write only confirms the request. **Normal · ACK** may allow CAN acknowledgements and error signalling. The capture workspace sends no application PGNs.
- Automatic reconnect is off by default. **Tools → Reconnect verified serial adapter in Silent mode** requires an unambiguous USB identity. Only the Waveshare USB-CAN-A serial path uses that feature. Reconnect other drivers manually. Treat a reconnect as a new session. Check all recording and archive indicators again.
- **Record…** writes the ordinary 15-column CSV in arrival order, independent of filters. The header shows recording state and includes the count and duration when space permits. Hover over the session strip for full status and the footer for the destination while recording. Admission begins after file preparation succeeds. Cancelling a pending file open can leave an empty new file. Stop and wait for confirmation before removing storage. A queue or disk failure can leave a partial recording. Preserve that file and inspect the error.
- **Settings → Archive** controls a separate writer. Set rotation minutes for continuous segments or set a before/after interval to capture incident windows. Overlapping windows share frames. The pre-event buffer holds up to 120,000 frames. Choose **Tools → Start archive…** and a parent directory. **Mark an incident** adds a manual trigger. Each archive has a unique directory, CSV segments and an `index.jsonl` sequence and gap manifest. The archive stops at its size budget. It never removes previous logs. Ordinary recording has no automatic disk budget.

## Replay, export and privacy

Open a CSV after disconnecting. Playback starts at the first valid frame. Step advances one frame even with equal timestamps. Play supports 0.25× through 16×. Seeking rebuilds the recorded prefix on a worker and can take time on a long log. Use **Esc** to cancel. An independent index locates findings and gaps. Use the arrows around **Findings** and **Gaps** to visit them. The index keeps the first 16,384 markers. **Health → Jump to time** uses the indexed row position when available so equal timestamps can be distinguished. If the original frame has rolled out of Raw traffic, choose **Find in CSV…** to inspect nearby recorded frames without moving the cursor. Display freezing and pausing replay are independent.

Raw ID, flags and bytes are authoritative. Bad rows and clock regressions produce warnings. Ambiguous quoting stops import at the last trustworthy row. Enable **Tools → Reject CSV files with warnings** before opening for strict import. A legacy log cannot reconstruct earlier claims, clear actions, host errors or data omitted before recording started. Results also depend on the selected profile.

**Health → Save traffic…** offers an adjustable interval around the selected finding with 15 seconds on each side by default. Review the available coverage and boundaries before saving. An archive with an unlocated gap or unverified manifest can block interval export. In a live session this action shows recording and archive status. Open the saved file for interval export. Starting an archive now cannot recover earlier traffic.

**Tools → Use this CSV as vessel baseline…** stores a path in the current local profile after confirmation. Open another recording and choose **Compare with saved baseline…**, or use **Compare with another CSV…**. The reference is A and the open trip is B. Comparison uses the common elapsed interval. A segment starting after the other file ends has no comparable interval. Confirmed NAMEs help distinguish address changes from devices seen in only one log. The time-range export preserves original elapsed time and rejects damaged intervals. **Export visible CSV** rebases elapsed time to the first selected frame. This subset can omit intervening packets. Boundaries may cut a multi-frame message. PGN descriptions are regenerated and formula-like text fields are escaped on export.

**Report…** creates a printable offline HTML snapshot. Keep **Redacted report** selected to omit identifiers, sensor values and free text. Choose **Private report** only for a trusted recipient. Inspect the preview before saving. Private reports can include device identity, serial, profile and comparison details. Even redacted reports include timing and traffic patterns. CSVs, profiles, crash logs and archives may contain sensitive information, including location. Review them before sharing.

**Settings → Alerts** sets the high-load threshold, heading tolerance and recovery interval. **Expected streams** assigns a timeout in milliseconds to a PGN. Check **Streams** for the source of each timeout and the number of intervals observed. The first 100 ms of a capture report zero rates while the measurement window fills.

**Settings → Apply** changes the current app preferences. Timing, history and analysis changes take effect on the next session. **Save locally** stores the selected port, preferences, thresholds, column visibility and widths, identity labels, the watchlist, the selected clock and any chosen baseline path in `%LOCALAPPDATA%\NmeaDiagnostics\profile.json`. Import and export use separate versioned JSON files. No profile automatically opens a port or arms a transmitter.

## Build and test

Open `Nmea.Diagnostics.slnx` to work on the WinForms project, core library and standalone test runner together. Set `Nmea.Diagnostics` as the startup project to run the app. Launching the Runner project with no arguments runs the quick suites. The tests use no external test framework.

Run from the inner repository in PowerShell with a stable .NET 11 SDK and Windows desktop packs. On a fresh machine, add `-Online` to the first self-contained build to cache Microsoft's runtime packages. Subsequent builds use the offline cache.

```powershell
.\build\Build-Candidate.ps1 -Mode SelfContained -OutputPath .\dist\NMEA2000Diagnostics-2.0.0-preview.72-win-x64.exe
.\build\Test-Candidate.ps1 -Task All
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -IncludeLoad -Legacy
```

The build verifies the pinned ZIP and embeds it as a resource. No separate FFmpeg installation or toolchain is needed to build the app. **Tools → FFmpeg license & source…** exports the package, including source, from an offline computer.

The gate builds and smoke-tests a separate one-file copy under `.build\All\`. For a paced 30-minute mixed trace, add `-PacedSoak`. [Interface verification](development/preview50-results.md) and [active output checks](ACTIVE_OUTPUT.md#verification) describe what has run on this machine.

To roll back, stop recording, close the preview and run `dist\NMEA2000Diagnostics.exe` or the existing PowerShell launcher. Keep original recordings and profiles. No application folder, driver or registry changes are needed for rollback.
