# Battery and raw CAN

For a quick reading, choose the BMS protocol in [Single bus](VESSEL_WORKSPACE.md#inspect-or-record-one-bus). For dedicated tools, open **Analyzers → Battery and raw CAN…** while disconnected. Close any NMEA replay first. The CAN window has its own decoder, display and session. **Back to NMEA** closes that window. The CAN workspace follows one session at a time. Use [Marine](MARINE_DIAGNOSTICS.md) for simultaneous inputs. **Ctrl+K → Battery demo** in the main window starts an offline example directly.

![Offline CAN choices](screenshots/preview16-can.png)

## Try it without hardware

Press **Ctrl+F** to filter a page and **Esc** to clear the filter. Choose **Show frames** on a supported reading and **Back to source** or **Alt+Left** to return. Filters reset when switching tabs.

1. Choose **Examples → Battery demo** or open the [synthetic recording](samples/jk-v21.csv). It has 310 frames spanning 30 seconds. CAN recordings open paused at the end so you can inspect the most recent signals.
2. Select **Cells**. The bars compare the 16 fresh readings against the lowest observed cell in this pack. The full scale is the observed spread. A full bar identifies the highest observed voltage. It carries no warning threshold.
3. Choose **Alarms** and drag the replay slider to 14 seconds. A simulated MOS temperature fault appears from 12 to 16 seconds. At 17 seconds an explicit cleared bit replaces it. Choose **Start** then **Step** to inspect individual frames, including frames at identical timestamps.
4. Switch to **Raw CAN** and filter for `18E028F4`. At the end of the trace you should find 31 samples. Clear the filter and select **JK BMS · Legacy** to compare the subset of identifiers it recognizes. Return to V2.1 to see the cell data.
5. The same file can be opened from **Open CSV** in the marine window. The recorded profile selects the CAN workspace automatically. Original NMEA logs opened from the CAN window start in Raw CAN because they have no CAN profile metadata.

![Battery dashboard with a synthetic JK pack](screenshots/preview6-battery.png)

![Individual cell readings and their source frames](screenshots/preview6-cells.png)

## Passive capture

Use **Raw CAN** for [CANable 2.0 FD](ADAPTERS.md#raw-can-fd) or [Waveshare FD over USB or Ethernet](WAVESHARE.md). FD capture is opt-in. The battery decoders process classic CAN only.

- Choose **Adapters…** and select the correct [driver and channel](ADAPTERS.md). Confirm the serial rate for COM devices. UCAN uses WinUSB and receives both identifier widths. Choose the protocol, verify the **CAN bitrate** and profile width, then choose **Connect**. For Ethernet, set the rate on the gateway and match it in the app. A gateway may acknowledge traffic. The four available speeds are 125, 250, 500 and 1000 kbit/s. Changing a profile while disconnected loads starting values for that protocol. Confirm those values against the device configuration.
- The [Waveshare USB-CAN-A protocol](https://www.waveshare.com/wiki/Secondary_Development_Serial_Conversion_Definition_of_CAN_Protocol) documents separate settings for standard and extended identifiers. The app requests silent mode and one width. The adapter does not confirm the settings. Whether both widths reach the host in one capture depends on the firmware. Every frame is interpreted using its actual identifier format. JK V2.1 uses **11-bit** frames for totals and **29-bit** frames for cell groups and other details. The demo deliberately contains both.
- The viewer sends no application frames, including polls, acknowledgements at the application layer, control requests or charger commands. It observes traffic already present. A Daly or JBD pack that is waiting for a poll may be quiet. The app does not change the battery configuration.
- **Record…** writes all received frames to a new file regardless of filters. Choose **Stop recording** to flush it. Disconnect before switching profiles or opening a log. The live view freezes on disconnect. Changing the decoder of a recording rebuilds state to the exact replay row using the original frame timing. Large files can take time to rescan.
- **Raw CAN** lists the newest 500 frames, including remote frames. Profile hints count distinct identifiers with compatible format and length. They do not authenticate a device, test the checksum or choose a decoder. Several protocols share the same IDs. Confirm the configured protocol before interpreting a value.
- **Measurements**, **Cells** and **Alarms** show the original frame sequence, identifier in hex, bytes and reading age. Values at least ten seconds old are marked stale and excluded from cards and active alarm counts. An event-driven alarm that goes quiet has an unknown current state. A gap clears current readings and extrema. Remote frames, unknown identifiers and unsupported lengths stay raw. Integrity failures for matched packets count as rejected. A valid checksum does not establish that the correct profile was chosen.
- The spread uses fresh individual cells when at least two are available, otherwise reported high and low values. Packets may arrive at different times and a partial capture may omit cells. Values and alarm names are for investigation only. This viewer cannot establish that a pack is safe or ready to charge.

## Supported profiles and sources

These are partial, read-only decoders for classical CAN. The table gives starting settings, signal coverage and limitations. All profiles were tested with synthetic data. They still need validation on real hardware. A device brand can support several incompatible protocols.

| Profile | Suggested kbit/s and width | Implemented subset |
| --- | --- | --- |
| JK BMS Legacy | 250 · 11 | `02F4`, `04F4`, `05F4` and `07F4`. Pack voltage, current, SOC, discharge hours, extrema and two-bit alarms. Positive current means discharge. |
| JK BMS V2.1 | 250 · 11 or 29 | Shared standard status and alarms, capacity, cycles, masked sensors, faults, operating time, SOH, switches, 25 cells and observed control and charge requests. Positive current means charging. Sender suffixes F4–FF stay separate. |
| [Daly CAN V1.0](https://motoev.net/download/BMS-Daly/BMSDaly%20CAN%20V1.0.pdf) | 250 · 29 | Response groups `90`–`98` from address 01 to 20, 40 or 80 hex. Totals, extrema, MOS state, capacity, I/O, cells, temperatures, balancing and faults. Group indices start at zero per the manual. |
| [JBD CANBUS](https://cdn-files.myshopline.com/file/store/1720492677212/JBD-CANBUS-communication-protocol-en.pdf) | 500 · 11 | Responses `100`–`110` with big-endian CRC-16, pack values, capacities, cycles, SOC, balance, protection, FETs, sensor count, temperatures and up to 30 cell voltages. Uses a four-byte `104` reply. |
| [Pylontech LV](https://axelzone.ro/storage/victron/bms-pylontech.pdf) | 500 · 11 | Limits, SOC, SOH, voltage, current, temperature, manufacturer, module counts, charge flags, protection words and selected alert bits. |
| [SMA Sunny Island](https://us.v-cdn.net/6034073/uploads/1GVSH0OE6WLD/sma-can-protocol-282-29.pdf) | 500 · 11 | Battery-side `351`, `355`, `356`, `35A` and `35E` with optional high-resolution SOC and selected alert pairs. |
| [BYD with Victron](https://github.com/dfch/BydCanProtocol) | 500 · 11 | Community mapping of shared inverter frames plus module counts, cell extrema and labels, accumulated energy and installed capacity. |
| [Pytes native](https://github.com/hoylabs/PytesCANProtocol) | 500 · 11 | Experimental community mapping of cyclic messages `400`–`40A` for the base group. Status and protection words retained in hex where meanings are incomplete. |
| [REC Q](https://www.produkte4u.de/media/00/58/37/1706100482/rec_2q-bms_manual_victron-compatible.pdf?ts=1706100482#page=25) | 250 · 11 | Native `031`–`038` broadcasts covering pack values, error channel, eight sensors, 16 cells, limits, capacity, BMS temperature and output flags. Configurable rate. |
| [VESC BMS](https://github.com/vedderb/bldc/blob/master/bms.c) | 500 · 29 | [Packet types](https://github.com/vedderb/bldc/blob/master/datatypes.h) 38–43 and 45, grouped by node. Pack, charger, current, charge and energy counters, cell groups, balancing, temperatures, status and extrema. Configurable rate. |
| [Orion Jr](https://www.orionbms.com/manuals/utility_jr/param_cell_broadcast_message.html) | 500 · 11 | Enter the configured broadcast ID in hex, then **Apply ID** during replay. Decodes checksum-checked cell voltage, resistance, shunt status and open voltage. Big-endian word order is an assumption to verify. No address guessing. |

The two JK sources were supplied with the project as `JKBMS-CAN-Communication-Protocol-English-Legacy.pdf` and `Factory-JKBMS-CAN-Protocol-Page-V2.1-PDF-V2.0.pdf`. The decoder uses the V2.1 revision history and field tables where examples conflict. For example, cycles use a little-endian word and faults use the listed bit positions. Cell location fields are shown as in the worked examples. Sensor 3 can represent MOS temperature depending on model. The observed control frame at `18F0F428` is kept separate from measured switch state. No vendor PDFs are bundled in the app.

## Extending the workspace

See [Protocol architecture and UDS roadmap](development/can-protocols.md) for recording columns, session boundaries and how a transport-based decoder can reuse the existing capture and replay engines. [Verification results](development/preview6-results.md) describe the checks behind this preview.
