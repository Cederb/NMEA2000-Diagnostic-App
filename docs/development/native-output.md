# Native CAN output

[Adapter setup](../ADAPTERS.md) · [Waveshare](../WAVESHARE.md) · [UCAN](../UCAN.md) · [Output implementation](../../src/App/NativeCanOutput.cs)

## Scope

These paths submit CAN frames to a deliberately selected local output adapter. The ordinary monitor never enables sending. Opening a recording or a saved connection does not activate the output path. Test first with a virtual scenario. Physical compatibility, timing, arbitration and stop behavior remain unverified on hardware.

| Driver | Supported output | Native operation |
| --- | --- | --- |
| PCAN | Classic 11-bit and 29-bit data and remote frames | [PCAN-Basic Write](https://www.peak-system.com/documentation/API/PCAN-Basic.Net/html/41fd5b62-7f8e-49cb-3490-f24e4c6d75bc.htm) using [TPCANMsg](https://www.peak-system.com/documentation/API/PCAN-Basic.Net/html/68f579df-e587-a3bb-9d25-7a7a8ee93550.htm) and [message type flags](https://www.peak-system.com/documentation/API/PCAN-Basic.Net/html/516eda32-8490-74a5-a139-86fa5efaeb88.htm). The selected USB channel must be free. |
| Kvaser | Classic 11-bit and 29-bit data and remote frames | [CANlib canWriteWait](https://webhelp.kvaser.com/canlib/group___c_a_n.htm) with a 100 ms timeout and [explicit identifier and RTR flags](https://webhelp.kvaser.com/canlib/canstat_8h.html). Opens the identified channel exclusively. |
| USB-CAN-B | Classic 11-bit and 29-bit data and remote frames | [Waveshare ControlCAN SDK](https://files.waveshare.com/wiki/USB-CAN-B/Demo/lib/Secondary-lib-dll.zip) via VCI_Transmit, one 24-byte VCI_CAN_OBJ. Uses single send, with no self reception. |
| USB-CAN-FD-B | Classic data and remote frames, plus raw ISO CAN FD data with or without bitrate switching, both identifier widths | [Waveshare ControlCANFD SDK](https://files.waveshare.com/wiki/USB-CAN-FD/Demo/USB-CAN-FD_%20Library.zip) via ZCAN_Transmit or ZCAN_TransmitFD. Single send and payload length in bytes follow the [API manual, sections 2.3–2.6](https://files.waveshare.com/wiki/USB-CAN-FD/Manual/USB-CAN-FD-B-API-Manual.pdf#page=10). |
| UCAN | Classic 11-bit and 29-bit data and remote frames on one candleLight channel | [WinUSB bulk OUT](https://learn.microsoft.com/en-us/windows/win32/api/winusb/nf-winusb-winusb_writepipe), [candleLight host frame](https://github.com/candle-usb/candleLight_fw/blob/master/include/gs_usb.h) and [gs_usb echo handling](https://github.com/torvalds/linux/blob/master/drivers/net/can/usb/gs_usb.c). Requires one supported bulk IN and OUT endpoint and matching echo slots. |

Nominal rates are 125, 250, 500 and 1,000 kbit/s. NMEA 2000 defaults to 250 kbit/s. Select a raw CAN profile for FD at 2 or 5 Mbit/s on a supported Waveshare FD adapter. The FD data length must be 0–8, 12, 16, 20, 24, 32, 48 or 64 bytes. Sending ESI, error frames, FD remote requests or payload bytes in a classic remote request is rejected. PCAN, Kvaser and candleLight use their existing classic-only profiles in this build. Firmware and hardware variants vary.

## Operating limits

- Use an isolated test network. Verify the selected model, channel, rates, wiring and intended recipients before enabling output. Normal mode can affect a bus even before the first requested frame. Changing the hardware or Windows enumeration can change the mapping of numbered channels.
- The application submits one native write at a time and never automatically retries an uncertain submission. Driver or controller queues can still contain frames after a stop request. A successful driver return or USB echo does not establish that the intended equipment received or acted on a frame.
- The native owner thread performs open, send and release on the same thread. Open is bounded to 4 seconds, each send to 500 ms, and the final join to 500 ms. A driver that remains blocked is reported as an unconfirmed close. A native call already inside a vendor DLL cannot be forcibly recalled. Its process-local channel reservation stays held while that worker is still running. Check the physical adapter before attempting another run.
- UCAN uses a 100 ms USB output timeout and waits up to 150 ms for the matching firmware echo. Manual output ignores regular CAN frames. [Interactive sessions](../MCP_OUTPUT.md) decode them while waiting for an echo and between sends on the same handle. Missing replies, short transfers, overflow or controller errors stop the run. The ordinary capture path keeps its existing endpoint requirements.
- The Waveshare paths use the same [verified local SDK installation](../../build/Install-WaveshareLibraries.ps1) as monitoring. Transmit exports are bound only during an output request. The reviewed x64 headers declare 20-byte classic and 76-byte FD transmit records for ZCAN, with transmit type after the frame. Receive buffers have different layouts.

## Verification

[NativeCanOutputTests](../../tests/Integration/NativeCanOutputTests.cs) use synthetic packets, fake vendor devices and fake USB transfers. They exercise field offsets, standard and extended identifiers, remote DLC handling, FD byte lengths and BRS, invalid flag rejection, failure counts, cancellation, echo timeouts, exclusive output ownership, thread affinity and release. Tests do not open a real CAN adapter. Hardware qualification requires a separate bench exercise with an independent receiver.
