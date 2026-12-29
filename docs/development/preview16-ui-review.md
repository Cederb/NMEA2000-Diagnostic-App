# Preview 16 · Desktop usability review

Three independent reviews followed the main NMEA 2000, Marine / Vessel and CAN workflows. The reviewers inspected real Preview 15 WinForms renders at 96 and 144 DPI, read the navigation and state code, and walked the tasks below in the revised desktop test harness. These are expert inspections and simulated workflow checks. No external usability study or onboard session took place.

## What blocked the user

| Workflow | Preview 15 finding | First pass | Second pass and acceptance |
| --- | --- | --- | --- |
| Start without a boat | Three repeated actions and large unused space. Two similarly styled dashboard buttons offered little guidance. The main demo hid the multi-input example. | A labeled start screen groups nine tasks and gives the six-input fault its own direct action. | **Find · Ctrl+K** searches 32 destinations and common terms. Open a PGN directly by number. Compact screens retain the launcher and explain unavailable actions. |
| Pick the correct session | A battery or engine shortcut beside serial settings appeared to require connected hardware. CSV and multi-input import were easy to confuse. | Separate protocol cards and distinct descriptions for **Open CSV** and **Open recordings**. | Try `BMS`, `0183`, `MCP` and `127250` from the launcher. Each should offer the relevant task without operating hardware. |
| Understand a fault | The filter was hidden by the page heading. Inspecting a packet discarded the selection. The network drill-down used a substring and could mix similarly named inputs. | Dedicated filter and clear controls, exact network selection, clear section groups and an explicit starter view. | **View pair → Original packet / Translated packet → Back** restores the earlier filter, row and position. Use **Alt+Left** and **Ctrl+F**. Disabled actions prevent invalid jumps. |
| Read a graph | The chart disappeared at compact heights. Comparing two nearby points relied on reading the axes. | Retain inline trends where space allows. | **Open chart…** shows a snapshot with time and value readouts. Verify it from a small window. |
| Locate equipment | Overview gave no global path to a particular quantity or PGN. “Diagnostics” closed the dashboard. | Clarify the return destination and keep the system matrix. | **Search all** on Vessel overview finds quantities, systems, sources and PGNs across sections. Clear or press **Esc**. Select a match to inspect its evidence. |
| Inspect a controller | The CAN workspace opened on an empty grid or blank cards. Controller addresses were hard to distinguish. | Provide a dedicated CAN start view, demo choices and profile guidance. Include controller position and active fault count. | Filter within a tab, switch tabs and return. A no-match state explains how to clear the filter. **Show frames** on the simulated DM1 retrieves frames 500–502. **Back to source** restores the fault selection. Older evidence outside the retained ring is identified. |
| Add a live input | A preselected COM port invited a connection to the wrong adapter. Passive inputs and periodic register reads looked alike. | Require deliberate port selection when no existing operator choice applies. | Modbus identifies the active polling action and shows its explicit register settings. The input dialog test cancels without opening a device. |
| Hand over results | Sharing private job details depended on noticing the export file type. | Review the run, vessel and pending checks first. | Redacted is the default. The private choice highlights its sensitive contents before file selection. AI access has separate opt-ins for control and private data. Stop sharing is visible while access is active. |

![Task-based start screen](../screenshots/preview16-home.png)

![Task search and keyboard hints](../screenshots/preview16-find.png)

## Review outcomes and remaining limits

The second pass checked compact and wide windows, light and dark styling, keyboard paths, offscreen dialogs and recovery after selection changes. The first pass exposed clipped or hard-to-find controls in short windows. The revisions shorten compact labels, preserve search and enable expanded charts. Dense fault tables can still require horizontal scrolling for secondary columns. Investigations remain split across the original single-session views, the multi-input Marine window and the Vessel dashboard. The task finder routes users to each. Testing with technicians on real installations remains useful.

[Validation record](preview16-results.md) · [App guide](../CSHARP_PREVIEW.md) · [Marine workflows](../MARINE_DIAGNOSTICS.md) · [Agent access](../MCP.md)
