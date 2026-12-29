# Preview 63 · Investigate intermittent faults

Open **Tools → Investigate faults…** with an active input or a recording. The window scans a snapshot independently of playback. Choose **Recent live packets**, the whole recording, or an interval centered on the current replay position and select **Analyze**. To refresh after more data arrives, analyze again.

Select **Possible faults** and review each observation, its alternative explanation and suggested follow-up. A packet reference carries UTC time, network and sequence. Select evidence and choose **Locate on timeline** during replay to inspect the original recording. Use the same time to review camera and microphone evidence when available.

## An example investigation

In the generated fault example, the battery input falls from 12.6 to 9.2 V at 12 seconds. A warning appears, a periodic heading stream pauses, and the same device NAME announces itself again. Heading updates resume. Verify the packet references and the later clear indication. These observations support investigating the supply. They cannot establish whether the measured battery powers the affected device or prove that it restarted.

**High** indicates direct packet evidence such as an active status or two different NAME values claiming the same address. **Moderate** indicates a measured change with corroborating evidence or an established comparison rule. **Low** flags a possibility worth checking. Confidence applies to the observation. It is a qualitative assessment. The analyzer leaves cause and any physical repair decision to independent verification.

## How to interpret the checks

| Check | Evidence used | Limits |
| --- | --- | --- |
| Supply disturbance | A battery or alternator voltage drops at least 1 V and 10% between readings at most a second apart. Look for an expected update missed within 1.5 s, an alert within 2 s or a repeat claim within 8 s. | Events can involve different circuits or clocks. Confirm a shared supply before attributing a reset. |
| Stream pause or silence | For selected periodic PGNs, look for a delay of at least four median periods and 500 ms after four regular intervals. The next packet of the same stream confirms resumed traffic. End-of-recording silence requires continuing traffic on the same input. | A mode change, different sender address, filtering or a changing reporting rate can give the same result. |
| Repeated claim or address conflict | A NAME reappears on the same network or two different NAME values claim a common address within ten seconds. | Discovery requests and ordinary negotiation can produce the same traffic. |
| Source or gateway disagreement | Configured links take precedence with their own skew and tolerance. Inferred candidates use compatible metric, unit and reference and require three disagreements within 250 ms of their paired readings. | Verify that the paired inputs represent the same equipment. Independent engines or sensors can report different values legitimately. |
| Drift or implausible value | A growing difference across at least six pairs over five seconds, or a value outside the supported physical range for latitude, longitude, state of charge or engine speed. | Check scaling, signedness, reference frame and decoder assumptions. |
| Uneven timing | At least twelve intervals excluding long outages. Compare the 10th and 90th percentiles against half the median period. | Host delivery and gateway buffering can affect timestamps. |
| High traffic | Estimate an extended classic CAN frame cost before stuffing. Report a busy UTC second with at least 900 ms of observed span and at least 70% estimated utilization. | Uses the stored nominal rate, or 250 kbit/s for NMEA 2000 if absent. This is a screening estimate. It excludes FD frames. |
| Alarm and recovery | A valid reading reports an alarm or limit. A later clear on the same signal establishes an observed transition. | The first observed status may already be active at the start. Clearing an alarm may reflect acknowledgement. |

## Coverage and privacy

Live analysis uses up to 4,096 retained packets. A recording scan has limits of 100,000 packets, about 300,000 decoded readings and 48 MiB of estimated packet storage. If clipped, repeat the scan on a shorter interval. Gaps, decoder rejection and operator stops split the evidence into separate segments. Time uncertainty lowers confidence in timing-dependent results. Missing findings cannot establish a healthy installation.

Each analysis returns up to 64 findings, four per category, with up to eight references per finding. Candidate comparisons use at most eight source series per quantity. The analysis does not alter a recording, change a link, transmit or start any capture. Local observations and evidence can contain network labels, equipment identifiers and measurements. Review private details before sharing.

`FaultCorrelationTests` compares the generated healthy and faulty sessions, checks packet references and interrupted evidence, verifies angle wrapping, configured links, incompatible measurements, timing jitter, bus load and cancellation. The tests use no physical devices.
