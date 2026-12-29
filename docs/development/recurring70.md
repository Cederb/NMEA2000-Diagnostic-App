# Preview 70 · Recurring faults

## Investigate a repeated problem

1. Open **Tools → Search recording history…**, choose the completed `.marine` files or the watch folder and let the [history scan](history68.md) finish.
2. Open **Recurring faults & conditions…** and choose **Recurring faults**. Leave the recording selector on all files to look for repetition across sessions. A UTC interval restricts both the events and the evidence available to the detectors.
3. Choose **Minimum occurrences** and **Find patterns**. The default is two. Select one to investigate the single fault in the boat example. Filter by network, signal or finding.
4. Select **Supply drops near other events**. In the example the battery signal falls at 12 seconds, an alert follows and heading traffic resumes after a repeated address claim. Inspect each occurrence and its supporting packets with **Open packet**.
5. Check clock quality, interruptions, circuit layout and source identity. Compare a healthy run under similar load and equipment settings. The observations describe timing. They cannot establish why a device behaved as it did.

## Reading the findings

| Finding | Detection rule | Check next |
| --- | --- | --- |
| Supply drop | Confirmed battery, electrical or alternator voltage falls by at least 1 V and 10% within one second. A three-second holdoff suppresses duplicate falls on that source. | Compare with an independent supply measurement at the equipment and check the wiring. |
| Supply drop near other events | A repeated NAME within ten seconds, a heading pause starting near the drop and resuming within ten seconds, or an active alert within three seconds. A preceding alert up to 250 ms earlier can also match. | Confirm a shared circuit and timing. A request can cause a new claim and unrelated loads can switch simultaneously. |
| Events near an RPM rise | An observed speed of 0–50 rpm followed within three seconds by at least 300 rpm, near a voltage fall, repeated claim, heading pause or alert. Up to three seconds of preceding context are considered. | Check starter state. An engine start is one possible explanation. |
| Heading pause | PGN 127250 from one address resumes after at least one second and four expected periods, following five consistent intervals. | Confirm the configured transmission interval and receiver health. |
| Possible gateway loss | A serial heading stream pauses while at least three native heading updates continue. The pair must have six preceding agreements within 1°, changing by over 0.5° with matching reference. | Confirm mapping and filters. Two instruments can agree without a gateway relationship. |
| Comparable readings disagree | Three consecutive pairs differ by over 15° in heading or 100 rpm. Pairing uses observations up to 300 ms apart, matching units and heading references. Angular differences wrap at north. | Check that the sensors refer to the same equipment. |
| Separation increases | At least six pairs over five seconds, with separation increasing in at least 75% of steps and growing by more than the disagreement threshold. A trend window restarts after 60 seconds. | Inspect timestamps, calibration and operating conditions. |
| Repeated claim | A valid, nonzero 64-bit NAME appears again on the same input. | Check requests, address arbitration and startup traffic. |
| Alert indications | The first observed active status or a further indication after five seconds without an active observation. | Check whether the flag stayed asserted. Silence can hide transitions. |

## Boundaries and evidence

- Each recording has its own timeline. A capture gap, operator stop, rejected packet or observed address reassignment breaks comparisons. This conservative rule can miss a relationship when an unrelated input was interrupted.
- Counts combine matching signatures, including network, protocol, source and instance when present, observed NAME when available, and kinds of nearby observations. A recurring signature does not establish that the same physical equipment was involved. Check for renamed inputs or reused addresses. The first and last times are UTC.
- The result tracks examined rows, gaps, uncertain times, decoder rejects and limited coverage. Any time uncertainty in a contributing recording conservatively lowers confidence, even if the uncertain row lies outside the selected interval. Observations from a resumed decoder scan can also have limited context.
- The index provides a recording identifier, network, sequence, UTC and original part and byte offset for every retained evidence point. Open the original recording to inspect raw data. Files moved or edited after indexing require a new scan. Search metadata can include sensitive identifiers and readings.
- Analysis reads bounded index pages and accepts cancellation between pages and during decoding. It retains up to 256 finding groups, eight examples per group, 1,024 sources, 128 comparison pairs with at most eight partners per source, 128 pending event windows and 256 recent event markers. A limited flag identifies exhausted analysis budgets. Narrow the interval when necessary.
- The synthetic `RecurringTests` cover two distinct recordings of the same disturbance, isolated gateway loss, drift and disagreement, an RPM rise, interruption boundaries, time uncertainty, packet lookup and cancellation. The tests do not exercise installed equipment.
