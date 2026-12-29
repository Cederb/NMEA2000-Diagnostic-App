# M1 and M2 · Standalone C# capture and recording

[Board and write areas](board.md) · [Interfaces](contracts.md) · [Verification](verification.md)

Keep the legacy executable intact. Every task supplies repeatable tests, a file list and a handoff. Use only simulated devices in automated runs. G01 is a synthetic demonstration. G02 is the first replacement candidate.

## M1 · A working path through the new application

### L01

**Create the C# build, shell and test runner.** Start from the verified [.NET 11 probe](../../build/EnvironmentProbe/EnvironmentProbe.csproj) and [environment test](../../build/Test-CSharpEnvironment.ps1). Provide `build/Build-Candidate.ps1` and `build/Test-Candidate.ps1` using the command contract in [verification](verification.md#commands). Set a single product version and generate matching assembly and manifest metadata. The existing host and manifest disagree.

Use SDK-style projects at the repository root or under `src/App/` with explicit file lists and default recursive compilation disabled. Separate the `net11.0` protocol and analysis core from the `net11.0-windows` desktop, adapter and test hosts. Keep package-free builds and tests operational offline. Use the same CLI isolation as the probe. Set `SelfContained` explicitly for each publish. Verify the framework-dependent build first and track self-contained validation as a separate cutover requirement.

- Add an STA entry point, fail-safe error reporting, a form factory, stable view IDs, injected session factory, cancellation and clean disposal. Provide a smoke mode with synthetic input that cannot open a port. Use a simple internal test runner with process exit codes.
- Separate production and test source lists. Include only accepted modules. Keep test fakes, the old C# PowerShell host and inactive transmission code out of the release. Support explicit source lists with spaces and independent output directories.
- Baseline the four views, recording controls, Silent default, 2 Mbps selection and named controls. Replace text manipulation in **new** tests with factory construction. The legacy tests strip a literal `Application.Run` line, count four tabs and mutate globals. Retain them only for the v1.1 baseline.
- Hand workers a minimal fixture-based view registration example and build command. Until F01 arrives, exercise the empty shell without creating competing contract types.

**Pass** when a clean build starts from a folder containing just the C# EXE, runs an actual UI timer, closes with exit zero and references neither the PowerShell engine nor the legacy script. An unrelated incomplete worker file must have no effect.

### F01

**Own the initial contracts.** Translate [the boundary table](contracts.md#boundary-types) into compilable models and small interfaces. Define the command, outcome and event enums. Use owned bytes, nullable metadata, immutable values, and helper constructors for fixtures. Keep UI handles, native dependencies and file access out of these types. Deliver the frame, clock, serial result and recorder signatures first. Include minimal message, stream, device, finding, virtual-session and snapshot shapes for downstream fakes.

**Pass** when an isolated test can construct a claim, clone its payload, advance a fake clock and create two source bindings without aliasing. Compile representative producer and consumer fakes. Document nullable and ordering rules and the exact list of public types. Ask the lead to own further cross-module changes.

### F02

**Tests only. Create the independent oracle.** Supply synthetic serial byte arrays, expected frames and JSON or CSV observations covering Q01–Q08 in the [matrix](verification.md#regression-matrix). Include a scripted sequence of monotonic times, failures, configuration writes and deliberately split packets. Store fixture IDs and units in a short README. Add a fake transport schedule independent of any particular method signature so consumers can adapt it after F01.

**Pass** when the fixture checker can validate lengths, row counts, source addresses, expected hex and time ordering without using the production parser. Include an error-injection example, CSV quoting and the case where two sources share one PGN. No real device identifiers or positions.

### F03

**Tests only. Characterize v1.1.** Build from the inner checkout into a unique ignored directory. Run both legacy tests. Keep the existing scripts untouched. Add a baseline driver using fresh Windows PowerShell processes, the legacy test initialization pattern, fake ports and a null output stream. Capture the conditions in [performance tests](verification.md#performance).

**Pass** when the baseline can be repeated and reports raw run times, recording status and the observed legacy failures separately from required compatibility. Mark unchanged success cases as comparisons and known failures as expected differences. Include script hash, machine/runtime details and exact command.

### F04

**Extract the Waveshare adapter.** Start with [NativeSerialPort](../../NMEA2000Diagnostics.ps1#L12) and the [configuration command](../../NMEA2000Diagnostics.ps1#L605). Preserve 8N1, high serial rates, the selected mode and the variable-length protocol. Compare both complete 20-byte packets against checked reference fixtures using [Waveshare's protocol](https://www.waveshare.com/wiki/Secondary_Development_Serial_Conversion_Definition_of_CAN_Protocol).

- Wrap native calls in a replaceable boundary. Use safe handle ownership, deterministic cleanup and finite reads. Include failures between open, purge and configuration. Separate status query from the read, carrying driver flags and native error information.
- Report overrun, overflow, parity and framing as host-side observations. [ClearCommError](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-clearcommerror) exposes this mask. Keep hardware controller health unknown where unsupported.
- Expose configured serial modes only. Application-level bus transmission stays outside this provider.

**Pass** Q01–Q03, including a failed query with zero queued bytes, each native failure disposing exactly once and a short configuration write producing no false success.

### F05

**Build an incremental parser and header decoder.** Port [Parse-RxBuffer](../../NMEA2000Diagnostics.ps1#L955) and [CAN ID decoding](../../NMEA2000Diagnostics.ps1#L523). Use a cursor with bounded carry-over, resynchronize after damage, validate flags, lengths, terminator and ID width, and count skipped bytes separately from bad candidates. Distinguish remote flags, CAN data length and observed payload length. Verify any ambiguous remote-packet framing against the adapter before claiming support.

**Pass** Q04–Q05 at every byte split, concatenated frames, in-payload delimiters, noise, invalid high bits and recovery after corruption. Assert raw frame order, addressed versus global destinations and zero device mutations from invalid or remote traffic. A long noisy input must leave bounded retained state.

### F06

**Implement statistics, source liveness and a bounded event history.** Replace [the old rolling computation](../../NMEA2000Diagnostics.ps1#L1181) with monotonic rolling totals and a connection or clear epoch. Compute five-second rates using actual observed time up to five seconds. Define zero at zero duration. Retain the current CAN overhead formula as a visible estimate. Show frames seen, active versus historical sources, last traffic, decode rejects, noise, driver overruns and queue depths separately.

**Pass** Q06–Q07 with virtual time, including clock jumps, no packets during a tick and a second session. A disconnect reason survives recorder completion. Make the initial inactivity threshold configurable and record it with the result.

### F07

**Build the raw traffic view and filter model.** Use immutable fixtures with stable frame IDs. Include toggles for frame type and remote flag, PGN, source, destination, hex ID, payload pattern, include/exclude, pin, copy and visible-row export. Compute changed bytes against the previous frame of the same stream. Highlight differences textually as well as visually. Preserve typed sorting, selected frame, scroll position and optional live following.

**Pass** Q08. A frozen display never pauses recording. Missing or expired evidence is explained. Invalid filters give a useful message without losing the previous result. Export selection and full recording must be clearly distinct operations.

### G01

**Integrate the first C# demonstration.** Wire L01, F04–F07 and test-only F02 adapters in a controlled harness. Supply the minimal v1.1 PGN names and numeric NAME field view until P04/P05 replace the projection. Keep that temporary mapper in `src/App/` and cover it with the shared claim fixture. No second hardware polling loop. Use an injected scripted pump until C02 lands.

Run Q01–Q08 in the relevant component or integration tests. Demonstrate split claim → traffic from two sources → filter and freeze → clear → failure → reconnect with zero rate. Save named-view renders, expected corrections versus F03 and the isolated launch result. Never label this synthetic harness ready for live capture.

## M2 · Replace the application runtime

### C01

**Port the background recorder and move formatting off the ingest path.** Reuse the useful bounded queue and flush behavior from [CsvTrafficRecorder](../../NMEA2000Diagnostics.ps1#L251). Enqueue immutable frames and their original mode context. Serialize once on the worker. Use create-new unless overwrite was confirmed. Retain UTF-8 no BOM, header-only output and [exact v1.1 columns](contracts.md#v11-csv-contract).

**Pass** Q09–Q10, including French locale, quote escaping, active file sharing, periodic flush, 523 rows, disk failure, saturation and cancellation. Every accepted row must be flushed in order on success. A failure during flush must identify the file as partial. Capture remains usable after a recorder error.

### C02

**Own the ordered capture session.** Use one lifetime owner for adapter reads, session clock, mode and recording commands, cancellation and the analysis sink. Apply the [boundary rules](contracts.md#session-decisions). Read batches, process one frame at a time, offer each valid frame to the recorder before interpretation, issue periodic ticks on silence and publish the latest snapshot. Bound per-batch work to prevent command starvation. Record queue depth and processing lag.

**Pass** Q01–Q10 end to end using a fake source and writer. Verify deterministic ordering around mode, clear, stop, disconnect and restart. Inject a slow or failing analysis component. It must leave an explicit finding and a usable raw log whenever input and writer remain healthy. No worker may call a control or execute a PowerShell callback.

### C03

**Implement snapshot presentation.** Supply a UI-thread presenter consuming the latest generation at an adjustable refresh interval. Update only visible, changed rows. Preserve row identity and typed sort order, defer hidden tabs and batch repaints. Coalesce obsolete snapshots and reject late previous-session snapshots. Support named controls, keyboard navigation, DPI scaling and resizable panes.

**Pass** Q08 and Q11. Confirm selection survives a refresh, a hidden tab becomes current on activation, and a delayed old snapshot cannot repopulate cleared rows. Measure refresh time with the form displayed off screen.

### C04

**Tests only. Create a repeatable load harness.** Generate a known sequence including several PGNs, claims, embedded delimiter bytes and multiple sources. Rate-limit the producer independently of the consumer. Compare expected frames with parser output, raw log and counters at the end. Include UI stall, slow writer and forced overflow variants. Save parameters, percentiles and loss accounting per run.

**Pass** the [performance criteria](verification.md#performance). Include the baseline comparison and exact reproduction command. Distinguish a saturated test host from an application drop.

### C05

**Implement controlled recovery.** Wrap C02 with bounded retry and cancellation. Reconnection is opt-in. Match the configured adapter identity where available, stop on ambiguous COM reassignment, cancel on manual disconnect or close, and begin a fresh Silent session. Never silently append to a partial file or restore active discovery. Handle close during startup, backoff, a blocked write or an existing stop.

**Pass** a scripted unplug, repeated query failures, same-port different-device ambiguity, manual cancellation during delay and successful reattach. Exactly one worker and handle survive a successful reconnect. No stale controls, duplicate callbacks or stale FPS.

### G02

**Assemble the first live-capable candidate.** Replace the demonstration pump with C02, C03 and C05. Wire native input, mode handling, recording lifecycle, shutdown and cancellation. Include working CSV selection, status, graceful shutdown and the four v1.1 workflows. Generate repeatable screenshots using fake snapshots. Remove temporary test-only routes from production.

Require all applicable Q01–Q11 cases, portable isolation, the load suite and an explicit parity report. Keep hardware rows pending until independently observed. Continue M3–M7 offline. Preserve v1.1 for rollback according to [cutover](verification.md#cutover).
