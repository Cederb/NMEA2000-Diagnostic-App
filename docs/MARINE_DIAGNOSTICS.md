# Marine diagnostics · Preview 54

[Capture a camera or microphone and review them at the bus cursor](MEDIA.md) · [Share approved tracks with an agent](MCP.md)

[Quick start and build](CSHARP_PREVIEW.md) · [Development plan](development/previews-10-15.md) · [Test record](development/preview16-results.md) · [Commissioning worksheet](COMMISSIONING.md) · [Vendor and switching coverage](PROPRIETARY_MARINE.md)

[Find an input, review network totals and replay a finding](VESSEL_WORKSPACE.md) · [Interface review](development/preview40-ui-review.md)

[Marine diagnostics](VESSEL_WORKSPACE.md) opens at launch. Use [Single bus on Start](VESSEL_WORKSPACE.md#inspect-or-record-one-bus) to inspect or record one input. Choose **Tools → Protocol tools** for NMEA 2000, J1939 or battery and raw CAN inspection. For an isolated equipment test, use the separate [Active output](ACTIVE_OUTPUT.md) workflow. Opening **Marine** within a specialist analyzer starts a separate workspace following **Current session**.

Use **Ctrl+K** to search tools and evidence. **Ctrl+E** toggles details. **Hold view** in Traffic keeps the packet list still while capture continues. In Marine, press **Ctrl+F** to filter a page. **Esc** clears a filter. **Back** or **Alt+Left** returns to the previous selection. **AI sharing…** lets a local MCP client inspect this run with optional controls. See [AI access and privacy](MCP.md).

## Try a gateway failure without connecting anything

1. Choose **Tools → Examples → Gateway demo** to open the comparison directly. The simulation pauses at 17 seconds. **Overview** shows the NMEA 2000 backbone, J1939 engines, NMEA 0183 bridge, VE.Direct house and solar monitors, and switch panel.
2. Select **Gateways**. The port engine reports **1,590 rpm**. Its translated reading is **1,390 rpm**. The solid line follows the original and the dashed line follows the bridge. The 200 rpm discrepancy exceeds the example's 50 rpm tolerance.
3. Choose **Faults**. Select a finding for its evidence, confidence and suggested check. Choose **Show packet** to inspect the supporting traffic. On a gateway incident, **View pair** opens the linked comparison. Choose **Original packet** and **Translated packet** to check either side, using **Back** to return. In **Signals**, search for `engine.rpm` to find all five sources.
4. Choose **Play**. The deliberate translation error runs from second 12 through second 20. When the reports agree again the pair returns to **Matched**. Filter the history for `Gateway` to see recovery. **Rewind** or the slider rebuilds history up to the selected time.
5. On **Energy flow**, select the house monitor. The current changes direction at second 8. Compare its positive and negative Wh with the separate solar meter. In **Switching → Transitions**, look for changes on the simulated panel. All ten **Commissioning** checks start pending.

![Simulated difference between the engine and the bridge](screenshots/preview16-gateways.png)

The demo uses the [vessel](samples/vessel-demo.csv) and [engine](samples/j1939-engines.csv) recordings plus four generated feeds. No hardware or network connection is required. Use **Open recording…** with the [six-input recording](samples/six-input-simulation.marine) to try the recording format separately. Only **Gateway demo** preselects the comparison. When opening independent files, choose your own endpoints.

## Choose a source

**Current session** follows the parent session while the Marine window is open. It uses the parent snapshot and retained evidence. Earlier activity outside that snapshot cannot be reconstructed. For full history use **Open recording…**. Opening files or adding the first live input starts a separate analysis. A parent capture can continue in the background. Stop it in its own workspace before reusing its interface.

Use [Connections → Add input](VESSEL_WORKSPACE.md#connections) to stage up to 16 inputs or **Tools → Add input…** on the Connections toolbar to start a channel directly. Opening a saved vessel setup leaves all inputs stopped. Use **Stop input** to drain one receiver and **Stop all** to close the group and finish recording. **Vessel setup → New capture** clears evidence while retaining the settings.

| Selection | Transport and interpretation |
| --- | --- |
| NMEA 2000 / VE.Can | Choose a [supported CAN interface](ADAPTERS.md), 29-bit, 250 kbit/s. The app asks local adapters for Silent mode. [Ethernet gateways](WAVESHARE.md) control their own CAN mode. That request does not verify the adapter's electrical behavior. |
| J1939, battery profiles or Raw CAN | Choose a distinct [adapter or channel](ADAPTERS.md) per bus. Raw CAN offers FD for CANable 2.0 serial firmware and Waveshare FD interfaces. Choose the [engine](J1939.md) or [battery](BATTERY_CAN.md) profile, frame width and bitrate for that bus. Raw CAN preserves frames without assuming a PGN layout. |
| NMEA 0183 and AIS | Serial, TCP client or UDP listener. Use the instrument's baud rate. Send one checksummed sentence per line. TCP can split lines across reads. Each UDP datagram must end on a sentence boundary. |
| [Yacht Devices RAW](SERIAL_WORKSHOP.md#yacht-devices-over-wi-fi-or-ethernet) | Serial, TCP client or UDP listener. Accepts receive records such as `17:33:21.141 R 09F80115 A0 7D E6 18 C0 05 FB D5`. Select PC receipt UTC or use gateway intervals with PC arrival evidence. Transmit echoes are rejected. |
| Victron VE.Direct TEXT | Serial or a transparent TCP/UDP bridge. Preserve the CR/LF boundaries, tabs and binary checksum byte. Each datagram must contain whole blocks. See the [VE.Direct protocol](https://www.victronenergy.com/upload/documents/VE.Direct-Protocol-3.34.pdf). |
| [USB-RS485](USB_RS485.md) and USB-RS422 | Match the physical interface, baud and serial format. See [batteries and Victron](SERIAL_POWER.md), [instruments and engines](SERIAL_INSTRUMENTS.md) and [raw serial](SERIAL_WORKSHOP.md#identify-an-unknown-stream). |
| [Modbus RTU and TCP](MODBUS.md) | Observe existing RTU read exchanges on USB-RS485 or transparent TCP. Explicit polling supports FC01–04 on both and on Modbus TCP. Configure up to 64 fields, including multiple units and typed values. Check the installed firmware's register map before use. |

For a [Waveshare RS485 server](WAVESHARE.md#rs485-over-ethernet), choose the instrument protocol, interface model and channel IP. Use the channel's remote port for TCP. Match the Modbus framing to transparent RTU or gateway conversion. Transparent serial UDP preserves line and block fragments across datagrams. The dedicated Waveshare UDP inputs take the gateway's source IP and a local port.

For generic UDP choose a **local** IP address and port. The listener accepts the first sender and ignores other endpoints. TCP connects to the specified remote host. Use a trusted network. The application does not send CAN commands or control equipment. CAN configuration requests go to the adapter itself. Use **Interface → UCAN** for candleLight or **CANable** for stock serial firmware. Choose **PCAN** or **Kvaser** for vendor channels. Opening the native adapter list rescans it.

![Six simulated inputs at 17 seconds](screenshots/preview15-networks.png)

### Legacy instruments and AIS

The [sentence decoder](../src/Protocol/SentenceDecoder.cs) handles selected fields in RMC, GGA, GLL, ZDA, HDT, HDM, HDG, DPT, DBT, VTG, VHW, MWV, MTW, RSA, RPM and Garmin PGRME. It distinguishes heading references and retains talker identity. Unsupported valid sentences stay visible as raw traffic. Missing or incorrect checksums are rejected. See the [GPSD sentence reference](https://gpsd.gitlab.io/gpsd/NMEA.html).

AIS VDM and VDO support includes MMSI, selected position and motion fields in types 1, 2, 3, 18 and 19 and names in 5, 19 and 24 part A. A recognized MMSI alone does not imply full decoding of the message. Fragment assembly checks the network, channel, sequence and order, and expires after five seconds. See the [AIS message guide](https://gpsd.gitlab.io/gpsd/AIVDM.html). This application is for diagnostics. It provides no collision avoidance or navigation guidance.

## Record and replay

- Use **Start recording…** after adding live inputs. Choose a new `.marine` file. **Stop recording** closes it while reception continues. The file contains one JSON packet per line, including network, protocol, sequence, UTC, payload, CAN or meter metadata and any recorded loss notices. It is private. Raw payloads can contain vessel identity, positions, equipment details and other sensitive information.
- Recording includes all live inputs, independently of display filters. Each part rotates before 500,000 records or 255 MiB would be exceeded. Preserve the file, its index and numbered parts. [Recording integrity and recovery](development/preview43-recording.md)
- **Open recording…** accepts `.marine`, app CSV and NMEA 0183 line files (`.nmea`, `.txt` and `.log`). Legacy inputs are limited to 256 MiB per file and 500,000 total packets. Indexed sets support larger recordings. CSV and text inputs use the file stem as the network name. Names within `.marine` are retained. The same address or packet number on a second network remains distinct.
- Choose **No** at the alignment prompt to preserve recorded UTC. Use **Yes** to shift the start of each file to the earliest start while retaining the intervals inside that file. Plain text receives an estimated cadence of 100 ms per nonempty line from the Unix epoch. Align it when comparing against dated files. Neither synthetic timing nor aligned starts can establish gateway latency.
- **Traffic** shows up to 4,096 recent packets. **Rejected only** isolates parser failures and loss notices. **Show packet** uses the network and message number. Use replay to return to older packets. The separate original NMEA 2000 workspace retains its CSV search, archive and high-rate capture functions.

## Diagnose and compare

**Rules…** adjusts heading, coolant, depth, tank step, position, cell spread, age and optional bank voltage thresholds for this window. Leave voltage limits empty when one band cannot describe every bank. Rewind to evaluate an earlier interval with changed rules. Device reports, local limits, inferred differences and missing observations have distinct evidence. An unexpected difference can be caused by reference frames, offsets, engine loads or timing. Inspect both sources before drawing a conclusion.

**Faults** combines network findings with sampled incidents. Active incidents show their first time and elapsed duration. **Recovered** needs evidence that the condition cleared. **Interrupted** marks a break in the evidence. A blank list cannot establish hardware health. History retains up to 2,048 open and 2,048 closed marine incidents. Fast events between samples can be missed.

![Device alarms, overdue measurements and gateway findings](screenshots/preview16-faults.png)

Select a numeric reading in **Signals** to see a chart of recent samples when the window has room. Choose **Open chart…** to enlarge the snapshot and point at a sample for its value. The diagnostic engine retains up to 240 samples each for up to 1,024 valid numeric traces. Stale or unverified inputs do not supply comparison samples. Historical engine fault counts and AIS identity fields can show their age without raising a periodic update warning.

![A signal, its recent values and source frames](screenshots/preview15-signals.png)

Use **Signals → Compare…** or **Gateways → Pair signals…**. Match the same instrument, metric, reference and units. Set a tolerance in the displayed unit and an acceptable capture offset in seconds. The difference is translated minus original. Offset uses receipt timestamps. A high correlation can coexist with a fixed calibration error. Pearson r uses up to 240 recent samples per signal and requires at least three time-matched, varying pairs. Angular quantities and times of day omit r. Missing, stale, unverified or incompatible endpoints cannot establish agreement. Up to 128 comparisons are available. Links survive a seek in the same recording.

## Energy and switching

![House battery and solar production](screenshots/preview15-energy.png)

**Energy flow** shows independent meters alongside generator, shore, inverter and bank readings when available. Select a meter for its recent power trace. **Energy history** holds up to 4,096 sampled entries across meters. A solar measurement and a battery measurement can describe the same energy. Summing them can double count it.

- Reported watts take priority. Otherwise battery power requires same-bank voltage and current within two seconds. Positive bank watts mean charging. Negative bank watts mean discharging. An unknown current convention needs a choice in **Bank settings…**.
- Wh totals use trapezoidal integration, splitting intervals at zero crossings. Missing data, interruptions and gaps over five seconds break integration. Where available, the app uses reported time remaining during discharge. Otherwise it can estimate hours from capacity in Ah, fraction charged, voltage and present discharge power. This assumes a constant load.
- Capacity and current overrides apply to all banks in the run. Leave capacity blank and retain profile direction with mixed systems. Changing settings clears the totals or recomputes the replay. Use **Bank and cell data** for individual readings.
- **Switching** groups received status by network, source, bank and channel. Use **Label circuit…** to give a circuit a name during this run. **Transitions** compares valid sampled reports. A loss of continuity resets the comparison. No switch command is transmitted. Of the 39 selected proprietary variants, 37 are flagged incomplete by CANboat. See [coverage and confidence](PROPRIETARY_MARINE.md).

## Commissioning and handover

1. Choose **Commissioning → Job details…**. Enter the vessel, technician, job reference and service notes. The job remains open when changing input, demo or recording. Verify the vessel and source before exporting.
2. Select each check and choose **Inspect…**. Leave unperformed checks pending. For a pass, failure or non-applicable check, record the method, device or interface, reference, outcome and follow-up or reason for exclusion. The app records UTC. A failed check takes precedence over pending checks.
3. Choose **Save job…** for a private `.service.json` file. This contains the manual record. Keep the corresponding capture separately. **Open job…** resumes that record without reopening any physical input.
4. Choose **Service report…**. Review the vessel, recording and inspection status before choosing a file. The default redacted HTML omits names, identifiers, positions, notes, raw data and individual readings. It retains timestamps, checks, rule settings, comparison statistics and meter totals. Private HTML also contains job details, evidence and individual readings. Review the saved file before sharing. Print it locally or use the system PDF printer.

![Ten commissioning checks awaiting manual inspection](screenshots/preview15-commission.png)

![Review the job and privacy choice before export](screenshots/preview16-report.png)

### Pending onboard validation

Use the [commissioning worksheet](COMMISSIONING.md) to record the interface, reference instruments and evidence for each check.

All physical checks remain pending. The [software test record](development/preview16-results.md) covers simulation and local loopback only. No simulated check populates a real inspection result.

For each installation, record the date, interface model, driver and firmware, protocol, bitrate or serial settings, network identity and reference instrument. Confirm the installation and listen mode independently. Compare source identities, instances, observed display values, units, timing and switch indications during normal operation. Match current direction and load with an independent reference. Save the original recording and evidence for each discrepancy. Reserve interruption and recovery tests for an isolated bench. Reopen a copy of the recording, reproduce the finding and document outstanding actions before handover.
