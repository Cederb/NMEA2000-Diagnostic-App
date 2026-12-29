# Serial batteries and Victron equipment

Preview 34 adds three passive BMS profiles. Preview 39 adds two Victron serial profiles. Monitoring decodes observed traffic without issuing queries, keep-alives, settings or control frames. A battery or adapter left alone on a bench can be silent. The separate [Active output](development/stream-output.md) workflow can send reviewed frames for isolated tests.

## Select the input

1. Open **Connections → Add input**. For a battery with an RS485 monitoring port, choose **USB-RS485** or the matching serial server. For VE.Direct or the host side of an MK interface, choose **Serial instrument** and its own COM port. A transparent TCP or UDP source may also carry these byte streams.
2. Select the matching protocol, give each network a unique name, and verify the actual baud rate and framing. For an Ethernet bridge, configure the serial format on the bridge.
3. Choose **Save stopped**, then start the input when ready. **Traffic** shows the captured bytes and decoding result. **Signals** shows the supported readings. Use **Record** to retain the observed exchanges.
4. If there are no readings, inspect traffic using **Raw serial**. Verify that the source exposes the expected protocol and, for paired protocols, that both directions of the exchange are visible in order. A serial port already owned by another application may require a separate capture feed. A connector or baud rate alone cannot identify the protocol.

| Profile | Suggested settings | What to look for |
| --- | --- | --- |
| Pylontech LV · RS485 | 115200, 8N1 | ASCII packets beginning with `~`, ending in carriage return. Some installations use 9600 baud. |
| JK BMS · legacy 4E57 | 115200, 8N1 | Binary JK status responses beginning with `4E 57`. Confirm the adapter matches the equipment’s electrical interface. |
| JK-PB · RS485 Modbus | 115200, 8N1 | Existing FC03 reads of JK status registers followed by the corresponding replies. |
| Victron VE.Direct HEX | 19200, 8N1 | Colon-prefixed HEX frames with a line feed. For tab-separated blocks choose the separate **Victron VE.Direct TEXT** profile. |
| Victron VE.Bus · MK2/MK3 serial | 2400, 8N1 | Host-side MK2/MK3 frames. Use a supported Victron interface or an existing capture of that interface. A generic USB-RS485 adapter directly on VE.Bus is unsupported. |

The rates are starting points. Match the exact device, firmware, port role and interface. A BMS may have a different CAN or inverter protocol selected on another port.

## Battery coverage

**Pylontech LV** checks both the length checksum and ASCII frame checksum for version byte `20` and battery class `46`. The decoder pairs a supported request with the next response from the same unit within two seconds. A response alone contains a return code in place of its original command. The app retains unmatched responses in Traffic without inferring their meaning.

- `42` reads cell millivolts, temperatures, pack current and voltage, remaining and full capacity, and cycle count. Supported layouts include 16-bit and extended 24-bit capacity values and grouped analog responses. State of charge comes from the ratio of remaining to full capacity. Power comes from voltage times current.
- `44` shows per-cell, temperature, current and voltage alarm codes plus five status bytes for a single module.
- `92` shows charge and discharge limits and enable flags for a single module.

The implementation follows the [low-voltage protocol reference](https://github.com/Frankkkkk/python-pylontech/blob/master/RS485-protocol-pylon-low-voltage-V3.3-20180821.pdf) and cross-checks the [python-pylontech](https://github.com/Frankkkkk/python-pylontech) and [pylontech-python](https://github.com/Tomcat42/pylontech-python/blob/main/pylontech/pylontech_decode.py) field layouts. High-voltage and unrelated inverter dialects are outside this profile.

**JK legacy** checks the length, terminator, checksum and read-all field tags. It reports cell voltages, temperatures, bank voltage and state of charge. The cycles and warning mask require their corresponding tags. Signed current and derived power require a recognized `C0` current format, version 0 or 1. See the [JK serial protocol](https://jikongbms.com/wp-content/uploads/2024/07/JIKONG-BMS-JKBMS-RS485-communication-protocol-V2.0Applicable-to-firmware-version-V6.x.pdf) and [legacy JK status reference](https://github.com/syssi/esphome-jk-bms/tree/main/components/jk_bms).

**JK-PB** uses the [JK-specific Modbus byte offsets](https://github.com/syssi/esphome-jk-bms/blob/main/esp32-jk-pb-modbus-example.yaml). An FC03 request gives a byte address and a count of 16-bit words. Its immediate reply must match the unit and length within two seconds. Both CRCs must pass. The profile covers up to 32 cell voltages in the `1200` block, MOS and pack temperatures, bank voltage and current, the alarm mask, balance current and status, state of charge, capacities, cycles and state of health. It reports derived power only when one response contains both voltage and current. It leaves partial 32-bit values undecoded. Use this profile for JK-PB monitoring traffic, and **Pylontech LV** if the connected port is actually speaking the compatible low-voltage protocol.

## Victron coverage

**VE.Direct HEX** checks the command nibble, payload, flags and checksum, then decodes GET replies and asynchronous values. A GET request or SET message cannot establish a measured value. Known register families include battery voltage, current, power, consumed charge, state of charge, time remaining, ripple and temperature, panel voltage, current and power, charger output, temperature, errors and selected yield statistics. Unknown registers remain visible by number. Coverage follows the [BMV-7xx HEX](https://www.victronenergy.com/upload/documents/BMV-7xx-HEX-Protocol.pdf) and [BlueSolar MPPT HEX](https://www.victronenergy.com/upload/documents/BlueSolar-HEX-protocol.pdf) references.

**VE.Bus host traffic** follows the [Victron MK2 protocol, revision 3.14](https://www.victronenergy.com/upload/documents/Technical-Information-Interfacing-with-VE-Bus-products-MK2-Protocol-3-14.pdf). It checks length and checksum, then decodes LED indications, mains input limits and AC/DC information frames. The LED values mean off (0), on (1) or blinking (2).

Voltage, current and frequency depend on calibration learned from observed Winmon RAM information requests and replies. Start recording before the controller initializes the interface if possible. Without the appropriate metadata, measurements stay in **raw counts** and cannot be compared as volts, amps or hertz. An input interruption clears the calibration. The decoder never initializes the controller itself.

## Compare and verify

To compare two instruments, choose the same physical bank, quantity and unit on both inputs in **Gateways**. Check measurement locations, current direction and timing before choosing tolerances. An example is `battery.voltage` from JK-PB and the same metric from VE.Direct HEX. A charger output voltage and a bank monitor can differ under load. A discrepancy alone does not establish a fault.

`PowerSerialTests` exercises fragmented and coalesced reads, checksum and format rejection, interruption recovery, protocol variants, MK calibration, simulated replay, voltage disagreement and recovery across protocols, and seeking backwards. Testing used generated traffic and documented examples. Physical BMS, VE.Direct and MK hardware validation is pending.
