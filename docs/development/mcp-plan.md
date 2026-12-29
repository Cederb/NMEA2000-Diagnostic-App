# Marine diagnostics MCP implementation plan

**Delivered in Preview 16** · [Operator guide and tool reference](../MCP.md) · [Verification](preview16-results.md)

The [entry point](../../src/App/Program.cs) selects the [stdio server](../../src/App/Agent/AgentServer.cs) before initializing WinForms. [Tool schemas](../../src/App/Agent/AgentTools.cs) drive validation on both sides. [Session commands](../../src/App/Agent/AgentSession.cs) and [query projections](../../src/App/Agent/AgentQueries.cs) share the same run model. The [desktop permissions and controls](../../src/App/AgentEntry.cs) and [pipe transport](../../src/App/Agent/AgentBridge.cs) bind temporary access to the open window. [Integration cases](../../tests/Integration/AgentTests.cs) and [portable process checks](../../build/Test-Mcp.ps1) exercise the boundary.

## Objective and boundary

An agent should be able to reproduce a fault from a recording, identify the affected sources, test a gateway hypothesis, follow its recovery, explain the supporting evidence and show the operator the same data in the desktop app. The existing external NMEA gateway exposes serial connection and a short message buffer. Keep it independent. This interface works on decoded diagnostics and retained evidence through the application's own C# session model.

No bus writes, interface selection, network discovery, Modbus polling, recording lifecycle, arbitrary file access, equipment edits or inspection approvals are delegated. The operator owns the vessel interfaces and commissioning decisions. Treat all identifiers, payloads and decoded text as untrusted observations.

## Modes and permissions

1. **Offline**. Launch the same portable EXE with `--mcp`. Use an isolated in-memory session. The agent can open a deterministic six-input demo or a set of recordings explicitly named at process startup with repeatable `--capture PATH`. Let the client request UTC or start alignment. No filesystem paths in tool requests. Return a structured service summary and optionally save a redacted HTML report to an operator-selected `--report-dir PATH` with a server-generated name and create-new semantics. No profiles, browser, adapter or login required.
2. **Desktop**. Start sharing from within the Marine window. Supply a temporary, randomized, current-user-only Windows named pipe identifier to the same executable in `--mcp --attach ID` mode. The MCP client still speaks stdio. The window owns the actual data and executes allowlisted actions on its UI thread. The user chooses observation only or additionally navigation, filtering, comparison and playback. Sharing is clearly visible, immediately revocable, disabled at startup, and ends on close or a source change. No automatic reconnect to another vessel. Do not start a second capture. Keep a short record of the last action. No report writes by attached clients.
3. Default to minimized output, including opaque network and signal references, numerical values, validity, age, confidence, counts, UTC and packet numbers. Withhold exact positions, AIS identities, device identification, free text, raw bytes and local paths. Make sensitive evidence an explicit opt-in (`--private` offline or a separate consent in the desktop). Never grant extra permissions by a tool argument.

## Protocol and tool contract

Use UTF-8 newline-delimited JSON-RPC on redirected standard streams. Reserve stdout for protocol replies. Support the [2025-11-25 handshake](https://modelcontextprotocol.io/specification/2025-11-25/basic/lifecycle) with earlier client negotiation and the [2026-07-28 discovery model](https://modelcontextprotocol.io/specification/2026-07-28/basic/versioning). Advertise tools only, support ping and cancellation, and handle EOF without a GUI. Implement the necessary protocol subset with built-in .NET JSON and streams for the existing offline, single-file build. Provide strict input schemas, bounded line and response sizes, paging, structured objects and matching textual JSON for older clients. Return protocol errors for invalid calls and actionable domain errors for valid calls that cannot run.

| Task | Tool behavior |
| --- | --- |
| Orient | Status exposes permissions, current source, generation, replay bounds, current time, freshness, counts and suggested next step. List network health and rejection counts. |
| Load and move | Open the synthetic demo or startup-approved recordings. Seek by elapsed seconds. Rebuild the recorded prefix on rewind. Desktop controls can pause, play, navigate to a page or focus on a signal or packet. |
| Investigate | List or search readings and incidents by network or metric. Return unit, equipment alias, sequence, validity, tentative state, severity, duration, confidence and next check. Inspect retained numeric history and packet evidence. Look up PGN metadata in the existing offline catalog. |
| Compare | Use opaque signal references, compatible metrics and units, aligned references and explicit tolerance and time offset. Evaluate and follow a link across seeks. Explain sampling, missing data and correlation limits. |
| Report | Expose sampled energy and switch changes, produce an evidence summary and a redacted report. No agent can certify manual checks. |

## Review decisions before implementation

Three independent reviews agreed on keeping transport, UI and diagnostic authority separate. They changed the implementation as follows.

- **Workflow review** identified that playback can move between requests. Include a run ID and observation time on data replies, bind signal aliases to the run, require the run ID for state changes and offer a paused timeline for paging. Preserve aliases across a seek. Distinguish an expired run from rolled-out packet evidence. Give the user a copyable launch configuration and visible stop action.
- **Desktop review** identified nested modal loops, replay rebuilds and additional live feeds as risks. Recheck consent, run identity, cancellation, modal state and busy state inside the owner thread. Revoke on every added feed and parent session replacement. Use explicit page names and references for focus. Do not expose a generic UI command or free-form remote filter. Playback requests report when a rebuild is still outstanding. Stop sharing must remain available during that rebuild.
- **Protocol and privacy review** called for direct modern requests without initialization, an explicit unsupported-version response and tests covering legacy and modern clients. Use a positive projection of known quantities and units. Apply it to search, histories, incident evidence and derived comparisons too. Keep packet payloads and focus on raw packets private. Distinguish bad protocol requests from tool errors. Validate the exact request again at the pipe boundary.

The first version uses operator-approved launch arguments and temporary local sharing. Persistent background services, remote HTTP, broad filesystem tools and agent-triggered hardware access add exposure without helping the reviewed diagnostic workflows. Defer them. The agent can open files only through the startup selection and can drive only the currently shared Marine window.

## Development sequence and acceptance

1. Review this plan independently from operator workflow, interoperability and privacy perspectives. Resolve important issues before implementation. Record accepted and deferred feedback.
2. Implement bounded stdio routing and capability discovery. Add a shared command service over MarineRun, MarineDiagnostics, MarineTape, FleetReplay and ServiceReport. Scope IDs to a run and reject stale edits. Keep replacements atomic on errors or cancellation.
3. Add the revocable UI bridge and visible permissions. Serialize operations, keep long replay work off the UI thread, enforce policy in the desktop endpoint, and distinguish queued and completed operations.
4. Test protocol negotiation, discovery, bad messages, unknown tools, input validation, text/structured results, redaction, source allowlists, cancellation, report boundaries, packet provenance, 200 rpm divergence and recovery, and a real local pipe driving an offscreen desktop. Test the published EXE from a separate process with redirected streams. No physical input.
5. Provide example client configuration, guided prompts and threat/limitation notes. Run the entire regression suite and inspect 96 and 144 DPI UI renders before delivering a local Windows x64 preview. Retain Preview 15 for rollback.
