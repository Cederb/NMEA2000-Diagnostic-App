# Preview 40 · Interface review

[Windows build](../CSHARP_PREVIEW.md) · [Workspace guide](../VESSEL_WORKSPACE.md) · [Offline workshop](../SERIAL_WORKSHOP.md)

## Scope and method

This review followed the tasks a technician performs from a disconnected start, from an existing setup and from a running capture. It used the Windows forms, rendered screenshots, simulated instruments, the two built-in demos, and local TCP and UDP loopback. The specialist analyzers, test bench, report preview and local agent handoff were included. The findings are based on interface inspection and repeatable tasks. No operator interviews, field trials or measured user completion times were available.

## First pass · finding the right starting point

| Observed problem | Implemented change | Reproduction |
| --- | --- | --- |
| A second search tile duplicated the visible search field. The serial example was buried in a setup menu. | Grouped eight tasks into **Your vessel** and **Explore offline**. Both demos have their own tile. Search remains in the header and sidebar. | [Start on a small display](../screenshots/preview40-small-start.png) |
| Typing a model into an empty connection list filtered zero configured rows. Many protocol names only led to the connection manager. | **Find input** searches by model, interface or purpose. Protocol results open the stopped editor. Hardware families lead to the model chooser. | [Search for wind](../screenshots/preview40-finder.png) or try `YDWG-02`, `JK PB`, `MK3` and `CANable`. |
| A search across the whole workspace could bury a reading among unrelated results. Different words had to be adjacent. | Added result categories and support for matching words across fields. Current sources, readings and findings come first during a session. | Open **Serial workshop**, press **Ctrl+K** and type `battery monitor charge`. |
| An empty page gave instructions with no route to carry them out. | Empty pages now offer actions for the current situation. A failed search can be cleared or widened. | [Failed device search](../screenshots/preview40-no-match.png). Also open **Signals** before connecting. |
| The first setup dialog presented the same text for different hardware and asked for a model even when there was only one. | Show the relevant connection instructions and hide redundant model selection. Validate the name, endpoint, port, rate, register and packet boundaries with field-specific prompts. | Compare **USB-RS485**, **RS485 over Ethernet** and **Yacht Devices**. |
| A stopped Modbus poll looked like a passive input. The gateway model obscured the IP address. | **Poll off** indicates a stopped polling configuration. The channel column prioritizes the endpoint. Details retain the model, settings, operation and troubleshooting advice. | [Stopped inputs in night mode](../screenshots/preview40-compact-connections.png) |

**Where to start** depends on the information available. Use **Add input** when the hardware is known. Use **Find input** when the device or protocol is known. Both paths stage a stopped input. **Quick input** retains its immediate-start behavior after confirmation.

## Second pass · following evidence and returning to work

| Observed problem | Implemented change | Reproduction |
| --- | --- | --- |
| The network summary mixed vessel totals and actions that applied only to the selected network. | Four vessel-wide buttons open signals, active findings, stale readings and rejected packets in the retained window. Commands below them inspect the selected network. | [Networks](../screenshots/preview40-networks.png). Compare the active findings count with **Backbone → Check faults**. |
| A technician had to estimate the beginning of a fault on a long timeline. | **Go to onset** seeks to the first observation. **Back** restores the prior time, filter, source and selection. Playback adds five-second steps and five speeds. | [Scoped findings](../screenshots/preview40-network-faults.png) and [the related packet](../screenshots/preview40-onset.png). |
| The first implementation selected the newest packet at a matching time, which could belong to a different instrument. | Resolve the signal identity at the replay position and focus its related sequence when available. If there is no match, the status reports the time context only. | At 17 seconds in the gateway example, select the Backbone over-temperature finding. The integration test checks engine PGN 127489 at onset. |
| Following a packet to readings dropped a held traffic list. | **Source signals** opens the input and focuses a current reading using that sequence if available. **Back** restores the most recent held list. Double-click opens the byte inspector and **PGN fields** opens the catalog. | [Held traffic](../screenshots/preview40-held.png). The loopback test records new packets while the held list remains unchanged. |
| Compact windows wrapped connection actions and the virtual bench controls. | Moved secondary connection commands to **More**, shortened column headings, resized replay controls and tightened the virtual bench settings. | [Compact test bench](../screenshots/preview40-bench.png). |
| The specialist NMEA 2000 launcher had no direct route to the serial example or input finder. | Added **Serial workshop** and **Find input** to its task search. | Open **Single bus → NMEA 2000**, then press **Ctrl+K**. |

## Other workflows and limits

- The CAN engine and battery tools keep their separate profile, bitrate and frame-width choices. Narrow diagnostic tables can still require horizontal scrolling for secondary data such as OEM fields and raw codes.
- Topology and equipment views retain their network and source navigation. Electrical history, switching, the dashboard and commissioning remain separate views. Pending inspection checks still require manual evidence. Service reports continue to default to redacted content.
- Search suggestions are starting configurations. They cannot establish electrical compatibility, gateway settings or the actual protocol on a port. Polling still requires a deliberate start. MCP permissions, physical output restrictions and report privacy are unchanged.
- Replay can only show recorded observations. An onset may represent the time an absence was detected. A current signal may have superseded the selected packet. Taking another snapshot, resuming, seeking or changing sessions releases the previous held list.
- Remaining field checks include sunlight and night readability, touch operation with gloves, unusual display scaling, actual serial driver behavior, and workshop use with independently confirmed vessel data.

## Verification record

| Check | Result |
| --- | --- |
| Focused suite at 96 logical DPI | All 15 suites passed. Includes both themes, compact window checks, CAN tools, input forms, replay, the virtual bench and integrations. |
| `.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -IncludeLoad -Legacy` | 57 suites passed, zero failures. Includes 144 DPI off-screen Windows layout checks. Test build reported zero warnings and errors. |
| Capture, replay and compatibility | Recorded all 60,000 frames. Accelerated 30-minute test passed with 178,800 rows. PowerShell read all 523 legacy rows and 15 columns. |
| Portable app | Isolated launch and MCP standard I/O passed. The copied executable passed the desktop pipe test for navigation, gateway evidence, energy data and the virtual twin-engine scenario. |

The focused suites overlap the release suite. The screenshots in this review come from the focused run. No physical ports or vessel networks were used.

The portable Windows x64 file `dist/NMEA2000Diagnostics-2.0.0-preview.40-win-x64.exe` contains 129,336,506 bytes. Its verified SHA-256 is `654AEC55AA0C62BC34FED3D27500DFEAF1E9B421066F35FD58CBE475CB07F9D9`.
