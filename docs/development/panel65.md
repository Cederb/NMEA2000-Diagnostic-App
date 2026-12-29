# Preview 65 · Inspect an instrument panel

Open an original recording with its `.marine.media` companion or start a local preview using [Camera & microphone…](../MEDIA.md). Choose **Tools → Inspect instrument panel…**. The inspector follows the existing preview or replay cursor. It starts no devices, sends no messages and grants no agent access.

## Try the simulated boat

![Seven-segment display compared to battery voltage over 51 images](../screenshots/preview65-panel.png)

[How the readings are calculated](instrument65.md) · [Agent measurement arguments](media66.md) · [Healthy and faulty recordings](example63.md)

1. Open `Boat-investigation\Incident.marine`. Keep its index and media companion in that folder. Advance to about 14 seconds so the battery reports are available.
2. Open **Inspect instrument panel…**, choose **Seven-segment display** and click **Use boat example**. Check the marked rectangle, three digits and one decimal place. Verify that **Compare with** selects the Bridge battery voltage and set tolerance to 0.1 V.
3. Choose the last five seconds and click **Analyze interval**. The bus drops from 12.6 to 9.2 V at 12.000 s. The display reaches 9.2 V at 12.200 s. The generated measurement should show two out-of-tolerance frames followed by a response at 200 ms. Double-click an observation to seek the original recording.
4. Choose **Analog dial** and **Use boat example** to measure the needle. The example uses an 8–16 V range across a 270° sweep. Check the reading against the digits and allow for needle resolution.
5. For **Indicator lamp**, click **Use boat example** to select the low-voltage lamp. For **Alarm sound** use the example to select 880 Hz with a 0.1 peak threshold. At a 14-second cursor the last five seconds include two 200 ms pulses, starting 400 ms apart. The generated lamp and first alarm appear at 12.300 s.

The delays in this exercise were built into the sample. Physical timing requires calibration and an independent time reference.

## Calibrate your own panel

Drag over the instrument. You can also edit X, Y, width and height in original image pixels. Allow at least 8 × 8 pixels inside the frame. **Save profile…** writes a new JSON file with that rectangle and its scale or recognition settings. **Open profile…** restores one calibration. Recheck the rectangle whenever lighting, zoom, resolution or the camera position changes. A profile excludes images, audio, bus data and device permissions.

| Mode | Setup | Interpretation |
| --- | --- | --- |
| Analog dial | Center a square on the pivot. Enter low and high values. Click **Pick start** and then click the corresponding scale mark in the image. Repeat with **Pick end**. | Degrees run clockwise from straight up. Adjust the signed endpoint manually for a wrap or counterclockwise sweep. The scale must be linear. |
| Seven-segment display | Frame one row of evenly spaced digits tightly. Enter digit count and decimal places. | Set decimal places yourself, including zero for an integer. Verify every digit. |
| Printed digits · OCR | Select an isolated line of plain numeric characters. Set digit count and decimal places. | Numeric recognition depends on the typeface and framing. It cannot transcribe arbitrary panel text. |
| Indicator lamp | Select the center of the lamp and test against both lit and unlit states. | The threshold is a fraction of brightness. Reflections, contrast and camera exposure affect state and color. |
| Brightness | Select a stable reference area. | Normalized image intensity depends on illumination and exposure. |
| Screen activity | Choose the changing part of the screen and analyze an interval. | Still time, blank intervals and possible restarts are clues. An unchanged value can also produce a still image. |
| Alarm sound | Choose a minimum normalized peak and optionally a dominant frequency, or 0 for any sound. | Checks 100 ms microphone blocks within ±25 Hz of the target. Pulses on a boundary, clipped audio or gaps can be partial. Nothing plays aloud. |

Use **Dark marks on a light face** where appropriate. Validate calibration at several known values and under realistic lighting. Treat low confidence or missing readings as uncertain.

## Compare bus and display

Choose a bus signal in the same unit as the calibrated scale. **Analyze interval** pauses a playing recording and checks up to 30 seconds of video or 60 seconds of sound, capped at 600 samples. Live windows can be shorter because the preview ring retains limited history. Reviewing earlier footage requires an original recording. Change the cursor and run the analysis again to update the table.

For a numeric reading the inspector uses the most recent valid packet on that signal, at most one second old. Error is displayed value minus bus value, in the chosen unit. The table excludes uncertain visual readings from error calculations. An incomplete packet scan prevents comparison. Gaps or clock uncertainty prevent response estimates.

A response requires a step larger than twice the tolerance, a matching prior image within 250 ms of the change and a reliable reading that reaches the new target within two seconds. The inspector reports the first qualifying response. Frame spacing, bus sampling, buffering, calibration and slow ramps affect the result. Inspect the cited packet and adjacent images before drawing a conclusion.

`InstrumentWindowTests` uses generated images and tones with simulated bus traffic. It verifies live preview and shutdown, profile round trips, incomplete coverage, the 200 ms transition and alarm repetition.
