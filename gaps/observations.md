# Observations from Sri's own testing

Log each observation here as O1, O2 and so on, with the screen or step, what was seen, and what was expected.
Each one is triaged into a gap in `complex-module-poc-findings.md` or fixed on `feature/module-authoring-build`.

| # | Date | Where | Observation | Expected | Status |
|---|---|---|---|---|---|

- **O1** Once the new module authoring page covers the agreed functionality, remove the old authoring components (the legacy threshold editor and its sample cases, live preview wiring and the dropdown-based draft list) so there is one path to maintain. Before removal the new page needs: a drafts list (P116), the review queue and approval, persisted scenarios (P117), and live preview on a real well. Tracked as step 5 of the build plan.

- **O2** Product focus for the ForeSite adapter: logic modules exist to adjust setpoints. Anything beyond that (calculating other values and pushing them back to ForeSite) is a later expansion, considered only if it proves valuable to users. Sri will share customer scripts to inform that future work. Until then every step is judged by whether it serves the setpoint workflow (steps 3 and 4 of the build plan).

- **O3** ForeSite history: a separate 'Well trend data' section is not wanted. Whatever is readable as a current value should also be readable as history over a time range, so history reuses the surveillance field list (today only PumpFillage and SPM are hard-coded in ForeSiteHistoricalDataProvider). Plan: generate history operations from the catalogue, drop the separate group, and verify on live wells which fields CygNet historizes, failing closed for the rest.

- **O4** Range calculations in a module need a good authoring experience. Examples: well downtime over a period, and production over a period summed from daily averages. Today a module reads one current value or one history window and writes its own loop. Plan (after O3 and the setpoint steps): provide built-in range aggregations the author picks rather than codes (sum, average, min, max, count, time-in-state/downtime, last-N-production-days) over a chosen window (last N hours/days, production day, custom), with a scenario preview that shows the window, the rows used and gaps. Downtime needs a state definition (for example SPM below a threshold or a status field) and a rule for missing data. Daily sums must respect production-day boundaries and fail closed on missing days. Keep it tied to the setpoint focus (O2): a setpoint can depend on such a result.

- **O5** Authoring experience needs a senior design and research pass. The workflow mode is being built, and the IDE mode and other modes were discussed earlier. Before more authoring UI is built, produce a UX research and design brief: user types (field engineer, production engineer, power author), tasks (setpoint rules, range calculations from O4, review), mode comparison (workflow, guided form, IDE/code, outside-WSA authoring), where each mode fits, how they share one draft and one package contract, and a recommended primary path with testable usability criteria. Output goes to the build plan; UI work on later steps (drafts list P116, scenarios P117, range calculations O4) follows its recommendation.

- **O6** After scenario tests pass, the user must be able to run the module against a real well configured on that deployment as a preview (read-only, nothing written back). The old authoring page had this live preview (GuidedLivePreviewService and its wiring); the new page must have it before the legacy components are removed (ties to O1). Needs: well picker limited to wells with a ForeSite connection, per-input live read with the capability routing from P113, shown value, unit, timestamp and source, the decision the module would make and the setpoint it would write, and a clear read-only label.

- **O7** Expressions: how does an author know which expressions are allowed and how to write one? Today the rule and calculation boxes only show clickable chips for the names in scope and for the functions (min, max, avg, abs, round, clamp, if) with no syntax help. Expected: an expression helper in the editor with the operators, each function's signature and a one-line example, the type of every name (number, text, true/false) with its unit, autocomplete, live validation that shows the error position and the result type as you type, and a check against the Tests values so the author sees the evaluated result. Include the same reference in the IDE mode and in the published docs. Feeds the O5 design brief and the O4 range functions (sum, count, time-in-state would be added as documented functions).

- **O8** Is the current workflow mode the best experience we can give? Challenge it rather than polish it. Today it is a tabbed form (Inputs, Settings, Calculations, Rules, Tests) where the author writes expressions in text boxes and sees the result only after running scenarios. Questions for the O5 design pass: should the page follow the flow of the logic (read, calculate, decide, set) as one visible canvas or step list instead of tabs; should each step show its live value and result beside it (a worked example column) so there is no separate Run; should rules be written in plain sentences or as a decision table (conditions in columns, outcome in rows) with expressions only as an advanced option; should the author start from templates for common setpoint cases (target fillage, SPM step, min/max clamp); should settings be separated into what the engineer tunes per well and what is fixed; how are mistakes caught (inline errors, unreachable or overlapping rules, missing-data behaviour). Deliverable: two or three prototyped alternatives tested with real users on the SPM optimizer and Target Fillage tasks, compared on time to first working module and error rate, before any more workflow UI is built.

## O9 - Module authoring is a framework feature

Sri: always look at module authoring as a framework feature, not a ForeSite feature. ForeSite is the first adapter; the authoring model, validation, expression helper, history/range operations, live preview and package contract must stay adapter-neutral and be driven by adapter capability catalogues (inputs, settings, history, daily, setpoints). Plan: review every new piece (daily registry, history catalogue, capability routing, expression checker) for ForeSite-specific assumptions; keep ForeSite names in the adapter, not in Application or web; add a second-adapter check (Wellflo or simulator) to prove neutrality.

## O10 - Modules must be buildable outside the application

Sri: make sure modules can be built from outside the application. Plan: the package contract (manifest, rules/code, tests) is the single artifact; the authoring kit/CLI validates, tests and packs it offline using the same checks as the app (including the expression checker, driven by an adapter capability catalogue file); import into any deployment through the existing package import path. Ties to O5 (outside-WSA mode) and O9 (framework feature). Verify with an end-to-end: author in a folder, validate and test with the kit, import, review, publish.


## O11 - Extend the ForeSite-style adapter work to WAMI

Sri: the adapter work could also reach WAMI; the Wellflo repo has the solution that runs Weatherford.WAMI.Server. Plan: (1) research in the Wellflo repo (project memory, WAMI.Server host, its API, auth, data model for wells, current values, history and setpoint writes); (2) map WAMI onto the adapter capability catalogues (inputs, daily, history, setpoints) and list the gaps; (3) stand up WAMI.Server locally on this box and run it against real or simulated wells; (4) build a WAMI adapter POC on a feature branch as the second adapter that proves O9 neutrality (no WAMI names in Application or web); (5) run the same authoring, preview and setpoint flow against it. Sequenced after the current module-authoring CI fix and P118/P121 work. Output: a WAMI findings doc and a build plan before any adapter code.


### O11 research findings

- WellFlo checkout: D:\P4\WFT_Services\WellFlo\WellFlo_R2_Release, solution WellFloAPI.sln (Weatherford.WAMI.Server plus Hosts, Core, Interfaces).
- WAMI is a WCF net.tcp router (port 5656, Windows auth, WCFAllowedGroups) fronting worker processes (max 10, no queue, COM-based WellFlo components). Needs the installed, licensed WellFlo stack, so it cannot run from a plain dev checkout.
- It is a well-analysis/model service (nodal analysis, model data get/set, operating-point overrides for rod lift, ESP, PCP, gas lift, plunger lift). No asset discovery, current values, history or daily values, and its setters change the calculation session, not stored well setpoints.
- Consequence: WAMI is not a second telemetry adapter. It fits as a calculation provider: a module input or calculation backed by a WAMI model run on a ForeSite-sourced model (ForeSite ModelFiles/CurrentWellModel/{wellId}). Existing design: D:\WellSiteAutoPilot\wt-wami-provider\docs\design\wami-provider-and-multi-provider-logic.md.
- New framework gap P127: authoring has no concept of a calculation provider (inputs that are computed by an external engine, with run cost, licence and latency limits). Needs a capability kind alongside current/daily/history. Next: read the wt-wami-provider design, then decide plan; a true second telemetry adapter for O9 should be Wellflo/simulator instead.


## O12 - Module authoring has no way to reach saved drafts on first click

Sri: when I first click Module authoring there is no option to look at saved drafts. Related to P116 (a drafts list with dates and status). Plan: the Module authoring landing shows the author's drafts first (name, adapter, status, last saved, open or delete) with New module beside it, so returning to unfinished work is one click; reachable from the draft page too (All drafts). Verify headed in the browser, then add to the O5 design brief.


## O13 - Check the UI as it is built

Sri: are you checking the UI as it is being built? Practice from here: every web change is followed by a headed Edge run (slowMo) of the real flow against the local stack, reading the page text and a screenshot, and judging the experience (not only that it works) before commit. Findings go into the gap log. Headed runs so far found: drafts hidden behind a dropdown (O12), live section above the scenarios, no-op chips too long, Save enabled by scenario-only edits.


## O14 - Full lifecycle from module authoring

Sri: from module authoring I must be able to create a logic module, send it for review, have it approved, map it to an asset, and test it in shadow, recommendation and autonomous modes. This is the acceptance scenario for the feature; verify each step headed against well 776 (RPOC_00016+9077) and log every break as a gap.


## O15 - Scheduling must work end to end

Sri: after the lifecycle (O14) check that the scheduling piece works: an approved module mapped to an asset actually runs on its schedule in shadow, recommendation and autonomous modes, and the runs appear on the Runs page. Verify against well 776; log gaps.


## O16 - UI refinements

Sri: UI refinements. Treat as a polish pass after the authoring gaps: sentence-case copy, spacing, long chip lists, disabled buttons that say why, scenario table density, consistent landing. Judge each headed run and screenshot.


## O17 - Authoring modes: Workflow and IDE

Sri: the new authoring page must offer the different modes discussed - Workflow mode (guided, step by step) and IDE mode (code-first, expression/manifest editing with the same validation, preview and tests). The legacy page already has a Workflow/IDE switch (readEditorView); the new page has only the workbench. Plan: one draft, two views over the same model, switchable without loss, preference remembered; IDE view backed by the offline kit (O10) so the same module can be built outside the app. Part of the O5/O8 design brief.

## O18 - ForeSite Autonomous Control (ASU/ACL) modes, for comparison

Source: ForeSiteService `IWellAutoSetPointService` and `POP.DTOs/ASU`.

- Mode is a per-well, per-logic setting: `AutoSetpointUpdateLogicMode` Recommendation=1, Autonomous=2 (`LogicEnabled` flag alongside, `ActiveLogicModule` chooses one module per well). ForeSite has no Shadow mode; ours adds it.
- Every run writes workbench rows (`WellAutoSetPointWorkbenchDTO`): setpoint, previous value, `IsApplied`, `AppliedDateTime`, `UpdateStatus` message. So both modes produce a recommendation record; Autonomous differs only in that the apply happens without a person.
- Apply path: `ApplyRecommendationForEachSetpoint` / `ApplyMultiple...` writes the value to SCADA (Cygnet). Statuses: Success, InvalidSCADA, InvalidDataElement, OtherError, CheckACLicenseOrEnableLogic, ScadaCommunicationFailure.
- Gating: license seats per well type (`GetAutonomousControlCurrentLicenseUsage`) and logic-enabled; wells outside seats are skipped.
- Scheduling: `ACLTaskDTO`/`ACLTaskSettingDTO`: well filter or asset list, start/end, recurrence pattern, interval + unit, enable/disable, run-now, per-task and per-well run logs, audit log by well and date range.
- Logic is a script (base64, optionally encrypted) per logic id; run logs keep script output, errors and events.

Implications for our adapter and UI:
1. Recommendation mode maps to a ForeSite workbench record (read via `GetWellAutoSetPointWorkbenchRecordsFiltered`); approval maps to `ApplyRecommendationForEachSetpoint`.
2. Autonomous apply must surface the ForeSite UpdateStatus values as our command outcomes, and respect the license/enable gate.
3. Keep Shadow as our first stage; show previous value, applied flag and apply status on the recommendation page.
4. Audit trail by well and date range is expected by ForeSite users.

## P128 - Blocked scheduled starts were invisible (fixed)
A schedule whose every start was refused (no scheduler read identity, unsupported read) still read "Running every 5 minutes". The scheduler now remembers its latest refused start per logic (in memory) and the schedule control shows the reason. Follow-up: persist the history so it survives a restart and appears on the Runs page.

## P129 - ForeSite daily RunTime has no unit (fixed)
ForeSite sends RunTime in hours with no unit. The daily catalogue marks it provider-fixed "h". Modules authored before the fix declare "s" and must be re-authored.

## Env note - ForeSite 401 for the dev Windows account
From about 20:18 local, ForeSite returns 401 for the Gateway Windows account on the Surveillance endpoints. This blocks live reads and the scheduled-run check until the account is accepted again.

### Env note update - 401 diagnosis (2026-11-26 21:10)
- Logon session 0x2de0a2 (started 18:46) is NEWER than the last password change (AD "Password last set" 09:30), so no full sign-out was needed. TGT was re-issued 20:47 (after the klist purge); HTTP/usdcfseappts004 service ticket retrieves fine. DC USDC2WFTADCPD09 responsive. No SPN is registered for HTTP/usdcfseappts004 (setspn -Q), so Negotiate falls back to NTLM-compatible auth on the host; this did not block access.
- Re-probe with Windows auth: `GET /TokenService/CreateToken` returns 200 + session cookie on usdcfseappts004 and usdcfstappts010. With that cookie, `GET /Wells/UserAssets` returns 200 on both. Probing API paths WITHOUT the token cookie returns 401 by design (the 401 seen in earlier probes of Surveillance paths was this, plus the earlier real rejection around 20:18, which cleared after the TGT was re-issued; likely the purged/stale ticket cache during DC flakiness).
- No ForeSite role problem observed for the account on UserAssets.
- Lesson: the adapter authenticates in two steps (Windows auth -> cookie). Probe with a web session, not bare paths.

## P130 - Rules could not send a command; Autonomous recorded empty runs (fixed in slice 1)
A rules module declared no commands and returned advice only, so Autonomous mode (which acts on control intents alone) had nothing to apply. A rule's recommend may now name a command; the package declares it and the module emits a control intent. Autonomous is refused for modules that declare no commands.
Review findings addressed with it: the step limit could be overridden by an absolute limit (now proposes nothing); the web model dropped the command on save (now kept and shown in review); a command's setpoint and unit are validated for one meaning per command.

## P131 - Guided providers do not include the simulator
The authoring provider list is ForeSite and CygNet. ForeSite setpoints are read-only and CygNet publishes no commands in the picker, so no authored rule can send a command to a provider that applies it today. The simulator publishes SET_SPEED (speed, spm) and PUMP_RUN (no unit) but is not a guided provider. Needed before Autonomous can be tested end to end.

## P132 - Open design items from the apply-path review
- The gate does not read the current value or enforce the catalogue's MaximumStep (ControlTargets.cs).
- A policy limit with no unit skips the unit comparison.
- Gateway command names match case-sensitively; authored names must come from the published catalogue (the picker does this).
- The declarative entry point is not versioned for commands; older readers reject the manifest.


## P133 - The autonomy policy API could not choose the Provider sink (fixed in slice 5)
Every policy was saved with the mock Simulator sink, so an Autonomous run was gated, marked verified from its own echo, and never reached a provider (the provider simulator's command log stayed empty). The service and the Provider sink already existed and were tested; only the HTTP request could not select them. The request now takes an optional sinkKind (default Simulator).
Verified live on the simulator, Autonomous, scheduled every minute: a rules module read PumpFillage 82 and CurrentSPM 5.5, emitted SET_SPEED, the gate passed it, the Gateway wrote it, and the read-back confirmed 5 then 4.5; the simulator log showed 2 received and 2 applied. A site command catalogue for the connection and an allowed provider adapter are required.

## P134 - UX review of an empty draft (screenshots ux-*.png)
- Fixed: empty Inputs and Rules tabs gave no starting guidance (notices added).
- Open: drafts list is cluttered, no search or paging; 'Contract only' and 'Provider' are jargon; 'New module' sits tight on the tab line; the Test tab only says 'Add a rule'; a Source picker with no explanation of what a source is; verbose timestamps.

## P135 - catalog step limit not enforced (fixed, #694)
The gate now reads the current value before a Provider send and blocks a move beyond MaximumStep (GATE_STEP_TOO_LARGE), or when the value is unreadable (GATE_CURRENT_VALUE_UNKNOWN). Still open: null policy-limit unit, adapter dispatch-time validation, command entry-point versioning.

## P136 - Landing emphasised drafts (fixed in #695)
The authoring landing was a flat table of drafts with 18+ untouched shells. It now shows modules by stage and provider; shells hidden by default. Open: create the record only on first edit, auto-expire shells, duplicate-name warning, per-stage row actions.

## P137 - Provider cards and box shadows (fixed in #696)
Provider cards did not scale past a few providers; now a Provider select with counts. Research (Carbon, PatternFly): >10 options needs in-menu search; multiple facets need a filter bar with chips. Next: multiselect with search, chips, Clear all, and a searchable provider picker for New module. Box shadows removed app-wide.

- P138: Modules list lived outside the shared panel, used its own search box and bare paragraphs; now PanelHeader + FilterToolbar + SearchInput + Notice, consistent with Runs/Access. Awaiting card bar and duplicate empty message removed.

## P139 - Gate, engine and CI follow-ups (fixed: #698, #699, #700)
- Asset view writes (Serializable) surfaced Postgres serialization aborts as a hard 409 and failed develop CI intermittently; now retried up to 3 times (#698).
- A policy limit with no unit skipped the unit check; now a unit-less limit only accepts a unit-less recommendation (#699).
- Rules: deadband and increment added; a value the run lacks fails with RULES_VALUE_MISSING, not KeyNotFoundException (#700). Cooldown is covered at the gate by the per-policy action window; the engine stays pure.
- Command entry point: the version lives in the entry point name (wsa.declarative.rules.v1); an unknown version is rejected with MODULE_DECLARATIVE_VERSION_UNSUPPORTED, so older readers fail safe. No change.
- Modes: ExecutionModeSafetyTests (Shadow, Recommendation, Autonomous, approval through the gate, kill switch, bounds, unit, staleness, dispatch) pass on the current code.
- Still open: create the draft only on first edit, duplicate-name warning, per-stage row actions, adapter dispatch-time validation, durable scheduler occurrences.
- P139 addendum: draft safety fixed in #701 (unreadable stored rules now refuse to open instead of loading empty and being overwritten).

## P140 - Draft lifecycle, dispatch validation and evidence (fixed: #702-#706)
- Duplicate module names now warn (case-insensitive, non-blocking) (#702).
- Create opens an unsaved local draft; nothing is stored until the first save, so abandoned modules leave no empty shells (#703).
- The provider sink re-checks the live adapter definition before sending: GATE_COMMAND_NOT_DEFINED, GATE_VALUE_SHAPE_INVALID, GATE_UNIT_MISMATCH. The catalogue was only validated at save time before (#704).
- Mode enforcement at assignment was already in place (server RequireSupportedMode; UI disables Autonomous without a declared command). Scheduler durability suite passes on a freshly migrated database.
- The execution notice shows the equipment read-back value when one exists (#705).
- Modules list: confirmed Discard for in-progress and not-started drafts (#706).
- Still open: pre-submit checklist, expected-versus-observed scenario table, rule priority table, searchable provider picker, capability catalogue and offline kit, calculation provider, live verification of all three modes on a fresh stack.

- P140 verification: on a stack rebuilt from develop after #706, the Autonomous configuration ran on schedule (22:26-22:28), each run gated and dispatched SET_SPEED to the simulator, and every action ended Verified / READBACK_CONFIRMED (5 -> 4.5 -> 4 spm, stepping within the catalogue's maximum step). Schedule paused afterward.

- P141 (2026-11-28): Live end-to-end verified on simulator (Autonomous, Shadow, Recommendation; manual and scheduled) and ForeSite well 776 (Shadow, Recommendation; Autonomous correctly refused, adapter has no commands). Advisory recommendation created only when the live value differs from the clamped proposal (11.2 SPM above a 10 cap gives none, by design). Environment: ForeSite intermittently returns 401 for the gateway Windows account, which fails some scheduled runs with FORESITE_AUTHENTICATION_FAILED. Stale modules with RunTime in s fail EXECUTION_INPUT_UNIT_MISMATCH (P129). WAMI is not in develop yet.

- P142 (2026-11-28): Sri: authoring offers ForeSite only current and daily values; where are history and well tests? Finding: both exist at the Integration Gateway (POST /adapters/foresite/history over CygNetTrends, GET WellTests/GetLatestWellTestData, DailyAverage windows) but neither is a module input capability. AdapterReadRules serves only engineering.current, engineering.daily and the structured surface card; the adapter reference says hosted-module history binding is not exposed; ForeSiteHistoricalDataProvider still hard-codes PumpFillage and SPM (O3); well test is an ExtensionRead (well-test.latest-reported) with no authoring or executor binding. Framework plan: add history (windowed series plus an aggregation: last, min, max, average, sum, count) and well-test (latest reported test and its fields) as capability kinds in the adapter catalogue, generated from the provider's own lists; teach the manifest validator, executor input binding and Inputs editor the new kinds; unit and quality carry through; fail closed on gaps. Resolved in the same entry: the ForeSite 401 and Kerberos issue was the locked Windows account, the connection is Healthy again, and WAMI ModelFiles/CurrentWellModel/776 returns JSON after the token handshake.

## P143 - History input slice (#716)
- Aggregation runs at the Server edge (GatewayAdapterClient), not in the worker; moving it needs a new subject.
- V2 structured modules (inputs with schema or capability) cannot use History yet; rules modules can.
- Well test deferred: ForeSite reader returns no values or units, needs provider research.
- Not verified live: stack still runs pre-history server code.

## P144 - well test values as module input
Modules read one field of the latest reported well test (engineering.welltest). Live: WellTests/Get/{id} shape confirmed (Units.<Field>.UnitKey, e.g. Oil = STB/d). The only imported well (776) has no well tests, so the value path ends in EXECUTION_INPUT_WELL_TEST_MISSING live; a value was not read live. Rejected tests (classification 9 or validation 2) are refused. Unverified: accepted-versus-reported eligibility beyond that, LatestValidWellTest checkStatus semantics.

## P145 - live history verified on ForeSite
rules-live-preview with a 60 min average History input returned 99.67 (HistorianSample, Uncertain) on well 776 once TokenService accepted the account again. The window average equals the current value; a flat trend is plausible but irregular sampling is untested.

## P146 - legacy parity and architecture review
See foresite-legacy-parity.md: setpoint read, AUC configuration read, workbench writeback and the SendSetPointsParams command sink are not built. Review also flagged: Manifest V3 not executable, hardcoded adapter switches in AdapterReadRules and GuidedProviders, history window not pinned per run, 1000-sample ceiling.

## P147 - ForeSite SetPointsParams is slower than the read budget
Surveillance/Well/SetPointsParams (scanOption=0) takes 10-12 s for well 776, so the 6 s gateway read budget (with 8 s Server and 10 s Worker deadlines above it) times out: FORESITE_READ_TIMEOUT. Reads need per-operation budgets taken from descriptor limits before setpoints can be read live. Setpoint input is built and fixture-tested on local branch feat/ma-setpoint-input (not pushed).

## P148 - Sample ports exposed engine gaps
- A rule with group still needs explicit recommend:null and the parser says only 'The definition is not valid.'
- Empty history window fails the run instead of a named hold.
- Scenarios carry no previous state or group assertions.
- Cross-input invariants impossible (constraints see settings only).
- Settings cannot be optional; calculations only numeric.
- No registered enum quantities (Gibbs, audit elements, SecSpdChg).
- vsd sample manifest: setpoint inputs allowUncertainQuality false though ForeSite setpoints are Uncertain - verify live.

## P148 resolution (feat/ma-engine-gaps)
- Done: empty history window holds as HISTORY_WINDOW_EMPTY; scenarios carry previousState and assert expectedGroupStatus, expectedGroup and expectedState; settings can be optional (hasValue); definition parse errors name the path and missing property; group invariants read inputs (already did - proved by test and documented; top-level constraints stay settings-only by design).

## P149 - Remaining after P148
- Calculations are still numeric only.
- No registered enum quantities (Gibbs, audit elements, SecSpdChg); sample vsd manifest uncertain-quality check still open.
- The live draft preview still fails a required empty history input instead of showing the hold.
- The hold reason is in rules preview/scenario results only; LogicModuleExecutionResult has no reason field, so run output carries the outcome code only.
- Scenario previous state and group expectations are read-only in the UI; no editing UI.
## P150 - Live preview on RRL wells (2026-11-29)
ForeSite reports history averages and setpoints with Uncertain quality, so samples must set allowUncertainQuality true on those inputs (VSD and Rod Buckling fixed). RPOC wells read IdealPF 0 and VFDMinSPM 0 (unconfigured). ESP and gas lift wells return EXECUTION_INPUT_HISTORY_EMPTY (no PumpFillage history). rules-live-preview intermittently returned 500 UNEXPECTED_ERROR in ~20 ms for wells that succeeded moments earlier; cause not found (server logs not reachable).

## P151 - Live samples on ForeSite (2026-11-29)
- VSD: RRL wells give real outcomes; ESP/GL/SAM give HISTORY_EMPTY (no PumpFillage history).
- Rod Buckling: EXECUTION_INPUT_STALE on RPOC-0074/0152, RRL-2368 (PumpFillage ControllerScan about 1h old vs 900 s max age; test-env wells not scanning). Correct behaviour.
- Unico: RPOC-0074 FORESITE_DAILY_RESPONSE_INVALID (strict daily reader rejects the live payload; reason not visible, needs specific sub-codes); RPOC-0152, RRL-2368 SETPOINT_MISSING for UNICO:* setpoints (not configured on those wells).
- Direct ForeSite reads: usdcfstappts010 401 with default creds; usdcforsqlts004:8000 is the UI only (SPA fallback, no API).
- RESOLVED #740: Unico FORESITE_DAILY_RESPONSE_INVALID was 'Values': null (no daily records); now empty window, reaches SETPOINT_MISSING.
- RPOC-0152 (VSD): VFDMinSPM=0 and IdealPF=0 are real ForeSite values (unconfigured); the sample rules act as the original LM would (FIX_MIN_SPEED 0 -> 3 SPM). Identical 99.6 fillage / 10.9 SPM across RPOC wells is the test-environment data, not an adapter fault. No code change.

## P152 Architect review (2026-11-29)
High: groups not atomic at dispatch (need coordinated dispatch, watch/revert, read-back, idempotency, audit before real writes); history coverage can read Good across long bad-data gaps (bound gaps, keep excluded-quality provenance); setpoint freshness is retrieval time, not source age (separate the two, require reviewed policy for unverified values).
Med: live preview is not a real-run simulation (settings, eval time, previous state; add differential tests); ForeSite contracts and error codes leak into generic authoring service and web (move discovery and failure categories behind descriptors); web expression checker drifts from server (generate metadata from RulesDiagnostics); no rules language version field, no lookups, numeric calcs only; serial preview reads, no correlated logs, opaque FORESITE_DAILY_RESPONSE_INVALID.
Next slices: 1 history/freshness provenance, 2 group transaction design (writes stay off), 3 preview/run context unification, 4 descriptor-driven authoring and generated language metadata, 5 correlated diagnostics, batched reads, local Python parity.

## P153 ForeSite AUC test scripts (2026-11-29)
Two scripts (Python, PowerShell) of the same AUC test: token, GET Wells/Well/{id}, POST WellAutoSetPointService/GetAutonomousControlConfiguration, fill LogicParameters.ReferenceParameters/SetPoints/RunLog/Logic.RunDateTime+RunStatus=3, optionally (RunMode 0 = autonomous) POST Surveillance/SendSetPointsParams/true, then POST SaveAutonomousControlOptimizationData. Ported as sample auc-basic-setpoints (read HiLim/POLoadSP/VFDMinSPM, propose bounded targets as one group). Open: (a) GET Surveillance/Well/AllSetPointParams?WellId&scanOption=1 returns every setpoint group in one call (vs per-group SetPointsParams at 10-12 s/well) - candidate for batched reads; (b) write-back of the run (RunLog, RunStatus, SetPoints with PreviousValue/Remark) to SaveAutonomousControlOptimizationData is the real AUC result channel - fs-writeback item; (c) GetAutonomousControlConfiguration is how a well's AC logic config, run mode and input parameters are obtained - fs-config-read item; (d) Python SetPointsParams sets item.Value=null on non-targeted elements so only the proposed ones change.

## P154 - ForeSite rejects the dev account (2026-11-29)
Direct GET usdcfstappts010/TokenService/CreateToken with default credentials (WFT\E206862) returns 401 for 8+ minutes, so live previews of auc-basic-setpoints and the HISTORY_WINDOW_EMPTY hold on ESP/GL/SAM could not be verified. Preview correctly returns FORESITE_AUTHENTICATION_FAILED. Re-run when ForeSite access is restored.

## P155 - live checks, 2026-11-29 (ForeSite access restored)
- auc-basic-setpoints reads HiLim (lb), POLoadSP (%), VFDMinSPM (spm) on RPOC-0074/0076/0121 and RRL-2368 with the expected units; outcome APPLY_BASIC_SETPOINTS (RPOC wells report 22000/30/0 so 2 of 3 differ; RRL-2368 reports 30000/96/30). The sample is verified live.
- vsd-target-fillage reads and decides on the same four wells (FIX_MIN_SPEED / REDUCE_MIN_SPEED).
- RPOC-0074/0076/0121 return identical readings (PumpFillage 99.6, SPM 10.9, same setpoints), so these test wells look cloned; use RRL-2368 for variety.
- ESP WELL 01 and gl fail with FORESITE_SETPOINTS_RESPONSE_INVALID (no setpoint group on those lift types; the code is opaque); SAM-0036 returned DEPENDENCY_UNAVAILABLE. Setpoints are read before the preview can reach the HISTORY_WINDOW_EMPTY hold, so that hold cannot be shown live on non-rod wells; it is covered by the sample check only.
- A malformed assetId (array) on rules-live-preview returns 500 UNEXPECTED_ERROR instead of a validation error.

## P156 - GetAutonomousControlConfiguration probe, 2026-11-29
POST WellAutoSetPointService/GetAutonomousControlConfiguration for ids 1-400 returns only 19 wells (RPOC-0001/9..20/42-44, SAM-0002..0015, 32G 17-14P). Each has Logic.RunMode (0 Autonomous, 1 Advisory), Logic.Name null, and empty InputParameters / ReferenceParameters / SetPoints. None of the imported test wells (RPOC-0074/0076/0121, RRL-2368, ESP, gl) is enrolled, so a read capability could expose RunMode only, and could not be verified on our wells. fs-config-read is deferred until a well with a configured AUC logic exists; the RunMode meaning (0 = Autonomous per the scripts) is the only confirmed field.

## P157 CygNet is service-oriented; modules cannot consume adapter operations
Surveillance quantity vocabulary does not fit CygNet. ExtensionRead operations are Gateway-only. Need module-consumable, parameterised operation inputs, then per-service CygNet capability groups. See adapter-research\cygnet\plan.md re-baseline.

## P158 CygNet DDS DynaCard payload
TransactionDataXml carries SL/SP/DL/DP arrays (111 points) without units; unit source unresolved. Card retention is a count cap (20), about 19 days at daily cadence. Earlier 10 h / stale claims corrected.

## P159 Static AdapterReadRules
CygNet parametric reads need a generic capability+quantity-grammar list in AdapterReadRule/FromDescriptor; ForeSite must stay unchanged.


## P160 CygNet history unusable by modules
Static AdapterReadRules CygNet entry has no HistoryQuantities although the descriptor advertises history; pinning and direct sources reject it. One source of truth needed.

## P161 CygNet vocabulary borrowed from ForeSite
CygNetQuantities derives from ForeSiteSurveillanceCatalogue; extract a neutral vocabulary with pinned-set tests.

## P162 Unexplained 2026-11-05 DDS transactions
Repeated read-only probes create no transactions; origin of the 11-05 SetPoints/CtrlParms Get by the dev user unconfirmed. Keep Poll/Send off the allow-list.


## CygNet v2 authoring fit (2026-11-30, see adapter-research\cygnet-v2\16-authoring-fit.md)
- P163: ConnectionRepository.WriteAsync serialisable vs monitor row locks gave 409 under CI; fixed in #776 with bounded retry.
- P164: ServesDaily/ServesAlarmCount and the production-days route embed ForeSite contracts in the generic read rule.
- P165: guided quantity discovery offers four ForeSite-shaped sources; CygNet Surveillance returns supported=false, WellTrend lists ~40 ForeSite names mostly Unavailable (live, RPOC_0001); no catalog-based discovery.
- P166: ConfiguredLogicSetupPanel direct-well hint is ForeSite-only.
- P167: execution pinning uses static AdapterReadRules while authoring uses the descriptor; two sources of truth.
- P168: Live CygNet connection point test reports mapped points missing on sampled facilities while RPOC_0001 reads them; CasingPressure/TubingPressure have no history on RPOC_0001.

## P169 - A domain lists facility services that this box cannot read
Live on domain 27212, domain-wide discovery (blank siteService) lists CYG4T.UIS besides CYG_DEMO.UIS; resolving its FAC service fails with MessagingException. A domain-wide connection must read what it can and name what it could not, never fail whole or hide it. Resolved in feature/cygnet-domain-connection: unreadable services are reported as a discovery warning and the discovery is marked incomplete. Multi-UIS reads are otherwise untested here (only one service answers).
