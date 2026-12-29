# Preview 56 · Diagnostic timeline

Open a recording in Marine diagnostics, then choose **Timeline…** in the playback bar or **Tools → Diagnostic timeline…**. The window follows the main replay clock, including remote seeks from a locally authorized MCP session. A new recording closes the old timeline. This view does not open a camera, microphone or bus adapter.

## Compare an instrument with its input

1. Open `Heading-delay\Heading.marine` in the Windows distribution. Keep the matching index and media companion beside it. The example uses simulated data.
2. Select **Timeline…**. Click the chart near 4.5 seconds and use **−100 ms** and **+100 ms** to place the cursor. While the chart has focus, use the left and right arrow keys for the same steps or hold Shift to step by five seconds. Home and End go to the ends of the recording.
3. At 4.500 s the reported heading reaches 90°. Choose **Set A**. Step forwards three times until the camera shows 90° and the simulated audio begins. Choose **Set B**. The signed difference is B minus A. The 300 ms delay is part of this fixture and says nothing about your camera's accuracy.
4. To hear the recording, pause and select **Listen 2 s**. Playback starts at the cursor and stops at a discontinuity or after two seconds, whichever comes first. The timeline never plays sound automatically.
5. Choose **Bookmark…** to save a note at the current time. Local bookmarks apply to a single file in recording history. The underlying recording stays unchanged. Removing the library entry removes the notes.
6. **Inspect packet** opens Traffic at the cursor. Right-click a signal sample to follow that specific packet. Return via **Timeline…** to keep your selections and A/B marks.

## Reading the chart

- **Signals…** selects up to four numeric readings. Each lane scales independently. The value on the left follows the main cursor. Hover over plotted samples for the source and sequence. Invalid, stale and tentative values are excluded from the plotted samples. Lines break at recording boundaries and large angle wraps.
- Packet bars count all received rows except gap markers. The microphone lane uses sampled absolute PCM peaks and scales to the largest displayed peak. Blank sections indicate missing audio. The peak label uses dBFS. Listen at a paused cursor to check the original sample.
- Click a marker, double-click an item or use **Previous** and **Next** to seek between findings, recording gaps, rejected packets and bookmarks.
- Images use the most recent validated frame at or before the cursor. The signed label is the frame timestamp minus the cursor time. A frame 250 ms old or older is suppressed. Device buffering and clock differences affect these estimated times. Aligned files cannot prove physical response delays.
- **Play**, **Pause** and speed changes affect the main replay too. The default UI refresh is slower than the camera. Pause and step when checking a short event.

## Limits and verification

A separate reader scans the input on a worker thread. It counts every bus row in 1,024 elapsed-time buckets. The chart decodes sampled signal snapshots in up to 2,048 time buckets, retaining up to 256 numeric lanes and 4,096 event markers plus local bookmarks. The audio envelope samples up to 1,024 verified blocks. This overview can miss rapid transients and brief sounds in long captures. Seek in the original recording for detailed packet evidence and synchronized media. The controlled replay cursor remains unchanged during indexing.

The isolated `TimelineTests` suite uses only generated media and local files. It checks cursor isolation, cancellation, visible gaps, angle wrapping, variable replay speed, the 300 ms response, opening packet evidence, event navigation and a change of source. The UI test produces `preview56-timeline.png` and `preview56-events.png` under the selected runner output directory.
