# Preview 66 · Investigate a marine fault with an agent

Use [MCP setup](../MCP.md) to start the portable executable in an MCP client. The `investigate_incident` prompt walks through the observations and checks below. Retrieving the prompt starts no recording or analysis.

## Try it offline

Choose the Preview 66 executable as the command. These example arguments assume that the generated `Boat-investigation` folder is in `C:\examples`. Replace the paths with your actual absolute paths. Create the private reports directory first or omit the last two arguments to disable writing files.

```json
[
  "--mcp",
  "--capture", "C:\\examples\\Boat-investigation\\Incident.marine",
  "--baseline", "C:\\examples\\Boat-investigation\\Healthy.baseline.json",
  "--media-video", "--media-audio",
  "--report-dir", "C:\\examples\\reports"
]
```

An example assignment for the agent follows.

> Investigate the simulated low-voltage incident around 12 seconds. Compare the recording with its healthy baseline. Check the battery reading, the simulated instrument display and the alarm pulses. Cite the packet and media observations, distinguish timing from cause and list alternative explanations. Prepare a case for review. Leave playback in place and keep physical output disabled.

1. Call `marine_open` with `{"source":"captures"}`. Save its `runId` and use it in every subsequent call. `marine_status` confirms whether the baseline and media are available. No need to seek to the end of the recording.
2. Call `marine_correlate` with `runId`. This scans the replay on a separate decoder. Copy `data.context.scanId`. Check `data.context.coverage`, including the packet count, gaps, uncertain timestamps and truncation. For a smaller interval, supply `fromSeconds` and `throughSeconds`. Live scans use recent retained packets. A new scan replaces the previous snapshot.
3. Call `marine_incidents` with `runId` and `scanId`. Use each `supply_disturbance` item's `incident` in `marine_incident_evidence`. Examine the visible readings to distinguish the battery from the alternator. Record UTC times, network references, packet sequences, possible alternatives and independent checks. The simulated battery changes from 12.6 to 9.2 V at 12.000 seconds. A gap in heading reports, warning and repeated address announcement occur nearby.
4. Call `marine_baseline_compare` with those same run and scan IDs. The example changes a reported firmware version, heading cadence and the interval between matching readings. Verify the input names and operating conditions match before interpreting a change. `available=false` means the scan had no selected baseline. Select one locally and repeat the scan.
5. Check `marine_media_status` for the separate track grants and `streamId`. The following two calls are calibrated for the generated recording. The digital display reads 9.2 V at 13 s. The two 880 Hz pulses start 400 ms apart. The [instrument inspector](panel65.md) shows how to verify the 200 ms display response, lamp and alarm on the desktop.

```json
[
  {"tool":"marine_visual_measure","arguments":{"runId":"RUN","streamId":"STREAM","preset":"digits","seconds":13,"expected":9.2,"tolerance":0.1}},
  {"tool":"marine_alarm_analyze","arguments":{"runId":"RUN","streamId":"STREAM","seconds":15,"windowMs":5000,"frequencyHz":880,"threshold":0.1}}
]
```

Use [calibrated regions and timing checks](media66.md) for other instruments. The application returns a `measurementId` only for eligible observations. A video citation identifies the reported reading. An alarm citation identifies the first complete pulse on the returned page and describes the pulse count. Check that the timestamps and the source correspond to the same event. A matching display is not independent proof of correct sensor calibration.

## Prepare a case

Use `marine_investigation` with `action` set to `start`, `add`, `link` or `submit`. These actions require control. `marine_report_prepare` is read-only. Substitute the current opaque references.

```json
[
  {"tool":"marine_investigation","arguments":{"action":"start","runId":"RUN","scanId":"SCAN","incident":"VOLTAGE","assessment":"consistent"}},
  {"tool":"marine_investigation","arguments":{"action":"add","runId":"RUN","scanId":"SCAN","incident":"BASELINE_CHANGE","investigation":"CASE","assessment":"uncertain"}},
  {"tool":"marine_investigation","arguments":{"action":"link","runId":"RUN","investigation":"CASE","measurementId":"DISPLAY"}},
  {"tool":"marine_investigation","arguments":{"action":"link","runId":"RUN","investigation":"CASE","measurementId":"ALARM"}},
  {"tool":"marine_report_prepare","arguments":{"runId":"RUN","investigation":"CASE"}}
]
```

- A case retains the selected findings across additional scans of the same run. Repeating **add** for one incident updates the assessment. Use `pending`, `consistent`, `uncertain` or `ruled_out`. An interpretation is separate from the observed confidence.
- The session holds up to eight cases, sixteen findings and eight measurement citations per case. The last 64 eligible measurements can be linked. References belong to the current client and run. Withdrawing a media grant hides linked measurements from previews and prevents submitting them. Start a fresh case without that evidence if necessary.
- When the user requests inclusion in the service record, use `{"runId":"RUN","action":"submit","investigation":"CASE"}` with `marine_investigation`. Submission is final for this case. Retrying the same submission does not duplicate entries. A new recording clears session cases. Save before switching.
- Offline, use `marine_report` to create a redacted HTML file in the preconfigured directory. Submitted cases include controlled titles, confidence, assessments, alternatives and reference counts. The redacted case omits packet values, identities, timestamps and media. On the shared desktop, the operator opens **Service report…** again to review submitted items. They remain pending checks until independently verified. Revocation cannot recall information already submitted, exported or shared.

## Prepare the next watch

`marine_monitor_status` exposes aggregate coverage. Use `marine_incidents` with `source` set to `monitor` to review timings, event causes and shortened windows. The agent cannot browse folders. Open a saved incident locally to authorize analysis of its packets.

`marine_trigger_prepare` validates a proposed rule. In a shared desktop session with control, the operator can select **Incident monitor… → Review AI proposal…**, inspect it, test recent packets, choose **Use rule**, select inputs and media, and arm locally. No proposal opens devices or starts capture. Offline, the returned `document` can be saved as JSON for local review. A minimized session with network-specific selectors withholds the private document. Use a desktop proposal for these selectors.

```json
{
  "runId": "RUN",
  "join": "sequence",
  "sequenceMs": 5000,
  "conditions": [
    {"kind":"fall","metric":"battery.voltage","unit":"V","limit":2,"windowMs":200},
    {"kind":"claim"}
  ]
}
```

Check [rule semantics](triggers62.md) and silent-period limits before arming. This example looks for a subsequent repeated address claim. A normal discovery request may produce one. The [separate approved physical output workflow](../MCP_OUTPUT.md) is unchanged.

## Boundaries and verification

Run `.\build\Test-Mcp.ps1 -ValidateSchemas` and `.\build\Test-McpDesktop.ps1` from the application directory. The latter creates its own isolated fixtures and exercises the packaged server over standard I/O as well as a local desktop bridge. The automated test checks correlation, the healthy comparison, the display, both alarm pulses, media references, submission and redacted HTML. No real equipment or external model is needed.
