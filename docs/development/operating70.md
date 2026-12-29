# Preview 70 · Recurring faults and operating conditions

Open **Tools → Search recording history…**, build an index from closed recordings, then choose **Recurring faults & conditions…**. This read-only analysis uses the indexed recordings. Saving a reference is a separate, local action. The review does not open a receiver, move an active replay cursor, transmit or grant access to files.

## Review a repeated event

1. **Recurring faults** checks the full index in the background. Select one recording or enable **UTC interval** to narrow the scope. Both displayed seconds are included. Changing the recording resets the dates to the new recording’s bounds.
2. **Minimum occurrences** defaults to two. The count includes repetitions within one file. Use one to include single observations, for example when reviewing a single demonstration recording. Choose **Find patterns** again after changing scope.
3. Read the separate event and file counts, first and last times, uncertainty and coverage. The first evidence column helps distinguish signals with similar findings. **Filter results** matches findings, networks, signal keys and retained example descriptions. It filters the visible results without changing the scan.
4. Choose a row, then choose an **Example** and **Evidence**. The report retains up to eight examples per pattern. The selected example explains what changed, an alternative interpretation and a next check. Choose **Open packet** or double-click the row to return that original packet to history. The lookup verifies the source against the index.
5. Check clock alignment, capture gaps and changes in network names or addresses before identifying a device across files. The findings are hypotheses. The absence of a match does not establish that equipment is healthy.

![Recurring faults and packet evidence across three recordings](../screenshots/preview70-faults.png)

## Build a reference library

Use one local folder per vessel. The library stores ordinary [vessel baseline](baselines64.md) files. A condition called `Cruising` uses `Cruising.baseline.json`. Existing profiles with this extension appear when opening the folder. The app reads the selected file on comparison. Reopen the folder to refresh the list.

1. Choose **Operating conditions** and **Choose library…**. Select a folder on a local drive. Redirected directories, network drives and linked profile files are excluded.
2. Select a recording and, if needed, a shorter UTC interval where the equipment is known to be healthy. The operator identifies the actual operating condition. A voltage change or RPM increase alone does not establish vessel state.
3. Choose a suggested condition or type a new one. Suggestions include shore power connected, battery operation, engine starting, engine idling, cruising, generator running, heavy electrical load and battery charging. For a particular vessel, a useful custom label might be `Port engine idle with thruster load`.
4. Choose **Save reference…**, verify the source and condition, then confirm. The library creates a new file and refuses to replace an existing reference. Use a distinct name to keep a revision. The folder holds up to 128 profiles. Names use 1–80 valid Windows filename characters. Each file has an 8 MiB limit. Treat files as private because they contain device identifiers, firmware, network labels and telemetry summaries.
5. For a test, select another recording and comparable UTC duration in the same operating condition. Select the corresponding saved condition and **Compare**. Switching conditions clears previous results. Choose **Compare** after switching to run the new comparison.

![Compare signals with a selected operating condition](../screenshots/preview70-conditions.png)

## Interpret the comparison

**Changes** use the existing vessel comparison rules for inputs, activity, identities, first and last observation order, timing and signal ranges. **Matched signals** includes comparable numeric channels even if no rule fired. The match requires identical network label, protocol, source, metric, field identity and unit. Counts appear in parentheses. A matched key does not prove that the physical transmitter is unchanged. Check identity and address claims first. Select a channel and inspect its minimum or maximum in **Evidence**. Only the selected recording has packet links. Missing observations can lack a packet to open.

**Filter results** can isolate a field such as `battery.voltage` or an input such as `Bridge`. Filtering does not alter saved reference content. The entire selected interval across all available networks contributes to the reference.

Each comparison decodes a bounded slice of one indexed recording in a separate decoder. The scan limits are 100,000 packets, 300,000 decoded values and about 48 MiB of packet storage. Choose a shorter interval when coverage is limited. The library declines to create a reference from a partial slice, including gaps or rejected packets. Existing partial references and incomplete comparison windows are flagged. Clock uncertainty is also flagged. A short interval can suppress absence checks. The change report holds up to 256 findings. Matched numeric ranges describe observed samples and are not equipment safety limits.

## Verification

`OperatingTests` creates three synthetic recordings, two with the same supply event on different dates. It checks UTC selection, cancellation, profile naming, collision prevention, incomplete references, protocol isolation, range evidence and equivalence of the reused snapshot. The off-screen WinForms tests switch conditions, save a custom profile, select an example, filter matched signals and open packets from both review modes. They use generated files under the isolated test output. Run them with both normal Windows scaling and `--logical-dpi`.
