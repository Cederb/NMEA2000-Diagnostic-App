# Preview 55 media health

In **Tools → Camera & microphone…**, start local preview and choose **Health & spectrum…**. To inspect an incident, open the original `.marine` capture and its companion, choose **View media…**, pause near the incident and open **Health & spectrum…**. The window follows playback and seeks. Closing this window leaves preview and recording running. **Stop media** closes the devices and revokes live access.

## What to check

- **Timing** describes the regularity of host timestamps. A steady indication needs at least five samples per selected track without recent gaps, stalls or repeated images. A limited indication points to evidence worth inspecting. Check timing with a known bus event and a visible or audible reference before drawing conclusions about physical delay.
- **Camera** reports observed frame rate, mean and longest intervals, and the age of the most recent image. Live age excludes the configured delay correction. At replay it measures the distance from the cursor. A gap is flagged for discontinuity, a missing sequence number or an interval over twice the configured frame duration. A frame at least 250 ms old is stale. One second or more of identical JPEG images in the window raises a possible freeze warning. A still instrument can cause this too. Check whether a deliberate visible change appears.
- **Microphone** shows the last complete 100 ms block’s RMS level. Peak and clipped sample count cover the rolling window. The estimated noise floor is the lower tenth percentile of block RMS levels once five blocks are available. Measure during a quiet passage. Continuous sound raises this estimate. Digital full scale is 0 dBFS and very low levels display at a floor of −120 dBFS. These readings cannot measure sound pressure.
- **Gain warnings** distinguish digital silence from a very quiet signal. The checks require ten or more continuous audio blocks. All-zero PCM suggests checking the selected input and mute settings. Peak level below −50 dBFS suggests checking gain and microphone placement during a known sound. PCM at either signed 16-bit limit triggers a clipping warning. Confirm the input setting before changing gain. No audio setting changes automatically.
- **Spectrum** uses 16 kHz mono samples, removes the block mean, applies a Hann window and computes a 2,048-point FFT. Each bar is the highest magnitude in a 125 Hz band below 8 kHz. A frequency is shown for peaks at or above −80 dBFS. The single-block measurement is approximate. It cannot identify an alarm or prove which device produced it.

Recording write failures, gaps and dropped samples have their own status. Keep the original media file and index with the bus capture. The window does not synthesize missing samples or play audio.

## Analysis and sharing

Measurements use the most recent 1.5 seconds, bounded to 32 frames and 16 audio blocks. A long pause preserves only an old timestamp for stall detection. The live strip updates warnings in the background. Opening the detail view never enables agent access.

The `marine_media_health` MCP tool uses the current media grant and a separate live ring starting at consent. It omits unshared track measurements and never includes raw media bytes or device names. Replay reads end at the requested UTC cursor. A complete PCM block is needed before its frequency estimate is available. The analysis checks the grant between reads, observes cancellation and discards results after revocation.

## Verification

`MediaHealthTests` generates tones, silence, clipping, timing gaps, repeated frames and an audio-only companion. It checks frequency and level measurements, selected-track isolation, the consent cutoff, future-sample exclusion, stale sources, cancellation, revocation, actual desktop updates and a backward replay seek. These tests use no camera, microphone, speakers or physical network. The rendered `preview55-health.png` in the test output uses synthetic input.

See [capture and replay](../MEDIA.md) and [MCP configuration](../MCP.md).
