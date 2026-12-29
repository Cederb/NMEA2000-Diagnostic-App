# Marine serial instruments · Previews 35–38

These eight profiles are passive while monitoring. For isolated tests, [Active output](development/stream-output.md) can send reviewed frames on compatible interfaces. Tests use synthetic traffic and published examples. Physical interfaces and onboard behavior still need verification.

## Connect or review

1. Open **Connections → Add input** in the [vessel workspace](VESSEL_WORKSPACE.md). Choose the transport that delivers the bytes to the application. For an existing serial bridge, match its stream type, address and port.
2. Select a profile below. Match the instrument manual and the adapter's output. Baud and format are starting points, and the same connector can carry unrelated protocols. Use an interface designed for the bus, especially for J1708, Fastnet, propulsion and lighting.
3. Choose **Save stopped**, review the selected channel and start the input. Check **Traffic** for checksum rejections or gaps, then open **Signals**. Reply-only devices may remain quiet until another controller reads them.
4. Save a recording to replay the same frames. For an unknown variant, preserve the original bytes with **Raw serial** before attempting to interpret them. Each decoded recording contains the framed payloads and gap markers. Bytes skipped during framing may be unavailable later.

| Profile | Suggested serial setting | Where to use it |
| --- | --- | --- |
| Gill WindSonic · ASCII | 9600 8N1 | Wind sensors with Gill polar or UV output on a compatible interface, including [USB-RS485](USB_RS485.md) and USB-RS422 |
| B&G Fastnet · broadcast | 28800 8O2 or 11000 8O2 | Supported B&G systems through an adapter that supplies correct polarity and baud |
| J1587 · J1708 interface | 9600 8N1 | A J1708 receiver that passes the original MID, PID, data and checksum bytes |
| Torqeedo TQ Bus · telemetry | 19200 8N1 | Existing display traffic, or a motor connection that carries both requests and replies |
| Omnicomm LLS · tank level | 19200 8N1 | LLS sensors configured for binary or ASCII output |
| Technoton DFM COM · fuel flow | 9600 8N1 | DFM COM binary or plain ASCII output |
| DMX512 · lighting slots | 250000 8N2 | A receiver preserving individual BREAKs or a bridge sending one complete frame per UDP datagram |
| RDM · fixture diagnostics | 250000 8N2 | Fixture management traffic, including GET replies |

## Wind and sailing

**Gill.** A WindSonic ASCII record must have STX, the comma-separated fields, ETX and the two-digit XOR. A fault status suppresses the measurement for that packet. An empty direction at very low speed remains absent. Polar direction is relative to the installed sensor. Signed UV components produce U, V and scalar speed without assuming alignment. The decoder converts supported speeds to knots. For a sensor configured to output NMEA sentences instead, select **NMEA 0183 and AIS**. See the [WindSonic manual, section 9](https://wegenernet.org/downloads/manual_WindSonic_GPA_1405-PS-0019_issue_26.pdf#page=14).

**Fastnet.** Match the hardware generation. H2000-style records use a zero-sum header and body. The documented Network example uses a body checksum seeded with `0x56`. Both are supported. Data broadcasts with signed or unsigned 16-bit numeric values include wind, boat speed, depth, air and sea temperature, rudder, battery voltage and selected navigation channels. A channel carries its own decimal scale. The decoder retains the channel number and format in the reading definition. Unknown numeric channels remain unitless. It skips recognized nonnumeric field sizes and stops at an unknown size to avoid misaligning subsequent readings. Other commands are raw evidence. The heading channel lacks a verified north reference and is kept separate.

Check the [B&G Fastnet bus notes and recorded example](https://www.oppedijk.com/bandg/fastnet.html), [channel list](https://www.oppedijk.com/bandg/fastnet-channels.html) and [Yacht Devices Network example](https://www.yachtd.com/news/b_and_g_fastnet.html). The channel descriptions come from community and integration work. Confirm the readings on the instrument for each installation.

## Diesel engines

**J1587.** The listener checks the J1708 checksum and PID lengths before projecting readings. Its standard operating-message window is 21 bytes. It can recover multiple records from a single USB read. Host timing can obscure actual bus boundaries, so reconstruction from a continuous stream is best effort. A valid unknown PID remains in Traffic. Page-two parameters remain raw. This profile does not assemble segmented diagnostic transfers.

| PIDs | Readings |
| --- | --- |
| 91, 92, 190, 247 | Accelerator position, load, rpm and hours |
| 94, 96, 183 | Fuel delivery pressure, level and instantaneous consumption |
| 100, 101, 102, 109 | Oil, crankcase, boost and coolant pressures |
| 110, 111 | Coolant temperature and level |
| 158, 167, 168 | Switched supply, alternator and battery voltages |
| 173–177 | Exhaust, fuel, engine oil, turbo oil and transmission oil temperatures |
| 194 | Latest diagnostic report with PID or SID, FMI, activity and optional occurrence count |

A report can represent a change to an individual fault. See earlier packets when investigating a history of alarms. Compare the [SAE J1587 reference](https://saemobilus.sae.org/standards/j1587_200202-electronic-data-interchange-microcomputer-systems-heavy-duty-vehicle-applications), [Simma Software examples](https://store.simmasoftware.com/assets/images/j1587-introduction.pdf) and [TI's J1708 interface notes](https://www.ti.com/lit/an/snla038b/snla038b.pdf).

**Volvo Penta EDC.** The [YDES-04 manual](https://www.yachtd.com/downloads/ydes04.pdf#page=16) distinguishes standard J1587 and proprietary KAD messages on J1708. Its PGN output table does not provide verified byte layouts for native KAD frames. For those installations use the NMEA 2000 output of a compatible gateway, or record the raw interface stream alongside instrument readings for future validation. Direct KAD and Cummins KCM-II decoding remain pending.

## Electric propulsion

**Torqeedo.** A TQ Bus frame uses byte escaping, delimiter checks and a CRC-8/MAXIM checksum. Display state (`20 41`) supplies signed motor rpm, motor voltage, current, power and temperatures, battery telemetry, warnings and selected GPS and range values. Validity flags gate charge, speed and range. Display setup (`20 42`) exposes type and version codes.

Motor replies lack their own request identifier. A reply is decoded only immediately after the corresponding status or measurement request on that input, with consecutive packet numbers and receipt times within 100 ms. That allowance accounts for USB scheduling. An unpaired reply stays raw. A charged battery or power reading alone does not establish available propulsion. See [ArduPilot's supported Torqeedo connections](https://ardupilot.org/rover/docs/common-torqeedo.html), [TQ Bus message descriptions](https://firmware.ardupilot.org/coverage/AP_Torqeedo/AP_Torqeedo_TQBus.h.gcov.html) and [telemetry interpretation](https://firmware.ardupilot.org/coverage/AP_Torqeedo/AP_Torqeedo_TQBus.cpp.gcov.html).

## Fuel sensors

**Select the correct model.** An LLS and a DFM COM response to `0x06` can be byte-for-byte identical. The two profiles interpret those fields differently. A passing CRC does not identify the device.

- [Omnicomm LLS](https://omnicomm-world.com/wp-content/uploads/2025/03/omnicomm-lls-fuel-level-sensor-integration-manual.pdf#page=6) covers observations of binary `06`, periodic `07` and plain `F=… t=… N=….0` lines. Relative level and frequency are shown as counts. No tank geometry or full-scale calibration is assumed.
- [Technoton DFM COM, Annex E](https://acdcmarineinc.com/wp-content/uploads/2021/12/DFM_%D0%BEperation_manual_v_8.0.pdf#page=118) covers binary `06` and `23` plus plain `Q=… B=… t=…` lines. It reports cumulative liters, L/h, temperature and meter events. Extended records also provide flow mode and hours. The manual gives sizes and scales but leaves binary byte order unclear. **Binary multi-byte values are tentative** and assume little-endian order. Compare against the meter before using them. DFM devices in Modbus mode require the Modbus profile.

## Lighting

**DMX512.** The frame begins with the zero start code and includes up to 512 channel levels. Channel numbers are one-based. Each value is the raw byte, independent of fixture personality. Idle time between reads cannot establish a frame boundary. The receiver waits for a BREAK or complete UDP datagram. Generic serial drivers can merge BREAKs or report them late. A compatible frame bridge is preferable if the captured lengths vary unexpectedly. Art-Net and sACN headers are outside this profile. See [Microchip's DMX512 guide](https://onlinedocs.microchip.com/oxy/GUID-19E32404-10A3-4F82-A4B0-9332290B918C-en-US-1/GUID-E3A73BEC-FD66-4B46-A7F8-8D84A734DF4A.html).

**RDM.** The reader validates `CC 01` message structure, data lengths and the additive checksum. Decoded GET acknowledgements include device info, model, manufacturer, fixture and software labels, DMX address, sensor values and identify state. Sensor values are unscaled until the corresponding sensor definition is known. Negative acknowledgements include a reason code. Requests and SET operations stay in Traffic. Encoded discovery responses and split ACK_OVERFLOW packets are outside the current decoder. See the [RDM developer resources](https://www.rdmprotocol.org/rdm/developers/developer-resources), [NXP lighting example](https://www.mouser.com/pdfdocs/AN11153.pdf#page=15) and [Open Lighting parameter definitions](https://github.com/OpenLightingProject/ola/blob/master/data/rdm/pids.proto).

## Validation

[MarineSerialTests](../tests/Integration/MarineSerialTests.cs) exercises split and concatenated messages, checksums, malformed lengths, instrument status, TQ Bus pairing, J1587 fault reports, both Fastnet checksum variants, fuel interpretation, DMX boundaries and RDM fixture responses. All tests are offline.
