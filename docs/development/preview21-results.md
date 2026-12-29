# Preview 21 verification · CAN adapters

[Adapter guide](../ADAPTERS.md) · [Test suite](../../tests/Integration/CanAdapterTests.cs) · [Simulated CANable FD file](../samples/simulated-canable-fd.csv)

Windows x64, .NET SDK 11.0.101. Checked on 25 December 2026. **No physical CAN channel or COM port was opened.** No driver or firmware was installed. Neither optional vendor DLL was present in the system directory. The PEAK and Kvaser tests exercise the message decoders and simulated vendor interface. Calls into the vendor libraries remain untested.

## Reproduction

```powershell
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -IncludeLoad -Legacy
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -LogicalDpi
.\build\Test-McpDesktop.ps1
```

The first command ran the full release checks. The second runs the whole suite in the 96 DPI layout. This release also ran the five affected suites separately at 96 DPI. The last command builds a runner and exercises the packaged desktop bridge. The local user session must allow the MCP named pipe.

## Results

| Area | Evidence |
| --- | --- |
| Driver selection | Device and driver label validation, no automatic firmware assignment on a new COM port, 115200 baud selection for CANable, vendor and USB selection, serial fields hidden for WinUSB and PCAN. |
| Serial configuration | Simulated CANable version, speed, data rate, silent request and close. Unknown firmware and a rejected mode command prevented an open. The LAWICEL branch required acknowledgements, including silent open. Checked Seeed operation mode and checksum independently from Waveshare. |
| Input | Partial and joined SLCAN lines, 11/29-bit data, remote frames, optional timestamp suffix, status records, rejection, oversize recovery and invalid identifiers. PCAN and CANlib layout, echo, error and overflow tests. Native handle lifetime stayed on one thread in simulated Marine and single-network sessions. |
| Recording | Mixed 18-row sample with all 16 FD DLC codes, through 64 bytes, plus a classic and an FD frame without switching. Verified strict CSV import, export, replay, Marine import, invalid DLC rejection, and separation from classical NMEA traffic. |
| MCP | Checked shared driver capabilities and opaque network references. The example COM port was absent from the returned status. |
| Regression | 50 suites passed at native 144 DPI. `CanAdapterTests`, `CanWorkspaceTests`, `HomeTests`, `MarineCentreTests` and `UcanTests` passed at 96 DPI. Checked manager and FD input renders. Legacy CSV round trip passed for 523 rows and 15 columns. |
| Load | Paced software capture recorded all 60,000 frames at 999.93 frames/s. The accelerated 30-minute test processed 178,800 rows, six gaps and six segments. These results do not measure USB throughput. |

## Hardware checks still required

For each adapter, record the board revision, firmware, USB identity or vendor runtime, Windows version, channel and bitrate. Use a correctly terminated, isolated test network and an independent observer.

1. Check discovery, explicit selection and disconnect. Test stale selections, multiple boards, unplugging and reattaching. For Kvaser, verify channel renumbering. For PCAN, check busy and unavailable channels.
2. Independently confirm listen-only operation at the selected bitrate and verify that failed configuration leaves the controller offline. Verify Normal acknowledgement separately on the bench.
3. Compare raw IDs, both widths, remote frames, payloads, counts and loss indications against the observer under sustained load. Check FD at both data rates on compatible CANable 2.0 firmware.
4. Save and reopen recordings. Repeat with multiple simultaneous Marine inputs. Check that sharing status never reveals the physical port or allows adapter control.

Physical bench transmission remains unqualified and unavailable.

## Windows package

Passed isolated startup, the 23-tool stdio MCP smoke check, a mixed-instrument test with 42 comparisons, and desktop sharing through the packaged client. The release runner ran `AgentTests` with `--agent-client` pointing to the final executable. A separate stdio run opened the simulated FD CSV through `--capture`, sought to the end and read all 18 traffic entries with one 64-byte frame and zero rejected records.

- `dist\NMEA2000Diagnostics-2.0.0-preview.21-win-x64.exe`
- 128,926,394 bytes
- SHA-256 `E3B360701DC6569A187CD41CE37DFAF438B39681E16F0E78AC126209BC1D716A`
