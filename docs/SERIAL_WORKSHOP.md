# Serial workshop and marine gateways

[Supported hardware](HARDWARE.md) · [Start the app](CSHARP_PREVIEW.md) · [Vessel workspace](VESSEL_WORKSPACE.md) · [Active output on an isolated bench](development/stream-output.md) · [Delivery and test record](development/previews-31-39.md)

## Try a fault in two minutes

1. While disconnected, select **Tools → Examples → Serial workshop** or search for `serial workshop` with **Ctrl+K**. This opens a simulation at seven seconds. No hardware, files or network connection are required.
2. **Gateways** compares the JK-PB battery monitor at 72% with a VE.Direct meter at 75%. Select **Original packet** to inspect the battery reading. Use **Back** and select **Translated packet** for the other meter. The comparison measures a difference of three percentage points. Neither instrument is assumed correct.
3. Press **Play**. The meter returns to 72% at ten seconds. Look in **Faults** for evidence of the disagreement after the readings match.
4. Open **Traffic** and find **Unknown serial**. Select a packet, choose **Inspect bytes…** and select **Find matching decoders**. Try **Yacht Devices RAW** to see NMEA 2000 position PGN 129025. This only decodes the retained sample. It leaves the original bytes and connection settings intact.
5. For a file-based test, open [the same simulated recording](samples/serial-workshop.marine) using **Open recording…**. Seek to seven seconds. The built-in workshop selects the comparison for you. When opening a file, use **Pair signals…** to select the two `battery.soc` signals.

![Two battery readings in the simulated workshop](screenshots/preview40-workshop.png)

## Choose an input

Try **Connections → Find input…** to search by model or protocol. To choose the hardware first, use **Connections** on a new workspace or **Connections → Add input…**. Select the hardware first, then the protocol. Choose **Save stopped** to review the setup before starting. For one input, choose a protocol and channel in **Connect a bus**. Select **Connect & monitor** or **Connect & record…**.

| What you have | What to select |
| --- | --- |
| Yacht Devices Wi-Fi or Ethernet gateway | [Yacht Devices](#yacht-devices-over-wi-fi-or-ethernet) for RAW frames or translated NMEA 0183 |
| A serial device with an unfamiliar format | [Raw serial](#identify-an-unknown-stream) on a compatible COM port or a TCP/UDP stream |
| A differential NMEA 0183 talker, AIS or Gill wind instrument | **USB-RS422** with the corresponding decoder and line settings |
| Local RS485 adapter or network serial server | [USB-RS485](USB_RS485.md) or [RS485 over Ethernet](WAVESHARE.md#rs485-over-ethernet) |
| Modbus meters, controllers and sensors | [Observe reads, build a map or import a CSV](MODBUS.md) |
| Pylontech LV, JK legacy, JK-PB or Victron equipment | [BMS and Victron serial guide](SERIAL_POWER.md) |
| Gill, B&G Fastnet, J1587, Torqeedo, LLS, DFM, DMX512 or RDM | [Instruments, engines and auxiliaries](SERIAL_INSTRUMENTS.md) |

The adapter must match the electrical interface. Some decoders require a dedicated receiver. Monitoring observes existing traffic. Starting a Modbus poll sends read requests. In the separate [output editor](ACTIVE_OUTPUT.md), raw and recorded messages can include commands that affect equipment. Use an isolated test setup.

![Connection families](screenshots/preview40-empty.png)

## Yacht Devices over Wi-Fi or Ethernet

Choose the model that matches the installation. See the [YDWG-02 Wi-Fi gateway](https://www.yachtd.com/downloads/ydwg02.pdf), [YDNR-02 router](https://www.yachtd.com/downloads/ydnr02.pdf) or [YDEN-02 Ethernet gateway](https://www.yachtd.com/downloads/yden02.pdf) manual for server configuration.

1. For PGNs, configure a gateway server for **RAW** and **Transmit Only** from the gateway to the computer. Check the server filters. A translated NMEA 0183 feed omits original CAN frames. On a factory YDWG-02 access point, `192.168.4.1` and TCP port `1456` normally supply NMEA 0183. Use a separate RAW server if you need both formats.
2. From **Connections → Yacht Devices**, select **Yacht Devices RAW**, enter the actual gateway IPv4 address and match the transport. Port `1459` in the example is a suggested separate port. Confirm it on the device.
3. For **TCP client**, enter the remote server port. For **UDP listener**, enter the local destination port and ensure the gateway sends to this PC or its subnet. The listener filters the gateway IP and retains the first sender port. A generic UDP instrument input uses a local bind address instead.
4. Optionally select **Listen for up to 6 seconds**. This opens a temporary connection to identify the format. It sends no setup commands. A quiet network or filter can make the result inconclusive.
5. Choose **Save stopped**, review the endpoint, then **Start input**. Open **Traffic** and search for a PGN. If the test detects NMEA 0183, either change the server format or select **NMEA 0183 and AIS** for translated sentences.

![Receiving RAW frames from a Wi-Fi gateway](screenshots/preview39-yacht.png)

Alternatively, start in **Connect a bus** with **NMEA 2000 / VE.Can** and your Yacht Devices model. Choose **Set up connection…** or **Set up & record…**. Confirm the RAW endpoint. This path starts the receiver after you accept the settings. See [connection workflows](development/preview44-49-connection.md).

The RAW decoder uses `R` records and rejects `T` transmit echoes. **Use gateway intervals** anchors the first gateway time of day to the PC clock, handles midnight and keeps PC arrival UTC alongside the reconstructed time. A backwards jump or drift over two seconds resets the reference. Check the packet details for a timing note. Use **PC arrival time** when measuring delivery to the computer. Neither choice synchronizes independent clocks.

## Identify an unknown stream

Select **Raw serial · hex and ASCII**. Match the COM port, baud, data bits, parity and stop bits, or configure the remote serial server. Save, start and record the input if you need the original bytes later.

| Packet boundary | Useful when |
| --- | --- |
| Idle | Devices pause between messages. Start with 40 ms and adjust between 5 and 5000 ms. |
| Line feed or carriage return | Each record ends with the selected character. |
| Fixed length | Each message has a known size between 1 and 4096 bytes. |
| Byte delimiter | A particular byte marks an end. Enter it as two hexadecimal digits. |
| Read chunks | You want to inspect data as delivered. Operating system reads can split or combine messages. |

Raw packets are limited to 4096 bytes. Boundary bytes and incomplete tails at a normal stop are retained. For a stream with sparse or fragmented traffic, compare different boundaries before concluding the protocol is wrong.

![Raw serial setup with a custom baud and byte delimiter](screenshots/preview39-raw.png)

In **Traffic → Inspect bytes…**, compare hex and printable characters or choose **Changes from the previous packet**. The offline decoder check uses up to 32 contiguous packets from this input through the selected packet, at most 16 KiB and 128 frames per decoder. It stops at a capture gap. Missing timing, a short capture or a lost message boundary can prevent identification.

![Trying Yacht Devices decoding against captured bytes](screenshots/preview39-preview.png)

Confirm a match against the device and known values. LLS and DFM can share a packet layout. DMX512 requires preserved BREAK events or a bridge that sends one complete frame per UDP datagram. The automatic check skips DMX512. Use [the coverage notes](SERIAL_INSTRUMENTS.md) before interpreting provisional or manufacturer-specific fields.

## Inspect with an AI agent

With the [offline MCP server](MCP.md), call `marine_open` with `{"source":"serial"}`, then `marine_gateways`. Ask for `marine_traffic` with `{"pgn":129025}` and use the returned network and sequence to inspect a packet. Seek to 13 seconds and repeat the gateway query. Raw data and printable serial text require private access. The workflow does not open a port or start polling.
