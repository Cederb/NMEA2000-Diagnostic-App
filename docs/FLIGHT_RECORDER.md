# Record and review marine incidents

For continuous background capture, use [Unattended monitoring…](development/watch-window67.md). That watch owns its receivers and can stay active in the tray. This guide describes the separate, trigger-based incident monitor with optional synchronized media.

Use **Tools → Incident monitor…** to keep a rolling history of selected inputs. When any enabled trigger fires the monitor saves all checked inputs together in one recording. The continuous recorder remains available independently. Leave it running as well if your investigation needs the entire session.

## First watch

1. Open a live input with **Connect & monitor**. Add other receivers in **Connections**. If the instrument display or sound is relevant, start local preview first in **Tools → Camera & microphone…**.
2. Open **Incident monitor…**. Check the inputs you need or use **Select all**. **Refresh** updates the list. Inputs added after arming stay outside this watch.
3. Choose a private local folder. Configure what should start an event. The interruption, silence, missing source, simple threshold and advanced rule are independent triggers. Clear the other boxes to run the advanced rule alone.
4. Choose the seconds to keep before and after the trigger, then set the cooldown. For a silence trigger, allow more history than the silence timeout. Check the storage budget. By default existing events are retained until the monitor reaches a limit. **Keep newest** permits automatic deletion of older, unchanged events created by this arming only.
5. For synchronized media, explicitly check **Camera**, **Microphone** or both. The watch can use only its original preview and samples after arming. Replacing the preview requires new consent. MCP sharing is a separate choice. Watch files can include identifying packet data, images and conversations.
6. Select **Arm monitor**. Use **Capture now** to check the workflow. The display shows packet loss, rejected input, shortened windows and suppressed triggers. Closing the monitor disarms it. Keep the computer awake.
7. Select **Stop monitor** and wait for finalization. Use **Review or recover…** or **Tools → Review incidents…**. Select the `Watch-…` folder and a row. **Open at event** is available once the receivers and bench are stopped. Use **Timeline…** for packet, signal, audio and image review.

![Choose inputs, evidence and triggers](screenshots/preview62-inputs.png)

## Configure a compound rule

Choose **Edit rule…**. For a suspected supply interruption choose an ordered sequence. Add a battery voltage fall and a repeated address claim on the relevant networks. Choose the allowed interval and test against retained packets. A repeated address claim can also be a normal reply to a request. Consider a separate instrument measurement and supply check. Adjust values to the equipment and expected reporting periods.

![Condition editor](screenshots/preview62-trigger.png)

## Interrupted recording

After the original process has stopped, choose its watch folder and **Recover interrupted event…**. Inspect the recovery message, report and any recovered copy. The trigger time may fall outside the packets on disk. In that case the review opens at the closest available boundary. Unflushed samples and time before arming cannot be reconstructed. Keep the original folder for further investigation.

![Review recorded incidents](screenshots/preview62-review.png)

## Coverage and limits

- Receiver input is collected ahead of the display queue. A separate bounded queue, history, event writer and per-session budget limit resource use. Review gap counts and event coverage. An indexed recording can still have missing intervals.
- The media history is limited to 64 MiB. High frame rates, large images, startup time and device buffering can shorten the available window. Compare timestamps with the resolution and correction of each track.
- Reconnect is opt-in and limited to eligible passive inputs. It does not start polling or reactivate output. Check the summary before treating a quiet network as a missing device.
- A session is a local interactive watch. Windows sleep, interruption or disk exhaustion can prevent further capture. There is no unattended boot service.

[Recorder internals](development/flight61.md) · [Storage and consent](development/storage61.md) · [Advanced rules](development/triggers62.md) · [Timeline](development/timeline56.md)
