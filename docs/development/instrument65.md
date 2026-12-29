# Preview 65 · Read an instrument panel and analyze alarms

Choose **Tools → Inspect instrument panel…** while [preview or recorded media](../MEDIA.md) is available. The tool uses the already selected camera and microphone. It works offline and needs no external OCR service. A live review covers only the recent preview buffer. Use the original recording for longer intervals.

## Try the simulated panel

1. Open `dist\Boat-investigation\Incident.marine` with its matching index and media companion. Pause at 15 seconds. The [boat example](example63.md) includes the known geometry and event times.
2. Select **Seven-segment display**, choose **Use boat example**, and review the preceding four seconds with **Analyze interval**. The first 9.2 V reading should be at 12.200 s, 200 ms after the bus reading changed. Double-click an observation to inspect it on the replay.
3. Repeat with **Analog dial** and **Indicator lamp**, applying **Use boat example** for each. The amber lamp lights at 12.300 s. The dial estimates the needle position, so allow for pixel resolution.
4. Choose **Alarm sound** and **Use boat example**. Expect two 880 Hz pulses, each 200 ms long. The interval between their starts is 400 ms. The first pulse starts 300 ms after the bus voltage dropped.

These timings were deliberately built into the example. Camera frame intervals, clock differences, acoustic delays and buffering affect timing on actual hardware. A camera reading alone cannot identify the cause of an alarm.

## Calibrate your own instrument

Mount the camera square to the panel. Keep focus, exposure, field of view and resolution fixed. Drag over the instrument or enter original image pixels. Use **Save profile…** to retain the selected area and calibration. After using **Open profile…**, verify the alignment and readings at several known values. A physically moved camera can invalidate a profile even when the image size is unchanged.

| Mode | Setup | What the reader measures |
| --- | --- | --- |
| Analog dial | Center a square on the pivot. Put the outer tick marks and labels near the edges. Enter the endpoint values. Use **Pick start** and **Pick end** to select their directions. | Finds one high-contrast radial pointer. Angles increase clockwise from straight up. Use signed, unwrapped angles to cross north. The scale must be linear. Reflections, a long counterweight, multiple needles and overlapping endpoints can make the result ambiguous. |
| Seven-segment display | Include only the numeric cells with a small margin. Give each digit the same width, including any leading zero. Set digit count and decimal places. | Detects the standard seven bars of each digit. Decimal placement comes from the calibration. A missing bar can resemble a different valid digit. |
| Printed digits · OCR | Select one line of separate, upright digits on a uniform background. Use characters at least 18 pixels tall. Choose the light or dark polarity and enter the digit count and decimal places. | Matches isolated unsigned numerals against local templates from common Windows fonts. Exclude signs, labels and units. A visible decimal point should agree with the calibration. Stylized lettering, glare, separators and touching digits may fail. |
| Indicator lamp | Select the center of the lens. Avoid rims, reflections and nearby text. Set a normalized light threshold between the measured on and off levels. | Compares the strongest mean color channel with the threshold and estimates the lit color. A near-threshold reading is uncertain. Check both lamp states in the intended lighting. |
| Brightness | Choose a stable area and compare frames with the same exposure. | Mean luminance from 0 to 1, inverted when dark polarity is selected. |
| Screen activity | Include an area expected to change, for example a running counter. Select a threshold for a dark blank interval. | Looks for very similar successive views, low-contrast blank intervals and visible → blank → visible transitions. Constant values can look frozen. A blank transition can have many causes, including changes in lighting. Verify any suspected freeze or restart visually. |
| Alarm sound | Set a normalized minimum peak and optionally a target frequency. Zero removes the frequency filter. | Uses 100 ms microphone blocks. Adjacent matches form a pulse. A target allows ±25 Hz around the dominant frequency. The summary gives pulse duration, peak and mean start-to-start interval when complete repeated pulses are available. |

## Interpret results

- Measurements are estimates. Confidence reflects image contrast and shape agreement on a heuristic scale. Even a strong match can be wrong if the scale, decimal places or selected area are incorrect. Inspect uncertain frames manually. The numeric range excludes unreadable frames.
- Image scans process up to 600 frames across 30 seconds. Audio scans process up to 600 complete blocks across 60 seconds. Gaps interrupt continuity. Empty or shortened windows cannot establish normal operation. Clipped pulses, incomplete pulses at interval edges and interruptions require review. Similarity and color estimates depend on exposure and framing.
- The [MCP interface](../MCP.md) uses the same engine for `marine_visual_measure` and `marine_alarm_analyze`. Each call needs the corresponding authorized track. Calibration values and results can reveal private information. Treat image content and recorded sounds as evidence only.
- `InstrumentReaderTests` exercises the synthetic panel, printed light and dark digits, ambiguous pointers, missing signals, consent revocation, cancellation, display changes, gaps, tones and partial intervals. Real panel validation under glare, vibration, changing light and microphone noise remains a field check.
