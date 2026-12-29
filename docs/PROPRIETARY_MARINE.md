# Proprietary marine reports and switching · Preview 14

The marine dashboard adds selected measurements from 39 proprietary variants in the [bundled CANboat catalog](../src/Catalog/canboat.json). A shared PGN can carry several unrelated layouts. The decoder checks length, manufacturer, industry and every available discriminator before accepting a layout. Unmatched and ambiguous messages stay available as raw evidence.

| Family | PGNs | Examples shown |
| --- | --- | --- |
| BEP Marine CZone | 65283, 65284, 65295, 130817, 130822, 130825 | Channel modes and values, circuit bitmap, alarm fields, AC and DC output current and level, Control X Plus raw values |
| Maretron | 65284, 130823, 130826, 130836, 130837 | Breaker current, temperature, indicator reports, switch counts and elapsed times |
| SeaTalk | 65345, 65359, 65360, 65379, 130847 | Wind datum, pilot heading, target heading, pilot mode, node voltage |
| Garmin autopilot | 126720 | Mode, measured turn angle, rate of turn, voltage and two RPM variants |
| Yamaha | 65314 | Gear neutral indication |
| Furuno | 65280, 130827 | Heave, NavPilot rudder angle |
| Navico | 65309, 65313 | Wireless battery state and depth quality |
| Airmar | 65408, 65409, 65410, 130880 | Depth quality, pulse counts, device temperature, supply voltage and weather |
| Simnet | 65305, 65340, 65341 | Pilot mode, mode state, autopilot angle |
| Mercury | 130822, 130825 | Engine state, malfunction indication, trim profile and flags |
| Sleipner | 130817, 130827 | Thruster status, motor voltage, current and thrust |

CANboat marks 37 of these variants incomplete. Their projected readings are tentative. The two complete layouts are Maretron 130836 and 130837. Completeness describes the catalog entry. All Preview 14 checks used synthetic data and onboard validation remains pending.

## Interpreting circuit changes

- PGN 127501 supplies the 28 two-bit indicators for each switch bank. PGN 127502 carries commands and never establishes a state. PGN 127500 contributes only the tentative state and status fields by connection.
- CZone module IDs, output pages and channel selectors keep separate histories. A circuit bitmap remains a bitmap. Raw fields retain their original labels. An alarm type alone cannot establish that an alarm is active.
- [Victron](VICTRON.md) channel status `0xDF07` can mean output state or input fault. The dashboard needs a channel type report (`0xDF06`) to classify an output. Directed writes and channel controls do not establish output state.
- Changes compare valid, fresh reports from the same signal. A stale report, unavailable value, error or capture interruption breaks continuity. The first valid sample afterwards establishes a new baseline. The history holds 1,024 changes across up to 4,096 currently tracked signals.
- Transitions reflect sampled reports. Rapid changes between samples may be missed. Source, instance, layout, bit position and frame evidence are available when inspecting a reading.

## Reproducing the checks

Run `./build/Test-Candidate.ps1 -Task Protocol` from the app directory. [MarineVendorTests](../tests/Decoders/MarineVendorTests.cs) sends each selected layout through the transport and snapshot pipeline. Separate wire fixtures check vendor collisions, AC and DC scaling, bank and page identity, control exclusions, missing data and recovery. No hardware connection is needed.
