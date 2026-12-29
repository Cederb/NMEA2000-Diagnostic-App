# Preview 41 · MCP review

[Setup and tool reference](../MCP.md) · [Test bench](../TEST_BENCH.md) · [Desktop](../CSHARP_PREVIEW.md)

The review followed an operator connecting a client, an agent diagnosing a gateway from a recording, an agent following a running desktop and a technician preparing virtual bench tests. It covered both stdio protocol paths, the same-user desktop bridge, the commands that change a run, and the fields visible with and without private access.

## Findings and changes

| Friction or risk | Change in this preview | How to check it |
| --- | --- | --- |
| The older USB gateway and the embedded server are easy to confuse. A copied configuration gave no suggested first task. | Distinct offline and desktop instructions, a matching **Copy starter prompt** action and discoverable diagnostic prompts. | Inspect `marine_status` and `prompts/list`. The desktop omits the recording scan prompt. |
| A first diagnosis required separate requests for faults, links, signal quality and input activity. | `marine_triage` puts severe active findings first, reports missing endpoints, loss, rejections and visible comparisons. | Open `demo` and inspect the gateway discrepancy at 17 seconds. |
| A signal inventory was hard to navigate across several networks. | `marine_equipment` groups visible readings by network and equipment. Filters include exact protocol, metric, PGN, SPN, equipment and stale state. | Open `serial`, search by measurement and follow the equipment reference. |
| A plausible pairing could be mistaken for proof of device identity. | `marine_candidates` checks compatible quantities, references and units without creating a pair. `marine_gateways` returns both readings, quality, timestamps and packet references. | Confirm instrument identity separately and compare the signed difference with skew and tolerance. |
| Finding the supporting frames meant joining several results by hand. A missing frame could look like an empty payload. | `marine_evidence` resolves a finding or signal, deduplicates per-network packet references, distinguishes expired evidence and reports limits. The signal view summarizes retained history. | Inspect the same issue in minimized and private mode. Raw evidence requires a separate request flag. |
| Scanning for a short-lived problem meant changing replay time repeatedly. | Offline `marine_scan` rebuilds an independent cursor from the start. Only the most recent endpoint's retained incidents are cached. Changing source or pairing invalidates that cache. | Scan through 28 seconds for a recovered gateway while playback remains at 17 seconds. Remove the pairing and repeat. |
| Paging a moving traffic list could skip or duplicate packets. | Incremental mode uses one network, an exclusive sequence cursor, ascending order and a gap indicator. Filtered empty pages advance over examined packets. | Read two pages. Change filters or seek backwards and restart the cursor. |
| An agent could change pages without showing which equipment or fault it meant. | A controlled desktop can focus findings, equipment groups and gateway comparisons, and set replay speed. Read-only access is still the default. | Send a reference to the correct page and verify rejection on the wrong page or on a revoked share. |
| Failures were difficult to diagnose among long instrument scenarios. | Bench previews and result pages count passed, failed and pending checks. `failedOnly` limits the rows without hiding pending counts. | Compare the simulated 200 rpm translation error with the full results. |
| Client feedback gave little guidance for invalid arguments. | Unknown tools still produce protocol errors. Invalid fields in a known tool return structured, actionable errors including nested paths. Optional `runId` on reads protects against source replacement. | Try an out-of-range value in `steps[0].rpm`, a stale ID and an unknown tool. |

## Compatibility and scope

The executable exposes 25 common tools, three additional offline tools and two additional desktop tools. The desktop share checks the operator's grants again for every call. Mode selection determines tool discovery. A listed operation can still require permission, an open recording or a specific bench state.

The shared argument definitions produce the input schemas and validation. Output schemas define the common success and error envelopes. Per-tool details inside `data` are described in the [guide](../MCP.md) and exercised by workflow tests. The server supports [MCP tools](https://modelcontextprotocol.io/specification/2026-07-28/server/tools) and [MCP prompts](https://modelcontextprotocol.io/specification/2026-07-28/server/prompts) over standard streams, including [initialization-based clients](https://modelcontextprotocol.io/specification/2025-11-25/basic/lifecycle). Prompts return text only and do not call tools.

Existing tool names and default newest-first traffic paging remain available. Clients handling invalid field values should inspect `isError` and `structuredContent.code`. Refresh all opaque references after a new run. Minimized mode includes selected engineering readings, timing and aggregate counts. It excludes precise position, free text, unknown quantities, vessel names and raw payloads. Treat observations and labels from a device as untrusted data.

## Verification

Use PowerShell 7 from the application repository and an installed .NET SDK.

```powershell
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -IncludeLoad -Legacy
.\build\Test-Mcp.ps1 -ValidateSchemas
.\build\Test-McpDesktop.ps1
```

The last two commands target the versioned executable in `dist`. Pass `-Path` to select a separately staged executable. The schema check writes a simulated report to a unique folder under `.build\McpContracts`. The desktop test needs access to a local same-user Windows named pipe.

### Recorded results

- The Windows x64 release check passed all 57 suites with zero build warnings or errors. The isolated executable passed launch and stdio tests.
- The load test returned 60,000 rows for 60,000 inputs. The accelerated 30-minute test processed 178,800 rows, six gaps and six segments. The legacy round trip preserved 523 rows and 15 columns.
- `Test-Mcp.ps1 -ValidateSchemas` validated real requests and replies for all 28 offline tools against the advertised input and output schemas. Scenarios included six simultaneous networks, 16 serial workshop sources, two engine tracks, simulated heading and wind, and a 42-check mixed instrument plan.
- The portable executable connected through the local same-user Windows pipe to an isolated desktop. It focused a fault and a gateway, retrieved evidence and completed a virtual twin-engine test. Desktop tests also checked read-only and revoked access, invalid target selection, replay speed, queued seeks and withholding of raw packets.
- A separate Python standard-library client parsed the delivered TOML and JSON configurations, confirmed identical launch settings and exercised per-request discovery, four prompts, 28 tool listings and the demo. The initial session was minimized with no capture files or report access. A scan found the recovered gateway without moving playback from 17 seconds.
- The AI access dialog was inspected at 96 and 144 DPI. See the [setup dialog](../screenshots/preview41-agent-setup.png) and [agent-controlled replay](../screenshots/preview41-agent-desktop.png).
- The versioned executable `NMEA2000Diagnostics-2.0.0-preview.41-win-x64.exe` is 129,434,810 bytes. The delivered copy matched the isolated build's SHA-256 digest `533DAE23FA89F2CB28419473A73B81A7A1A4BCD6F52E85EA3EF6F4E2C689713E`.

### Remaining limitations

Testing used simulated or recorded inputs and local loopback. Onboard behavior, physical adapters and bus transmission remain unverified. No hardware adapter is qualified for a physical bench run in this build. A scan only sees retained, sampled incidents and can miss brief events. The live packet window is shared across networks and bounded to 4,096 packets. If a quiet source has fallen out of that window, its packet references may no longer be resolvable. Client support for surfacing prompts varies. The app's copyable starter text works without a prompt picker.
