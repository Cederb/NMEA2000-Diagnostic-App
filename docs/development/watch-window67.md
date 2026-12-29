# Preview 67 · Unattended monitoring

From the main **Marine diagnostics** window, open **Tools → Unattended monitoring…** to record passive traffic for an extended period. The dashboard owns the settings. A separate worker records one continuous session in the background. The incident monitor remains available for shorter event-triggered windows and synchronized media.

## Start a watch

1. Under **Inputs and storage**, use the configured passive channels or choose **+ Add input…**. Check the names, endpoints and protocol. A checkbox selects a channel for this session. **Edit…** and **Remove** affect the watch draft only. **Use workspace inputs** reloads the available configurations from when the window opened.
2. Stop any live receiver already using a selected channel in **Connections**. Supported inputs include passive serial and network streams, monitor-only Modbus, supported silent CAN adapters and receive-only gateways. Do not rely on a software request alone to verify physical listen-only behavior. Confirm the adapter firmware, gateway mode and network settings independently.
3. Choose an existing private local folder. Each session gets its own `LongWatch-…` folder. Set the rotation interval and file size. The worker starts another independently replayable `.marine` file when either limit or the archive row limit is reached.
4. Review the disk and retention settings below. Enable optional retries, keeping the computer awake or automatic launch only as needed. Click **Start recording** and review the destinations and selected behavior before confirming. The worker has no polling, active output, media or agent grants.
5. On **Recording status**, verify every receiver and the saved count. Check that the selected folder is accessible and compare progress after the first rotation. Choose **Hide to tray** to hide both windows. Double-click the tray icon to return. **Close window** leaves an active watch running. Use **Stop recording** to finish the current file.

![Background watch with one receiving input and one pending retry](../screenshots/preview67-dashboard.png)

## Manage storage and interruptions

- **Session budget** limits the retained recordings in this new session. Keep space for the next file and its index. The worker also maintains a 512 MiB disk reserve. Other applications can consume disk space during a watch. The remaining-time estimate depends on recent throughput and can be unavailable with rolling retention.
- **Retention** defaults to preserving every segment. Enabling **Keep latest** permits deletion of older verified recording files from this session after later segments close. A budget smaller than the rolling set plus the next file can stop recording before old files expire. Archive important evidence independently.
- **Receiver failure** optionally retries a failed input a bounded number of times. **No messages** flags a quiet receiver. Silence alone does not trigger a retry. The per-input table shows counts, gaps, losses, retries, the last packet time and upcoming retry time. The interruption list uses UTC.
- **Sleep** requests wakefulness while the worker runs. Closing the lid, forced sleep, shutdown or loss of power can still interrupt capture. Test the actual computer and adapters before leaving a watch unattended.
- **Recover session…** inspects a stopped or interrupted session folder. If an incomplete final segment can be recovered, the application writes a separate recovery file. Keep originals and matching indexes together. Use **Tools → Search recording history…** to review completed recordings.

## Profiles and automatic start

**Save as…** creates a new local `.watch.json` file containing the profile name, connection details, recording folder, recording limits and retry policy. This is private information. **Open…** stages the file without opening inputs. Portable profiles always clear sleep, sign-in and interrupted-session choices on import. Check the endpoints and retention selection before using any imported profile.

- **Start recording at Windows sign-in** lets the application launch and begin the selected watch when that user signs in. It requires the published executable to remain available in the chosen location.
- **Resume interrupted recording on next app launch** restarts an interrupted watch when the application next opens normally. This option alone does not start Windows or launch the app. A normal stop clears interruption status. A resumed watch uses a new directory.
- **Apply automatic start…** stores those local choices without starting a recording immediately. Starting manually also applies the selected automatic settings. **Disable automatic start** turns off both choices while leaving a running watch in progress.

## Verification

`WatchWindowTests` uses generated profiles, simulated receiver status and isolated delegates. It checks passive-input validation, privacy boundaries, profile round trips, overwrite protection, opt-in defaults, explicit disable and the dashboard lifecycle. It does not open devices, alter Windows startup, change power policy or create an operating-system tray icon. Long-duration physical monitoring and actual sign-in behavior require local validation.
