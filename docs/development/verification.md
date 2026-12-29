# Verification, evidence and cutover

[Plan](../DEVELOPMENT_PLAN.md) · [Board](board.md) · [Contracts](contracts.md)

Use deterministic simulations by default. Track results as passed, failed or untested. A synthetic pass can close a software assignment. Hardware and clean-PC results must be recorded independently before qualifying a release.

## Commands

**Already available** from the inner repository. These commands do not overwrite either existing EXE. The legacy portable test runs a hidden isolated copy. The recording test creates files under `.build/`.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build\Test-CSharpEnvironment.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\docs\development\Get-NextTasks.ps1 -Through G02 -Workers 3 -Forecast
$legacy = Join-Path $PWD ('.build\legacy-' + [Guid]::NewGuid().ToString('N') + '\NMEA2000Diagnostics.exe')
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Build-Portable.ps1 -OutputPath $legacy
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build\Test-Portable.ps1 -ExecutablePath $legacy
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build\Test-Recording.ps1
```

For the optional distribution probe, use `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build\Test-CSharpEnvironment.ps1 -SelfContained`. This may need NuGet for Microsoft runtime packs. For an offline distribution test, append `-PackageDirectory <path>` pointing to a trusted local NuGet feed with the required packages. The ordinary probe uses installed SDK packs. The two results are distinct.

The offline restore check with SDK 11.0.101 identified these direct requirements for the self-contained x64 probe. Recheck `project.assets.json` under the probe's `.build/sdk-*/artifacts/` path after any SDK change. The installed desktop runtime alone was sufficient for the development probe.

| Package | Requested version |
| --- | --- |
| `Microsoft.NETCore.App.Runtime.win-x64` | 11.0.1 |
| `Microsoft.WindowsDesktop.App.Runtime.win-x64` | 11.0.1 |
| `Microsoft.AspNetCore.App.Runtime.win-x64` | 11.0.1 |
| `Microsoft.NET.ILLink.Tasks` | 11.0.1 or later compatible version |

**Current application commands.** Run from the inner repository. Stop a gate on any nonzero exit. [Local preview results and remaining checks](preview-results.md) record the scope of the software pass.

```powershell
.\build\Build-Candidate.ps1 -Gate G01 -Mode Development
.\build\Test-Candidate.ps1 -Task F05
.\build\Test-Candidate.ps1 -Gate G01
.\build\Test-Candidate.ps1 -Gate G02 -IncludeLoad
.\build\Build-Candidate.ps1 -Gate G02 -Mode SelfContained
.\build\Test-Candidate.ps1 -Gate G07 -Mode SelfContained -IncludeLoad -Legacy
```

- Development builds use the installed .NET desktop runtime. Tests use an offline NuGet configuration. On a fresh host with no cached runtime packs run `.\build\Build-Candidate.ps1 -Mode SelfContained -Online` once or use the probe with a local package directory.
- A task selects a suite group. Every gate label now runs the integrated application with the cumulative suite. `-Legacy` runs the preserved Windows PowerShell recording test and checks the round trip in both directions. `-IncludeLoad` adds the real-time one-minute producer test, the desktop incident cycle and an accelerated 30-minute input trace. Use `-LogicalDpi` to exercise the test runner at 96 logical DPI without changing the user’s display. For the extended wall-clock check, add `-PacedSoak`. It replays the same mixed input over 30 minutes. A forecast does no compilation.
- The SDK projects use explicit source lists, unique `--artifacts-path` directories and clean output folders. The package-free test harness exercises fake serial sources, actual WinForms controls and temporary files. No COM port is required.
- For distribution, set `PublishSingleFile=true`, `SelfContained=true`, `RuntimeIdentifier=win-x64`, `IncludeNativeLibrariesForSelfExtract=true` and `PublishTrimmed=false`. Keep symbols outside the portable delivery folder. If restore cannot obtain the runtime packs, mark this validation pending. Keep the framework-dependent build labeled with its installed runtime requirement.
- Save machine-readable outcomes, timings, file hashes, seeds, bounded sanitized logs and off-screen renders under `.build/<ID>/<run>/`. Never commit private recordings. Add a short durable outcome to the board log.

## Regression matrix

| ID | Input or action | Acceptance evidence |
| --- | --- | --- |
| Q01 | Fail open, post-open purge, configuration or queue query including five failing polls | Failure visible, no false Connected state, original reason survives, no leaked handle, one close per owned handle |
| Q02 | Start recording, throw on read, then finish writing queued rows | Report the read failure separately from the writer result, stop admission, flush accepted rows, re-enable safe controls |
| Q03 | Compare both complete adapter packets. Fail Normal → Silent write | Mode byte and checksum verified, last successful context retained, selector restored without recursive write, actual mode unverified |
| Q04 | Split `AA E8 20 FF EE 18 01 02 03 04 05 06 07 08 55` at each boundary | Exactly one complete frame, ID `0x18EEFF20`, PGN 60928, source 32, destination 255, NAME `0x0807060504030201` |
| Q05 | Prefix noise, malformed DLC, bad terminator, `0x38EEFF20`, out-of-range standard ID, remote claim, short claim, valid frame with AA and 55 in the data | No false device. Invalid identifiers rejected. Valid remote or short raw records retained. Count noise and reject reasons. Recover the next valid packet |
| Q06 | 100 frames, disconnect, reconnect immediately, no fresh traffic. Clear after a long session then inject 100 frames over the first second | First rate and load both zero. After clear, 100 frames/s at one second. A UTC clock adjustment leaves monotonic age unchanged |
| Q07 | Set an inactivity threshold, stop only source 15 and advance time beyond the threshold, keeping 35 active | Active count one, seen count two. Separate last claim, last traffic and PGN-specific activity |
| Q08 | Freeze, filter, sort and select while 600 more frames arrive | Stable display, 500 retained by default, full incoming count. In M2 verify all 600 recorded. Clear, resume and expired selection behave explicitly |
| Q09 | Reproduce the [523-row test](../../build/Test-Recording.ps1), including partial clear, French locale, quote, mode change, standard remote and header-only file | 15 ordered columns, 523 rows, no BOM, invariant elapsed time, numeric 255 distinct from global, final remote preserved. `0x18F1122A` maps to PGN 61714. `0x09F1120F` maps to 127250 |
| Q10 | Existing file, missing path, blocked writer, saturation, disk failure during flush, close during stop | No unapproved overwrite, bounded queue, visible partial file, accepted rows accounted for, no double dispose, capture can continue after logging failure |
| Q11 | Isolated EXE, no COM ports, repeated UI updates and close. Check 1100×700 and 1240×820 at 100%, 125% and 150% scaling | No clipped essential controls, correct keyboard order, named views, selection retained, no stale callbacks or PowerShell dependency. Record actual DPI tested |
| Q12 | NAME A repeats at 32, moves to 33, NAME B claims 32, competing live claims then occur | One current binding per identity where known, history retained, no metadata bleed, possible conflict carries evidence |
| Q13 | Interleaved packets, duplicate, missing, reordered fragment, timeout, transport abort, known gap and address reassignment | Exact bytes for completed transfers only. No cross-stream join. Incomplete cases produce evidence. Raw frame, complete message and error counts reconcile |
| Q14 | Per-PGN valid, unavailable and malformed vectors, invalid signed boundaries, two instances and unknown PGN | Units, stated tolerances, raw bit ranges and validity match independent expectations. No fabricated zero, extrema pollution or loss of raw bytes |
| Q15 | Two heading publishers, one missing, then a host-side capture outage | Alert for the affected stream alone. Host faults suppress unsupported device conclusions. One incident lifecycle with timestamps and recovery |
| Q16 | Equal timestamps, pause, silent gap, step, seek into a transfer, backwards seek, EOF and corrupt final record | Rebuilt state agrees with linear run for the same prefix. No stale generation. No adapter access. Original file unchanged |
| Q17 | Spike among a million samples, outage, rotating files, overlapping triggers, comparative export | Bounded memory and visible gap/spike. Rejoined raw sequence matches. Export round-trips. Redaction in M7 also passes planted-value checks |
| Q18 | Silent, unarmed Normal, replay, unverified configuration, contested claim, cancellation, timeout, restart, profile load and reconnect | Zero application transmissions in each disabled case. Simulated successful requests obey targeting, limits and cancellation. Passive builds exclude transmitter implementation |

## Performance

Use the F03 baseline on the same host as C04. Report OS, architecture, build configuration, SDK/runtime, capture settings, CPU, peak working set and output destination. Separate parser-only, full-session and visible-UI measurements. These are proposed engineering targets, independent of physical bus guarantees.

1. Warm up each mode. Run three repetitions of 25 batches × 40 extended eight-byte frames. Use the same input in v1.1 and C#. Report median and range with recording off and with a null writer. Time grid refresh separately with 500 retained rows.
2. Feed 1,000 sequenced frames/s for 60 seconds from an independently scheduled source while recording to a local file. Count 60,000 input frames, 60,000 accepted raw frames and 60,000 ordered CSV rows, with zero unexplained omissions, duplicates or corruption. Report achieved feed rate and invalidate an underfed run.
3. Inject a two-second UI stall. Verify uninterrupted ordered capture, eventual convergence and no replay of stale UI work. Target p95 visible refresh below 50 ms for 500 retained rows on the reference host outside forced stalls. Record p95 and maximum command latency independently.
4. Force a blocked writer until overflow. Expect a single explicit incomplete-log event, bounded memory and continued capture. Verify accounting separately from the success test. Repeat start/stop and disconnect 50 times. Check handles, worker counts and memory after warm-up.
5. Before cutover run a 30-minute soak with mixed traffic, gaps and rotating recordings. Record queue high-water marks and a memory time series. Investigate sustained growth. Preserve the seed and compact results, with no large fixture committed.

## Cutover

The lead maintains a pass, fail or pending entry with version, date, tester, command or setup, and evidence for each row below. A failed gate returns to its owner. No user-facing release or legacy removal is implied by this plan.

- [ ] All relevant software gates passed. Compare legacy success cases and document intentional behavior changes. Provide a compatibility table for CSV, adapter settings and supported Windows architectures.
- [ ] Publish a self-contained candidate and run the isolated EXE as an ordinary user on clean supported Windows 10 and 11 x64 machines without preinstalled .NET 11. Verify launch, UI timer, portable file count, read-only application folder, error handling and clean shutdown. Record other architectures as unverified.
- [ ] On a separately authorized passive setup, verify the adapter and driver, valid traffic at the selected baud, observed behavior of the configured mode, receive rate against an independent trace, unplug, reconnect, idle bus and long recording. Record unknown controller status honestly. Do not combine this with active discovery.
- [x] Open the legacy 523-row, header-only, close and disconnect samples and check that PowerShell can read newly produced ordinary CSVs. The [software record](preview-results.md) covers original-file protection and damaged-input tests. No user files were migrated.
- [ ] Update product documentation, notices, generated screenshots, version metadata, known limitations, checksum and rollback instructions in the same change as the preferred launcher. Retain the old EXE and source until the replacement is accepted.
- [ ] If capture or recording regresses, restore the previous launcher and use the preserved v1.1 build. Keep affected logs intact, record the candidate hash and add a reproducer. No machine-wide setting or driver change is needed for rollback.
