# Victron VE.Can diagnostics

The Windows preview reads Victron registers (VREGs) during live capture and CSV replay. **Tools → PGN catalog… → Victron** opens the register index. Select **Victron** in the source list and clear any existing search. Search by hex ID such as `0x0381`, field, description or header bytes. Select a row to see the assembled bit positions, units and scale.

![VE.Can channel layouts in the offline register browser](screenshots/preview5-victron.png)

## Try a recording

Open [victron-tour.csv](samples/victron-tour.csv), play to the end and go to **Live data**. This 2.3-second trace contains fictional devices and selected example bytes from the manuals. All commands are recorded data. Opening or replaying a file sends nothing to the bus.

| Search | What to look for |
| --- | --- |
| `Consumed Ah` | Source 64 reports −12.3 Ah. Choose **Frame** to see the single-frame message. |
| `Fuse blown` | A Lynx Shunt reports indicator 6 on. The source has a matching address claim and product announcement. |
| `Cell voltage` | Source 65 reports 3.25 V and 3.29 V. B0 C1 and B0 C2 identify separate cells in battery 0. |
| `0x0210` | The reported input limit falls from 12 to 10 A. Compare it with the directed write and subsequent report for `0x0214`. |
| `0xEDDA` | Source 67 reports charger error 67, a lost BMS connection. The number remains visible next to the interpretation. |
| `0xDF13` | Channel 5 has minimum and maximum output limits of 10% and 90% in two adjacent 12-bit fields. |
| `Channel measurement` | Channel 5 moves from −12.34 to −12.16. Use **Recorded detail…** to see both samples. Each uses two frames. |
| `0xCAFE` | An unsupported request receives a negative acknowledgement. A different source reports an unknown register with bytes `11 22 33 44`. |

![Live cell readings and their raw frame evidence](screenshots/preview5-values.png)

## What is covered

The register index contains **245 IDs**. The app builds on the 174 entries in CANboat 10.1.0 and adds 71 IDs from Victron’s documents. There are 244 structured entries, including commands without values. The retired `0xDF04` has no published field layout in version 24. It and unlisted IDs expose their original data as hex and count as limited coverage.

- PGN **61184** (`0xEF00`) is the single-frame carrier. PGN **126720** (`0x1EF00`) carries fast packets. The app strips the destination before PGN lookup. For example, `0xEFFF` represents PGN 61184 with destination 255. Both transports match manufacturer 358 and marine industry 4. In the assembled payload, `66 99` is followed by the little-endian register ID. Values start at bit 32.
- One register can use either transport when its payload fits. The catalog shows the usual carrier. Short values can have padding in a single frame. Truncated values, malformed strings and mismatched fast-packet lengths generate an invalid-payload event. Raw frames remain available.
- Requests, acknowledgements, addressed writes and broadcasts have separate stream identities. A negative acknowledgement adds a warning with the target and code. Use the subsequent broadcast to check the actual state. The app never sends a request or writes a setting.
- The index includes product identity and firmware, communication counters, charge and inverter states, charger faults, input limits, BMS flags, battery configuration, cell readings, history, relay settings, alarms and digital switching. Device inventory uses reported product metadata when standard product information is absent. The firmware display follows the version table on page 12 of the v24 PDF.
- Digital switching includes fuse codes, mode, state, limits, decimal exponents and color control. A reported `0xDF06` establishes input or output meaning for later `0xDF07` status bits on that channel. Until then, the first two bits show both meanings. A capture gap or source reassignment clears the learned modes. Numeric channel units depend on the installation and are left unspecified. This release does not join external PGN 130060 labels.
- PGN **127501** uses standard switch values. For a Victron marine NAME and a recognized model, the app labels BlueSolar MPPT 150/70 and 150/85, Skylla-i and Lynx Shunt indicators. VE.Bus interface labels also require the default bank number and matching indicator pattern. The LEDs show the panel display. Use the device state register for operating state. Unrecognized models retain generic indicators. Legacy PGN **127502** retains its standard control interpretation.
- Keep a copy of original recordings. Private reports and CSVs may contain serial numbers, model names and installation text. The redacted report suppresses these values. The supplied tests use software-generated input. Confirm device-specific readings against the installed firmware.

## Sources and tests

The implementation follows [Victron VE.Can registers](https://www.victronenergy.com/upload/documents/VE.Can-registers-public.pdf) version 24, dated 27 October 2026 in the supplied copy. See pages 5–16 for transport and identity, 18–48 for device and battery registers and 49–56 for switching and language. The [data communication whitepaper](https://www.victronenergy.com/upload/documents/Technical-Information-Data-communication-with-Victron-Energy-products_EN.pdf#page=9) identifies `0xEEFF` as a signed 32-bit consumed charge reading in tenths of an amp-hour. The [switch-bank reference](https://www.victronenergy.com/live/ve.can:pgn_details) and [VE.Bus interface manual, sections 1.6–1.7](https://www.victronenergy.com/upload/documents/User-Manual-VE.Bus-to-NMEA-2000-interface-EN.pdf#page=8) describe the product-specific indicators.

[Protocol tests](../tests/Decoders/VictronTests.cs) · [Replay and redaction tests](../tests/Integration/VictronReplayTests.cs) · [Preview 5 verification](development/preview5-results.md)
