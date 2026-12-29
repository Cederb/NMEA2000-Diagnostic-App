# Protocol architecture and UDS roadmap

The recommended unit of selection is a **session**. Choose a bus configuration, a protocol stack and a workspace suited to its output. Capture the original frames once. A recording can be replayed through another stack while preserving the original identifier format, order and timing.

## Multi-network workspace

[Marine](../MARINE_DIAGNOSTICS.md) opens from either workspace. Each added input owns its decoder state and sequence numbers. [MarineReceiver](../../src/App/MarineReceiver.cs) emits [MarinePacket](../../src/Contracts/MarineInputs.cs) observations to a finite queue. [MarineRun](../../src/Replay/MarineRun.cs) uses a separate CAN analysis session or text / meter decoder per input. The merge boundary qualifies signal and equipment identities by network. The original CAN capture path and CSV format remain available.

For a new transport, add validated input options, a bounded framer, a cancellation path and a replay fixture. For a new message family, add an `IMarineDecoder` or a CAN profile, normalize units, retain evidence and state uncertainty explicitly. Replay must share the live decoder. Test overlapping identities, bad inputs, clock behavior, interruptions and recording round trips before adding diagnostic rules.

## Where each part belongs

| Layer | Responsibility | Implemented through Preview 15 |
| --- | --- | --- |
| Hardware | Serial rate, CAN bitrate, requested frame width and listen mode | `AdapterContext`, `CanBus` and `WaveshareSource` |
| Evidence | Immutable classic CAN frames, sequence, timestamps, data, identifier width, remote flag and loss observations | `Frame`, `CaptureSession` and `CsvRecorder` |
| Session | Choose a fresh stateful analysis instance for each connection, replay or seek | `IAnalysisSession`, `CanProfiles` and `ReplayTimeline` |
| Message assembly | Recover complete payloads where required. Bound memory, expire transfers, discard partials on loss | NMEA 2000 and J1939 own separate instances of `MessageAssembler`. Only NMEA uses fast packets. The current battery profiles consume individual frames. |
| Interpretation | Apply identity rules, checksums, units and status semantics | `NetworkAnalysis`, `J1939Analysis` or `CanAnalysis` with the selected battery decoder |
| Marine signals | Project an existing analysis snapshot into system, instrument, instance, normalized value and frame evidence | [MarineMeasurements](../../src/Protocol/MarineMeasurements.cs) and [MarineValue](../../src/Contracts/MarineValue.cs) |
| Presentation | Show the current session by system or by protocol | [Vessel systems](../VESSEL_SYSTEMS.md), NMEA views and the CAN workspace with engine, battery and raw pages |
| Vessel records | Associate identity, observations and service notes with a vessel | [EquipmentRegister](../../src/Profiles/EquipmentRegister.cs) distinguishes confirmed NAMEs from temporary reporters |

Start in NMEA 2000 or the CAN window. Use **Marine** to combine independent inputs. The application currently supports one active profile per session. A new protocol can own an independent analysis instance without changing the recorder or feeding the traffic into a PGN decoder. A substantially different output type will need its own view. The decoders are compiled into the application. The NMEA and J1939 sessions each accept separate local data definitions.

The [J1939 profile](../J1939.md) uses [J1939Analysis](../../src/Protocol/J1939Analysis.cs) to parse extended identifiers locally. A raw CAN frame has no NMEA metadata. The transport observer accepts the parsed identifier explicitly and attributes directed transfers to the original source. NAME changes retire stale state and affected transfers. Data gaps reset identity, measurements and DTCs. The offline catalog and manual references have their own namespace and never modify the NMEA catalog.

### One frame through the viewer

A standard `0x356` frame, for example, is evidence of a particular 11-bit identifier, payload length and byte sequence. Several inverter profiles can match it. Raw CAN records it once, displays the bytes and increments each compatible profile's distinct-ID count at most once. A selected inverter profile can interpret it as battery values. A future vehicle profile would need independent addressing rules before passing a frame to any diagnostic transport.

- [Contracts](../../src/Contracts/Contracts.cs) provide the ordered worker boundary. `Accept` consumes a frame, `Observe` receives warnings and gaps, `Tick` advances deadlines, `Reset` separates sessions and `Snapshot` publishes a detached view.
- [Replay](../../src/Replay/Timeline/ReplayTimeline.cs) asks any session for `SnapshotAt` and signals `EndOfInput` exactly once per forward pass. A transport can flush unfinished messages at the boundary. An optional `IFindingSource` feeds the existing finding index. A decoder change rebuilds to the saved tick and row count, including timestamp ties.
- [Profiles](../../src/Protocol/CanProfiles.cs) supply a stable key, suggested settings, a hint and a session factory. Today the battery profiles share [a bounded analysis session](../../src/Protocol/CanAnalysis.cs), [identifier and DLC checks](../../src/Decoders/BatteryFrame.cs) and the [reading model](../../src/Contracts/CanSnapshot.cs). It retains 500 raw frames, up to 512 matched identifiers and up to 4,096 distinct device and signal pairs.
- The [integration test](../../tests/Integration/CanWorkspaceTests.cs) uses a minimal independent pair assembler to check replay boundaries without depending on any PGN or battery fields. It is a test double, not an ISO-TP implementation.

### Recording compatibility

The original 15-column NMEA format remains unchanged. New CAN recordings leave derived PGN columns empty and add `can_profile`, `can_kbps`, `can_width` and `can_address`. Width is the adapter request. The per-row `frame_type` determines how to read each ID. The optional profile-specific address is hexadecimal. Unknown valid profile keys reopen in Raw CAN. Mixed settings in a single recording are rejected. CAN recordings do not participate in marine trip comparison.

The recorder preserves incoming frames. It does not record every live diagnostic event. Malformed CSV rows trigger gap handling during replay. Raw replay cannot recover a packet lost before recording. Retain the original recording alongside any interpretation.

## Adding ISO 14229 in a later release

[ISO 14229-3](https://www.iso.org/standard/77323.html) describes Unified Diagnostic Services over CAN. [ISO 15765-2](https://www.iso.org/standard/84211.html) provides the CAN transport layer. A useful [ISO-TP overview](https://docs.kernel.org/networking/iso15765-2.html) covers frame roles, addressing and listen mode. Start with a passive analyzer of exchanges already on the wire. This release has no UDS decoding or active diagnostic client.

1. **Define endpoint pairs and direction.** Add a versioned set of request and response identifiers with explicit IDE bits and optional address bytes. Start with normal addressing and a single bus. Preserve separate conversations for each responding ECU. Functional addressing can result in several responses. Do not equate extended addressing with a 29-bit CAN identifier.
2. **Implement and test ISO-TP independently.** Use a bounded reassembly context per bus, endpoint, direction and addressing format. Handle single, first and consecutive frames, observe flow control, track the declared length and sequence, trim padding and retain source sequence numbers. Show incomplete transfers on a gap, conflicting start, timeout, invalid length or end of input. A passive viewer must never send flow control.
3. **Map complete payloads to observed UDS exchanges.** Track service, request time, responses and elapsed times. Distinguish pending, negative, positive, unanswered and unmatched messages. Begin with data identifiers and diagnostic trouble code reports. Keep undecoded bytes visible. Add a versioned, vehicle-specific identifier dictionary for units, scaling and layouts where documentation is available.
4. **Build a diagnostics workspace.** Provide endpoint, conversation, transport error and raw evidence views. Preserve request and response links through seek and export. Make identifying data such as VIN opt-in in shared reports.
5. **Validate with recorded fixtures.** Include standard and extended IDs, interleaved responders, timestamp ties, sequence wrap, lost frames, delayed responses, repeated requests, malformed lengths, frame padding, a mid-transfer start, seeks, gaps and EOF. Compare results between one-pass replay and incremental playback.

CAN FD would require a separate hardware and framing change. The current frame and CSV validation enforce eight data bytes. A future active tester would also be a separate feature with explicit transmit authorization and a distinct user experience. Neither is required to analyze an existing classical CAN exchange.

## Other expansion paths

- For another one-frame battery protocol, add published source references, precise ID and length checks, typed fields, hardware assumptions and independent positive and negative fixtures. Keep formulas and status meanings scoped to the selected profile.
- [J1939 imports](../J1939_EXTENSIONS.md) use the normalized PGN, source constraints, make, model, length and multiplexer. A future general DBC profile should use the full CAN identifier and IDE bit for networks without J1939 addressing.
- For CANopen or other stateful protocols, build a separate session that owns that protocol's addressing and transfer semantics. Reuse an assembler only where the relevant framing and lifetime rules actually agree.
- For concurrent analysis, dispatch the same immutable frames to explicitly enabled, isolated sessions. Give each its own counters, evidence links and bounded state. Present ambiguous matches side by side. Keep a single owner for hardware, timestamps and recording.
