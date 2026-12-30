# Vessel workspace · Preview 54

Use **Connect a bus** to inspect one network or record it from startup. The [hardware guide](HARDWARE.md) matches each adapter or gateway to its driver and connection settings. **Connections** is for multiple inputs, saved configurations and advanced connection settings.

For a synchronized camera or microphone, open **Tools → Camera & microphone…** before connecting. Select **Include in next bus recording** and start preview, then record as usual. **View media…** follows a single original recording during review. [Device setup, storage and media sharing](MEDIA.md)

![Start with a single bus](screenshots/preview50-start.png)

## Inspect or record one bus

1. **Choose an interface and channel.** Confirm the board and firmware. A detected COM port alone does not establish a model. Select the correct channel and protocol. Use **Connection settings…** when you need to change the defaults. Network gateways and address-dependent devices open an editor.
2. **Check the request.** NMEA 2000 defaults to 250 kbit/s. A serial adapter can have a separate USB baud rate. A request for listen-only operation is unverified. Confirm the adapter's actual operating mode separately where necessary.
3. **Choose an outcome.** **Connect & monitor** opens Signals or raw Traffic. **Connect & record…** asks for a new `.marine` destination and reserves it before acquiring data. Cancel leaves the input stopped. The most recent eligible input can be reused after a successful reception. If channel identity is uncertain, select the channel explicitly.
4. **Read the status row.** The source badge identifies Live, Replay, Simulation or Stopped. Select the receiver status for per-input information. A waiting file has zero saved packets. REC counts flushed data packets. Select the file progress for disk estimates, part count, last flush and pending writes.
5. **Finish deliberately.** **Stop recording** keeps monitoring. **Disconnect & save** stops the last receiver and finalizes the file. Disconnecting one of several inputs leaves the others running. **Stop polling** ends active requests. Check for an incomplete file or gaps before leaving.

The workspace uses **Overview**, **Signals**, **Devices**, **Traffic**, **Faults** and **Charts** for everyday investigation. Expand the icon rail with its top button. **Analysis** groups topology, gateways, energy flow, energy history and switching. **Tools** holds the protocol tools, commissioning, examples, activity and AI sharing.

[Connection choices and polling](development/preview44-49-connection.md) · [Capture, queue limits and disk recovery](development/preview43-recording.md)

## Review a recording

Use **Open recording…** to select a file or **Recordings** to reopen a recent session. Keep the original file, its `.index.json` and every numbered part in the same folder. Select the first file or index to reopen the entire set. Use a single selection for each set.

- Select **Play** to replay the entry. **Resume** uses its last saved cursor if available. Double-click an interruption or bookmark to seek to it. Inspect the event times and recorded gaps before comparing values.
- Add a bookmark to the current replay position or selected event. The local index retains up to 200 recent sessions, 512 notes per session and an 8 MiB history file. Keep important case notes separately. Removing history also removes its local bookmarks. It leaves recordings on disk.
- **Compare…** evaluates numeric readings with matching source keys, protocol and units at the last common time. Choose original UTC or aligned starts. Check instrument identity and timestamps yourself. An aligned replay cannot establish physical gateway delay.
- Choose **Locate…** to relink a moved recording. **Recover a copy…** writes valid ranges to a new file and preserves the original. Watch for incomplete recordings and missing parts. A recording made before indexed sets may have unknown quality.
- **Export summary…** previews a redacted text report. **Private copy…** exports raw messages that may contain identity and location data. Store the original files, private copies, local history and vessel setups securely.

## Find a tool before connecting

Press **Ctrl+K** or type in the box on **Start**. Search for `Waveshare` to see the connection manager and compatible interface families, `Modbus RTU` to configure a listener, or `127488` to look up engine speed. Use the arrow keys to select a result and press **Enter** to open it. Back returns to the previous query. The read-only **PGN catalog** includes fields and Victron register definitions. Use **Tools → Protocol tools → NMEA 2000 → Tools → PGN catalog** to manage custom definitions.

Use **All results ▾** to narrow the search to input setup, tools, sources, signals, faults or packets. Search words can match separate fields. Try `battery monitor charge` in the serial workshop. During a session the search shows matching sources, readings and findings before setup choices. **Esc** clears the query. A second press goes back when history is available.

Open **Connections** to review individual health, timing and request settings. The input state and file outcome are independent.

## Offline examples

Find **Gateway demo** or **Serial workshop** under **Tools → Examples**, or press **Ctrl+K** and search by name. The [serial workshop](SERIAL_WORKSHOP.md) compares battery monitors and helps identify an unknown stream.

1. Choose **Tools → Examples → Gateway demo**. At 17 seconds the engine and bridge differ by 200 rpm. Select **Original packet**, then press **Alt+Left** and select **Translated packet**.
2. Open **Analysis → Topology** to see how the six simulated inputs relate to the readings. Click a source group to inspect the equipment on that network. **Expand sources** lists individual sources.
3. Press **Ctrl+K**, type `engine.rpm` and open a signal. Choose **Pin signal**. Pin another engine and compare them on **Charts**.
4. Choose **Play** and watch the readings change. **Live chart** follows the selected signal in a separate window. Click a chart sample for its retained packet. Use **Back** to return.
5. To leave the demo and use a live input, choose **Connections**. Starting the first live input replaces the demo.

## Connections

**Find input…** lets you start with the equipment name. Try `YDWG-02`, `JK PB`, `wind`, `MK3` or `N2K`. Select a result and press **Enter** to review its suggested protocol and interface. The app does not detect your wiring or start a receiver from search. Check the actual adapter, channel and settings, then choose **Save stopped**. A hardware family result opens the interface chooser.

![Searching for wind instruments](screenshots/preview50-finder.png)

When no inputs are configured, select an interface family or use **Vessel → Open vessel setup…**. **Change hardware** returns to the selected family and model before saving. Changing hardware discards unfinished fields from the second step.

![Choose the instrument interface](screenshots/preview50-empty.png)

**Add input** first asks how the instrument reaches the computer, then offers the matching decoders. Enter a short, distinct network name such as `Helm` or `Port engine`. Choose **Save stopped**. Review the endpoint, channel mode and decoder before pressing **Start input**. **Tools → Add input…** in the toolbar opens the protocol-first editor and starts the input when you accept its final action.

![Configuring a serial gateway over loopback](screenshots/preview29-channel.png)

![Stopped inputs in compact night mode](screenshots/preview50-connections.png)

| Source | Check before starting |
| --- | --- |
| [USB CAN](ADAPTERS.md) | Match the installed firmware, driver, channel, frame width and bitrate. Local CAN capture requests silent operation. Software cannot verify the electrical state. |
| [CAN over Ethernet](WAVESHARE.md) | Match the gateway model, address, conversion mode and channel port. The gateway controls the CAN interface. Recording metadata cannot change its settings. |
| [USB-RS485](USB_RS485.md) | Match the COM port, baud and serial format. For [Modbus RTU](MODBUS.md), listen for existing reads or explicitly select polling. |
| [USB-RS422](SERIAL_WORKSHOP.md#choose-an-input) | Match the instrument and line settings for NMEA 0183, AIS, Gill wind or raw data. |
| [Yacht Devices](SERIAL_WORKSHOP.md#yacht-devices-over-wi-fi-or-ethernet) | Choose a RAW or NMEA 0183 server. Match the gateway IPv4 address, transport and configured port. |
| [Raw serial](SERIAL_WORKSHOP.md#identify-an-unknown-stream) | Select packet boundaries. In **Traffic**, select **Inspect bytes…** to compare packets or try a decoder offline. |
| [RS485 over Ethernet](WAVESHARE.md) | Give each channel its own name and port. Set the serial format on the server. Select a matching passive protocol, or explicitly configure Modbus reads. |
| Serial, TCP or UDP instrument | Check baud rate or host and port. For a generic UDP listener enter the local bind address. Only the first sender is accepted. |

**Age** measures the time since the last valid packet. **Poll off** identifies a stopped input configured to send Modbus reads when explicitly started. On compact windows, use **More** for duplicate, save and remove. Double-click a new stopped input to edit it.

Select a row for the full endpoint, status, last result and suggested checks. The rate counts recently received packets per second. A connected socket can still be **Waiting**, **Quiet** or receiving **Invalid data**. **Offline** indicates a finished receiver. Review the reason before choosing **Retry**. **Signals** and **Traffic** open that input alone.

- Up to 16 inputs share a workspace. **Disconnect** affects the selected receiver. **Disconnect all** drains the live queues and closes the recording. Starting a stopped input continues the same capture until you choose **Vessel → New capture**.
- A restart preserves packet numbering, inserts a boundary in the recording and interrupts derived measurements. Last readings at an intentional stop appear stale. Opening a recording at its final stop can show this same state. Seek just before the stop to inspect earlier activity.
- **Edit** a stopped input to correct its endpoint. The recorded lane keeps its name, decoder, CAN settings and register. Use **Duplicate** and assign a different channel or start a new capture before changing its identity. Removal requires an unused, stopped input.
- **Start recording…** saves all active inputs to a new `.marine` file, including inputs started later. **Stop recording** closes the file while receivers continue. Stopping the last input also closes the file. Check the footer for file errors. See [retention, clocks and replay](MARINE_DIAGNOSTICS.md#record-and-replay).

## Save a boat or a workshop bench

**Vessel → Save setup as** writes a local `.vessel.json` file. Give a second copy a different vessel name and filename to keep independent configurations. **Open vessel setup** validates the file before replacing the current configuration. Save any changes first. Loading closes the previous analysis, resets the commissioning checklist and restores inputs stopped. [Commissioning jobs](COMMISSIONING.md) and recordings have their own files.

The setup includes endpoints, decoder settings, register mapping, diagnostic rules, battery calculation, live comparison pairs, source and circuit labels, ordered pins, dashboard layout, filters, columns and theme. Review endpoint and register settings when moving a setup between computers. A file can contain private names, addresses and filter text. It contains no recording, running worker, MCP grant or bench approval. Choose **Save setup as** after editing. No setup opens automatically.

## Evidence and layout

![Compact replay and signal inspection](screenshots/preview50-compact-signals.png)

Filter Signals, select a reading and use **Show packet**, **Source** or **Live chart**. **Freeze display** holds the displayed values while acquisition and recording continue. Use **Set baseline** to see changes. Open **More** for additional actions. [Signals, comparison, layout and protocol tools](development/preview46-48-inspection.md)

The four buttons on **Networks** open all signals, active findings, stale readings or recently rejected packets across the vessel. Rejected packets refer to the current traffic window. The table's rejection count includes earlier observations.

![Vessel-wide shortcuts and individual networks](screenshots/preview40-networks.png)

Select a row in **Networks**, then **Check faults**, **Signals**, **Devices** or **Traffic**. The next view is restricted to that network. In **Faults**, choose **View signal** and then **Devices** to inspect a source, or **Show packet** to read the underlying bytes. For a comparison spanning two networks, opening the finding from a network highlights evidence from that side. **All sources** widens the view while preserving the text filter. The navigation count covers the whole vessel.

When replaying, use **−5 s** or **+5 s** to step and pause. Select **0.25×**, **0.5×**, **1×**, **2×** or **5×** before or during playback. These change playback speed only. Source times and recording files are unchanged.

In **Faults**, choose **Go to onset** to pause at the first observation. Traffic selects the related packet when available. Choose **Back** to return to the finding at the previous replay time. **Show packet** still opens evidence directly at the current time. First observation is when the software reported the finding. The physical issue may have begun earlier.

![Findings scoped to one network](screenshots/preview50-network-faults.png)

Choose **Hold view** on **Traffic** to inspect a stationary list of up to 4,096 packets. Receiving, recording and replay continue. **Resume view** returns to the newest matches. Use **Back** to return to the last held list after inspecting a reading. Seeking clears the snapshot. To stop replay use **Pause**.

Double-click a packet to inspect bytes. **PGN fields…** opens the offline catalog for a recognized CAN header. **Source signals** opens the latest readings from that input and focuses a reading that uses the packet when available. **Back** restores a held list until you resume, replace the snapshot, seek or change sessions.

![Stationary packet list during a live loopback recording](screenshots/preview40-held.png)

Use **Ctrl+E** or **Hide details** for more vertical space. **Copy details** copies the selected part of the detail pane or the complete text if nothing is selected. Review clipboard contents before sharing. Names, packet bytes and coordinates can be private.

![Topology of a simulated vessel](screenshots/preview29-map.png)

**Analysis → Topology** groups sources by input. Configured paths can be shown beside replay data. A recording does not establish a connection to a similarly named physical endpoint. Paired readings come from configured comparisons or the example scenario. Possible matches share a metric, unit and reference. Check instrument identity and timing before linking them in **Analysis → Gateways**. The map makes no claim about physical wiring. Filter to narrow long lists. The view limits source paths to 100 and suggests up to eight matches.

**Devices** groups decoded readings by network and reported source identifier. **Label equipment** changes the local name. Review labels after a source address or instrument changes. Select **View signals** to inspect the exact group. **Faults** retains its links to readings and packet evidence.

![Pinned readings with independent trends](screenshots/preview50-tiles.png)

Pin up to 32 signals. Use **Move up**, **Move down** or **Unpin** to organize them. **Tiles** gives each numeric trend its own scale. **Table** shows the selected trend with axes when space allows. **Open chart** opens a snapshot. **Live chart** follows one selected signal across page changes and replay seeks. Opening another live chart replaces it. The history is sampled. **Show packet** and chart selections use the network and sequence number. If a packet has left the 4,096-packet window, use a recording.

Use **Ctrl+F** to filter a page, **Esc** to clear its scope, **Ctrl+K** to search across the workspace, and **Alt+Left** to return. Global search shows up to 250 results. Right-click a row for available actions. The **Filter** menu offers network selection and quick filters where relevant. It can save one query per page and show or hide columns. Drag headers to resize columns. Saved queries are reapplied on demand. **Tools** switches between day and night themes.

## Activity and permissions

- **Start polling** sends the configured Modbus reads (FC01–04), one block at a time. Review unit IDs, addresses, scaling, framing and any existing client first. **Stop polling** leaves passive readers running. The Modbus profile only offers reads. Raw output has no equivalent protocol checks.
- **Test bench** is separate from live capture. Its virtual scenarios can be stopped from the workspace. See the [bench guide](TEST_BENCH.md).
- **Tools → Active output…** opens a separate [output review](ACTIVE_OUTPUT.md) for a free adapter or network destination. Use an isolated test setup. Recheck the protocol, channel and each message before arming. **Stop output** cancels future submissions. Equipment may still receive queued messages. Starting a manual schedule ends AI sharing. [MCP session…](MCP_OUTPUT.md) grants one connected client the ability to send and receive repeatedly within a reviewed scope.
- **AI sharing** defaults to read access. Enable navigation and replay control or private evidence separately. The footer shows access while shared. **Activity & AI** shows the most recent 200 local events, including input changes, recording operations, permission changes and MCP tool names. It is an in-memory history. **Stop sharing** revokes the link. See the [MCP guide](MCP.md).

## Single bus tools

Choose **Tools → Protocol tools** for read-only inspection of the current data. Opening these tools keeps the same adapter, session clock, recording and permissions. Independent analyzer windows remain available as **Separate session** options when live inputs are stopped. Use `--single-bus` to launch the standalone NMEA 2000 window directly. [Inspection and compatibility notes](development/preview46-48-inspection.md)

[Build and test](CSHARP_PREVIEW.md) · [UI review and verification](development/preview50-results.md)
