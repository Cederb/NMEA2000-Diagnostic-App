# Offline PGN catalog

Open **Tools → PGN catalog…** with or without a capture. Search by number, description, field, manufacturer or identifier. Filter by source and confidence. Select a row to inspect the fields, units, matching conditions and notes. The original viewer's familiar names take precedence in traffic tables.

**717 built-in entries cover 347 distinct PGNs.** The app combines 654 CANboat entries, 61 community variants on nine existing PGNs, one Victron fast-packet layout and one reference for PGN 128793. Of the 347 numbers, 310 have at least one interpretable layout and 37 are raw only. The catalog also accepts a [local custom database](../../docs/CUSTOM_PGNS.md).

The [J1939 workspace](../../docs/J1939.md) uses a separate, unchanged copy of [CANboat's J1939 JSON](https://github.com/canboat/canboat/blob/v10.1.0/docs/canboat-j1939.json) under the same [Apache 2.0 license](Apache-2.0.txt). Its 89 entries and J1939 manufacturer codes are excluded from the NMEA counts above.

## CANboat base

The Windows app embeds [CANboat v10.1.0](https://github.com/canboat/canboat/releases/tag/v10.1.0), schema 2.9.0.

| CANboat alone | Count |
| --- | ---: |
| Entries including range fallbacks | 654 |
| Specific definitions, including manufacturer and command variants | 646 |
| Distinct PGNs with explicit definitions | 346 |
| PGNs with at least one layout containing fields beyond match bits, reserved bits and binary data | 310 |
| PGNs with only raw layouts | 36 |
| Range fallbacks, shown for reference | 8 |

These are **catalog counts**. A field definition may be incomplete, require another selector, or describe protocol metadata. **Complete** and **Partial** reflect CANboat's confidence in a definition. Even a missing transmission interval can make a definition partial. **Raw layout** identifies a layout without interpretable fields. The eight fallback entries describe ranges and do not assign a packet type to unknown traffic.

## Victron VE.Can

The [register index](VictronRegisters.cs) starts with 174 scalar definitions from CANboat. It adds 71 IDs, explicit scaling and special codes, multi-field values, [switching layouts](VictronSwitching.cs) and [code labels](VictronCodes.cs). Both the existing single-frame selector for PGN 61184 and the new fast-packet selector for PGN 126720 route to the same [reader](../Decoders/VictronDecoder.cs) after manufacturer and industry matching. The 245 register IDs are counted separately from PGNs. A [device-specific interpreter](../Decoders/VictronDevice.cs) applies switch-bank labels and tracks channel modes within an address binding. The [Victron guide](../../docs/VICTRON.md) includes source references, limitations and a [replay fixture](../../docs/samples/victron-tour.csv).

## Experimental community variants

| Manufacturer | PGNs | Variants |
| --- | --- | ---: |
| Garmin | 61184, 126720 | 42 |
| Mercury | 130816, 130817, 130821, 130826, 130830 | 9 |
| Fusion | 130820 | 9 |
| Navico | 130822 | 1 |

The **Community** source filter lists the 61 experimental variants. Of these, 59 have named readings. Two Garmin identifiers, `garminButtonInterfaceIdleBeacon` and `garminAhrsAttMessage25`, identify a message with an opaque body. They expose the remaining bytes as hex and count as limited coverage. Seven other candidates conflicted with existing selectors and were excluded. The app preserves numeric values for disputed Garmin autopilot field codes 114, 115, 116 and 161 in community lookups. The CANboat tables are unchanged.

[community.json](community.json) is a subset of [Pete Jorgensen’s CANboat branch](https://github.com/pete-jorgensen/canboat/tree/Decode-In-Progress-HyperActiveJ). The [input file](https://raw.githubusercontent.com/pete-jorgensen/canboat/Decode-In-Progress-HyperActiveJ/docs/canboat.json) reports version 9.1.0 and schema 2.8.0. The expected source SHA-256 is `7EB15376B9DD85664E920DB5F9002C9EA2B9FA8E2EA4819F8F6E4790BBD04638`. The subset includes the copyright, source, Apache 2.0 notice and a description of the modifications. **CANboat license…** also displays these in the app.

To regenerate, save that exact input as `.build/variant-source.json` and run `./build/Extract-Community.ps1 -SourcePath .build/variant-source.json` from the repository root in PowerShell 7. The [script](../../build/Extract-Community.ps1) checks the source hash, selects the reviewed IDs and gives changed lookups a `COMMUNITY_` prefix. A new upstream release or branch revision requires reviewing the selection again. [ExtensionTests](../../tests/Decoders/ExtensionTests.cs) checks for overlaps with the bundled base and exercises all variants through frame assembly.

## PGN 128793 · Instrument Backlight Synchronization

The [NMEA PGN report, page 35](https://continuouswave.com/whaler/reference/NMEA2000/NMEA_PGN_Listv3.002.pdf#page=35) gives the order of the zone, preset, configuration, reserved, illumination, status and final reserved fields. The [EmpirBus controller documentation](https://empirbus.atlassian.net/wiki/spaces/EE/pages/1143996417/NMEA2000%2BInstrument%2BBacklight%2BSynchronization%2BPGN%2B128793) describes zones 1–252, six presets, brightness in tenths of a percent and light status indicators. These describe the controller interface. The references leave the transport, bit positions, field widths and wire codes unverified.

Filter the catalog to **Reference** or search for **Illumination level**. The app labels these fields **Unverified**, retains the frames and produces no inferred brightness or fault readings. A verified fixed layout can be supplied in a custom database. Restoring the built-ins restores this reference.

## Custom definitions

[CustomDatabase.cs](CustomDatabase.cs) compiles a bounded, versioned JSON document into a new catalog and checks each candidate against existing length and match bits. An installation writes a temporary file and replaces the local copy before switching catalogs. Each analysis holds its own catalog snapshot. See the [editor guide and format](../../docs/CUSTOM_PGNS.md) for collision rules and a working [sample recording](../../docs/samples/extension-tour.csv).

## From frame to value

[Canboat.cs](Canboat.cs) loads the embedded data and lookup tables once. [CanboatDecoder.cs](../Decoders/CanboatDecoder.cs) matches the assembled length and all discriminator fields. A unique match with the most discriminators wins. Equal matches and unknown selectors remain raw. This matters for shared numbers such as 65280, 126720 and 130824.

The reader handles signed and unsigned integers, special values, scale and offset, floating point, lookup labels, flags, dates and times, MMSIs, fixed and length-prefixed strings, decimal pairs, repeated groups, nested groups, selected key/value records and resolvable group-function fields. It follows instance and primary-key fields, including AIS target IDs. Optional fields disappear when a newer packet omits them. Satellite measurements use constellation and PRN when available.

**Tools → Decoder coverage…** shows session counts by PGN and address. Decoded counts completed messages with interpreted fields or management metadata. Limited counts include missing field definitions, unsupported sections and raw-only messages. A partially interpreted message can contribute to both. Malformed lengths, impossible counts and unresolved variable layouts can produce an InvalidPayload event instead of a completed message. Raw traffic retains the underlying frames. Opaque binary data, unsupported encodings such as RDS G0 and unavailable dynamic types are never converted into guessed measurements. A message is limited to 512 displayed fields.

Incoming date and time measurements are informational. They have no effect on the computer clock or the receipt-based statistics. Coded values retain their numeric evidence. Private reports can contain decoded text, coordinates and vessel identifiers. Use a redacted report for sharing.

## Data provenance and updates

The bundled [canboat.json](canboat.json) is the unmodified [release file](https://raw.githubusercontent.com/canboat/canboat/v10.1.0/docs/canboat.json) by Kees Verruijt and contributors, distributed under the [Apache 2.0 license](Apache-2.0.txt). SHA-256 is `FD69CE016185A1233F4928BB8FCCA922A18EE34CBC61DB408287F6983A66130C`. The **CANboat license…** button displays the embedded copyright notice and license. Neither downloading data nor running CANboat is required at build or run time.

To update the data, replace the JSON from an official tagged release, verify its license, schema and checksum, and review the field types, match logic, transport classifications and changed variants. Update the counts in [CanboatTests](../../tests/Decoders/CanboatTests.cs) and this document after reviewing differences. Run the protocol tests and the [desktop and replay checks](../../docs/CSHARP_PREVIEW.md#build-and-test). Structural checks exercise each layout with synthetic payloads. Independent vectors verify selected meanings. Hardware compatibility and NMEA certification have not been established.

## Specialized decoders

Existing management behavior and signal names are preserved for these PGNs. Other explicit layouts use the generic reader. See the [CANboat field reference](https://canboat.github.io/canboat/canboat.html) for the upstream definitions.

| PGN | Bytes | Implemented values |
| --- | --- | --- |
| 60928 | 8 | NAME, manufacturer, unique number, lower and upper instances, class, function, system instance, industry and arbitrary addressing |
| 59392 / 59904 | 8 / 3 | Target PGN and acknowledgement code if present |
| 126993 | 8 | Heartbeat observation and stream timing. Offset, sequence and status are parsed internally |
| 126996 | 132–134, fast | ASCII model, firmware, revision and serial. The inventory presents model, firmware and serial |
| 126998 | Variable, fast | Up to three length-prefixed ASCII or UTF-16 installation fields, displayed together |
| 126464 | 1 + 3n, fast | Advertised transmit and receive PGNs, kept separate from observed frames |
| 127250 | 8 | Heading, deviation, variation and north reference |
| 128259 | 8 | Water and ground speeds, water sensor type and direction code |
| 128267 | 8 | Depth below transducer, offset and range |
| 129025 | 8 | Signed latitude and longitude |
| 129026 | 8 | Course, speed and north reference |
| 129029 | 43 + station blocks, fast | Position, altitude, fix method, satellites, HDOP, PDOP, geoidal separation, date, time, GNSS type, integrity and repeating reference station details |
| 127488 | 8 | Engine instance, rpm, boost and trim |
| 127489 | 26, fast | Instance, oil and coolant temperatures and pressures, fuel pressure and rate, alternator potential, running time, load, torque and both status words. Check engine, over temperature and low oil pressure bits have labels |
| 127505 | 8 | Tank instance and type code, level and capacity |
| 127508 | 8 | Battery instance, voltage, signed current and temperature |
| 130306 | 8 | Speed, angle and reference |
| 130312 | 8 | Temperature instance, source code, actual and set temperatures |
| 130314 | 8 | Pressure instance, source code and pressure |

[SensorDecoder](../Decoders/SensorDecoder.cs) and [ManagementDecoder](../Decoders/ManagementDecoder.cs) specify little-endian bit positions, units and scales. Raw bit offsets count from zero at the least significant bit of the first **assembled** byte. Unsupported variants are not inferred from payload patterns. Manufacturer names, device classes and functions use CANboat lookups with existing short class and function labels retained. Unknown codes stay numeric. PGNs 60416 and 60160 are consumed as passive ISO transfer envelopes. The observer expects in-order transfers, including grants and a closing confirmation for a directed exchange. It discards unsupported renegotiation. No application frames are emitted.

## Interpretation limits and defaults

- Traffic ages and rates use host receipt or replay time. Rates are zero for the first 100 ms to avoid extrapolating a single opening USB burst. The rate window then uses the shorter of elapsed capture time and five seconds. The sliding window groups frames into roughly 10 ms buckets. The estimated bus share adds 47 standard or 67 extended overhead bits, uses the observed data length excluding remote payloads, and rounds a 20% stuffing allowance up to whole bits. Only fully assembled messages contribute to a stream's estimate. Unclassified traffic and incomplete messages still contribute to the total estimate.
- Stream interval mean, maximum and population standard deviation use up to 64 recent intervals. An explicit PGN deadline wins. Otherwise a periodic PGN requires 12 intervals with under 20% relative deviation and a mean within 20% of nominal before applying a five-period deadline. Opt-in learning can use another stable mean with a 100 ms floor. An on-demand PGN requires an explicit deadline.
- Heading comparison requires exactly two matching true or magnetic references under 500 ms old and a circular difference above the configured tolerance (15° by default) for a second. Use this prompt to inspect sources. Three delayed returns with less than a minute between consecutive late returns can indicate intermittent traffic. Capture gaps suppress missing-stream conclusions during recovery.
- Default retention is 500 raw frames per session, 512 events, 512 open and 256 closed incidents, 512 identified devices, 32 recent addresses and up to 512 observed PGNs per identity, 4,096 aggregate PGNs, 2,048 streams, and 128 simultaneous transfers. Fast packets are bounded to 223 bytes. Passive ISO transfers are bounded to 1,785 bytes. A new session or seek starts with empty state.
- Run `build/Test-Candidate.ps1 -Task Protocol` from the repository root to verify the field, transport, timing and identity fixtures.
