# Preview 60 · Service reports

Open **Tools → Service report…** or search for **Service report**. The report uses a snapshot of the current workspace, including the commissioning job, equipment seen on each input, recent checks, findings and signal histories. Advance a replay to the period of interest before opening the editor. Reopen to take another snapshot.

## Choose a copy

**Redacted** is the default. The report presents input counts, recognized protocols, signal health, finding count, manual checklist outcomes and numbered sequence results. It distinguishes simulated tests from observations. The document omits vessel and technician names, source identifiers, positions, individual readings, event times, firmware, free text, plots and camera images. It retains the preparation date and time. Review the preview before sharing.

**Private details** lets you edit the vessel, technician, job reference, observations, recommendations and evidence annotation. These edits belong only to the report. Use the existing commissioning job tools to retain job details for future sessions. Private copies can include locations, serial numbers, device names, model and firmware details, incident descriptions, individual check evidence and other sensitive information. Verify that retained results and the commissioning job apply to the equipment being serviced.

1. Choose up to three signals with retained, verified numeric history. The charts show the time span, elapsed seconds, unit and sampled readings. Large time gaps and angular wraps interrupt the line. Use the annotation to describe the installation, reference instrument and expected response.
2. For a camera still, pause an original recording with its media file before opening the report. Choose **Private details** and check **Include paused camera image**. The app reads the frame only on explicit selection. It requires the same paused recording and cursor, with a preceding frame less than 250 ms old. A capture delay correction already stored in the recording is reflected in the timestamp. No camera or microphone is started. Audio is never included.
3. Use **Previous** and **Next** to review the pages. Selecting **Redacted** clears the image selection. Review each export separately.
4. Save **PDF** for fixed A4 pages or **HTML** for a reflowable browser copy. Choose a new name. The app preserves existing files. Both formats are self-contained and use local rendering, with no external browser, PDF printer or network service required for export.

The PDF uses selectable text for standard Latin characters and Windows font rendering for lines with additional scripts. Text search on those lines depends on the viewer. Keep the HTML for accessible text and machine processing. Only the HTML page layout adapts to the reading window.

## Scope of the evidence

The inventory shows observed source relationships. It cannot establish physical cabling or termination. Firmware and identity depend on the messages actually observed. A missing software field is marked unknown. Recordings can include synthetic data. A simulation result cannot qualify real equipment.

Reports show up to 128 equipment entries, 128 automatic findings in severity order and the latest 256 available test rows. Plot selection uses up to 96 recent numeric histories discovered among the first 512 eligible signals. Each plot uses up to 512 retained samples. Histories are bounded and interruptions may already have cleared earlier samples. The fixed page renderer limits reports to 128 pages. Very long text may require a shorter draft.

The existing offline MCP HTML report can append a sequence section with numbered rows, the observation type and allowlisted outcomes only. It never uses the private desktop draft, camera or raw sequence evidence.

## Verification

`WorkshopReportTests` uses generated heading messages and a synthetic camera image. It checks redacted and private HTML, script escaping, camera opt-in and age limits, stale selection removal, plot inclusion, overflow pagination, file collision protection, PDF references and footer offsets. No physical input is required. For release review, render both PDFs with Poppler and verify their structure and searchable text with an independent reader.
