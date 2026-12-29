# Preview 71 · Check the response of an instrument panel

The [procedure guide](procedures71.md) describes replay filters, CAN edits, timing limits and local output review. This walkthrough checks a generated battery voltage drop against independently recorded panel and sound samples. It works without a camera, microphone, CAN adapter or physical transmission.

## Walk through the incident

1. Open the packaged `Boat-investigation/Incident.marine` recording with its companion media files. Pause at the start. Keep the original media beside the recording. A bus-only export lacks camera and microphone evidence.
2. Open **Tools → Equipment tests… → Workshop procedure…** and choose **Panel example**. It uses the generated incident as the stimulus with the `Bridge` network and `pgn=127508` filter. The selected recording in the main window remains the response source.
3. Choose **Rehearse**. The supply falls to 9.2 V at 12 seconds and recovers to 12.6 V at 14.5 seconds. The voltage checks can pass. Media checks remain inconclusive during rehearsal. No device opens and no frames are transmitted.
4. Select **Check camera / mic** to use existing local media, then **Check from cursor**. The example expects a digit reading and lamp change, an 880 Hz tone, the dial returning to 12.6 V, the lamp going out and a quiet period. Check the shown delays against the start of each individual window. The packaged incident models a 200 ms delay before the digit change and 300 ms before the lamp and sound.
5. Select a row to see the timestamp and sequence of a detected change. Camera and audio sequence numbers belong to their respective tracks. A successful quiet window has no pulse to point to. **Save results…** creates a private result file. **Add to report** attaches the current findings to the service report once. Generated incident runs retain the simulation label even when checking separately recorded observations.

![Eight recorded checks of a voltage display, lamp and alarm](../screenshots/preview71-procedure.png)

## Set up another panel

Choose a preset in Equipment tests and edit the sequence before entering the procedure. **Use current steps** replaces the procedure with those steps. Choose **Replay settings…** to use the selected replay source as the stimulus while retaining existing checks. Choose an input network and a duration long enough for those checks. **Choose file…** supplies a separate stimulus without switching the observation workspace. Changing the procedure or source clears any prepared output and previous results.

- **+ Signal** can fill the exact network, metric, unit and signal identifier from a decoded bus reading. Verify these identifiers on the response instrument. A sender can differ from the receiver. A value target means the observation reached the requested tolerance at least once within the window.
- **+ Camera** takes a [saved panel calibration](panel65.md) or an example region. Regions use original camera pixels. Check alignment and lighting before each run. Lamp targets use one for on, zero for off and zero tolerance. Brightness and display regions report normalized brightness. A camera sample must be reliable with at least 70% confidence to establish a match.
- **+ Sound** tests a minimum peak with an optional frequency within 25 Hz. Specify seconds as milliseconds. Use a quiet lead and tail around the expected sound so at least one full pulse can be distinguished. The peak is normalized to the recording level. A frequency match alone cannot identify the device that produced it.
- Double-click a check to adjust its target, deadline, source or note. **Edit JSON…** provides the full portable definition. Use **Save as…** for a new file. Selecting a source, checking local media and reviewing output are separate actions when opening a saved definition.

## Observe without changing the network

**Observe live** uses an already connected receiver and starts the clock when selected. Provide the stimulus independently. To include a camera or microphone, start the local preview before opening the procedure, then explicitly select **Check camera / mic**. The procedure retains only the relevant preview intervals in memory for this observation, up to 64 MiB. Stopping media ends access. This action never grants an MCP client access. For long tests, use a synchronized recording and **Check from cursor**.

Missing tracks, failed calibration, gaps, unreliable readings and incomplete coverage can give inconclusive results. Audio uses whole 100 ms blocks. A clipped or partial pulse cannot establish the expected sound. Quiet checks need complete blocks covering the requested interval. If the check window cuts across blocks, align its start and end with the recording or review the source manually.

**Review output…** becomes available after rehearsal and opens the separate local output controls. The observation buttons never arm transmission. Output review is a separate operation from response checking. For a repeatable comparison, record the response with a separate input, pause at the stimulus start and check from that cursor. Review the real schedule if output pacing changed. Neither the rehearsal nor a matching instrument reading proves the physical stimulus was delivered.

`ProcedureWindowTests` uses generated recordings, an in-memory sample source and off-screen WinForms. It checks full and incomplete media, revoked access, calibration errors, audible and silent periods, simulation labels, staged control availability, report insertion and stale result clearing. It makes no transmission and opens no capture hardware.
