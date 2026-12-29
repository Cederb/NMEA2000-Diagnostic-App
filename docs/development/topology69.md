# Preview 69 · Vessel topology

Open a recording and choose **Tools → Vessel topology…**. Select a source to see its reported identity, its activity and its nearest links. Search by input, address, model, NAME, serial number, firmware, signal or a manual label. The source count refers to observations within the scan. One physical unit may have several sources.

## Follow an observation

1. Open `Boat-investigation/Incident.marine`. Search for `Test heading`. The Bridge source at SA 35 reports firmware 1.5.
2. Select **Address history**. The source announces its NAME again at 12:00:16 UTC. Select a row and choose **Locate on timeline** to inspect nearby packets. The timestamp locates the interval. Use input and packet sequence to distinguish packets at the same time.
3. Select **Connections**. Each matched pair shows a packet on each side. The Gateway heading stream follows the Bridge stream by about 150 ms in this example. Select **Follow link** or click a neighboring card to inspect the other source. Following a link clears the search and source filter.
4. Select **Signals** to find the first valid publication of each decoded metric. To add context from your installation, use **Edit equipment…**.

The diagram highlights a source when a packet was seen in the two seconds ending at the replay cursor. An edge becomes heavier near its evidence packets. A slow source may be quiet between updates. The diagram shows up to three links at a time. Use the Connections list to navigate additional links.

![Heading source, gateway candidate and address evidence](../screenshots/preview69-topology.png)

## How to read the evidence

- **Observed** comes from packet timestamps, decoded signals, address claims or addressed transmissions. A request points from the requester to a previously observed destination. It cannot establish that the other unit received, displayed or acted on anything. Broadcast traffic alone cannot identify listeners.
- **Candidate** links are estimates. The baseline matcher compares like metrics and units on separate inputs, requires at least three distinct matching values and reports the median time difference. A shared physical sensor, independent publishers and clock skew can all produce a similar pattern. The arrow follows median timing. Inspect raw packets before inferring direction.
- **Configured** uses a gateway pairing already set up in the diagnostic session with corresponding observations. The arrow follows the configured direction. A negative offset means the second stream appeared earlier.
- **Manual** identifies a relationship entered by the operator. Choose the supplying device first. Select a peer and either **Powers selected device** or a published metric and **Sends signal to device**. Enter a power feed label if the source of power has no network presence.

Source identity is scoped by network, protocol, source and observed NAME when present. Distinct NAMEs on the same address are separate entries. A move of the same NAME, a repeated claim and a reused address are shown separately. Claims by different NAMEs within two seconds flag a possible conflict. Traffic continuing on an old address after a move can indicate a duplicate. Missing claims, startup arbitration, equipment replacement or a gap can explain either pattern. Matching reported model and serial at distinct addresses also merit checking for defaults. A gap clears ownership assumptions on that input. Firmware and serial are reported when the final inventory can be associated with that source. Confirm physical identity before acting on a label.

## Private notes

**Apply** updates the open view. **Save notes as…** writes a new `.vessel-map.json` file. Keep it with the correct vessel's recording. Open it explicitly using **Open notes…**. Replacing the notes or closing the window loses unsaved edits. A file stores labels, source keys and manual links only. It can contain private location or power details. The app does not load it automatically. Similar input names and unclaimed sources can coincide on different boats. Check that the selected recording and vessel match. Missing peers and signals stay unresolved. Files are limited to 2 MiB, 2,048 labels and 2,048 links. Existing files are never replaced.

## Scan limits and verification

Replay analysis runs on a separate decoder and leaves the cursor in place until the operator explicitly locates a timestamp. Choose a smaller interval around the cursor and click **Analyze** for a large recording. Live analysis uses recent retained traffic, frozen at scan time. Click **Analyze** again for updates. No discovery requests or other transmissions are made.

Study scans stop at 100,000 packets, 300,000 readings or 48 MiB estimated packet cost. The topology caps sources at 2,048, metric names at 256 per source and 8,192 total, address events at 1,024 and observed directed links at 1,024. Gateway matching uses up to 4,096 baseline channels and 128 matched links. Each evidence list displays up to 4,096 rows. Narrow the interval when coverage is limited. Clock warnings apply to both gateway direction and timing. Physical cable routes, termination and current flow require separate inspection.

`VesselTopologyTests` exercises the synthetic Bridge and Gateway recording, address changes, directed packets, manual relationships, strict file parsing, cancellation, source searching, peer navigation, replay timeline and source switching. No physical network is required.
