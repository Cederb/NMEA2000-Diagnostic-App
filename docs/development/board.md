# Implementation board

[Plan and dispatch instructions](../DEVELOPMENT_PLAN.md) · [Interfaces](contracts.md) · [Test gates](verification.md)

Only the coordinator edits this table. Each row links to one assignment. Order gives dispatch priority among ready tasks. An accepted module may exist in the checkout before the milestone that enables it. A G row integrates a testable C# build. It never authorizes publishing.

- `todo` can start when every dependency is `done`. `active` reserves a worker or the lead. `blocked` needs a reason below the table. `done` means the coordinator has accepted evidence and the code is available in the integration checkout.
- `Worker` owns `src/<Area>/` and `tests/<Area>/`. A tests-only brief limits that scope to tests. `Lead` owns the shared files listed in the [plan](../DEVELOPMENT_PLAN.md#ownership). `Manual` is excluded from automatic dispatch.
- Effort is relative. S is a narrow change, M is a module with tests, L needs several scenarios or a migration. Split L tasks into test and implementation steps within the same assignment. No duration is implied.
- Keep IDs, paths and comma-separated dependencies stable. Use a single dash for no dependencies. Run `Get-NextTasks.ps1` after edits.

| ID | Target | State | Role | Size | Needs | Area | Assignment |
| --- | --- | --- | --- | --- | --- | --- | --- |
| L01 | M1 | done | Lead | L | - | Shell | [Build a standalone C# shell and test runner](capture.md#l01) |
| F01 | M1 | done | Worker | M | - | Contracts | [Freeze the shared types and interfaces](capture.md#f01) |
| F02 | M1 | done | Worker | M | - | Fixtures | [Build independent fault and traffic fixtures](capture.md#f02) |
| F03 | M1 | done | Worker | S | - | Baseline | [Characterize the unchanged application](capture.md#f03) |
| F04 | M1 | done | Worker | M | F01,F02 | Adapters/Waveshare | [Make serial failures observable](capture.md#f04) |
| F05 | M1 | done | Worker | M | F01,F02 | Framing | [Validate serial packets and CAN identifiers](capture.md#f05) |
| F06 | M1 | done | Worker | M | F01,F02 | Statistics | [Correct rate windows and source liveness](capture.md#f06) |
| F07 | M1 | done | Worker | M | F01,F02 | Views/Traffic | [Filter and freeze raw traffic](capture.md#f07) |
| G01 | M1 | done | Lead | L | L01,F01,F02,F03,F04,F05,F06,F07 | Shell | [Run a C# vertical slice with synthetic traffic](capture.md#g01) |
| C01 | M2 | done | Worker | M | F01,F02 | Recording | [Move CSV formatting into the writer](capture.md#c01) |
| C02 | M2 | done | Worker | L | C01,F04,F05,F06 | Capture | [Serialize session work off the UI thread](capture.md#c02) |
| C03 | M2 | done | Worker | M | F07 | Views/Snapshots | [Render incremental view updates](capture.md#c03) |
| C04 | M2 | done | Worker | M | F03,C02,C03 | Load | [Measure throughput, lag and overload](capture.md#c04) |
| C05 | M2 | done | Worker | M | C02 | Recovery | [Recover from unplug and shutdown](capture.md#c05) |
| G02 | M2 | done | Lead | L | G01,C02,C03,C04,C05 | Shell | [Prove C# feature parity and portable packaging](capture.md#g02) |
| P01 | M3 | done | Worker | M | F01 | Catalog | [Version the offline PGN definitions](protocol.md#p01) |
| P02 | M3 | done | Worker | M | F01,F02 | Transport/FastPacket | [Reassemble fast packets](protocol.md#p02) |
| P03 | M3 | done | Worker | L | F01,F02 | Transport/Iso | [Observe ISO transfers passively](protocol.md#p03) |
| P04 | M3 | done | Worker | M | P01,F02 | Decoders/Management | [Decode network management and product data](protocol.md#p04) |
| P05 | M3 | done | Worker | M | F01,F02 | Devices | [Track identities and address history](protocol.md#p05) |
| P06 | M3 | done | Worker | M | F07 | Views/Inventory | [Show readable device details](protocol.md#p06) |
| P07 | M3 | done | Worker | M | P02,P03,P04,P05,C02 | Protocol | [Route complete messages and evidence](protocol.md#p07) |
| G03 | M3 | done | Lead | M | G02,P06,P07 | Shell | [Deliver device inventory and transport diagnostics](protocol.md#g03) |
| V01 | M4 | done | Worker | M | P01,F02 | Decoders/Fields | [Read typed fields with validity and provenance](protocol.md#v01) |
| V02 | M4 | done | Worker | M | V01 | Decoders/Navigation | [Decode navigation and GNSS](protocol.md#v02) |
| V03 | M4 | done | Worker | M | V01 | Decoders/Machinery | [Decode engine, tanks and power](protocol.md#v03) |
| V04 | M4 | done | Worker | M | V01 | Decoders/Environment | [Decode wind, temperature and pressure](protocol.md#v04) |
| V05 | M4 | done | Worker | M | F07 | Views/Values | [Inspect values, units and source bytes](protocol.md#v05) |
| G04 | M4 | done | Lead | M | G03,V02,V03,V04,V05 | Shell | [Deliver live sensor inspection](protocol.md#g04) |
| D01 | M5 | done | Worker | M | F01,F02 | Diagnostics/Cadence | [Measure per-stream timing and load](analysis.md#d01) |
| D02 | M5 | done | Worker | L | D01 | Diagnostics/Rules | [Correlate faults and suppress misleading alarms](analysis.md#d02) |
| D03 | M5 | done | Worker | M | F07 | Views/Health | [Build dashboard, health and evidence navigation](analysis.md#d03) |
| D04 | M5 | done | Worker | M | F01 | Profiles | [Persist vessel names, preferences and thresholds](analysis.md#d04) |
| D05 | M5 | done | Worker | M | D02,D04,P07,V02,V03,V04 | Scenarios | [Test complete troubleshooting scenarios](analysis.md#d05) |
| G05 | M5 | done | Lead | M | G04,D03,D05 | Shell | [Deliver explainable network health](analysis.md#g05) |
| R01 | M6 | done | Worker | M | F01,F02 | Replay/Csv | [Read existing recordings and detect bad rows](replay.md#r01) |
| R02 | M6 | done | Worker | L | R01,P07,D02 | Replay/Timeline | [Provide deterministic playback and seeking](replay.md#r02) |
| R03 | M6 | done | Worker | M | F07 | Views/Replay | [Build recording and timeline controls](replay.md#r03) |
| R04 | M6 | done | Worker | M | V05 | Views/Plots | [Plot bounded series with visible gaps](replay.md#r04) |
| R05 | M6 | done | Worker | M | R01,D01 | Replay/Compare | [Compare runs and export selections](replay.md#r05) |
| R06 | M6 | done | Worker | M | C01,D02 | RecordingExtensions | [Add rotation and pre-event recording](replay.md#r06) |
| G06 | M6 | done | Lead | L | G05,R02,R03,R04,R05,R06 | Shell | [Deliver offline investigation](replay.md#g06) |
| X01 | M7 | done | Worker | M | R05,D05 | Reports | [Generate shareable diagnostic reports](expansion.md#x01) |
| X02 | M7 | done | Worker | M | C02,F02 | Adapters/Conformance | [Prove the adapter interface with a second implementation](expansion.md#x02) |
| X03 | M7 | done | Worker | S | P04,F04 | Discovery/Review | [Document prerequisites for active discovery](expansion.md#x03) |
| G07 | M7 | done | Lead | M | G06,X01,X02,X03 | Shell | [Qualify the passive release candidate](expansion.md#g07) |
| A01 | TX | done | Worker | L | X03,P05 | Discovery/Simulation | [Exercise discovery against a simulated bus](expansion.md#a01) |
| A02 | TX | done | Worker | M | A01,C05,R02 | Discovery/Guard | [Prove the transmit interlocks in simulation](expansion.md#a02) |
| B01 | TX | blocked | Manual | M | G07,A02 | Bench | [Review evidence and authorize an isolated bench trial](expansion.md#b01) |
| A03 | TX | todo | Worker | L | B01 | Discovery/Bench | [Implement the bench-only integration](expansion.md#a03) |
| B02 | TX | blocked | Manual | L | A03 | Bench | [Run the approved bench matrix and review results](expansion.md#b02) |
| GTX | TX | todo | Lead | M | B02 | Shell | [Decide whether to offer opt-in discovery](expansion.md#gtx) |

## Holds

- B01 needs verified transmit capability, protocol review, an appropriate identity and explicit authorization for the named isolated bench. The current checkout has simulation evidence only.
- B02 needs the physical setup, approval within scope and evidence from the supervised trial. A simulator cannot close this row.

## Coordination log

The coordinator records one line per claim, handoff, hold or acceptance. Use date, ID, assigned agent, base revision, decision, test evidence location and residual risk. Save durable summaries here because `.build/` outputs are local. Never paste real captures, identifiers or vessel positions into this log.

2026-12-25 · Base `cea2235` · Lead owns integration and independent replay, profiles, report and simulator work. Capture worker owns contracts, serial, framing, recording and session. Protocol worker owns fixtures, analyses and decoders. UI worker owns the baseline and presentation. F01–F03 accepted after the contract suite, fixture inspection and legacy comparison. Legacy median was 668 frames/s without recording and 529 with a null writer. The .NET 11 self-contained desktop probe passed. Run folders are local under `.build/`.

F04–F07, C01–C03, C05, P01–P05 and initial sensor decoders accepted in integrated tests. Test-Candidate -Gate G02 passed ten component suites. A separate core symbol file initially prevented the one-file check, addressed by embedding core symbols. Desktop checks ran at 144 DPI. Parallel modules were built from the agreed contracts while integration was being assembled.

2026-12-25 · Base `cea2235` · Integrated the capture, protocol and UI workers with the desktop shell, replay, profiles, archive, Demo and reports. Accepted software work through G07, plus simulator-only A01 and A02. The [verification record](preview-results.md) covers 22 passing suites, the 523-row legacy round trip, 60,000 ordered load-test rows and the isolated portable EXE. The 30-minute wall-clock run on the earlier integration snapshot passed with 178,800 verified rows and six intentional gaps. The final source passed the accelerated counterpart and the 60-second paced regression. Physical checks, additional DPI settings and clean Windows machines remain pending for cutover. [B01 and B02](../../src/Discovery/Review/README.md) stay held. No release or hardware access.
