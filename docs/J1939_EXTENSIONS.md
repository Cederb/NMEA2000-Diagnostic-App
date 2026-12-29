# J1939 engine extensions and local imports

[Engine workspace](J1939.md) · [Test recording](samples/engine-import-test.csv) · [Verification](development/preview8-results.md)

Choose **Tools → J1939 engines… → Database…**. The app reads local definitions while disconnected or paused. **Apply** stores the complete set of staged definitions on this computer and replays the open recording up to the exact selected row. **Cancel** discards the staged changes. Live capture must be disconnected first.

## Try all three formats

The following example uses invented lab signals. Keep the example confined to the synthetic recording. Source 0x00 identifies as Volvo Penta and 0x01 identifies as Cummins. Both broadcast the same two private test PGNs. Only the Volvo source should match.

1. Open [engine-import-test.csv](samples/engine-import-test.csv) with **Open CSV** in the J1939 workspace. Use **Database…** to open the definition manager. Export an existing local database first if you want a backup.
2. Select **Volvo Penta** in the top Make box. Leave Model blank. Add [test-lab.dbc](samples/test-lab.dbc). Four fields should be added.
3. Return Make to **All makes**. Add [test-annex.csv](samples/test-annex.csv) for three general fields, then [test-lab.json](samples/test-lab.json) for two more fields scoped to Volvo Penta D12. The JSON file supplies its own scope.
4. Review the nine additions. **Apply** saves them. In **Reference → Extension fields**, filter by file name or PGN. Under **Measurements** on source 0x00 check LabTorque at −4 Nm, LabTemp at 90 °C, Test inlet at 47 °C and Test oil flow at 12.3 L/min. The two multiplexed lab values come from separate frames. Switch to 0x01 to check that LabTorque is absent.
5. To remove the examples, stage **Built-ins only**. If you exported previous definitions in step 1, add that JSON to restore them. Choose **Apply**. Reopening the dialog before applying or using **Cancel** leaves the existing set intact.

![Staging the three synthetic files in the desktop app](screenshots/preview8-engine-import.png)

![Measurements in the synthetic recording after applying the local database](screenshots/preview8-engine-local.png)

## How the engine profile is chosen

* The automatic profile uses the make from component identification (PGN 65259), with [recognized aliases](../src/Protocol/J1939Catalog.cs). When specified, model matching is exact and case-insensitive. A NAME registrant alone never selects a private profile. Earlier frames stay raw if identity arrives later.
* When a passive capture lacks component identification, use the lower **Source** and **Profile** selectors in **Database…** to assign a known make to a source address. Assignments are temporary for the current replay or the next connection. The upper Make and Model boxes scope imports only. An assignment cannot supply a missing model. A conflicting reported make takes precedence.
* The app displays manual assignments in **ECU / PGNs** and above the live grid. Capture gaps and observed identity replacements retire affected assignments. Closing a recording or disconnecting clears them. Verify the source and engine controller before assigning a profile, especially for MTU Smart Connect and Cummins Onan.
* **Reference → ECU coverage** compares recent readings on the selected source with the documented capabilities of a controller family. These are checklists. Optional equipment, bus location, gateway configuration and an unobserved request can all explain a missing reading. A make match does not establish a specific controller revision.
* **Reference → Controller faults** lists 31 SPN/FMI references to the DEIF guide and two MAN display examples. A DEIF page reference identifies a lookup table. The engine's DM1 and DM2 determine the actual diagnostic reports. **OEM fault index** is a separate list of 79 model-specific references.

![Comparison of reported signals and controller capabilities](screenshots/preview8-engine-coverage.png)

## Built-in data and sources

Preview 8 adds **44 fields across 16 PGNs**. PGN 65271 also has a base layout. Together the base and extension tables provide 327 field definitions across 83 distinct telemetry PGNs, before local imports. Supplemental readings are marked with an asterisk. They have been tested with synthetic examples. Confirm them against an actual capture from the applicable controller.

| Scope | Decoded measurements and limits | Technical source |
| --- | --- | --- |
| Common | 65252 wait to start and shutdown approaching, 65271 keyswitch potential, 65279 water in fuel | [DEIF engine communications, pp. 39–40](https://deifmarineinstruments-cdn-umbraco-gycff5f5hqdnc0bw.a03.azurefd.net/media/t3ddpscm/ie-150-agc-150-engine-communication-4189341302-uk.pdf?rnd=134050993695500000&v=9#page=39) |
| Volvo Penta | EMS VP71, PGN 65351 from SA 0. Running, restored operation and power-down permission. Two additional PGNs, trim 65373 and MDI warnings 65417, have group labels only. Verify which data is exposed on the specific EVC network. | [Volvo Penta 47706587, VP71](https://www.marinpro.com/Cms_Data/Contents/powerhouse/Folders/Accessories/AccessoryFiles/~contents/4YD2DR3WYE3MEBNA/OpenCAN_InstallGuideline_rev_1.pdf#page=29) and [YDEG-04 Appendix C](https://www.yachtd.com/downloads/ydeg04.pdf#page=45) |
| Caterpillar | Source 0 supplies coolant, filtered fuel pressure and turbo inlet fields on 64870, 64735 and 65176. Source 241 supplies exhaust port temperatures 1–16 on 65187 down to 65184. Assign the second ECU separately if it has no make announcement. | [DEIF pp. 63–64](https://deifmarineinstruments-cdn-umbraco-gycff5f5hqdnc0bw.a03.azurefd.net/media/t3ddpscm/ie-150-agc-150-engine-communication-4189341302-uk.pdf?rnd=134050993695500000&v=9#page=63). The contradictory auxiliary temperature/pressure row was excluded. |
| Cummins | The CM family has a coverage checklist and 15 controller fault references. The QSM11 index adds four SPN/FMI pairs for Cummins codes 151, 153, 154 and 155. | [DEIF pp. 79–83](https://deifmarineinstruments-cdn-umbraco-gycff5f5hqdnc0bw.a03.azurefd.net/media/t3ddpscm/ie-150-agc-150-engine-communication-4189341302-uk.pdf?rnd=134050993695500000&v=9#page=79), [QSM11 fault matrix](https://lj-machine.com/wp-content/uploads/2025/04/Cummins-Generator-Fault-Codes-List-Pdf.pdf#page=4) and [Cummins code cross-reference](https://dealers.doosanportablepower.com/emea/documents/Service/01_Portable%20Compressors/Compressor%20Manuals/24_USAmade_25-300_25-330_XHP1070_XHP1170_HP1000_XP1200_P1300_HP1300_XP1400_P1600/HP1600WCUT4i_SEP12_46614489_gb.pdf#page=93) |
| Cummins Onan | Marine generator PGN 65280. Status and type are decoded for types 1–3. Type 3 adds load at 1% per bit, capped at 120%. Requires the Onan profile or a listed Cummins model, and a documented NIM address (158, 179, 203 or 234). | [Cummins Onan D-3315 issue 3, sections 2–4](https://pdfcoffee.com/supported-messages-on-sae-j1939-1-scope-pdf-free.html) and [YDEG-04 p. 45](https://www.yachtd.com/downloads/ydeg04.pdf#page=45) |
| MAN | EDC17 and EMC 2.0/2.5 checklists. MMDS display codes 3100 and 4022 are listed as D2676 examples only. No private payload offsets were inferred. | [DEIF pp. 143–145](https://deifmarineinstruments-cdn-umbraco-gycff5f5hqdnc0bw.a03.azurefd.net/media/t3ddpscm/ie-150-agc-150-engine-communication-4189341302-uk.pdf?rnd=134050993695500000&v=9#page=143) and [MAN 51.99493-8607 p. 80](https://static.yachtwave.com/m/Man/I6800/f6c939ef-cfe4-40e9-9372-a7d9fec4f33d.pdf#page=82) |
| Scania | DLN2 0xFF81, DLN7 0xFF87 and DLN8 0xFF88 from source 0. Includes oil pressure warning, temperature and stop thresholds, alternator, diagnostics, reductant, filter and fan signals. DLN2 requires configuration byte 0xA1. | [Scania 03:05 issue 11, pp. 48–58](https://www.scania.com/content/dam/scanianoe/market/au/products-and-services/engines/electrical-system/september-2019/Electrical-Installation_Can-interface-issue-10.pdf#page=48) |
| MTU | Smart Connect PGN 65284, SPN 1218. Displays the numeric EIC fault value. Requires a reported ECU8, ECU9 or Smart Connect model, or a manual MTU selection for a confirmed Smart Connect source. MDEC and ADEC model strings are excluded. | [DEIF pp. 150 and 170](https://deifmarineinstruments-cdn-umbraco-gycff5f5hqdnc0bw.a03.azurefd.net/media/t3ddpscm/ie-150-agc-150-engine-communication-4189341302-uk.pdf?rnd=134050993695500000&v=9#page=170) |

[Manufacturer extensions](../src/Protocol/MarineExtensions.cs) and [model-specific fault references](../src/Protocol/MarineFaultReferences.cs) contain the data used by the viewer.

## Import behavior

Each import builds a candidate in memory. Loading a new file appends to the candidate. A rejected file leaves previously staged additions intact. The preview shows the first 150 local fields and up to 60 skip explanations per import. The skip count includes unsupported records and fields, so it may differ from the number of skipped PGNs.

**Apply** replaces `%LOCALAPPDATA%\NmeaDiagnostics\j1939-local.json` using a temporary file in the same directory. The input files are never modified. Definitions persist locally, separately from the NMEA catalog. CAN logs retain the raw data and profile name. They do not contain the definitions or manual assignments. Save an authorized copy of the JSON separately if you need to reproduce a later session. Import only definitions you have permission to use and share exported JSON only where permitted.

The importer protects address claims, identity, software, transport, acknowledgements, requests, DM1 and DM2. Bit ranges may fill unused space in CANboat layouts. An existing field takes priority. DBC and Annex imports report skipped conflicts. JSON validation rejects conflicting documents. A supplemental message already defined for the same PGN and overlapping scope blocks another message at that scope. Distinct makes, models or addresses can share a PGN when the scopes are disjoint.

### DBC

Select **Make** and optionally **Model** before opening the file. **All makes** is useful for general PGNs. Set a make for Proprietary A and B groups. The importer accepts the decimal extended-ID flag used in DBC files and native 29-bit IDs above 0x7FF. It [matches by J1939 PGN](https://www.csselectronics.com/pages/can-dbc-file-database-intro), excluding priority and source. Addressed frames also exclude the destination. If two IDs in one file map to the same PGN the importer skips that group. Use explicit JSON source restrictions for address-specific signals.

Supported data include fixed 1–8 byte frames, signed and unsigned 1–32 bit integers, Intel and Motorola order, factors and offsets, one `M` selector with simple `mN` branches, `VAL_` labels and numeric `BA_ "SPN"` annotations. Raw DBC integers use the file's scale and labels. J1939 status bytes require a signal with `Indicators` enabled in JSON. Min/max metadata, node names, transmission timing and other attributes are ignored. Standard 11-bit messages, IEEE floating point, extended multiplexing, CAN FD and multi-packet extensions are outside this importer. Text imports accept UTF-8 and fall back to Windows-1252 for legacy CSV and DBC files.

### Local SAE Digital Annex

Use your own [SAE J1939 Digital Annex](https://www.sae.org/standards/content/j1939da_201907/) workbook or a CSV export of the combined SPN/PGN worksheet. No SAE workbook or licensed signal table is supplied. The header aliases reflect the [NMFTA converter's supported workbook generations](https://github.com/nmfta-repo/pretty_j1939/blob/master/pretty_j1939/create_j1939db_json.py). The viewer uses its own C# reader. Testing covered synthetic fixtures with these column shapes. A full licensed workbook has not been tested.

| Meaning | Common column headers |
| --- | --- |
| Group and parameter | PGN, SPN |
| Display name | SPN Name or SP Label |
| Wire location | SPN Position in PGN or SP Position in PG |
| Signal width | SPN Length or SP Length |
| Conversion | Resolution or Scaling, plus Offset |
| Optional metadata | Unit or Units, Parameter Group Label or PG Label, PGN Data Length or PG Data Length |

The XLSX reader searches the first 20 rows of each sheet for the first matching header. It reads stored numbers, inline strings and shared strings directly. It does not evaluate formulas or follow external relationships. For an older .xls file use a values-only CSV or .xlsx export. CSV may use commas, semicolons or tabs.

- Positions start at byte 1, bit 1. Supported examples include `3`, `2.1`, `1-2` and `4,5`. Ranges must agree with the bit width. In CSV quote values containing the delimiter.
- SPN lengths default to bits and PG lengths to bytes. A missing PG length column defaults to eight bytes. Use explicit values such as `2 bytes` or `16 bits` when possible. Positions and numeric scaling are interpreted as contiguous little-endian J1939 fields.
- Supported numeric expressions include `0.125 rpm/bit` and `1/32 deg C/bit`. A blank offset is treated as zero. Status patterns are kept out of numeric extrema. Check skipped fields for variable length, state descriptions, compound encodings and unsupported positions.
- Files are limited to 32 MiB. XLSX expansion is bounded to 256 MiB. A local database holds up to 60,000 fields. These limits apply to the converted JSON as well.

### Version 1 JSON

Start from [test-lab.json](samples/test-lab.json) or **Export JSON…**. The root contains `Version` and `Messages`. Each message needs `Pgn`, `Name`, `Reference` and `Signals`. Optional keys are `Length` (default 8), `Make`, `Model` and decimal `Source` (0–253). A model requires a make. Use one layout per scope.

Each signal needs `Name`, zero-based `Start` and `Bits`. Optional properties include `Unit`, `Spn`, `Factor`, `Offset`, `Signed`, `Motorola`, `Labels`, `Indicators`, `MaximumRaw`, `Selector` and `Case`. The physical value is raw × factor + offset. Motorola starts at the most significant bit using DBC numbering. `Labels` maps raw integer keys to display strings. `Case` compares with the raw selector. Mutually exclusive branches can reuse payload bits. Each displayed branch keeps its latest value and age. Unknown properties, out-of-bounds fields, ambiguous selectors and overlapping signals fail validation.

![Built-in and local fields with source references](screenshots/preview8-engine-extensions.png)
