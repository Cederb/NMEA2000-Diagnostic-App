# Preview 55 · Device profiles and delay calibration

## Set up the devices

1. Open **Tools → Camera & microphone… → Find devices**. Select a camera, a microphone, or both. The app never starts a device when loading settings.
2. Select **Settings…**. **Apply** uses the choices for the current selection. **Save profiles** also remembers them locally for each selected device. **Defaults** restores the original values in the dialog. Choose **Save profiles** after resetting if you want to replace saved preferences.
3. Start preview. Open **Health & spectrum…** to check frame intervals, picture changes, level, noise and clipping. Stop media before changing capture settings. Use **Include in next bus recording** for a synchronized capture.

| Setting | Range | Default |
| --- | --- | --- |
| Camera input | Driver default, 640 × 480, 1280 × 720 or 1920 × 1080. Explicit modes request 30 fps. | Driver default |
| Video size for preview, storage and MCP | 320 × 180, 640 × 360, 960 × 540 | 640 × 360 |
| Frame rate limit | 8, 10 or 20 fps | 10 fps |
| JPEG quality | Compact, Balanced or High detail | Balanced |
| Microphone digital gain | −12 to +24 dB | 0 dB |
| Delay per track | 0–5,000 ms subtracted from estimated host UTC | 0 ms |

The driver decides which input modes are available. Choose **Driver default** if a requested mode fails. The output preserves aspect ratio with black margins. The frame rate is a ceiling. No images are generated to fill missing frames. Each image must fit within 384 KiB. Reduce the size or quality if the capture rejects a large image. Higher frame rates can reduce recording time, and the live MCP query budget can leave gaps at 20 fps. Use recorded review for every stored frame.

Digital gain scales the 16 kHz, 16-bit mono samples after capture and before preview, recording and sharing. It increases background noise along with the signal. Start at 0 dB and avoid clipping. The application leaves Windows mixer settings unchanged. Existing recordings contain the adjusted samples. Replaying a recording does not reapply the current profile.

Preferences live in `%LOCALAPPDATA%\NMEA2000Diagnostics\Media\Profiles`. A hash of the DirectShow alternative identifier and track kind selects each file. The stored JSON has no device address, friendly name, recording path, executable path or permissions. A device assigned a new identifier requires a new profile.

## Measure a delay from a known reference

Use an independent test source that marks a bus packet and emits a bright central flash and/or an audible pulse at the same instant. Leave at least half a second of quiet, dark baseline. A gauge or alarm under investigation may have its own genuine response delay. Keep that out of the calibration.

1. Make a synchronized recording with the reference source, preferably using three well-separated pulses. Keep the camera and microphone settings fixed.
2. Open the original recording. Pause on the reference packet and open **View media… → Measure delays…**. Verify the elapsed seconds and UTC shown. You may type a different elapsed time.
3. Choose **Measure**. The app restores the recording's prior correction for each track and searches for up to five seconds after the reference. It checks central brightness in each video frame and RMS in 10 ms audio windows. Missing baseline, a gap before a pulse or weak contrast can leave one or both results unavailable.
4. Repeat with other reference packet times. Up to 12 separate trials contribute to the median and range. A large range suggests drift, buffering or ambiguous pulses. Inspect and repeat before relying on the result.
5. Choose **Keep for setup**. The values stay in the current marine workspace. Return to Start, select the same physical devices and choose **Settings… → Use measured delays**. Check both numbers, then **Apply** or **Save profiles**. Recheck with a fresh recording.

A measurement is an estimate. Video timing is limited by the actual camera intervals. The 10 ms sound window does not remove driver buffering or acoustic propagation delays. Delay calculations never modify the original recording. The calibration dialog opens no hardware and generates no light or sound.

## Validation

`MediaProfileTests` uses the bundled FFmpeg generator for both alternate resolutions and rates. It checks device command construction without opening hardware, profile isolation, invalid inputs, managed gain saturation, frame validation, storage round trips and a synthetic bright flash with a short PCM pulse at independently known delays. It exercises the calibration and settings dialogs and renders them into the test output. `MediaCaptureTests` and `MediaStorageTests` cover the original 640 × 360 format. Physical driver modes, field timing and acoustic response still need checks with the intended equipment.
