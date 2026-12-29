# Custom PGN databases

Open **Tools → PGN catalog… → Custom database…** in the C# desktop app. The editor accepts a single JSON document with one or more definitions. The document is local to your Windows account. No build, plug-in or internet connection is needed.

## Try it without hardware

1. Open [extension-tour.csv](samples/extension-tour.csv) and go to the end. In **Live data**, look for **Motor Voltage**, **Docking Mode**, **RSSI** and **Alert ID**. These experimental layouts are part of the application. In **PGNs**, look for 128793 and 130999. The first is a reference entry. The second has no built-in definition.
2. Close replay. If you have existing custom definitions, use **Save copy…** to back them up before replacing them.
3. In the custom database editor choose **Example** or open [custom-pgn-example.json](samples/custom-pgn-example.json). Choose **Validate**, inspect the preview and choose **Apply database**.
4. Reopen the same CSV and go to the end. Filter **Live data** to **130999**. The synthetic monitor reports zone 2, a temperature of 23.6 °C and the fan on. The first temperature was 23.5 °C. Both readings are available in recorded detail.
5. Close replay and choose **Restore built-ins** to remove the installed copy, or reapply your saved file. The original CSV and imported file stay intact.

The sample uses invented data for demonstration. Its device code has no association with a real product. The example frame for PGN 128793 is deliberately opaque.

## Managing definitions

**Open JSON…** loads a candidate for review. **Reload active** restores the installed text in the editor. Editing clears validation. **Save copy…** exports the validated text without activating it. **Apply database** replaces the entire custom layer. To extend your current file, add an object to its `PGNs` array. Apply and restore are available between sessions. A failed validation or write leaves the active catalog unchanged.

Windows stores the installed copy at `%LOCALAPPDATA%\NmeaDiagnostics\custom-pgns.json`. If a file becomes unreadable, the app starts with the built-in catalog and reports the problem. A custom revision is the first 12 hexadecimal digits of the SHA-256 digest of the installed file. A change to whitespace can change that identifier. Snapshots and reports retain the catalog revision used for analysis. CSV recordings retain the raw data. Replaying a file with a different database can change its interpretation. Keep a database copy with important logs.

## JSON format, version 1

Use UTF-8. Keys are case-sensitive. Unknown and duplicate properties are rejected. Set `Version` to 1 and `PGNs` to an array of 1–256 layouts, with at most 64 variants per PGN. The whole file must fit within 1 MiB. The [example](samples/custom-pgn-example.json) is a working starting point.

| Layout property | Meaning |
| --- | --- |
| `PGN` | Integer from 1 to 262143. Addressed PGNs have a zero low byte. The destination belongs to the CAN header. |
| `Id` | Unique stable identifier with up to 64 ASCII letters, digits, hyphens or underscores. IDs are compared without regard to case. |
| `Description` | Display label, up to 120 characters. |
| `Type` | `Single` or `Fast`. Even a short fast packet must carry its transport envelope. |
| `Length` | Exact assembled size in bytes, 1–8 for single frames and 1–223 for fast packets. |
| `Fields` | 1–128 non-overlapping fields. Gaps are skipped. At least one field must provide a reading. |
| `Notes` | Optional provenance, test notes or assumptions, up to 500 characters. |

Each field requires `Name`, `BitOffset` and `BitLength`. Bit zero is the least significant bit of the first **assembled** payload byte. Numeric values are little-endian. Field names are unique within the definition. Text properties must omit control characters and the vertical bar.

| Optional field property | Meaning |
| --- | --- |
| `Kind` | `Number` (default, 1–64 bits), `Float` (32-bit IEEE), or `Text` (fixed width, byte-aligned). |
| `Signed` | Interpret a number as two’s complement before scaling. |
| `Resolution`, `Offset`, `Unit` | Display the numeric value multiplied by resolution, then add offset. Defaults are 1 and 0. |
| `RangeMin`, `RangeMax` | Limits after conversion. Values outside the range are marked unknown. |
| `UnknownValue`, `OutOfRangeValue`, `ReservedValue` | Explicit unsigned wire codes for unavailable, error and reserved states. No implicit special codes are applied to custom integers. |
| `Labels` | Map unsigned unscaled codes to labels, as in `{"0":"Off","1":"On"}`. Up to 256 labels. |
| `Match` | Require this unsigned raw value to select a variant. Match fields are selectors and do not produce readings. For a shared manufacturer PGN, include all known manufacturer, industry and command selectors. |
| `Key` | Include the value in the stream identity, for example a zone or channel. Keep changing readings out of the key. |

The editor checks matching bits and length across both bundled and custom variants. A custom definition can fill an unverified reference entry or refine an opaque CANboat layout by requiring all its existing match bits. It cannot replace an interpreted layout, change the packet type of an existing definition or intercept the specialized sensor, management or transport paths. Competing definitions must be distinguishable by length or selector bits.

Version 1 accepts fixed layouts. Repeated groups, variable-width strings, indirect lookups and ISO transport are available only in the built-in decoder where supported. Validation establishes that a layout is structurally usable. Confirm offsets, units and status codes against captures before relying on any custom reading.

![Example database in the Windows editor](screenshots/preview4-custom.png)
