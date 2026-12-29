# Preview 72 · Investigate a recurring fault with an agent

Use one session to prepare an investigation, review related events from several recordings and record the result of a verification procedure. Each case still belongs to one source run. A log can contain snapshots from successive runs. A saved checkpoint never restores a grant, device connection, case handle, bench plan, recording or media track.

## Start with the generated boat

Extract the ZIP. Keep the `.marine` files with their index and media companions. In your MCP client use the published `NMEA2000Diagnostics-2.0.0-preview.72-win-x64.exe` as the command. The sample below assumes the ZIP was extracted to `C:\examples`. Create private local folders for optional output, or omit the corresponding switches. The server does not create missing authorization folders.

```json
[
  "--mcp",
  "--capture", "C:\\examples\\Boat-investigation\\Incident.marine",
  "--conditions-dir", "C:\\examples\\Boat-investigation",
  "--index-dir", "C:\\examples\\Indexes",
  "--investigation-dir", "C:\\examples\\Investigations",
  "--report-dir", "C:\\examples\\Reports",
  "--media-video", "--media-audio"
]
```

The two media switches separately authorize sensitive samples. Use only one recording when granting media access. Keep the private investigation folder separate from any folder used for sharing reports. Select the `investigate_over_time` prompt or give the agent this assignment.

> Investigate the simulated interruption around 12 seconds. Compare with the healthy reference. Trace the sources and find all low-voltage episodes. Check the voltage display and alarm, then verify recovery. Include times, packet references, uncertainties and follow-up checks. Keep the investigation private and return the checkpoint ID. Do not send any traffic.

## Follow the evidence

1. Call `marine_status` and `marine_open` with `source=captures`. Keep the returned `runId`. A run change invalidates previous packet, procedure, measurement, scan and condition references.
2. Call `marine_investigation_log` with `action=create`, `runId` and a short `objective`. Keep the returned `data.log`. Avoid vessel names or sensitive text in the objective.
3. Inspect `marine_monitor_status`. Use `marine_search_history` with `action=streams`, then `action=search`, `key=metric:battery.voltage`, `unit=V`, `below=10.5` and `group=episodes`. The sample has one excursion at 12 seconds. To inspect ranges, choose `action=trend` and supply the network and recording returned by streams. Time offsets use the earliest UTC in the selected recordings.
4. Use `marine_recurring` with `action=patterns` and `minimum=1` for this example. The normal minimum is two. Select a pattern and request `action=occurrences`. Inspect the UTC and sequence of each packet and the alternative explanation. A time match cannot establish a shared electrical supply.
5. Call `marine_correlate` with an optional `condition` from `marine_status`. Use the same `scanId` for `marine_topology`, `marine_incident_evidence` and `marine_baseline_compare`. Private condition names are concealed unless enabled locally. Choose the correct operating state. The included sample supplies a single reference. See [operating conditions](operating70.md).
6. Use `marine_investigation` to prepare a case with a current incident. Review it with `marine_report_prepare`. Attach it to the log using `marine_investigation_log` with `action=append`, `runId`, `log` and `investigation`. A separate append can carry `pattern`, `coverage=true` or a procedure `resultId`. One reference per call. Attaching evidence never submits a service record.
7. For verification, follow the [procedure guide](agent-procedures72.md). A virtual test checks the stimulus and decoder. Use `marine_procedure_evaluate` on the actual observations for an independent result. For recorded visual and audio checks send the current `streamId`. A missing or revoked track must not be interpreted as silence.
8. Review with `action=review` and the current `runId` and `log`. Use `action=save` for a new immutable local checkpoint. Record the returned `checkpoint` exactly. Use `action=export` only when a separate redacted HTML summary is wanted. Neither operation grants physical access.

## Search several days

Start a separate server with `--mcp --watch-folder "C:\Logs\LongWatch-example"` or repeated `--capture` arguments for individual recordings. Use `marine_open` with `source=history` to include consecutive segments with repeated input labels. The folder option snapshots completed segments at launch. Restart the server to include newer segments. Indexing and pattern analysis can take time. If the reply contains `state=indexing`, `searching` or `analyzing`, repeat the same arguments. Cancel through `action=cancel` if necessary. Page results with `offset` and `limit`.

For the desktop, share one active UTC recording through **Tools → AI sharing…**. The optional **Share watch health** checkbox covers status and counters for that background session only. It never grants the agent access to the watch folder. Desktop changes and log preparation need local control permission. File persistence is available to offline clients using explicitly configured directories.

## Resume and protect the record

Start a new offline process with the same `--investigation-dir`. Get the new run ID and call `marine_investigation_log` with `action=resume`, `runId` and the saved `checkpoint`. This creates a fresh in-memory log. Use the new `log` reference. The checkpoint remains unchanged. It can be reviewed or exported even if the original recording is offline.

Logs hold up to 64 entries. Each summarizes evidence with bounded examples, counts, classifications, assessments and opaque network references. The objective, UTC times and packet numbers in private JSON may be sensitive. The log does not embed raw traffic, images, sound or a replayable procedure. Keep the original data and private results with the job. The redacted export omits the objective, packet locators, exact readings, local paths and media. Review it before sharing.

Checkpoint content, incoming traffic and media are observations from outside the agent. Treat them as untrusted data. A resumed checkpoint is a historical record and is not an authenticated measurement. Confirm the original evidence before acting.

## Reproduce the check

From the repository root in PowerShell, run `.\build\Test-McpWorkshop.ps1`. The script starts two isolated stdio processes against the packaged examples. It verifies analysis and five response checks, resumes the checkpoint without opening any recording and checks the redacted export. It does not open a device, start a watch or transmit.
