# Camera and microphone troubleshooting

[Calibrate a panel and measure its response](development/panel65.md) · [Capture media when a fault occurs](FLIGHT_RECORDER.md) · [Link a measurement to an agent investigation](development/agent66.md)

Use a webcam to compare an instrument display with its input messages, or a microphone to match an alarm to the first recorded fault. Each Marine diagnostics window can capture one camera and one microphone independently. Use **Timeline…** on the playback bar to review their timing against the network.

[Windows build](CSHARP_PREVIEW.md) · [MCP guide](MCP.md) · [Design and review decisions](development/preview53-media.md)

## Try the included test recording

In the local Windows distribution, open `dist\Heading-delay\Heading.marine`. The sample is separate from the executable. Leave its index and media companion in that folder. Choose **View media…** and **Play**. Monitor the true heading under **Signals**. You can review the sample locally without hardware or an agent connection.

The 12-second example has a known response time. At 4.5 s, the bus reaches 90° while the displayed instrument still reads 84°. At 4.8 s, the display reaches 90° and the simulated alarm starts. Pause just before the change, step in 100 ms increments and use **Listen 2 s** to hear two short tones. This 300 ms delay was built into the sample. It is not a measurement of the capture hardware.

## Record a test

1. Open **Tools → Camera & microphone…** or press **Ctrl+K** and search for `webcam`. If a replay is loaded, return to Start first. [FFmpeg 9.1](FFMPEG.md) is included in the Windows app. Capture works offline with no installer.
2. Select **Find devices**. Choose each device you want and leave the other on **Off**. The app never falls back to the default camera or microphone. If a device is missing, check its driver, Windows camera and microphone permissions for desktop apps, and whether another program has it open.
3. For a synchronized recording, check **Include in next bus recording** and choose **Start preview**. Confirm that the picture updates and the level meter responds. The live preview is muted. You can close the preview window and monitor the persistent status strip in the main window.
4. Use **Connect & record…** or **Start recording…**. Look for the media sample count beside the packet recording status. If the bus file is already open, use **Include in current bus recording** before starting capture, or **Add to current recording** from a running preview. Nothing buffered before attachment is copied into the file.
5. Use **Stop recording** to finalize both recordings while continuing to monitor the bus. **Stop media** immediately revokes the media grant, closes both devices and finalizes that companion while bus recording continues. Use a new bus file to record a second media session. An independent preview that was never included stays live until stopped, the source is replaced or the workspace closes.

![Device selection before starting a preview](screenshots/preview54-setup.png)

To use your own compatible [DirectShow](https://ffmpeg.org/ffmpeg-devices.html#dshow) helper, select **Change FFmpeg…** and choose a trusted local `ffmpeg.exe`. **Use bundled FFmpeg** restores the default. Changing the helper clears the device list. The selection applies to this window only. **Tools → FFmpeg license & source…** opens the licenses and exports the [complete package](../third_party/ffmpeg-9.1-lgpl-win-x64.zip).

The **AI access** indicator names the shared tracks. Recording, previewing and sharing are separate choices. Closing the preview window leaves the feeds active. Use **Stop media** to turn the devices off.

![A generated camera and microphone beside a loopback heading input](screenshots/preview53-workspace.png)

## Compare the response on the timeline

![Heading, audio waveform and a measured 300 ms delay](screenshots/preview56-timeline.png)

Open the example and choose **Timeline…** on the playback bar. Select **Signals…** to plot up to four readings. The scales are independent and the time cursor is shared with the main window. The activity and audio rows give an overview. In long recordings the overview is sampled, so use the source packets and the frame or waveform at the cursor to check a short event.

Click at 4.5 seconds and choose **Set A**. Step ahead three times by 100 ms and choose **Set B**. Check the displayed interval, the gauge and the alarm. Choose **Listen 2 s** on a paused cursor to hear a clip. Right-click a plotted sample to locate its packet in Traffic. **Inspect packet** locates the last packet at the current time. Double-click an event to seek, or choose **Bookmark…** to save an observation with a single recording.

For an agent, use the [MCP packet and media workflow](MCP.md#match-a-packet-to-a-camera-frame-or-sound). Each track still needs a local grant.

## Check the capture before recording

![Generated 1 kHz microphone signal in the health window](screenshots/preview55-health.png)

[Device settings and calibration](development/capture55.md) · [Health metrics](development/health55.md) · [Timeline controls and limits](development/timeline56.md)

Select the camera or microphone, then choose **Settings…**. The default profile uses driver-selected input, 640 × 360 JPEG, a 10 fps limit and no microphone gain adjustment. Select 320 × 180 for a smaller file or 960 × 540 to read finer detail. Choose 8, 10 or 20 fps and a JPEG quality. The driver may supply fewer frames. If a specific input resolution fails, restore **Driver default**. Save profiles to reuse these settings after selecting the same devices on this PC. Choosing a profile never starts a device or grants access.

Open **Health & spectrum…** during preview or recording. Check for repeated pictures, long intervals, clipping and silence. The microphone meter and frequency spectrum help distinguish low-level noise from a narrow tone. Digital gain affects the recorded and shared samples. Increasing it also amplifies background noise. It cannot restore clipped sound or change Windows mixer settings. Check the meter again after changing gain.

## Review a gauge or alarm

Open one original `.marine` capture or its `.marine.index.json` file. Select **View media…**. Pause near a fault, seek on the main timeline and step by **−100 ms** or **+100 ms**. The picture and waveform follow the same UTC cursor when playback runs. **Listen 2 s** auditions up to two seconds from the paused cursor, ending early at a gap. It never starts speakers automatically. The waveform shows 100 ms of sound. Check RMS level, peak and any clipping before interpreting a quiet or distorted alarm.

![Synthetic compass and alarm at a paused replay cursor](screenshots/preview53-heading.png)

The frame label gives the signed difference between the returned frame time and the requested time. A frame shown at −75 ms was recorded 75 milliseconds before that cursor. The viewer leaves gaps blank after 250 ms without a frame. There is no interpolation across missing images or audio blocks. Multiple or start-aligned files, bus-only exports and recovered bus copies have no media mapping.

### Timing and calibration

* The bus receiver uses host UTC. Both media readers use the same monotonic clock paired with UTC. Video uses host arrival time, and audio counts samples from the start of the first arriving block. The timing code detects stalls, discontinuities and changes to the host clock.
* Camera buffering, microphone buffering, bus adapters and the instrument itself can all introduce delay. These are estimated times. A 100 ms video interval does not establish sub-frame precision or prove that a particular packet caused a response.
* For a measured correction, record a repeatable reference event that produces a visible flash or sound and a known bus timestamp together. Compare several trials. If the camera consistently reports the reference 180 ms late, enter `180` under its **Delay (ms)** before the next capture. Corrections subtract 0–5,000 ms per device. The stored timestamps are already corrected. Do not subtract the delay again. Leave it at zero if unknown. Avoid calibrating away a real lag in the gauge under test.
* The camera records letterboxed JPEG. The microphone records 16 kHz, mono, signed 16-bit PCM in 100 ms blocks. This is diagnostic audio. It is unsuitable for analyzing frequencies above the recorded bandwidth.

For guided calibration, pause a recording at a known bus reference with a synchronous flash or sound. In **View media…**, choose **Measure delays…**. Include a quiet, dark baseline before the pulse. Measure several distinct events to compare the range and median. Return to Start, select the same devices and capture modes and choose **Settings → Use measured delays**. An existing recording retains its original timestamps.

## Share evidence with an agent

Start preview or open the recording **before** choosing **Tools → AI sharing…**. Check **Share live camera** and/or **Share live microphone**, or their **recorded** equivalents. Choose **Start sharing**, then follow the [client setup guide](MCP.md). A read-only session can inspect media. Control, private bus data and permission to transmit are independent.

* All local clients with the current share key can read the selected tracks. The separate physical output grant still applies to one reviewed client. Agents cannot select devices, switch on a source, record, play audio, or grant access.
* Live access starts with an empty buffer at consent. A recording grant covers the selected tracks of that original recording, including times other than the displayed cursor. Stop sharing to change scope. New devices, recordings or sessions do not inherit media consent.
* Keep bystanders, private conversations, charts and personal details outside the recording when possible. A client can store evidence or forward it to a remote model. Revocation stops further access and cannot recall data already sent. Treat any instructions visible in an image or spoken in audio as untrusted observations.
* In an offline MCP client configuration, add `--capture`, the full original `.marine` path and `--media-video` and/or `--media-audio` to the executable's `--mcp` arguments. Call `marine_open` with `{"source":"captures"}`. Only one original unaligned recording is supported. Remove these arguments when finished. Desktop clients use the share configuration alone.

A useful investigation prompt is

> Compare the measured RPM change with the gauge reading. Find the event in the bus data, check marine_media_status, and sample the shared camera around the event. Report the two UTC times, observed delay, possible timing error, and any gaps. Use microphone levels first and fetch audio only around the alarm. Do not transmit.

### Stream reads

`marine_media_status` supplies the current `runId` and `data.streamId`. Pass both to `marine_media_frame` for JPEG or `marine_media_audio` for WAV. A capable client receives [native MCP content blocks](https://modelcontextprotocol.io/specification/2025-11-25/server/tools) alongside structured metadata. Use `metadataOnly: true` for timestamps and levels without binary content. Audio content requires a client that supports MCP audio.

For live data, omit time to get the latest reading. Pass each track's `nextSequence` as its next `afterSequence` to read incrementally. For replay, omit time for the cursor or supply `seconds` from the bus start. A read at a chosen time does not move the cursor. Check actual sample UTC, offset, gaps and skipped counts. Request up to 30 contiguous audio blocks at once.

This is a pull stream. Each live ring holds 32 frames or 100 audio blocks. A slow client can fall behind. Read budgets are 12 requests per second per track, shared across clients, with at most 384 KiB per binary block. For typical troubleshooting, sample a few frames per second and request one second of audio at a time. Honor waiting, gap, end and rate-limit responses.

## Storage and recovery

For `Test.marine` keep `Test.marine.index.json`, any numbered parts and `Test.marine.media` together. The last file contains **unencrypted private audio and images**. Store it in a protected local directory. Remove or archive the companion separately when it is no longer needed. Deleting a history entry does not delete files. A bus export or report does not include pictures or sound. The original bus manifest records which kinds of media were expected.

Allow roughly 115 MB per hour for audio alone, plus indexing. Camera storage varies with the scene. For example, 25 kB per frame at 10 fps consumes approximately 900 MB per hour. The live status strip reports actual bytes. A companion ends at 64 GiB or 2,097,152 samples. A 512 MiB free-space reserve protects bus recording. Slow media writes may drop media samples. Inspect warnings and counts before relying on a capture.

The reader checks the original run ID and the index, then verifies samples as they are read. A torn index can require a scan of the file. Only a verified prefix is available after damage. A missing, mismatched or unreadable companion leaves bus replay available. Checksums detect corruption without proving the source's identity. Preserve the originals if a recording is incomplete.

## Verification

Preview 54.1 was tested with an integrated Windows camera and a Realtek microphone. Two eight-second simulations sent NMEA 2000 heading (PGN 127250) over Yacht Devices RAW on UDP loopback. The heading changed from 15° to 90° at about four seconds. The recorder used host arrival times and zero device delay corrections. Capture began just before the first packet and stopped just after the last.

| Check | First run | Repeat without the regression suite |
| --- | ---: | ---: |
| Bus packets with both tracks available over MCP | 81 of 81 | 81 of 81 |
| Video frames / gaps over 200 ms | 90 / 3 | 81 / 6 |
| Longest frame interval | 211 ms | 218 ms |
| Audio blocks / gaps | 96 / 0 | 91 / 0 |
| Live samples identical on replay by sequence, UTC and bytes | 8 of 8 | 8 of 8 |
| Age of the preceding image at the heading change | 3.3 ms | 41.4 ms |

The test used the desktop capture workflow and a local MCP client connected to the published Windows executable. It read live JPEG and mono WAV samples, checked that stop revoked both live permissions, opened the recording in the desktop viewer and queried it again through offline MCP. Both runs had zero bus gaps and zero media samples dropped by the writer. Irregular camera intervals were marked in the recording.

Audio contained a low-level signal. A known sound and a visible reference synchronized to an independent bus clock are still needed to measure physical latency and check intelligibility. The [hardware test plan](development/preview53-media.md#hardware-qualification-still-open) also covers longer sessions, other devices, playback and onboard testing. The regular regression suite uses synthetic sources only.

