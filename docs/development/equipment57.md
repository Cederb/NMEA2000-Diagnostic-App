# Equipment test sequences

Open **Tools → Equipment tests…**. This window can run a virtual sequence or evaluate packets already available to the desktop. It does not open an adapter, start a camera, start a recording or send a command to equipment.

## Try a complete sequence

1. Choose **Engine panel** and **Use preset**. The seven steps exercise stopped and idle speeds, a ramp to 3,000 rpm, temperature and oil warnings, missing updates and recovery. Each step lasts three seconds.
2. Select **Run simulation**. The existing bench encoder produces a timed virtual packet stream. A separate Marine decoder reads those packets. The ramp should first reach its target about 2,900 ms into its step. Change **By (ms)** on that row to 1,000 and run again to see a missed deadline.
3. Try **Navigation & wind**, **Power & tanks** or **J1939 engine**. **Use preset** replaces the editor. Save your changes first with **Save as…**. A sequence JSON stores the steps, tolerances, deadlines and notes. Other connections, device access and recordings remain separate.
4. Choose **Save virtual trace…** to make a new `.marine` recording. Open it for timeline inspection. Startup management packets are omitted. Leading and trailing silent periods have no packet timestamps, so the file can end before the final test deadline. The evaluator marks truncated windows inconclusive.

A simulation pass checks virtual encoding and decoding. Actual display accuracy, warning lamps, audible alarms and communication-loss behavior require independent observations. To review a saved trace for bench output, use [Active output](../ACTIVE_OUTPUT.md) with its existing connection, filtering and local approval steps.

## Configure the test

Each row emits one simulated stimulus. **Time (s)** sets the duration. **By (ms)** sets the response window from step start, ending before that many milliseconds so a packet from the next step cannot satisfy this one. Hold **Start** constant by leaving **End** blank. Ramps are supported for RPM, navigation, wind, depth, battery voltage and tank level. A heading ramp follows the short arc across north. For a quiet interval, clear both value fields and choose `silence`.

| Rule | Meaning |
| --- | --- |
| `value` | Reach the expected response within the absolute tolerance at least once. This does not check stability for the whole interval. Use the response signal's unit. |
| `alarm` or `clear` | Observe a valid alarm or limit state active or clear. Choose an appropriate alarm-capable signal. Warning flag stimulus values are 1 for active and 0 for clear. |
| `silence` | Expect no updates for that signal during the window. An established signal and subsequent evidence on the same input are required for an observed silence pass. |
| `manual` | Await a visual observation. Select the result and choose **Observe manually…** to record whether it meets the expectation and describe the evidence. |

The virtual generator supports NMEA 2000 engine speed, oil pressure, coolant temperature, warning flags, heading, apparent wind angle and speed, depth, battery voltage and tank level, plus J1939 engine speed. Use the [test bench](../TEST_BENCH.md) for concurrent fields and custom CAN layouts. Sequences accept 1–24 steps, each 1–60 seconds, up to 180 seconds total.

## Check independent responses

- **Check from cursor** starts at the current replay time and reads forward without moving playback. Pause at a known event first. **View on timeline** moves the main replay cursor to the selected response, or to the step start for a missing or manual response. Review any synchronized video and audio there.
- **Observe live** starts now. Supply the stimulus independently. The operator must already have connected the input. **Cancel** stops this observation only. The main window remains available to monitor the session. A background change to the input, loss of display packets or a stopped receiver interrupts the check.
- **Passive response** can match the metric of each stimulus across protocols, or use one explicitly selected current signal for every step. Choose a specific response if multiple sources report the same metric. A passive check can evaluate a different bus from the simulated stimulus, for example an NMEA 0183 heading corresponding to NMEA 2000 heading. It does not establish that the stimulus occurred, nor that it caused the response. Delay is measured from the operator's step start on the host UTC timeline.
- **Add to report** copies the displayed results to the current session's service report once. Complete manual observations before adding the result. Simulation results retain their origin. Report notes and equipment identifiers can be sensitive.

The evaluator processes up to 12,000 packets per sequence. Shorten the interval or choose one response signal to restrict the network. Missing observations, incomplete windows, ambiguous sources, capture gaps and rejected packets can yield **Inconclusive**. Use **Timeline…** and Traffic to investigate. The [MCP guide](../MCP.md) describes the corresponding agent workflow.
