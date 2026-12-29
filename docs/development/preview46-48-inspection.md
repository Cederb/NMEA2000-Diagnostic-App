# Signals, charts and protocol tools · Previews 46 and 48

[Interface plan](previews-43-50-interface.md) · [Workspace guide](../VESSEL_WORKSPACE.md)

## Follow a reading to the bus

1. On **Signals**, press **Ctrl+F** to filter this view, or **Ctrl+K** from any page to search by network, source, signal, PGN, SPN or metric. Try `engine.rpm` with the gateway example. Inspect **Source** and **Network** before comparing readings.
2. Select **Source** to see the equipment, **Show packet** to inspect the supporting frame, or **Live chart** to open its sampled history. For a multi-frame reading use **More → Supporting packets** to choose a specific sequence. **Alt+Left** returns to the previous selection and filter.
3. **Show details** or **Ctrl+E** expands evidence. Drag the divider to change the size. Under **Filter** select **Dock evidence on the right when space permits** for a side-by-side view. Compact windows use the lower drawer. Signal details start collapsed. The Traffic drawer opens initially so the payload is accessible.
4. Select **Freeze display** to hold the current Signals and Charts readings and their sampled histories. Navigation, reception, recording and the health indicators continue. **Return to live** resumes incoming values. Replay and stopped sessions use **Resume display**. Traffic has a separate **Hold view** command.

Evidence links use the selected network and sequence within the open run. The workspace holds the most recent 4,096 packets across its inputs. Once a packet leaves that window the link reports the expiration. Consult the saved recording for older evidence. A display freeze does not extend the raw packet window.

## Read the table

- **Rate** is the observed rate of retained numeric samples. It can be lower than the message rate. **Age** measures the interval since the last observation on the capture clock. A dash indicates missing or insufficient evidence.
- **Trend** shows up to 60 sampled points with an independent vertical scale. The table highlights changes briefly. The status column still identifies stale, unavailable, alarm and unverified values.
- **Set baseline** captures the current verified numeric readings, including rows hidden by a filter. **Change** shows the signed difference with the same network, source, units and reference. Cyclic headings use the shortest signed angular difference. A change from 359° to 2° reads +3°. Clear the baseline to start over. A new session or explicit replay seek resets the baseline and held display.
- Click a header to sort the visible sample. The order remains stable while the data changes. Click again to reverse the sort, or use **More → Reset sort**. Newly appearing identifiers follow the sorted set.
- Drag headers to reorder or resize columns. Choose optional columns such as **Min**, **Max**, **System** or **PGN / SPN** under **Filter**. Min and max reflect the range supplied by the decoder, when available. Rate and trend are omitted on narrow screens. Signal, value, units, source, network, age and status stay available.
- A desktop session saves the layout, drawer preferences and explicitly saved filters to `%LOCALAPPDATA%\NmeaDiagnostics\inspection-v1.json` on normal close. The file is local and can contain private filter text. Filters are reapplied only on request. **Reset layout for this view** restores column order and size defaults. Loading a vessel setup restores its own columns, saved filters and pins. Older six-column signal presets remain readable.

## Compare sources over time

Pin readings from **Signals**, open **Charts**, and select **Compare charts**. The pinned readings share one horizontal UTC time scale. Each row has its own vertical range and units. Use the slider, arrow keys or pointer to move the shared cursor. Each row reports the nearest sample and its actual UTC time. **Show packet** opens that sample's evidence. **Follow latest** returns to the end of the available samples.

The charts use up to 240 sampled numeric readings per trace. Stale or interrupted traces can disappear, and a cursor can fall outside retained history. Sampled lines cannot establish timing precision, missing traffic between samples or physical gateway latency. For timestamp-sensitive questions use the packet evidence and original recordings.

## Inspect without reconnecting

In the main desktop choose **Tools → Protocol tools** and select an input under **Current session**. A signal's **More → Protocol tools** opens its own network directly. Each window is modeless. The workspace retains control of receivers, recording, polling, AI sharing and replay time. Reopening the same network's view focuses the existing window. Closing the view leaves its input running.

| Input | Shared tools | Scope |
| --- | --- | --- |
| NMEA 2000, including Yacht Devices RAW | Devices, sources, PGNs, streams, values, health, traffic, graphs, read-only catalog and network report | Uses the workspace's current analysis snapshot. Review report privacy before saving. CSV export includes raw identifiers and possible locations. |
| SAE J1939 | Engine source, measurements, ECU identity, PGNs, reported faults, raw frames and engine reference | Displays observed controller evidence. The view cannot edit the database, change the driver or open another file. |
| Battery CAN and raw CAN | Profile-specific measurements, cell spread, alarms, candidate matches and raw frames as applicable | Uses the assigned capture profile. An identifier match by itself does not verify a protocol. |
| Serial and mixed vessel equipment | Vessel systems for the selected network, equipment and links back to readings | Uses the same decoded readings as Signals. An input without decoded readings should be inspected in Traffic. |

**Separate session** launchers remain available while all inputs and the bench are stopped. Use those windows for independent adapter configuration, legacy CSV workflows, specialist database editing and archive operations. The shared NMEA inspector exposes the analysis snapshot's shorter raw history. Its incident export is limited to retained frames within 15 seconds of the selected instant. It cannot reconstruct missing rows from older archive segments.

## Verification

The `InspectionTests` suite exercises the six-input simulation and a local UDP heading stream. It checks matching packet identity, freeze and baseline behavior, synchronized pinned charts, shared NMEA and engine snapshots, duplicate-window prevention, inactive transport controls, an attached vessel dashboard during recording, heading wrap and reset on session replacement. `MarineCentreTests` covers the older workspace entry point, evidence selection, replay, chart sizing and the reporting workflow. Both passed at 96 and 144 DPI during implementation. These tests use no marine hardware. Physical adapter and onboard behavior remain pending.
