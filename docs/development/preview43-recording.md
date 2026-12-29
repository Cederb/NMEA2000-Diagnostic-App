# Preview 43 · Recording integrity and continuous replay

[Workspace](../VESSEL_WORKSPACE.md) · [Interface plan](previews-43-50-interface.md) · [Writer](../../src/Replay/MarineWriter.cs) · [Replay](../../src/Replay/MarinePageIndex.cs)

## Record a session

1. Choose **Connect & record…** and select a new `.marine` destination. The app creates the first data file and reserves an index before starting the receiver. **Start recording…** during live monitoring begins at each active receiver's next acquisition boundary.
2. Check both the input status and the saved count. A ready file can contain zero data packets. A quiet or interrupted input can leave the file open. The scope includes all live inputs and any connected later. Display filters, selected rows and frozen views never restrict the recording.
3. Choose **Stop recording** to close the file and keep monitoring. The writer drains the accepted queue through each input's cutoff. **Disconnect & save** stops the last receiver and includes its final events. Wait for the outcome before moving files. On several inputs, disconnecting one leaves the others running.
4. Open **Recordings** to inspect the outcome and replay. If an interruption occurred, review its position before relying on that interval. A successful close confirms completion of software writes. Gaps upstream of the adapter can remain undetectable.

**Saved** counts data packets after a successful stream flush. Pending packets are still queued or being written. A valid raw packet counts even if its decoder later rejects it. Operator stops, receiver error markers and backlog notices do not increase the count. The writer separately tracks unresolved writes after failure. The app reports an incomplete recording when a write, final flush, close or index update fails. A prior saved count alone cannot guarantee survival of power loss.

The estimated time left uses available space on the recording volume and recent bytes per second. It needs ongoing traffic to be useful and can be unavailable on some volumes. Low-space guidance starts around 15 minutes, with a stronger warning at 5 minutes. Free space can change independently of the app. Rotation does not free any disk space.

## Keep the set together

If you chose `Helm.marine`, the recording directory can contain the following files.

| File | Purpose |
| --- | --- |
| `Helm.marine` | First part, with one JSON record per line |
| `Helm.part00002.marine`, `Helm.part00003.marine`, … | Additional parts created before the next record would exceed 500,000 rows or 255 MiB per file |
| `Helm.marine.index.json` | Version 1 manifest, created for single-part sessions too |

Keep the exact filenames together when moving or copying a session. Open the **first** data file for continuous playback. An individual numbered part can be inspected separately, with decoding starting at that part. A reader that understands only legacy JSON lines sees only the selected data file. The index and data may contain vessel identifiers, network names and private measurements. Keep them private.

The manifest includes a run identifier, creation and completion times, recovery flag, relative filenames, byte and row counts, data and gap counts, UTC limits, per-input sequence ranges and a SHA-256 digest for each sealed part. Digests detect accidental changes. They provide no authentication of the source. The app checkpoints open metadata periodically and at part boundaries. It writes an adjacent temporary file and replaces the previous index. A successful final update includes the close time. Existing data files and conflicting part names are never overwritten. The index supports up to 10,000 parts or 64 MiB of metadata.

## Recover after interruption

- If storage fails, preserve the original files. Choose a new writable destination for any continuing capture. Treat the interval between files as unobserved.
- In **Recordings**, select the damaged session and choose **Recover a copy…**. Select a new `.marine` destination. This creates a separate run and preserves the source. Keep every remaining part and the original index available. A missing first part can still be handled if its index survives.
- Recovery reads valid ranges, skips missing parts, rejects altered full-length parts whose digest fails, and keeps parseable rows from a truncated tail. It inserts interruption markers where possible and adjusts a recovered sequence only when necessary to preserve ordering. The recovered copy has its own identity and a recovery label. Review its timeline before using it as evidence.
- A malformed index or unsafe path is rejected. For an unavailable index, individual intact files can be opened as standalone captures from a separate working copy. Standalone legacy files have **Unknown** completion quality. The app cannot infer that all parts survived from one file.

## Export a private raw copy

`MarineArchive.Export` validates the source and writes a new `.marine` set in replay order with fresh identity. It preserves packet bytes, sequence numbers, timestamps, labels and markers. Part boundaries and JSON formatting can change. Notes and other local library preferences stay separate. This copy contains private evidence, including any locations or device identifiers carried in the original data. Use a reviewed, redacted report when raw evidence should stay private.

Choose a new destination. A source with a damaged index or failing content check must first be recovered. Cancelling an export or recovery after writing begins leaves any created set marked incomplete. The original remains unchanged.

## Integration notes

- The receiver calls `MarineWriter.Offer` at acquisition, independently of the 8,192-entry display queue. An overloaded display can lose readings while the file remains complete. The writer queue holds up to 16,384 records. An overloaded writer records per-input loss notices in order, including a terminal notice if an input stops before its next successful enqueue. `Append` is the backpressure path for finite exports and recovery.
- `SetRecorder(null)` serializes against the receiver enqueue point. After detaching all producers, await `FinishAsync()`. Completion can fail even after the last batch was flushed. Use `Progress` for current accepted, flushed, pending, dropped and unconfirmed counts. Operator markers are forwarded explicitly at disconnect.
- `MarineArchive.Inspect` verifies structural metadata and part lengths for a library listing. `FleetReplay.Open` checks the complete set, content digests and per-input order, then reads bounded pages when needed. It merges inputs by UTC, keeps decoder state across parts and rebuilds sequentially on backward seek. Opening and long seeks take time proportional to the recording. Run them off the UI thread and pass a cancellation token.
- `MarineArchive.Events` returns the first 4,096 interruption and operator events in playback order. `MarineArchive.Recover` exports a fresh set. Legacy CSV, text and unindexed JSON recordings retain their existing 256 MiB per-file and 500,000 total-row import limits. The virtual bench also requires a selection within 500,000 rows. The workspace accepts up to 16 distinct inputs.

## Automated coverage

[Archive tests](../../tests/Replay/MarineArchiveTests.cs) cover six-network replay equivalence at part boundaries, timed seek, count and byte rotation, invalid paths, interrupted and stale indexes, missing parts, truncation, duplicate destinations, writer overflow, failed writes and failed finalization. They compare legacy CSV, NMEA text and standalone raw serial playback against the previous merge behavior. The optional load suite writes and replays 500,011 packets across the real count threshold and checks rewind.

[Receiver boundary tests](../../tests/Integration/MarineBoundaryTests.cs) use local TCP loopback and hold the display queue undrained. The first file includes 10,000 packets. The next 50 arrive after the cutoff. The following file receives exactly the next 200. This is a simulated load and queue-boundary test. Hardware operation and long-duration onboard validation remain pending.

## Preview 50 storage performance sample

Run `.\build\Test-MarineStorage.ps1` from the repository root to reproduce the [standalone probe](../../build/StorageProbe/MarineStorageProfileTests.cs). The script builds a private test runner and retains the captures and CSV measurements under `.build\storage-profile`. No adapter, port or external service is opened.

The reference run used an AMD Ryzen 9 5900HX with 16 logical processors, Windows build 26300, SDK 11.0.101 and runtime 11.0.1. Each profile generated 60 seconds of timestamped NMEA 2000 heading frames. The first four supplied 100 ms of traffic in each 10 ms burst. The last supplied 10 ms in each 10 ms burst, splitting traffic across two inputs in a 5:3 ratio. A reduced 50,000-row limit on the last profile exercised two rotations within one minute.

| Profile | Saved | Parts | Write and close | Finalization | Peak pending | Peak working set | Process CPU | p95 progress read |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 100 packets/s, 10× | 6,000 | 1 | 6.021 s | 19.14 ms | 80 | 48.0 MiB | 1.27 s | 2.40 µs |
| 500 packets/s, 10× | 30,000 | 1 | 6.014 s | 8.44 ms | 272 | 58.2 MiB | 0.55 s | 0.80 µs |
| 1,000 packets/s, 10× | 60,000 | 1 | 6.024 s | 10.19 ms | 500 | 62.0 MiB | 0.61 s | 0.90 µs |
| 2,000 packets/s, 10× | 120,000 | 1 | 6.018 s | 9.58 ms | 400 | 60.7 MiB | 0.56 s | 1.40 µs |
| 2,000 packets/s, real time | 120,000 | 3 | 60.020 s | 7.03 ms | 80 | 58.6 MiB | 3.03 s | 1.10 µs |

All 336,000 packets were saved and replayed with matching timestamps and per-input sequences. No packets were missing, dropped or left pending. The separate default-limit test crossed 500,000 rows, writing 500,011 packets in two parts totaling 109,835,314 bytes.

Peak pending is sampled after each burst and includes unflushed records. Working set is sampled every 100 ms. Process CPU is cumulative processor time during capture. The progress read measurement covers the writer's snapshot getter only. These numbers characterize this storage path on this machine. UI responsiveness, real driver behavior, disk exhaustion under production traffic and sustained operation onboard need separate validation.
