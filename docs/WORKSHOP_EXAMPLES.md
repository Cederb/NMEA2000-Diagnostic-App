# Workshop examples for Windows x64

[Back to the feature overview](../README.md) · [Download the workshop ZIP](https://github.com/Cederb/NMEA2000-Diagnostic-App/releases/download/v2.0.0-preview.72/Marine-Diagnostics-Preview-72-win-x64.zip) · [Release notes and checksums](https://github.com/Cederb/NMEA2000-Diagnostic-App/releases/tag/v2.0.0-preview.72)

The ZIP includes the Preview 72 executable, two synthetic recordings with video and sound, a healthy baseline and a [quick start](Preview72-Start.txt). The voltage test uses the files in the ZIP. The engine and serial exercises also work in the [standalone application](https://github.com/Cederb/NMEA2000-Diagnostic-App/releases/download/v2.0.0-preview.72/NMEA2000Diagnostics-2.0.0-preview.72-win-x64.exe). None of these exercises needs a connection to equipment.

![Diagnostic timeline showing a drop from 12.6 to 9.2 volts, the simulated instrument panel and two alarm pulses. Markers A and B are 300 milliseconds apart.](screenshots/preview72-timeline.png)

*In this simulation, the voltage drops from 12.6 to 9.2 V. The display changes after 200 ms. The lamp and alarm respond after 300 ms.*

## Reproduce the fault without hardware

1. Extract the **workshop ZIP**, run the EXE and choose **Open recording…**. Open `Boat-investigation/Incident.marine`. Keep the companion files beside it.
2. Pause replay and open **Timeline… → Signals…**. Select **Voltage** for the test battery on **Bridge**.
3. Mark the drop at 12 seconds with **Set A**. Step forward with **+100 ms** until the lamp comes on. Choose **Set B** to measure the delay.
4. Choose **Listen 2 s** to hear both alarm pulses. Use **Inspect packet** to see the traffic at the cursor.

<details>
<summary><strong>Check the gauge, lamp and alarm automatically</strong></summary>

Return to the beginning of the recording and pause. Open **Tools → Equipment tests… → Workshop procedure…** and select **Panel example**. Choose **Rehearse** to simulate the bus traffic. The camera and sound checks remain inconclusive until you select **Check camera / mic** and **Check from cursor** to use the recorded media.

The example passes all eight checks, including the return to 12.6 V and the alarm going quiet.

![Eight passing checks with measured delays for voltage, display digits, warning lamp, alarm and recovery](screenshots/preview71-procedure.png)

To see how the display was read, go to 14 seconds and open **Tools → Inspect instrument panel…**. Select **Seven-segment display → Use boat example** and analyze the last five seconds. The first two images after the drop still show 12.6 V.

![Panel inspector comparing a seven-segment reading with the bus voltage and highlighting the first matching frame](screenshots/preview65-panel.png)

[Workshop walkthrough](development/workshop71.md) · [Calibrate your own instrument](development/panel65.md)

</details>

## Two more simulations to try

Both examples are built into the app. You can run them without an adapter or sample files.

| Does the engine reach 3,000 rpm in time? | Which battery reading changed? |
| --- | --- |
| [![Engine simulation with six passes and one missed RPM deadline](screenshots/preview72-deadline.png)](screenshots/preview72-deadline.png) | [![Gateway comparison showing a battery monitor at 72% and a VE.Direct meter at 75%](screenshots/preview72-serial.png)](screenshots/preview72-serial.png) |
| Open **Tools → Equipment tests…**. Select **Engine panel → Use preset** and **Run simulation**. Change **By (ms)** on step 3 to `1000` and run again. The ramp now misses its deadline. The other six checks pass. | Open **Tools → Examples → Serial workshop**. At seven seconds the battery monitor reads 72% and the VE.Direct meter reads 75%. Compare their source packets, then press **Play**. The readings agree again at ten seconds. |
| [Try navigation, wind, tanks or J1939](development/equipment57.md) | [Explore the serial workshop](SERIAL_WORKSHOP.md) |

## Search both recordings

Open **Tools → Search recording history…** and select both recordings in `Boat-investigation`. Search for `metric:battery.voltage` on **Bridge** with unit **V**, **Below** and a limit of 10.5. Select **First per episode** to group 25 low readings into one event. Use **Open at packet** to inspect the first reading in context.

[Recording history](development/history68.md) · [Compare with the healthy baseline](INVESTIGATIONS.md) · [Review the incident with an agent](development/investigation72.md)
