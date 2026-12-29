# Preview 68 · Search recording history

Open **Tools → Search recording history…**. Use **Choose recordings…** for one or more original `.marine` files, **Current recording** for the selected file, or **Watch folder…** for completed continuous segments. Pick the base name once per recording. Keep its parts and `.index.json` beside it. Incomplete recordings need recovery to a separate file before indexing.

## Find a recurring supply problem

1. Choose the healthy and incident recordings from the generated boat investigation example. Let the scan finish. **Cancel** leaves complete index pages available for the next scan of the same files.
2. Select the `Bridge` input and `metric:battery.voltage` with unit `V`. Choose **Below** and enter 10.5. Leave time limits clear for the whole selection.
3. Choose **Search**. The incident has 25 low-voltage readings starting at 12 seconds. Select **First per episode** with separation 1,000 ms to return the first reading of the excursion.
4. To check for missing headings, clear the numeric filter and choose `pgn:127250`. Select **Resumed after silence** with 1,000 ms. The recovered heading packet arrives 16.3 seconds into the incident. A sender that never resumes has no recovery packet.
5. Select an observation and choose **Open at packet**. Keep the UTC, recording identity, network and sequence together. Sequence numbers can repeat across inputs or recordings.

![One voltage excursion across two recordings](../screenshots/preview68-history.png)

## What the index measures

| Stream | Meaning |
| --- | --- |
| All packets | Each original row once, including boundaries. |
| `pgn:127250`, `can:…`, `sentence:IIHDT`, `protocol:…` | PGN, raw CAN identifier, NMEA 0183 sentence or protocol family. A multi-frame PGN has several frames. |
| `claim` | PGN 60928 on NMEA 2000 or J1939. An address claim alone cannot prove a device restart. |
| `gap` and `stop` | Reported interruption and intentional stop. A boundary breaks pending episode and pause comparisons. |
| `metric:engine.rpm` | A freshly decoded, valid and confirmed numeric observation. Numeric comparisons use the selected unit and strict above or below limits. |
| `alarm:…` | Observed alarm flags from the decoder. Check the original packet to interpret the state. |

The engine records counts, first and last UTC and numeric minima and maxima per recording, network, protocol, key and unit. It compares times within a network and source address where available. First-per-episode suppresses repeated matches until a gap in observations of at least the selected duration or a reading outside the requested range. Resumed-after-silence uses elapsed UTC between consecutive matching observations. Each recording starts a separate history. Select the same source, metric and operating conditions before interpreting timing. Serial senders without separate addresses can share an input. An interruption marker is distinct from a delayed delivery, an unavailable decoded field or an instrument fault.

## Coverage, privacy and limits

- Results use selected recording order, then UTC. They retain the original one-based part number and byte offset. The index checks part lengths and source digests on build, verifies the source stamps again on queries and checks original page bytes when opening evidence. A changed input requires a new scan. Search never writes to the selected recordings.
- The private local cache contains network labels, timing, identifiers and decoded numeric values. Locations can be sensitive. Store it on a trusted device. Audio and images remain in their original media companions.
- Independent compressed pages hold up to 8,192 rows, 4 MiB of source bytes or 65,536 derived measurements. Finalized pages survive an interruption. On a continued scan the engine replays recent context from the preceding two pages. A limited flag warns about possible missing historical decoder state or an exceptionally dense packet. Inspect the original recording for context-sensitive results. Cache identity includes the application and decoder version.
- Each build accepts up to 4,096 distinct recording identities, 64 MiB combined manifest metadata, 65,536 pages and streams, 512,000 page summaries and 16 GiB of index data. It reserves free disk space. This bounds a selection. Older caches remain separate. Use smaller selections when reaching a limit.
- Reopening an existing index still verifies source bytes. Searches use the page summaries to skip nonmatching time ranges and extrema. Pages with up to 256 streams also store exact counts for numeric channels with up to eight distinct values. This speeds up deep pagination across sparse alerts. Dense channels, partial time windows and episode searches read the underlying observations whenever counts alone are insufficient. Cancellation is checked between pages and during decoding. Interrupted scans preserve completed pages. A search spanning severely skewed clocks can require a narrower time interval or one network.
- The synthetic examples verify the implementation. They cannot establish sustained throughput, media clock precision or actual recorder uptime on a specific vessel.

## Reproduce the load check

The ordinary tests include `HistoryIndexTests`. The optional generator writes seven days of synthetic UTC data to an isolated build output directory. It uses repeated NMEA 2000 heading and battery values, a J1939 engine lane and periodic voltage excursions. The test records cold and cached timing, working set and query latencies in `history-benchmark\results.json`. Repeated payloads exercise the bounded native measurement cache. Real traffic with changing payloads and transport assembly can take longer. This accelerated check does not simulate seven days of computer uptime.

After compiling the full test runner, set `$runner` to its `Runner.dll` path. Launch a new PowerShell session in the inner application directory. The explicit variable keeps the generator out of normal load runs.

```powershell
$env:NMEA_HISTORY_BENCH_ROWS='350000'
$output=Join-Path '.build\history68' ([guid]::NewGuid().ToString('N'))
& "$env:ProgramFiles\dotnet\dotnet.exe" $runner $output --load --suite=HistoryIndexLoadTests
```

Use `100000000` only with adequate disk and time available. The tool checks estimated free space before creating the archives. Each run needs a fresh output directory. To reuse a previously generated set of the same size, set `$env:NMEA_HISTORY_BENCH_REUSE` to the original `history-benchmark` directory containing `Day-1.marine` through `Day-7.marine` inside `.build`. The next run builds an independent index and omits generation time.
