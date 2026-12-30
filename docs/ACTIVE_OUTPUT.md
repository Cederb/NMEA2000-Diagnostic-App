# Active output · Preview 52

[Supported hardware](HARDWARE.md#can-modes-and-transmission) · [Windows build](CSHARP_PREVIEW.md) · [Monitor and record](VESSEL_WORKSPACE.md) · [Design a simulation](TEST_BENCH.md) · [AI permissions](MCP.md#test-bench-tools)

Use **Tools → Active output…** or search for **Active output** with **Ctrl+K**. The app can submit manual messages, a selected recording or a virtual CAN trace to one free output channel. Connecting a monitor, opening a recording, preparing a simulation or reviewing a plan never starts this transmitter.

**Use an isolated bench.** Physical compatibility remains unverified. A recorded frame can operate equipment, change settings, impersonate another source or contain private information. Check every message, the destination, the electrical interface, the permitted test identity, the rates and the downstream routing. Isolate actuators and have an independent means of disconnecting the test equipment. Use simulation alone if you cannot ensure isolation.

## Manual or agent-controlled

For a single scheduled run, follow the manual steps below. To let an agent respond to incoming data, use [MCP session…](MCP_OUTPUT.md) in the review window. One local grant permits repeated exchanges within the limits you set.

## First run

1. Stop simulation and active polling. Disconnect the intended output channel. To observe responses, start passive recording on a separate input first. Keep the two channels distinct.
2. Select a stopped configuration or **New target…**. Check **Edit target…** even when reusing a setup. For UDP and TCP the address and port describe the **remote receiving endpoint**. A listener's local bind address or port may be inappropriate. Network targets require a numeric IPv4 address. Match a gateway's channel, conversion mode and configured bus speeds.
3. Choose **Manual messages**, **From recording…**, a retained network or a test bench feed. For replay, select one network, the start and length in seconds, and a speed. Choose the interval and run count. The Modbus profile uses only its configured read blocks.
4. Choose **Review output**. Inspect the destination, settings, schedule, excluded count and every payload. Use **Edit plan** to change the selection. **Edit messages** copies up to 2,000 reviewed rows into the timed editor if the text fits. This makes changes to the draft only. Check message counters, checksums and multi-packet boundaries after editing.
5. Retype the destination exactly as shown, including `UDP` or `TCP` when present. Confirm the isolated setup, choose **Arm for 30 s**, then **Start output**. Approval applies once to the reviewed snapshot. Changing the confirmation, returning to edit, expiry or completion clears it.
6. **Stop output** or **Esc** requests cancellation. A close request waits for the worker. Check the final submission count and any error. Already queued frames can still leave a device. A submission count does not establish receipt, controller health, network silence or equipment behavior. Verify results with independent observations.

![Review of two timed NMEA 0183 sentences on loopback](screenshots/output51-review.png)

[Configure a gateway](screenshots/output51-target.png) · [Prepare a sequence](screenshots/output51-prepare.png) · [Stop a running sequence](screenshots/output51-active.png)

## Choose a message source

**Navigation and wind.** In **Tools → Test bench · simulation…**, choose **Navigation & wind** and preview the scenario. **Run simulation** stays virtual. With the simulation stopped, choose **Active output…**, select the virtual CAN network and choose NMEA 2000 on the target. For a wind-only test set `pgn=130306`. For heading alone use `pgn=127250`. Clear the filter to review the whole trace. An engine or discovery trace can include traffic from both ends of a simulated exchange. Check the suggested `!src=82` exclusion before use. A fixed sequence cannot answer new requests, arbitrate an address conflict or model a live autopilot.

**Recording.** Use a `.marine` file, its index or a supported legacy file. Start time is relative to the first row of the chosen network. The first included message is scheduled at zero. Remaining relative intervals are scaled by the selected speed, subject to minimum spacing. Loss markers are excluded. Review gaps before sending adjacent rows. Selecting a time range or a filter can leave an incomplete message. A protocol mismatch may require a different target profile. Raw CAN accepts physical CAN packets across profiles. Verify identifiers, payloads and bus settings yourself.

**Manual.** Enter one message per line. Blank lines and lines beginning with `#` are ignored. Optional `@milliseconds` times set absolute offsets in the draft. The interval separates untimed messages and runs. For example, on an isolated NMEA 0183 receiver the following simulates a change in heading.

```text
@0 $IIHDT,112.3,T
@5000 $IIHDT,098.0,T
```

The editor supplies a missing NMEA checksum and terminates each sentence with CR LF. If you edit a sentence with an existing checksum, remove the old checksum or update it. Most other serial protocols use full hexadecimal wire frames. Include the protocol checksum and any required framing. See [serial formats](development/stream-output.md#wire-formats).

## CAN syntax and limits

| Entry | Meaning |
| --- | --- |
| `s:123 01 02` | Standard 11-bit data frame |
| `x:09F2002A 00 C0 1C FF FF FF FF FF` | Extended 29-bit frame |
| `fs:123` or `fx:18FF0042` followed by bytes | FD with standard or extended identifier |
| `bs:123` or `bx:18FF0042` followed by bytes | FD with bitrate switching |
| `s:123 ?4` | Classic remote request with DLC 4 on supporting adapters |
| `id=09F2002A`, `pgn=127488`, `src=42` | Exact hex identifier, decimal PGN or decimal source filter. Separate terms with spaces for AND. Prefix `!` to exclude. |

Filters apply before the optional source override. The override replaces only the low byte of a 29-bit identifier with a value from 0 to 253. It does not update embedded addresses, destination fields, device identity, checksums, transport sessions or application state. Use it only when that byte actually denotes the intended source.

One approval covers up to 50,000 scheduled submissions over at most 120 seconds, including up to 1,000 repetitions. Replay speed choices span 0.25× through 5×. The scheduler stretches dense intervals and avoids catch-up bursts. Driver delays, arbitration, USB buffering and network behavior affect timing. An unresponsive review window triggers a stop request after approximately two seconds. Neither this watchdog nor the Stop button can cancel a write already inside a driver.

## Compatibility

| Family | Available in this build | Limits |
| --- | --- | --- |
| NMEA 2000 and VE.Can, J1939, battery/BMS and raw CAN | All 11 current CAN adapter drivers support classic data frames. Choose a matching protocol or use Raw CAN to review individual frames. | NMEA 2000 and J1939 require extended identifiers. This is a frame scheduler. Multi-packet construction, protocol roles and source identity must be correct in the supplied data. |
| [Native CAN](development/native-output.md) | PCAN, Kvaser, UCAN/candleLight, Waveshare USB-CAN-B and USB-CAN-FD / FD-B | Classic data and remote frames. FD and BRS on the Waveshare FD path only. Match vendor libraries and firmware. |
| [Serial CAN and gateways](development/framed-output.md) | Waveshare USB-CAN-A, Seeed, SLCAN, CANable, 2-CH-CAN-TO-ETH and CAN FD Ethernet including the RS232/RS485 converter in CAN gateway mode | FD and BRS require recognized CANable 2.0 firmware or an FD gateway. Seeed remote requests are unavailable. |
| [Serial and network protocols](development/stream-output.md) | Serial COM, USB-RS485/422, TCP, UDP, supported Waveshare serial servers and Yacht Devices gateways | Match each profile and interface. Yacht RAW accepts 29-bit classic CAN, 1–8 data bytes. Gateway configuration must permit forwarding. |
| Instruments, battery and auxiliary devices | NMEA 0183/AIS, Victron, JK, Pylontech, Gill, Fastnet, J1587, Torqeedo, LLS, DFM, DMX/RDM and raw serial | Profile validation varies. Raw serial can contain arbitrary commands. Direct DMX/RDM BREAK timing is experimental. |
| [Modbus](development/stream-output.md#modbus-reads) | FC01–04 on configured serial RTU, transparent RTU over TCP or Modbus TCP | One read at a time with a matching response required. Use a single controller. The Modbus profile excludes writes and replay of captured exchanges. |

Use **Raw CAN** for FD, with a matching 2 or 5 Mbit/s data rate. FD payload lengths are 0–8, 12, 16, 20, 24, 32, 48 or 64 bytes. Remote requests are classic only. Error-state replay is rejected. Verify every connected node supports the selected mode. [CAN in Automation discusses mixed controller behavior](https://www.can-cia.org/fileadmin/cia/documents/publications/cnlm/december_2020/20-4_p20_injector_and_scanner_communication_ron_kong_bayer_us.pdf#page=1). See also [Kvaser's CAN error reporting notes](https://webhelp.kvaser.com/canlib/page_user_guide_bus_errors.htm).

## AI and operator control

A controlling desktop client can prepare and preview a virtual test. Review that trace locally. Manual **Start output** closes desktop sharing. For interactive tests, choose **MCP session…** instead. The operator chooses the connected client, target, messages, editing scope and limits. [Set up a grant, check replies and stop](MCP_OUTPUT.md). The agent cannot create or extend the grant. Review privacy before enabling raw data access.

## Verification

[Preview 52 exchange checks](MCP_OUTPUT.md#verification) cover the interactive path. The earlier Preview 51 checks below apply to the manual workflow.

The portable Windows x64 build `NMEA2000Diagnostics-2.0.0-preview.51-win-x64.exe` passed the G07 self-contained check, 67 suites, the legacy CSV exchange, isolated launch and stdio tests. The final target-editor adjustments and wind, heading and simulated-peer fixtures were checked in six targeted suites at 96 and 144 DPI. The executable's SHA-256 is `7D9BD4C3834DB6D287A9640713743C5B4C9355E89BFA3E80CCF0EC5CC06522DF`.

The additional coverage test built a reviewable classic data-frame plan for all 154 combinations of 14 CAN profiles and 11 drivers. It opened no channels. A wind-only tape was saved, reopened and filtered at twice the speed with matching payloads. The packaged client passed schema checks for 28 offline tools and desktop named-pipe tests, including the operator-only status flags.

[Operator workflow](../tests/Integration/ActiveOutputTests.cs) · [Native driver tests](../tests/Integration/NativeCanOutputTests.cs) · [Framed CAN tests](../tests/Integration/FramedCanOutputTests.cs) · [Stream tests](../tests/Integration/StreamOutputTests.cs)

Validation used fake adapters, generated traffic, Windows forms and local TCP/UDP loopback. The operator test verified that review and arming sent nothing, the first heading sentence reached loopback, and stopping prevented the second submission. Physical adapter revisions, vendor driver operation, forwarding, actual delivery, bus load, timing, power loss and stop behavior require independent bench qualification. No onboard tests were performed.
