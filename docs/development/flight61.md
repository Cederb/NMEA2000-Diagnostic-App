# Preview 61 · Multi-input incident recording

Use **Tools → Incident monitor…** after starting the receivers. Select the running inputs to include, choose an existing private local folder and review the triggers and storage settings. **Arm monitor** takes effect from now. The monitor cannot recover packets from before arming. Start ordinary continuous recording separately if you need the full session.

## Try a gateway comparison

1. Start the source bus and its translated feed. Confirm both show a valid heading with the same unit and reference. Select both in the monitor.
2. Choose a pre-trigger window longer than the expected interruption. Select a post-trigger interval long enough to show recovery. **Capture now** is a useful first test. Verify both inputs by opening the event.
3. Choose an advanced difference rule using the two inputs and an appropriate tolerance. Compare readings from the same instrument. A different position, reference or update interval can create an apparent discrepancy.
4. To include a camera or microphone, start the desired local preview and explicitly select its tracks. Review the [media and retention limits](storage61.md). Media consent applies only to this watch and preview. It grants no MCP access.
5. Keep the computer awake and the application open. Minimize the monitor if needed. **Stop monitor** finalizes any pending event. Closing the monitor or intentionally disconnecting a selected input ends this watch. An unselected input can be stopped independently.
6. **Review or recover…** opens the event list. Use **Open at event** to inspect a capture in [the timeline](timeline56.md). Keep each `.marine` file, index and any media companion together. The watch folder and its summary can contain private information.

## Coverage and timing

- The receiver hands each packet to the continuous recorder and the flight recorder before the display queue. The monitor has a separate bounded inbox of 16,384 rows or approximately 16 MiB. Overload creates independent gap markers for each affected network, including a final loss marker if that network falls silent. Compare **dropped** with the application's display loss counters.
- One worker decodes packet observations for the enabled rules, including a single-frame excursion. Thresholds require a fresh, valid, confirmed reading in the selected unit. A gap resets pending advanced conditions. A missing-source watch uses the CAN source address on NMEA 2000, J1939 and Yacht Devices RAW. Other inputs use the decoded equipment identity. A changed address or intermittently reporting device can also produce a missing-source event.
- A watch covers 1–16 distinct inputs. Silence is evaluated separately for each input. A triggered event includes retained packets from all selected inputs. Repeated triggers while collecting, writing or cooling down are counted as suppressed. Media-enabled events can wait an extra five seconds for corrected timestamps before sealing.
- Packet sequence numbers are local to each input. Use UTC to compare networks. Gateway receipt times drive event windows when available. Hardware clocks, buffering and dropped packets can limit timing accuracy. The timing warning flags timestamp adjustments or uncertainty. Inspect the original data before attributing cause.
- The rolling packet history holds up to 65,536 rows or approximately 16 MiB across all selected inputs. A whole incident can retain twice those limits. Early arming, forced stop, capture gaps or capacity pressure can shorten an event. A fully silent bus produces an empty event. With media enabled, gap markers delimit the otherwise empty interval so media can be replayed without fabricating a sensor reading.
- Reconnect is opt-in. It requires every selected receiver to be passive TCP, UDP or serial. Only a terminal receiver failure can initiate a retry. Each eligible input gets up to three attempts after 2, 5 and 15 seconds. CAN adapters, Modbus registers, polling, intentional stops and a quiet bus alone never initiate this action. Restarting a receiver ends desktop sharing.

## Verification

`FlightRecorderTests` uses a generated CAN stream and two UDP loopback inputs. One 90° sample after the display queue has filled must trigger a recording. The rolling event and continuous recording each retain all 8,302 packets. Another check records two separate heading networks in one disagreement event. Dedicated cases exercise bounded queue loss, terminal gaps, per-message decoding, media permissions and a silent bus. `IncidentMonitorTests` checks storage limits, trigger latching, independent recording, retry bounds and manual shutdown. Physical equipment, hardware clock offsets and unattended multi-day operation still need field validation.
