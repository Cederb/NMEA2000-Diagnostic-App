# M7 · Reports, adapter support and discovery evaluation

[Board](board.md) · [Interfaces](contracts.md) · [Verification](verification.md)

G07 is a passive release candidate. It can succeed with active discovery unavailable. The TX assignments are an independent evaluation. A task becoming technically ready never authorizes contacting a vessel or transmitting frames.

### X01

**Produce an offline report.** Build a self-contained printable HTML summary with application and catalog versions, session range, input type, profile, capture quality, device inventory, stream statistics, open and resolved findings, representative evidence and limitations. Include comparison deltas when available. Encode all imported or device-provided text. Include no external scripts or network dependencies.

Default to omission or pseudonyms for device IDs, serials, installation labels, paths, coordinates, identifying text and raw payloads that can reintroduce them. Use consistent replacements within a report so evidence links remain useful. Make unredacted export a deliberate user action with preview.

**Pass** open a report offline, inspect the raw HTML for planted sensitive strings and markup, verify redaction also covers headings, attributes and embedded chart data, and reproduce one finding from its included evidence. A reported sequence gap must disclose the confidence limits.

### X02

**Prove the adapter interface.** Supply a second implementation using a deterministic virtual adapter with a different buffering and fault model. Build conformance tests for capability reporting, open failures, returned batches, timestamps, cancellation, close, driver-health availability and unsupported modes. Run the same suite against the simulated Waveshare boundary. Keep device framing independent of PGN analysis.

**Pass** a source switch requires no decoder or UI logic changes. An unavailable counter reads unknown. Name a future physical adapter only after protocol documentation, real hardware and support demand are identified. A virtual adapter proves isolation, and leaves physical compatibility unverified.

### X03

**Research only. Document active discovery prerequisites.** Within `src/Discovery/Review/` provide a short decision record, references, a capability matrix and unresolved issues. Investigate applicable network management and address-claim requirements, appropriate device identity, product obligations, adapter transmit support, mode verification, rate limiting, and whether acknowledgements, aborts or error states can actually be observed. Compare evidence to the exact adapter and firmware. Treat reverse-engineered definitions as implementation aids.

**Pass** each required capability is marked verified, unknown or unsupported with rationale and a proposed test. An unresolved prerequisite can close the review with a hold decision while preventing B01. Configuration writes or receipt of traffic alone cannot prove transmit readiness.

### G07

**Qualify the passive candidate.** Integrate report export and adapter capability handling. Exclude all active discovery, bench fixtures and simulated transmission providers from this binary. Run the complete passive test matrix and [cutover checklist](verification.md#cutover). Capture version, file hash, runtime requirements, changed behavior, known limits, data notices and a rollback path. Separate verified physical support from simulated compatibility. Keep any unperformed bench tests visibly pending.

## Optional discovery track

### A01

**Simulator only. Model discovery.** Use an in-memory bus with fictional identities. Model disarmed, claiming, contested, ready, waiting, acknowledged, rejected, timeout and cancelled states. Begin disarmed. Simulate an allowlist of read-only information requests for an individual target. Include rate limits, bounded retries, response correlation by target and PGN, duplicate responses and delayed replies. No production transport reference.

**Pass** a successful simulated sequence, competing claims, missing identity, a negative acknowledgement, disconnect during a request and timeout followed by a late response. Only verified evidence can advance a real implementation. An unknown prerequisite stays unavailable outside the simulator.

### A02

**Simulator only. Prove the interlocks.** Inject a counting transmitter spy, independent of adapter configuration writes. Require a live session type, supported verified mode, current explicit user arming, valid claimed identity, clear conflicts and a permitted request within limits. Invalidate arming immediately when any prerequisite changes. Review all UI and automation entry points. No saved preference or replay action can arm a session.

**Pass** Q18, including zero simulated application frames for every disabled case, cancellation and repeated rapid commands. Verify the passive candidate lacks the transmitter implementation and cannot enter this path through a saved profile.

### B01

**Manual hold before any hardware implementation.** Record the reviewed prerequisites, appropriate network identity, exact adapter and firmware, isolated test equipment, intended frames and rate limits, observer, stop procedure, authorization scope and rollback. A person responsible for that equipment must authorize the trial. A general software-build permission supplies no bus access authorization.

**Exit** only after all unresolved prerequisites are cleared and a bounded test plan is approved. Otherwise keep B01 on hold and continue shipping passive improvements independently.

### A03

**Bench-only implementation.** Once B01 is recorded, isolate the approved transport in a separate bench build. Wire only the reviewed request set and implement the required identity and contention behavior. Provide a persistent visible state, disarm control, cancellation and an audit log. Rerun the simulator and spy matrix with the real provider replaced by a fake driver. Building this artifact performs no hardware I/O.

**Pass** a second review of the allowlist, state machine, arm lifetime, mode recovery and packaging separation. Hand the isolated build and evidence to the supervisor for B02. It stays out of normal distribution.

### B02

**Supervised trial.** Only under recorded B01 conditions, compare intended and observed traffic with an independent monitor. Observe startup, successful request, timeout, conflict, disarm, unplug, reconnect and shutdown. Stop on any unexpected frame or unknown state. Record exact versions, observed limits and deviations. Protect sensitive capture details.

**Exit** only on explicit acceptance of the results. An inconclusive trial returns the bench build for revision. A different adapter or firmware requires a new scope review.

### GTX

**Make an independent release decision.** Review B02 evidence and any remaining protocol or support constraints. A decision to keep discovery disabled is a valid outcome. For an approved feature, require an opt-in flow with clear status, supported-device checks, Silent default, full regression evidence and a tested path back to the passive build. Publication requires a separate instruction.
