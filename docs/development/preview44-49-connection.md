# Previews 44 and 49 · Connections and active operations

[Interface roadmap](previews-43-50-interface.md) · [CAN adapters](../ADAPTERS.md) · [USB-RS485](../USB_RS485.md) · [Yacht Devices and serial workshop](../SERIAL_WORKSHOP.md) · [Test bench](../TEST_BENCH.md)

## Choose how to start

| Goal | Entry point | What happens |
| --- | --- | --- |
| Inspect one bus | **Connect a bus → Connect & monitor** | Decoded inputs open Signals. Raw CAN and raw serial open Traffic. |
| Capture from startup | **Connect & record…** or **Ctrl+R** | Choose a new recording destination before the receiver starts. Cancelling leaves the input stopped. |
| Enter a network endpoint or a required profile setting | **Set up connection…** or **Set up & record…** | Review settings. The recording checkbox retains the chosen action. |
| Change serial framing or CAN timing | **Connection settings…** | Review the profile, adapter, selected channel, USB serial rate and CAN bus settings separately. |
| Choose hardware first | **Connections** on an empty setup or **Connections → Add input…** | Pick an interface family and model. The editor offers compatible protocols. **Save stopped** stages the input. |
| Find equipment by name | **Ctrl+K** or **Connections → Find input…** | Try `YDWG-02`, `JK PB`, `NMEA 2000`, `Modbus RTU` or `CANable`. Results open setup for review. |
| Open saved work | **Open recording…**, **Recordings** or **Open vessel setup…** | Replay captures separately from restoring a vessel. Loading a setup leaves its inputs stopped. |

Use **Tools → Examples** for offline demonstrations. There is no example shortcut among the startup actions.

## Identify a channel

**Detected** means that enumeration returned a channel. On opening the interface list, desktop setup prioritizes available UCAN, PEAK and Kvaser choices. It does not open a CAN channel. A Windows COM port can serve unrelated equipment. The operator chooses the adapter driver and firmware. **Manual** Waveshare device and channel numbers are possible selections. Check the actual board and channel.

**Suggested** rates are defaults. For example, a Waveshare USB-CAN-A carrying NMEA 2000 can show USB serial 2 Mbaud and CAN 250 kbit/s. These operate on different links. **Listen-only requested · Unverified** describes the request to the adapter. Independent observation is needed to establish electrical behavior. Ethernet gateways control their own CAN mode and bitrate.

On **NMEA 2000 / VE.Can**, choose a USB CAN adapter, compatible Ethernet gateway, or a Yacht Devices model. Choosing YDWG-02, YDNR-02 or YDEN-02 maps to **Yacht Devices RAW** in the saved connection and recording. Confirm the gateway's actual server address, TCP or UDP mode, and port. The optional temporary listener runs only when explicitly selected. For translated sentences choose **NMEA 0183 and AIS** instead.

For supported instruments, use a local **USB-RS485** or **USB-RS422** device, or choose the appropriate serial server. Match the COM line settings locally or configure them on the remote server. USB serial and network transports have distinct channel and framing settings.

If the format is unknown, choose **Raw CAN** or **Raw serial** at a known rate. The Traffic summary for one raw source shows possible matches, including alternative profiles when available. CAN hints use observed identifiers and the latest 128 retained frames for marine PGN clues. Serial suggestions use the received bytes. Select **Inspect bytes…** for offline checks on serial captures. Shared identifiers and short messages are ambiguous. The app does not open other ports, sweep bitrates, switch profiles or send test requests to make a guess.

## Remember a passive input

After an accepted packet on a single eligible input, the desktop can save the last configuration under `%LOCALAPPDATA%\NmeaDiagnostics\last-input.json`. This is a private local preference containing the configured endpoint and name. It excludes Modbus, output destinations, sharing grants and automatic startup. Use **Forget** on Start to remove it. **Use settings** restores the choice without opening it. The next eligible single-input session can save a new preference.

- A remembered network endpoint is a previously configured address. Its current availability is unknown until you explicitly connect.
- Local selection requires the original channel to be present once with matching identity evidence. Supported evidence includes a serial-based USB instance, a uniquely resolved serial-based UCAN path, or a Kvaser board and connector identity. The saved token omits the raw USB serial or path.
- A missing or ambiguous identity, location-only USB identifier, generic COM number, PEAK channel index or manual channel requires explicit selection. The app rechecks an automatically selected local channel before opening it.
- Reused serial numbers, changed firmware or rewiring can invalidate a previous choice. Check the model, rate and channel before connecting. A matching identity cannot verify the wiring or controller mode.

## Review and stop active operations

Modbus RTU starts with **Listen only** for new serial profiles. The Modbus TCP conversion path requires active requests. Before an active start the review lists the target endpoint, framing, each unit ID, read function and zero-based address range. The request loop reads one block at a time, waits one second after each reply and has a four-second response timeout. Confirm the register map and check for other controllers before choosing **Start polling**. Closing the review keeps the input stopped.

While polling, the operation strip provides **Stop polling** or **Stop all polling**. Stop individual inputs in Connections. Stopping requests leaves passive readers running. When a dialog disables the main window or a busy operation blocks its controls, a separate stop window runs on an independent UI thread. It requests cancellation on the displayed receiver workers immediately. The main window completes cleanup only for those same workers. A request already transmitted cannot be recalled.

**Tools → Test bench · simulation…** opens the offline workspace with live inputs stopped. The simulation status and **Stop simulation** are visible above the bench tabs. Use **Navigation & wind** for a navigation preset or **Edit signals…** for custom profiles. Previews 44–50 have no separate physical transmitter. [Preview 51](../ACTIVE_OUTPUT.md) adds a locally reviewed output path. The UI changes do not authorize an AI client to open a port, enable polling or drive physical CAN.

## Verification

[ConnectionDesignTests](../../tests/Integration/ConnectionDesignTests.cs) exercises transport compatibility, detected-driver ordering, explicit channel selection, passive settings, startup actions, one-click UDP monitoring, passive CAN evidence, Yacht Devices staging, request review and cancellation of two loopback pollers during a modal dialog. **WorkspaceTests**, **MarineCentreTests**, **SerialWorkspaceTests** and **BenchTests** cover existing setup, replay, serial and simulation workflows. The five suites passed together on the integrated Windows test build.

This evidence uses simulated identities, local loopback and generated recordings. Real USB enumeration and reconnect behavior, vendor drivers, actual gateway traffic, physical listen-only operation, display conditions aboard a boat and hardware bench qualification remain unverified.
