# Commissioning worksheet · Preview 15

**Status on delivery — all onboard checks pending.** Use this worksheet with [Marine → Commissioning](MARINE_DIAGNOSTICS.md#commissioning-and-handover). A simulated or loopback run verifies software only.

## Record the installation

| Field | Entry |
| --- | --- |
| Vessel, job reference, date and technician | |
| Application version and recording filenames | |
| Applicable installation drawings and device documentation | |
| Operating condition, vessel state and UTC clock source | |
| Reference instruments, units, calibration and site tolerances | |
| Access limitations, exceptions and outstanding work | |

Use a row for each interface. Attach its actual identifier and the corresponding input name. Keep serial numbers, site addresses and network details in the private job record.

| Network | Interface and firmware | Protocol, version and rate | Connection and listen mode evidence | Reference | Status |
| --- | --- | --- | --- | --- | --- |
| | | | | | Pending |
| | | | | | Pending |
| | | | | | Pending |

## Inspect and record

Follow the equipment manufacturer's procedures for the installation. Agree on the applicable tolerance and reference before making a comparison. Work within the vessel operator's authorized test conditions. Keep interruption and recovery exercises on an isolated bench. The software cannot establish physical wiring, termination or adapter silence from ordinary capture data.

| Check in the app | Evidence to record | Initial outcome |
| --- | --- | --- |
| Physical installation and connector inspection | Interfaces present, observed condition and differences from the installation drawing | Pending |
| Backbone power and termination check | Independent inspection or measurement record, instrument and applicable manufacturer criterion | Pending |
| Interface, driver, firmware and silent configuration | Driver, firmware, link speed and bench evidence for the selected mode. Identify any intentionally configured Modbus read. | Pending |
| Device inventory and instance assignments | Map source addresses, NAMEs, instances, product identity and circuit labels to installed equipment. Record any duplicate or unresolved source. | Pending |
| Navigation, depth and heading reference comparison | Simultaneous UTC readings, fix quality, true or magnetic reference, depth offset and observed differences | Pending |
| Propulsion and gateway reference comparison | Identify engine and instance at both endpoints. Record original and translated readings, units, UTC, tolerances, offsets and packet numbers. | Pending |
| Electrical readings and current direction | Bank identity, state of charge, power source, direction during known consumption or charging, meter scale and independent readings | Pending |
| AIS and legacy input verification | Talker, receive channel, sentence type, checksum and fragment handling, instrument display comparison and any rejected traffic | Pending |
| Switch indications against the physical panel | Source, bank and channel, observed state, report time and verification of tentative labels during normal operation | Pending |
| Recording, recovery and handover | Reopened capture, reproduced findings, separate bench recovery record, outstanding failures and report recipient | Pending |

For each row, use **Inspect…** and enter the observed result, comparison criterion, reference and time. Mark **Pass** only after verification, **Fail** for an observed failure or **Not applicable** with a reason. Keep untested items **Pending**. If the run contains data loss, identify the affected interval and record what can still be established.

## Retain the evidence

Save the private job, original recording and reference notes together. Verify the selected job and recording before exporting the service report. Review the redacted copy for timing, operational and meter information before sharing. After corrective work, preserve the original job and record the retest in a new copy. A completed checklist records the operator's observations. It does not certify the vessel or its equipment.
