# Reproduce an intermittent electrical fault on a boat

The Windows distribution includes `dist\Boat-investigation\Healthy.marine` and `Incident.marine`. Both are generated, 30-second recordings of the same simulated vessel. Each has three inputs, a 640 × 360 camera and a 16 kHz microphone. Keep each matching `.index.json` and `.media` file beside its recording. The example uses no customer data or physical devices.

## Investigate the incident

1. Open `Healthy.marine`. Choose **Tools → Investigate faults…**, then **Analyze** and **Save scan as baseline…**. This is the reference for normal operation.
2. Open `Incident.marine`, analyze the same interval and choose **Compare to baseline…**. The Bridge input is an NMEA 2000 network. Engines carries SAE J1939. Gateway carries NMEA 0183 headings and RPM.
3. On the [diagnostic timeline](timeline56.md), compare battery voltage, battery current, true heading and engine RPM. Inspect individual packets around 12 seconds. Set marker A at the battery voltage change and B at the first audible warning. The generated delay is 300 ms.
4. Advance to 16.45 s. Compare the returned Bridge heading with the Gateway reading. The simulated engine continues reporting throughout the heading interruption.

| Elapsed time in the incident | Expected observation |
| --- | --- |
| 0 s | Heading unit at source address 35 claims its address. |
| 12.000 s | Battery voltage falls from 12.6 to 9.2 V. Current changes from −4.5 to −180 A. |
| 12.100 s | Engine interface reports low system voltage in PGN 127489. Last heading before the interruption. |
| 12.200 s | Panel voltmeter reads 9.2 V. |
| 12.300 s | Amber warning lamp lights and a 200 ms, 880 Hz tone starts. A second tone starts at 12.700 s. |
| 14.500 s | Battery voltage and current return to their previous values. |
| 14.600–14.800 s | Engine voltage flag clears, then the voltmeter returns to 12.6 V and the lamp goes out. |
| 16.000 s | Source 35 repeats its address claim. |
| 16.300 s | Bridge heading resumes at 90.9°. |
| 16.450 s | The Gateway HDT sentence reports 90.9°. |

The incident also includes a heading firmware version change from 1.4 to 1.5, heading cadence changing from 10 to 5 Hz and gateway delivery delay increasing from 30 to 150 ms. At 5 Hz the missing interval is evident when the next expected reading fails to arrive at 12.300 s. Exact timeouts depend on the rule being applied.

An address claim is evidence of a reannouncement. It cannot prove a device reboot. The timing of this supply disturbance makes a shared electrical problem plausible. Check the power source, connections, network and independent measurements before assigning a cause. No thruster command or device reset diagnosis is encoded in the example.

## Instrument calibration reference

Coordinates are full-resolution image pixels measured from the top left. The digital readout shows three digits with one decimal place. The analog scale uses angles clockwise from the upward vertical.

| Instrument | Geometry and calibration |
| --- | --- |
| Analog voltmeter | Center (174, 180). The cyan needle extends 113 pixels. 8 V at −135°, 12 V at 0°, 16 V at 135°. |
| Seven-segment readout | Rectangle (366, 95), width 222, height 104. Three equal-width white digits. Divide the integer reading by 10. |
| Warning lamp | Center (397, 257). Inspect a 24 × 24 pixel square centered on this point for amber light. |
| Alarm sound | Mono 16-bit PCM, 16 kHz. Each 100 ms block contains 1,600 samples. |

`VesselFaultExampleTests` generates both recordings from the application's packet builder and synthetic camera and audio samples. It reopens each file and checks the signal values, legal packet order, alarm and recovery, camera illumination, selected timestamps and tone frequency.
