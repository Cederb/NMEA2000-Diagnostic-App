# Vessel systems · Preview 9

Open **Vessel** from NMEA 2000 Diagnostics, **J1939 engines…** or **Battery / Raw CAN…**. In a narrow NMEA window use **Tools → Vessel systems…**. The window follows the current live source or recording. **Back to diagnostics** returns to the underlying session. Closing the dashboard leaves capture and recording running.

Use **Search all** or press **Ctrl+F** in the overview to find measurements across systems. Try `voltage`, a PGN or a source name. Select a result to inspect it. **Esc** or **Clear** returns to the unfiltered view. Search inside an individual system remains local to that system.

![Cross-system search](screenshots/preview16-vessel-search.png)

## Try it at the dock or at your desk

For a repeatable exercise, choose **Open CSV** and open the [vessel demo recording](samples/vessel-demo.csv). It contains 2,572 synthetic frames. Move the replay cursor to 3 seconds, 17 seconds and 27 seconds to compare the baseline, the two engine warnings and recovery. Open **Vessel** at each position. The live demo below runs the same sequence in a loop.

1. Start the [Windows preview](CSHARP_PREVIEW.md) disconnected. Choose **Vessel → Vessel demo**. Eleven simulated NMEA 2000 devices announce themselves through the normal parser. The **NMEA demo** button still runs the four-device exercise.
2. Open **Propulsion**. Compare the port and starboard speed, load, coolant temperature and oil pressure. The demo supplies the engine names. On an unfamiliar boat, verify which instrument reports each engine before assigning names.
3. At 14 seconds the simulated positioning source pauses. From 16 to 24 seconds the port engine reports low oil pressure and over temperature. Check **Health & faults**, then watch the readings recover. The positioning source returns at 26 seconds. The cycle repeats every 30 seconds.
4. Choose **Equipment**. Select the port engine and open **Signals and PGNs**. Try a nickname or service note, then choose **Apply**. Demo changes stay in memory.
5. Choose **Diagnostics**, then **Disconnect**. For a second example, open **J1939 engines… → Engine demo → Vessel → Propulsion**. Select **Active faults** to see the decoded fault details and the associated frames.

![Twelve systems in the simulated vessel](screenshots/preview9-vessel-overview.png)

## Compare reporters

Only systems with recognized readings appear. Select a card or a system in the left column. Each column in the comparison is a reporting device, instance or reference. Two reporters of the same quantity remain separate, even if they have the same nickname. A dash indicates a missing combination. The age beside a reading uses the session clock, including when replay is paused.

| System | Examples when present |
| --- | --- |
| Propulsion | Engine speed, load, coolant temperature, oil pressure, fuel rate, hours and J1939 faults |
| Transmission | Gear, oil pressure and temperature |
| Electrical | DC and AC voltage, current, power and frequency |
| Batteries & charging | State of charge, voltage, current, cell data and alarms |
| Fuel & tanks | Level and capacity by fluid and tank instance |
| Navigation & GNSS | Heading, course, speed over ground and position |
| Wind & weather | Wind angle and speed, temperature, humidity and pressure |
| Depth & speed | Water depth, offset and speed through water |
| Steering & autopilot | Rudder position, steering mode and reported orders |
| AIS | Decoded target identifiers, position, course and speed |
| Digital switching | Channel states and reported bank data |
| Generators | Generator state and AC output |

Press **Ctrl+F** to filter by signal, source, PGN, SPN, value, status or metric such as `engine.oilPressure`. Press **Esc** to clear the filter, then **Esc** again to return to the overview. **Enter**, a double-click or **Inspect signal** opens a reading. Choose a value cell to inspect a particular source.

![Port and starboard NMEA 2000 engine readings](screenshots/preview9-vessel-propulsion.png)

The dashboard uses common marine units, including knots for boat and AIS speed, degrees for angles, kPa for pressure and hours for engine run time. Signal details include the original decoder definition where available. Confirm the current direction in the selected battery profile. Unverified fields carry an asterisk. Invalid and unavailable data retain their status.

## Inspect a signal

Opening the inspector pauses replay. Live acquisition continues while the inspector shows a snapshot. Select a row in **Sampled history** to highlight the point and see its UTC timestamp, field definition, identity, raw payload and contributing frame numbers. Retained frames show their CAN IDs and bytes. For an NMEA 2000 reading, **Show frame** opens the selected sample in the traffic view.

![Signal history and a four-frame fast packet](screenshots/preview9-vessel-inspect.png)

- Live history samples published dashboard snapshots while the window is open. It retains up to 240 distinct samples for each of the first 512 tracked signals. A recording preserves traffic between samples. If a frame was already outside the raw buffer when observed, its bytes can be unavailable.
- The replay inspector reads the file independently at 250 ms intervals over the preceding minute. It uses the exact selected frame boundary for the final sample, even with tied timestamps. Reading a large file can take time. Close the inspector to cancel.
- The decoder range covers available extrema from the underlying session. The plot uses the smaller sampled history. Seeks, new sessions and detected gaps restart sampled history. Fault report timestamps may be unavailable after raw frame rollover.

## Health and limits

**Health & faults** brings together active network findings, signal alarms, errors and stale readings. A network finding opens the existing Health view. A stale signal is a last observation whose current state is unknown. A previous fault count remains separate from an active fault count.

For a numeric reading, enter a minimum, maximum or both using the displayed units. **Save limits** stores the rule for that vessel, instrument and signal. **Apply limits** keeps it in memory for temporary devices and demos. Leave both blank to remove a rule. Values outside the range show **Local limit** while valid and fresh. Device alarms remain visible independently of user limits. No model-specific alarm thresholds are assumed. Use specifications for the installed equipment.

Limits affect the Vessel display only. They do not change onboard settings, send CAN commands or trigger archive recording.

## Equipment records

Choose a unique vessel name in NMEA settings before creating persistent records. Under **Equipment**, select a network to see its summary or select a device to see available identity, firmware, serial number, address history and observed signals. Reported PGN lists and observed traffic have separate entries. Temporary devices without a confirmed NAME and battery profiles without stable device identity are read-only.

![Equipment identity and address history](screenshots/preview9-vessel-equipment.png)

- **Apply** keeps reviewed changes in the current workspace. **Cancel** discards the dialog edits.
- **Save locally** writes all confirmed records, including records hidden by a search. On replay, check that the recording belongs to this boat before saving. Built-in demos and files identified by a `DEMO` or `SYNTHETIC` adapter port use memory only.
- Each vessel has local JSON files under `%LOCALAPPDATA%\NmeaDiagnostics\equipment`. Filenames use a hash of the normalized vessel name. The contents include identifiers and any entered notes in plain text. A different vessel name selects a different register. Equipment keys combine the protocol and the claimed 64-bit NAME. A source address alone never makes a record persistent.

The dashboard is a passive diagnostic view of one session. For simultaneous networks, gateway comparisons and service reports, open [Marine](MARINE_DIAGNOSTICS.md). Neither view identifies physical wiring, steers a vessel or operates switches. Raw CAN requires an appropriate decoder to show measurements. See the [J1939 guide](J1939.md), [battery guide](BATTERY_CAN.md) and [verification notes](development/preview9-results.md) for coverage and remaining checks.
