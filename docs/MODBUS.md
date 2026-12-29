# Modbus reads and equipment profiles

Use one [workspace input](VESSEL_WORKSPACE.md#connections) for each physical bus or TCP endpoint. A map can include up to 64 fields across different unit IDs. [USB-RS485](USB_RS485.md), transparent [RTU over TCP](WAVESHARE.md#rs485-over-ethernet) and Modbus TCP all use the same maps.

For a finite set of reviewed reads on an isolated bench, use [Active output](development/stream-output.md#modbus-reads). This guide covers monitoring and continuous polling.

## Observe traffic first

1. Choose **Connections → Add input…**. Select **USB-RS485** for a local COM port, or a TCP interface for a serial server. Choose **Modbus**. For a transparent TCP server select **RTU over TCP**. Configure serial settings on the server or in the local USB input.
2. Select **Listen only** for RTU. Use **Register map → Edit map…**. Check **Observe all units** and click **Use observer** to identify existing read exchanges. To decode known values, leave this option clear and add the fields instead.
3. Choose **Save stopped**. Review the endpoint, then **Start input**. Look in **Traffic** for the responding unit, function and address range. **Signals** shows each unit's latest successful read range by function in observer mode, or the measurements in a configured map.
4. Save the vessel setup to retain the map. A recording carries its own map snapshot, so a later CSV edit cannot change existing evidence. Use **Vessel setup → New capture** before changing a map on an input already used in a capture.

Passive monitoring requires both sides of each RTU exchange in the same stream. A silent meter, a one-way output and a controller that only writes will produce no readings. Observation covers FC01 through FC04. It sends no discovery requests. A serial server performing Modbus TCP conversion requires explicit polling.

## Build a map

- Choose a profile and **Append profile**. Change each unit ID and address to match the equipment. Append another profile for a second device on this bus or enter your own fields using **Add field**.
- **Import CSV…** opens a saved map. Try the [two-device sample](samples/modbus-shore-and-fuel.csv) to see a meter and fuel sensor with three read blocks. The sample assumes the devices share compatible serial settings. **Export CSV…** saves the current map to a new file.
- **Review reads** shows the planned blocks. Adjacent and overlapping fields on the same unit and function share a request. Unmapped gaps separate blocks. A passive decoder can extract complete mapped fields from a larger observed read.
- Choose **Use map** to return to the input settings. **Use single register** returns to the original FC03 single-word editor.

![An ET112 meter and a DFM flow sensor sharing one register map](screenshots/modbus-register-map.png)

### Import a solar controller

1. Choose **Register map → Edit map… → Import CSV…** and select the file for your controller. Both examples use unit ID 1. Change every row if the controller uses another ID. Confirm that the actual port exposes Modbus RTU over RS485 and match the configured baud and framing.
2. Click **Review reads** and compare the function and address ranges below with the controller manual. Delete unsupported fields before saving. Choose **Use map → Save stopped**.
3. If an existing display polls the controller, start in **Listen only**. In **Traffic** check that the display requests the mapped addresses. In **Signals** search for `solar.` and verify the readings against the controller. A mapped value appears only after a read covering the complete field.

| Import file | Read blocks and interpretation |
| --- | --- |
| [EPEVER Tracer](samples/modbus-epever-tracer.csv) | FC04 addresses 12544–12547 for PV input voltage, current and power, 12556–12559 for DC load output, 12570 for estimated battery SOC and 12801 for running and fault flags. Power uses the low word first and a 0.01 W multiplier. Remove the load rows for models without that output. The [controller protocol, pp. 3–5](https://www.img4.cz/i4wifi/attach/StoItem/7069/MODBUS-Protocol-v25.pdf#page=3) covers the Tracer-A/B family. The [ESPHome Tracer-AN reference](https://devices.esphome.io/devices/epever_mptt_tracer_an/) documents corresponding inputs on 10–40 A models. |
| [Renogy solar](samples/modbus-renogy-solar.csv) | FC03 addresses 256–258 for SOC, battery voltage and charging current, then 263–265 for panel voltage, panel current and charging power. Use only on controllers matching [Renogy’s Solar Charger Controller Modbus Protocol V1.0](https://renogy-website.oss-us-east-1.aliyuncs.com/DeveloperPlatform/Solar_Charger_Controller_Modbus_Protocol_V1.0_EN.pdf). This example labels charging current `charger.current` because other loads can change the net current at the battery. |

The two maps measure `solar.power` at different points. EPEVER reports panel input and Renogy reports charging power. Expect a difference across a converter. Both examples were checked with synthetic replies. Hardware verification remains pending.

### Poll a device

**Start polling** sends read requests. Confirm the register map and verify that no other master controls the serial bus. Choose an automatic-direction adapter for direct USB polling. The short traffic check on the USB port cannot identify an intermittent master. For a TCP endpoint, verify whether it expects RTU messages with CRCs or a Modbus TCP header.

The app reads one block at a time in unit, function and address order, with a one-second pause after each response. Four blocks therefore take at least four seconds per cycle. Active requests time out after four seconds and stop the input. **Stop polling** leaves passive listeners running. Writes and broadcast requests are unavailable.

**Traffic** reports protocol exceptions and invalid replies. The active timing is the elapsed time from host request to assembled reply, with the mean and maximum of up to 32 recent responses for that unit. On passive inputs the observed gap reflects host receipt of the complete request and complete reply. A pair arriving in one read has no measured gap. A pending passive request expires after two seconds without more bytes. A disconnect or serial error interrupts correlation.

## CSV format

Use UTF-8 text with the exact header below. Each row has ten unquoted columns. Keep the final comma when no states are defined. Use a decimal point. The stored map size limit is 8 KiB including JSON escaping.

```csv
unit,fc,address,type,order,metric,symbol,scale,offset,states
1,4,0,U16,BE,battery.voltage,V,0.1,0,
1,4,1,S16,BE,battery.current,A,0.01,0,
2,2,12,BOOL,BE,switch.bilgeHigh,,1,0,0=Clear|1=!High level
```

| Field | Meaning |
| --- | --- |
| unit | Device address 1–247 for RTU or 1–255 for Modbus TCP. |
| fc | 1 coils, 2 discrete inputs, 3 holding registers, 4 input registers. |
| address | Decimal, zero-based protocol address. For example, the first holding register commonly printed as 40001 has address 0 and FC03. |
| type | `BOOL` for FC01/02. FC03/04 support `U16`, `S16`, `U32`, `S32`, `U64`, `S64`, `F32`, `F64` and `BIT0` through `BIT15`. U and S are unsigned and signed integers. F uses IEEE floating point. BIT0 reads the least significant bit of one register. |
| order | `BE` stores the high word first with high byte first. `SWAP` reverses the word order, `BYTE` reverses the bytes in each word and `LE` reverses both. For 32 bits these correspond to ABCD, CDAB, BADC and DCBA. Choose BE for BOOL. |
| metric | Unique per unit. Follow the existing metric names, such as `battery.voltage`, `battery.current` and `shore.power`, to populate energy views. |
| symbol | Short engineering unit for display, such as V, A, W or L/h. |
| scale and offset | Reading = raw × scale + offset. Use 1 and 0 for bit values. Numeric charts use floating point. Unscaled 64-bit counters also preserve the exact integer in the evidence and display. |
| states | Optional raw integer codes separated by a vertical bar. Prefix a label with `!` for an active alarm or `?` for an unavailable reading. Example `0=Off\|1=On\|2=!Trip\|255=?No sensor`. |

Read functions and maximum wire sizes follow the [Modbus application protocol](https://www.modbus.org/docs/Modbus_Application_Protocol_V1_1b3.pdf#page=11). Requests and replies must agree on address range, unit, function and byte count. Both RTU CRCs or the TCP protocol and transaction IDs are checked again on replay.

## Equipment references and confidence

These are starting points for the installed firmware. Confirm addresses, units, invalid-value codes and device roles against the actual register map. No physical hardware was used in the verification.

| Choice | Basis and limits |
| --- | --- |
| Carlo Gavazzi ET112 | [Series 100 protocol, pp. 7–8](https://api.gavazziautomation.com/fileadmin/images/PIM/OTHERSTUFF/COMPRO/EM111_EM112_ET112_CP.pdf#page=7). FC04, voltage, current and active power. The template assumes a shore meter and treats 0x7FFFFFFF as overflow. Change the metric names if it serves another role. |
| Technoton DFM 232/485 | [DFM v8 operation manual, Annex D](https://acdcmarineinc.com/wp-content/uploads/2021/12/DFM_%D0%BEperation_manual_v_8.0.pdf#page=111). FC03 fuel rate, temperature and high-resolution total. Confirm Modbus mode. DFM COM has separate framing. |
| DSE GenComm template | [Victron generator register list](https://www.victronenergy.com/media/pg/Venus_GX/en/appendix.html), [DSE sender-fault example](https://www.manualslib.com/manual/1453954/Deep-Sea-Electronics-Plc-550.html?page=38) and [community scaling reference](https://mbmap.nobrega.me/devices/deep-sea-electronics/dse86xx/). Check page 4 scaling, supported sensors and sentinel codes. Only the oil-pressure fault 0xFFFC is preconfigured here. |
| MCS Magnum chiller template | [MCS v17 point mapping](https://www.mcscontrols.com/Documents/MCS/Manuals/MCS-Centrifugal%20V17%20Manual.pdf#page=162). Sensor inputs use FC04 and relays use FC01. Addresses are deliberately empty. Enter the controller's BMS point addresses, units and configured decimals. |
| Two devices | Synthetic example for learning the editor. No manufacturer mapping is implied. |

The `ModbusMapTests` suite exercises register validation, grouped reads, active and passive transports, corrupt frames, mapped values, saved setups, recording, replay and the editor using virtual ports and local sockets.
