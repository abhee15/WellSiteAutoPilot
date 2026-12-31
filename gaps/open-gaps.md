# Open gaps

**Open now: 64** (55 before, less gaps 42 and 44 now fixed and not yet renumbered, plus 11 new CygNet gaps 56 to 66 below). Last updated 2026-12-28 (CygNet adapter round); earlier text updated 2026-12-17, after the Perforce mirror reached upstream `1ecbf8a3` and the fresh test round.

## How this list works

- Only open gaps are numbered, 1 to N down the whole page. The last number is the open count.
- A gap that is fixed, or no longer applies, leaves the tables and goes to **Completed** below, without a number. Then the open gaps are renumbered so the count stays exact and the header above is updated.
- A new gap takes the next number. It has no permanent id.
- **Ref** is the id the gap had in the test log. It is kept only so the full write-up can be found: search the log for that id. New gaps write their detail here instead.
- Severity: H blocks the task or loses work, M causes confusion or rework, L polish.
- The test log, `manual-test-2026-12-07.md`, is the as-found record and is not edited. Status lives here.

## Waiting for a decision (13)

| # | Ref | Sev | Gap |
|---|---|---|---|
| 1 | P195 | M | Run and Keep as scenario look like one step, but only Keep as scenario saves anything. Submit stays disabled until a scenario is kept and saved, and only a banner says so. |
| 2 | P197 | M | One person can submit and approve the same module, and approving is separate from publishing in the catalog with no link between them. |
| 3 | P202 | M | An active configuration with no schedule offers no way to add one, and nothing says a new revision is needed. |
| 4 | P203 | M | Current-reading inputs came out with a 25 h maximum age, or none, and the authoring page does not warn that a recommendation can rest on a stale reading. |
| 5 | P204 | M | A schedule is a live setting once it exists, but part of the immutable revision before that, so adding the first one needs a new revision. |
| 6 | P206 | M | A schedule that cannot succeed is accepted, validated, activated and shown as running. The problem appears only after the first missed start. |
| 7 | P211 | M | Button size, width and placement have no written standard and are not checked, so they differ from page to page. |
| 8 | P216 | M | Left from P216 (the revision action row is done, #832): the Autonomy policy panel is a card inside the detail pane with its own border and body-size type, touches the action row, and shows for a draft that cannot run yet. Whether it becomes a section of the detail pane is still open (P217 is now fully done, so this is no longer tied to its outcome). |
| 9 | P220 | M | Required fields are marked in only a few places and the rules for them live in two places that can drift. Needs a shared per-field description. The problem markers from the P186 fix are a first step. |
| 10 | P221 | M | Authoring has no way to undo unsaved edits (only Save, Submit and Discard draft, which deletes it) and no warning when leaving with unsaved edits, unlike the other editors. The unsaved-changes guard is done (#828), and Revert to saved and Back after Stay are done (#883). Left for decision: undo for deleting a rule, calculation or input (not found in the source). |
| 11 | P231 | H | A copy of an approved module that the author renames through "Create new version" keeps the same module id, so it is still grouped with the original on the Modules page rather than becoming its own module. Reproduced live by API: a renamed new version groups under the original module id, with the old version shown disabled alongside it. Needed: decide between a separate "Copy as new module" action and blocking the rename on a version bump, and the name of the new action. |
| 12 | P232 | M | The canned samples sit in a section below the author's module list rather than their own tab, even though a sample is a starter kit, not a module. Tester has decided the tab is named "Templates" and shown only to users with authoring access. Remaining: confirm "Templates", and that the page tab bar shows for author-only users (it must, or they cannot reach it). |
| 13 | P233 | H | There is no way to download an in-progress draft as .NET or Python code, and no test proves the app and the console build the same module the same way (nothing runs the whole app path end to end, nothing for "Create new version", and nothing cross-checks the two paths land in the same catalogue state). Needed: which download form (package, code, or both), whether Python is offered, and which tests come first. |

## Needs the ForeSite team or live access (7)

| # | Ref | Sev | Gap |
|---|---|---|---|
| 14 | P171 | H | Configured setpoint reads fail on this well (`GETSPDATA` and "Invalid transaction for data group SetPoints"), so every `setpoint.*` operation is unusable. Reproduced 2026-12-09 on USDCFSEAPPTS004: ForeSite itself answers "Failed to execute UIS command GETSPDATA on well 12646 (UNIT05.UIS::AEPOC_00001)", so the unit does not serve setpoints. The reader now reports that message (done, #830). The ForeSite team must say how a setpoint-capable well is configured. |
| 15 | P188 | M | "Decide at most once per day" is scoped to one configuration, revision and asset, so it does not coordinate several modules on one asset. |
| 16 | P189 | M | A skipped once-per-day rule shows only as a guard step in the run trace, and a borderline first reading can use up the rule. |
| 17 | P190 | M | The once-per-day window resets at 00:00 UTC and is not configurable. A cooldown or "only if the value changes" would fit better. |
| 18 | P191 | L | The once-per-day label does not say what is skipped, and repeat Shadow runs behave differently from the first. |
| 19 | P192 | M | Several modules can target the same setpoint on one asset and nothing detects or arbitrates the conflict. |
| 20 | P193 | L | A clean-test database was not clean (an old connection row), and the AppHost ignored a `Database__ConnectionString` override. |

## Parked for the ForeSite proof of concept (3)

| # | Ref | Sev | Gap |
|---|---|---|---|
| 21 | P170 | H | ForeSite had no write path. Done: the setpoint writer (#810). Left: a live end-to-end write. The 401 is gone (CreateToken is a GET), but on 2026-12-16 wells 1 to 40 all fail `GETSPDATA` with a UIS error, so no well serves setpoints and the writer refuses before sending. Also modules must declare a command to use Autonomous. |
| 22 | P172 | M | Reading names disagree with ForeSite (`PumpFillage` against `CurrentPumpFillage`). Renaming touches the contract, samples and golden hashes. |
| 23 | P174, P175 | H | The setpoint list is a fixed catalogue in our contract, but ForeSite's setpoint data groups are configured per controller (device type) and each group lists its own elements. The user cannot pick a group and a setpoint that exist on their well, and the rule Setpoint field is free text. Decided direction (`adapter-research\setpoint-data-groups.md`): the author types group, ordinal, element and unit, the same for ForeSite and CygNet modules, and the compatibility check validates them on each asset. Proof of concept is waiting on a working ForeSite login (the handshake now answers 401) and a well that serves setpoints. |

## Found in live testing (6)

Found 2026-12-09 against the running Trunk instance (ForeSite - USDCFSEAPPTS004, wells `AEPOC_ROTAFLEX_PU_WFT-00001` and `-00002`).

| # | Ref | Sev | Gap |
|---|---|---|---|
| 24 | live | L | Import preview on ForeSite - USDCFORSQLTS004 times out at 60 s and 100 s. The host is slow (root page 16 s against 1.5 s for USDCFSEAPPTS004). Needs the ForeSite team. |
| 25 | live | M | On both ForeSite wells `PumpFillage`, `CasingPressure`, `TubingPressure`, `PumpIntakePressure`, `MotorAmps`, `LoadFactor`, `DailyMaximumLoad` and `StrokesToday` return no value (`FORESITE_MEASUREMENT_MISSING`); only `CurrentSPM`, `AverageSPM`, `RunTimeToday` and `CardArea` are returned. ForeSite's own snapshot confirms it: its fields `CurrentPumpFillage`, `AveragePumpFillage`, `CasingPressure` and `TubingPressure` are empty on these wells (the two wells share one simulated source). Needs the ForeSite team to confirm what these wells publish. Related to #20. |
| 26 | P237 | H | Live 2026-12-15 (ForeSite connection): the tester's own domain account, which the Gateway signs in with, was locked repeatedly right after each Test connection (auto-unlocked later). Cause unconfirmed (needs DC 4740/4625 events) but likely repeated failed sign-ins: `ForeSiteSession` retries once on every 401, Negotiate can add Kerberos retries, and Microsoft's lockout guidance says such retries count toward the threshold. No back-off after a 401. Suggest no retry on 401, stop calling a connection after a 401 until retested, and document a dedicated Gateway service account. Update 12/16: confirmed by test. After two more Test connections (one per ForeSite server, both 401) the account locked again; the moment the Gateway process was stopped, the tester could sign in again. So the Gateway is the lock source. The 12/16 server build (#869) only paces automatic checks after a failed manual test; the Gateway's own one-time retry after a 401 is still in place. Research 12/16: (1) Creating a ForeSite connection makes the monitor check it within about 15 s (empty next-check time) with no click, and each failed check is two sign-ins, so two connections plus manual tests gave about 8 failed sign-ins in 3 minutes against a threshold of 10. (2) Both ForeSite servers answer anonymously with 401 and NTLM only, so a rejected sign-in is validated by the domain controller and counts as a failed logon there (Microsoft 4625 and NTLM docs). (3) Password last set 12/10 1:08 PM; both current logon sessions are newer, so a stale cached password is unlikely. (4) Open: whether the 401 is an NTLM rejection (counts toward lockout) or an app-level refusal (does not); recovery came the moment the Gateway stopped, which a 30-minute lockout does not explain. Needs DC events 4740 and 4625 for e206862, or one controlled sign-in outside the Gateway. |
| 27 | P239 | M | Live 2026-12-16: a ForeSite server with a self-signed certificate (`meinwesswks6`, Kerberos) shows Unreachable, because the Gateway rejects the certificate (`SEC_E_UNTRUSTED_ROOT`) and no setting lets it be trusted. Importing the served certificate does not help (issuer not sent). Test workaround: a local Gateway thumbprint list, not for release. Decide: install the real issuing certificate on the Gateway host, and whether a connection may carry a trusted thumbprint. |
| 28 | P240 | M | Live 2026-12-16: a failed setpoint read shows only "Foresite setpoints error" on the run; ForeSite's message ("Failed to execute UIS command GETSPDATA on well 10 …", the controller link is down) is not shown, and the readings show "An input was too old", so a down controller looks like a stale feed. |
| 29 | P242 | M | Live 2026-12-16: a module with a "Latest well test" or "Latest valid well test" input cannot be submitted. The editor adds the input with no unit (by design, the unit is read live) but the rules module requires a unit on every non-enum input, so submit fails with "A rules module requires one batched asset role (minimum 1), current or history inputs with units, and a settings schema." naming no input. Decision (Sri): well-test units are fixed per field like daily averages (ForeSite's default US system), so the author never types one: add a per-field unit catalogue to the adapter, fill the unit into the input when it is added, keep the rules check, fail the run if the test states a different unit, and name the input in the error. |

## Found in the fresh test round 2026-12-17 (12)

Found on a new database (`wsa_test_1217`) against both Kerberos ForeSite connections (`meinwesswks6`, `usdcfstappts010`). Decided by Sri: a view holds one connection's wells and a saved view lists its wells flat, both intended, so they are not gaps. A one-off HTTP 503 during the first import did not recur and is treated as a non-issue.

**Must do (3)**

| # | Ref | Sev | Gap |
|---|---|---|---|
| 30 | live | M | A saved view's Filters button opens an empty gray bar, while the Default hierarchy shows the full panel (Connection, Status, Hierarchy, Sort by). Either show the controls that apply to a view or hide the button. |
| 31 | live | M | Choosing Create on a new module makes a server draft at once. Leaving with the unsaved guard orphans an empty draft: it is missing from All and the list, shows only under "Not started", the tab counts do not add up, and it reserves the name so the real module's editor warns about itself. Suggested: create the draft on first Save, or show it under All and let a new module reuse an empty draft of the same name. |
| 32 | live | M | To verify first: the run details for a two-well run (MEIN configuration) list both assets but the inputs read for only one, and Overview "Latest runs" shows the two wells as one run, while the page says "Started 2 runs, one for each well". Confirm whether one run per well exists and each shows its own inputs. |

**Nice to have, look at later (9)**

| # | Ref | Sev | Gap |
|---|---|---|---|
| 33 | live | L | The empty search message in a saved view reads "No available wells in this view"; the Default hierarchy's "No authorized assets match these filters" is clearer. |
| 34 | live | L | The Connections card on Overview had no caption in one state. Suggested: always say "All healthy" or how many need attention. |
| 35 | live | L | The Failed runs card says "same as before" when both counts are 0. Suggested: show nothing, or "None in 24 hours". |
| 36 | live | L | Submitting a new module the first time reports "revision 2", and withdraw then resubmit skips a number, although the banner says "submit it again as it is". Suggested: do not count withdrawals, or hide revision numbers until approved. |
| 37 | live | M | Assign logic blocks the whole view when one well cannot supply an input ("AR-ESP4 never reports CurrentSPM"). Suggested: list the incompatible wells and offer "Continue without these wells", or create a view without them in one step. |
| 38 | live | L | A read-only module (approved, or in review) still shows enabled-looking controls: the Source dropdown and Remove input. |
| 39 | live | L | The Tests tab in the workflow bar shows no count for kept scenarios, unlike Inputs, Rules and the others. |
| 40 | live | L | After a revision is validated, the configuration header still says "1 saved draft awaiting review". |
| 41 | live | L | The activation dialog says "This supersedes the current active revision" when there is none. |

## Found in the LM port test 2026-12-21 (14)

Found by rebuilding the original ForeSite Edge script `tgt_fillage_phaseone` (SPM) from scratch through the authoring API and checking it against a line-for-line port of the original logic. Full write-up: `lm-port-test-2026-12-21.md`.

| # | Ref | Sev | Gap |
|---|---|---|---|
| 42 | lm | H | **FIXED by #944 (provider message now shown); awaiting move to Completed and renumber.** Was: Every setpoint input fails live on all three imported wells (RPOC-00007, RPOC-00009, AEPOC2) with `FORESITE_SETPOINTS_ERROR`, so no module that reads or bounds a setpoint (all five originals) can be previewed live. Probably the same unit-side cause as gap 14; not confirmed. The ForeSite error text is cut off and is not shown to the author, so the cause cannot be told from the screen. |
| 43 | lm | M | The shipped samples hard-code the group name `SetPoints` (for example `SetPoints:VFDMinSPM`), and that group is the one that fails in gap 42. A starter kit should let the author pick the group, element and unit before first use. |
| 44 | lm | M | **FIXED by #943 (history window can be given in hours); awaiting move to Completed and renumber.** Was: `windowMinutesFrom` reads a setting in minutes, but the originals keep the averaging window in hours (`hoursAvgCalc`). A port needs an extra minutes setting or a calculation. A unit on the window setting would remove the conversion. |
| 45 | lm | M | Alarms and the autonomous setpoint write (MINPFA) in the originals are intents only in the app, so a port covers recommendation mode only. Needs a decision on how a port states what it cannot do. |
| 46 | lm | M | All five originals now have a rebuild that passes its scenarios (SPM and VSD Hz built from scratch, Rotaflex phase 2 built from scratch with substitutes, UNICO and Rod buckling checked through the shipped samples). None can run live yet (gap 42). Each rebuild leaves out what gaps 49 to 55 describe. |
| 47 | lm | L | AEPOC2's PumpFillage history is empty (`EXECUTION_INPUT_HISTORY_EMPTY`), so only the two MEIN wells can exercise the fillage inputs. Test data, not a defect. |
| 48 | lm | L | The earlier port analyses (`lm-ports\*`) and the "12 fixed setpoint ids" note are out of date after #849. They need a refresh or a note saying they are history. |
| 49 | lm | M | No fallback element names. The originals read the first element that exists (`getfirst(["VFDMinFrq","SloSpeed"])`, `["IdealPF","PmpFillPer"]`); a rebuild must pick one name, so it fails on the other controller type. |
| 50 | lm | M | No lookup table input. Rotaflex phase 2 reads the pumping unit speed table (maximum speed, corner speed for a speed); the rebuild enters the maximum and corner speeds as settings and approximates the lookup with a four-point interpolation, which is not the real table. |
| 51 | lm | M | No input for active intelligent alarms. Rotaflex phase 2 stops and reverts on them; the rebuild uses a count entered as a setting, so it is only correct if someone keeps it up to date. |
| 52 | lm | M | No device-type or controller attribute input. Rotaflex phase 2 branches on WellPilot versus other controllers and UNICO needs the Gibbs analysis method; both are entered as settings in a rebuild. |
| 53 | lm | M | A run cannot read data the original persisted itself (yesterday's mean speed and fillage). The rebuild keeps them in run state, which works only after a first run of this module; the first run cannot confirm the mean and holds. |
| 54 | lm | M | No in-run watch loop. Rotaflex phase 2 waits after a raise, checks every 5 minutes for manual changes and alarms, and reverts. The rebuild reverts on the next run (a day later), a different behaviour. |
| 55 | lm | L | Reason text cannot name a state value (`{PrevMaxSpm}` is refused) and expressions nest only a few levels deep, so a lookup needs several chained calculations. Works, but awkward. |

## Completed

| Ref | What was fixed | PR |
|---|---|---|
| P173 | The Reading field says where readings come from, that added ones leave the list, and that setpoints are a separate source | #825 |
| P176 | A notice says why Save is unavailable | #813 |
| P177 | Reason and Outcome code are shown while unfinished and marked required | #814 |
| P178 | Edit rule has a Name field with the same validation as settings | #818 |
| P179 | Inline error for an invalid Outcome code. The starter wording left over is in #13 | #814 |
| P180 | Current value is marked required with a reason once a change limit is set. The reported revert to None could not be reproduced | #821 |
| P181 | The rule card head shows "Needs more detail" while the rule would block Save | #816 |
| P182 | Edit rule is ordered Name, When, What it does, then Wording and codes | #820 |
| P183 | One choice (nothing, one setpoint, several setpoints) replaces two checkboxes | #816 |
| P184 | The nine recommendation fields are grouped into two sections, and the Alarm id is required with a reason | #822, #823 |
| P185 | Current value and the limit sources explain themselves, Reason and Outcome code have hints, and the empty Rules guide has a worked example | #816, #819, #827 |
| P186 | The outline marks any part that has a problem, and the save notice names those parts | #824 |
| P187 | One-line hints say what Reason code and Outcome code mean | #816 |
| P194 | The Edit rule section keeps its open state while typing | #811 |
| P213 | The revision's next step (Validate or Review activation) is the first, primary action, directly under the revision heading; Copy is hidden when unavailable | #832 |
| P208 | The module row's status caption shows only when several versions exist, and reads "Status of vN" | #831 |
| P210 | Retire and Confirm retire use a new danger button variant | #831 |
| P198 | The module detail subtitle shows only the version | #812 |
| P199 | The module panel shows nothing when the package is ready, and otherwise lists only what is wrong | #826 |
| P200 | The notice reads "Ready to run" | #812 |
| P207 | The filter summary row reserves the standard control height | #817 |
| P209 | Approve and Retire buttons sit in the shared actions row at natural width. Not checked in a browser | #815 |
| live | A missing required query parameter answered 500 `UNEXPECTED_ERROR`; it is now a 400 validation failure | #829 |
| P228 | The add well test / setpoint value panel lines up: equal fields, aligned labels, Add level with the controls. Verified live in a real headless-Chrome render (not just a static diff), confirming the fields stay equal width and the button stays level with the controls even with helper text wrapping to two lines | #835 |
| P212 | A Draft configured-logic revision can be deleted by its author or anyone with configured-logic manage rights; deleting the sole remaining revision removes the whole configuration | #834 |
| P218 | A draft started from a sample is auto-named from the sample, and an opened draft can be renamed | #833 |
| P196 | After Submit for review, a link to that submission's review appears next to the success notice when the signed-in user can open Reviews | #837 |
| P201 | The On demand/Scheduled choice in the assignment review summary is called out as a highlighted notice for Scheduled modules, so it is harder to miss | #838 |
| P217 | Activating a second Recommendation or Autonomous configuration for the same module and asset fails with `CONFIGURED_LOGIC_ASSET_OVERLAP` at activation time, and a proactive warning now appears at the asset-selection step before the user reaches activation. Shadow is never blocked | #840, #843 |
| P205 | An administrator screen under Administration sets and rotates the scheduler's own read identity (a stored connection/credential reference), used only by scheduled runs; on-demand runs are unaffected | #844 |
| P222 | Readings are now filtered by the asset's imported well type before run time: an incompatible reading is rejected at authoring/configuration time with a new `GUIDED_LIVE_WELL_TYPE_UNSUPPORTED` reason, instead of only failing at run time with `FORESITE_MEASUREMENT_MISSING` | #845 |
| P214 | The Autonomy policy panel hides itself for modules that declare no commands, and collapses to a short explanatory note when the deployment-wide Autonomous kill switch is off; the full interactive panel is unchanged otherwise | #846 |
| P219 | The Runs list now offers Connection/Asset/Configuration filter dropdowns with removable chips, matching the Configurations page's filter pattern | #847 |
| P227 | The latest well test's fixed 7-field contract now exposes about 103 numeric fields (rates, pressures, temperatures, and ESP/rod-pump/gas-lift/plunger cycle and tuning fields), matching the research finding that applicability is emergent from which fields a given test populates, not a fixed per-well-type table | #848 |
| P223 | Replaced the fixed 19-entry setpoint catalogue with a typed `SetpointQuantity` declaration (group, optional ordinal, element and unit) the author enters directly, so an unsupported setpoint no longer fails only at read time | #849 |
| P225 | The ForeSite adapter no longer hard-codes the `SetPoints` data-group name; the group now comes from the module's own `SetpointQuantity` declaration, fixing reads on WFordKS controllers (`GLCtlParms`) and wells with no setpoint group | #849 |
| P229 | Setpoint declarations are now a typed Group/Ordinal/Element/Unit form (no catalogue) in the web rule editor, with `MODULE_DATA_SETPOINT_QUANTITY_INVALID`/`MODULE_DATA_SETPOINT_UNIT_REQUIRED` validator codes, the same shape intended for both ForeSite and CygNet | #849 |
| P230 | A new "Latest valid well test" input source implements ForeSite's base validity rule (allocatable/representative test, on/after the well's production start, type WellTest); the tuning-status overlay, test-kind filter, date range and live-preview support are explicitly deferred follow-ups | #848 |
| P215 | The Edit rule outcome select is now a grouped picker separating Report/Hold/Change a setpoint, with starter-rule templates pre-filling new rules and tightened labels/helper text throughout. The report/hold distinction is UI-only (per-rule, per-session state), not persisted server-side, since the rules engine and manifest contract still treat report and hold identically | #850 |
| P224 | The live ForeSite `Surveillance/AvailableQuantities/{wellId}` call is now wired into asset-compatibility checking alongside the P222 well-type filter. ForeSite's `WellQuantity` enum id-to-name mapping could not be verified without vendor/live access, so for now the call is used only as an empty-response "no applicable quantities" signal, not full per-quantity attribution (documented in `docs/implementation/foresite-native-applicability.md`) | #851 |
| P226 | A new pre-authoring advisory panel shows readings as "not typical for {wellType}" against ForeSite's static catalogue before any asset is chosen, and configuration-time binding resolution now gates on well type too, with a specific `CONFIGURED_LOGIC_INPUT_WELL_TYPE_UNSUPPORTED` error surfaced up front rather than only at save/first-run. Pre-authoring setpoint guidance was descoped: PR #849 replaced the setpoint catalogue with typed declarations that have no catalogue to check against, so setpoint compatibility is still only knowable once a real asset is chosen | #852 |
| P234 | Reviewers can return a submitted module for changes with a reason, and authors can withdraw a submitted module from review. The server locks the draft on submit, so a submitted draft cannot be edited while its review is open (decided: block edits during review rather than auto-withdraw). Two migrations add the review-decision columns and allow the Withdrawn value. Design note: `docs/design/module-review-change-request-workflow.md`. The withdraw-versus-approve race check (`GuidedModuleReviewLifecycleChecks`) has not been run yet | #870, #891 |
| P236 | One name check is shared by every Add box in authoring and runs as the name is typed. A shared fixture (`tests/fixtures/logic-names.json`) is run by both a web test and a server check so the two cannot drift | #886 |
| P238 | Assigning a one-module-per-well logic module to a saved view fans out to one run per well, with one schedule per configuration. Adds `GET /asset-views/{viewId}/affected-configured-logic` and a fan-out summary on the configuration activity response. Modules with more than one asset keep the all-in-one behaviour (not a requirement for now). Database-backed checks not run yet | #882 |
| P241 | An optional input skips the well-type check. `resolve-inputs` returns each input's readiness (`Ready`, `NotReported`, `Unsupported`) and a missing optional input is reported as `NotReported` rather than blocking assignment. Assignment flow check not run yet | #889 |
| P243 | The Shadow run details name the logic, assets and inputs instead of showing ids | #884 |
| P244 | The rules preview takes the previous run's state and returns the state the run leaves. The Tests panel shows a "Previous run left" field per declared state, shows the state each run leaves and keeps both on a scenario, with the expected state starting as the run's result | #897 |
| P245 | The duplicate-name warning excludes other versions of the same module, so a new version no longer warns about its own name | #887 |
| P246 | An empty When is marked required on the field with an inline message (read in `AuthoringLogic.tsx`; not seen in a browser) | #887 |

## CygNet adapter round (2026-12-28)

Tested on a freshly reset database against domains 27212, 9033 and 9077 (7 facilities imported), through the UI and the API. Nothing was written to CygNet.

What works end to end: connection create and test on all three domains; discovery and import (27212 scoped to `CYG_DEMO.UIS`, 9077, 9033); point catalog (91 points on 27212 and 9077; 0 on 9033); current reads of user-defined codes (`RRLIDLTDY`, `TMRUNT`, `RRLEFFRT`, `RRLSPMAVG`, `RRLMXLDDLY`, `RRLMNLDDLY`); calculations checked by hand (idle 74124 s of 78660 s gave 94.2 %); bad-quality readings are rejected; view, assign, validate, activate and Shadow run in the UI for 27212 (3 wells) and 9077 (2 wells). All eight starter kits pass their own shipped scenarios (41, 20, 33, 4, 5, 6, 6 and 5).

| # | Ref | Sev | Gap |
|---|---|---|---|
| 56 | cyg | H | CygNet has no write path (`commands` is empty and the command catalog has no entries, per the read-only decision). Autonomous mode is correctly refused ("module declares no command to apply"), but Recommendation mode still activates for a CygNet module and its confirmation says "Each run may propose a set-point change. A person approves it before anything reaches the equipment." Nothing can reach CygNet, so a recommendation can never be acted on. Recommendation and Autonomous cannot be tested end to end on CygNet until a write sink exists. Recommendation mode was activated but not run on a schedule. |
| 57 | cyg | M | The four CygNet starter kits cannot run on any of the three domains as shipped. Low fillage, average fillage and pressure differential need `PumpFillage`, `CasingPressure` and `TubingPressure`, which have no point on these facilities (`CYGNET_POINT_NOT_FOUND`, or `DEPENDENCY_UNAVAILABLE` for the history kit). The rod load kit reads 0 lb with quality Bad and is rejected. The authoring screen does not show the author which points the facility has, or offer them as the input. |
| 58 | cyg | M | Discovery on 27212 withholds the whole facility list when any service cannot be read (CYG4T.UIS, WAOIL.UIS here). The API returns 1000 items with `complete=false`, but the page shows only "This list is incomplete" with no facilities and no import. The only way round is to set Site and service by hand. |
| 59 | cyg | M | A malformed Site and service (for example `NOT A SITE SERVICE`) is accepted on save (HTTP 201). Only the later test call reports it, as a 400 from the page. The form should refuse it on save. |
| 60 | cyg | L | The Domain field silently cuts a 6-digit entry to 5 digits (123456 becomes 12345) with no message. |
| 61 | cyg | M | Live preview rejects a History input on a user-defined point (`GUIDED_HISTORY_INPUT_UNSUPPORTED`), although the adapter lists `history.point`. Averages over a window can therefore only be previewed for the default quantities, and those had sparse or no history here (`EXECUTION_INPUT_HISTORY_SPARSE`, `DEPENDENCY_UNAVAILABLE`). |
| 62 | cyg | M | CygNet reports units as `second` and `spm`. An input declared in `s` fails with `EXECUTION_INPUT_UNIT_MISMATCH` and the message does not say which unit the point actually has. `SPM` matched `spm` but `s` did not match `second`. |
| 63 | cyg | L | A draft started from a kit keeps the kit's module id (for example `lm.cygnet-rod-load-check-0e33ba`) while the display name is changed, and the id cannot be changed (`GUIDED_DRAFT_IDENTITY_IMMUTABLE`). Two different modules therefore carry the id of the kit they came from. **Clarification needed (2026-12-28):** what a module id is for. Today a blank new module gets an opaque id (`authoring.` plus a random UUID) and a kit start gets the kit's id plus 6 random characters, so ids are already unique; the issue is that the id reads as the kit and can never change, even before the first submit. Needs a decision on: (1) is the module id an opaque key that people never read, so a kit start just gets an opaque id like a blank module, or a readable name the author chooses; (2) if readable, can the author change it until the first submit, and is it fixed from then on; (3) should a draft keep which kit it came from as its own field. The same answer decides gap 11 (P231), whether a renamed "Create new version" stays the same module, so both should be settled together. |
| 64 | cyg | L | Run details show the outcome code in words ("Idle time high", "Eff low fast") instead of the rule's own title ("Low efficiency at high speed"). |
| 65 | cyg | L | The Recommendation activation page says "The existing editor creates Shadow revisions. Authoring for other modes will be refined separately.", and the page logs a 404 in the browser console (autonomy policy lookup for a configuration with no policy). |
| 66 | cyg | M | Domain 9033 is unusable for reads: the point catalog is empty, every current value is NoReading, and the connection test reports pressures 3.1 years old. 9077 discovery returns exactly 1000 items with `complete=true`, which may be an unflagged cap (not verified). These may be data or access limits rather than adapter faults. |

Not tested, so not gaps yet: surface-card and fillage-phase ACLs (rod buckling, Lufkin, Rotaflex, UNICO), which need card data this adapter does not expose; a scheduled Recommendation run; the three domains' set-point read operation (`setpoint.read`).

## Retest after the upstream fixes (2026-12-30)

Depot and develop are at the same commit. Fixes confirmed on the running stack:

- 7, 8, 9, 11, 43, 50, 52, 55: fixed upstream (button standard, autonomy policy section, required-field marks, copy as new module, sample setpoints, lookup tables, asset attribute inputs, formula nesting and remembered values). Moved to Completed in spirit; only 43 was re-checked here (samples now list setpoints; an unknown setpoint id is refused with GUIDED_SAMPLE_SETPOINT_UNKNOWN).
- 62: fixed (unit spelling; run details now show `SPM`).
- 63: confirmed. A sample start returns an opaque `authoring.<guid>` module id and an origin of kind Sample.
- 64: confirmed. A fresh 9077 Shadow run shows "Efficiency is fine" with a Why line ("Efficiency is 128.14% at 11.01 SPM.").
- 65: confirmed. The revision page opens on an any-mode configuration, with "Copy revision 2" offered; the missing autonomy policy answers `204` with no console error.

New:

| # | Area | Size | Gap |
|---|---|---|---|
| 67 | cyg | M | The connection test for domain 9077 reports Unreachable ("a connection to CygNet domain 9077 cannot be established from this Integration Gateway"), yet a Shadow run on the same connection reads live values at the same time (Eff, Spm, Good quality). The test and the run use different checks, so an operator is told the connection is down while it works. |
| 68 | cyg | L | A Recommendation-mode configuration has no manual run button (only Shadow has "Run active revision"), so a recommendation run can only come from a schedule. Testing recommendations end to end then depends on the scheduler, and nothing on the page says so. |

Not re-run: Recommendation and Autonomous runs on CygNet (no manual trigger, no write path); the UI steps c03 to c06 are creation steps and no longer apply to existing data.

## Live UI test on a fresh database (2026-12-30)

| # | Area | Size | Gap |
|---|---|---|---|
| 69 | fs | H | A module whose commands are all inside setpoint action groups (kits Basic setpoints, Rod buckling, Unico) declares no `commandRequirements`: `RulesPackageBuilder.DeclaredCommands` reads only `rule.Recommendations`, not the members of `rule.Groups`. The assignment page then says "Autonomous is unavailable: this module declares no command to apply" and disables Autonomous for exactly the modules built for it. Only "Target fillage - speed window (VFD)" and single-setpoint modules offer Autonomous. |
| 70 | fs | L | The Recommendations page filter defaults to "Awaiting review", and after a decision the run is hidden from the run selector, so an approved recommendation that still needs its separate Execute step disappears from view until "Approved or rejected" is ticked inside the collapsed Filters panel. |
| 71 | fs | L | The autonomy policy section does not appear on the Logic setup page of a Recommendation-mode configuration in the dev session (no `Create policy` button), so the policy could only be set through the API. Not yet confirmed whether this is the test principal's permissions or the page. |
| 72 | fs | L | Starter kit text "What it shows and what it cannot do yet" is not empty for any of the 8 kits and several lines are out of date (see below). |

Control gate checks seen on a ForeSite setpoint recommendation (all as designed): execute refused with `GATE_NO_POLICY` with no policy, and with `GATE_RECOMMENDATION_STALE` once the recommendation was older than 30 minutes.

Kits: all 8 start, pass their saved scenarios (4, 41, 20, 33, 5, 6, 6, 5), submit and approve from the UI.

### Additional findings (live UI test, continued)
- Gap 73: CygNet "point not found" run error does not name the missing point.
- Gap 74: run details show the CygNet input label capitalised ("Rrleffrt").
- Gap 75: duplicate configuration names are allowed (re-running deploy created a second identical name).
- Gap 76: control writes reach the Simulator sink only; a Recommendations page "executed" state was not verified.
- Gap 77: POST configured-logic/resolve-inputs returned HTTP 503 when assigning an Autonomous-mode scheduled configuration (MEIN and USDC views), so Save draft stays disabled. Server processes were up; no log line found. Autonomous scheduled auto-execution is therefore NOT verified end to end. Cause unconfirmed.

### Correction to gap 69 and POC branch
- Gap 69 root cause corrected: the engine already counts action-group members as declared commands. The kits did not name commands: auc-basic-setpoints named none; vsd-target-fillage named SET_VFD_MAX_SPM, SET_VFD_MIN_SPM, SET_MIN_FILLAGE, which ForeSite does not send (catalogue is SET_VFDMaxSPM, SET_VFDMinSPM, SET_MinPFA). Fix on poc/gap-action-group-commands (kit data plus a catalogue check).
- Still open: rod-buckling (Sec4ScaSpd, Sec5ScaSpd) and unico (DMAXSPM, DMINSPM, UMAXSPM, UMINSPM) setpoints are not in the ForeSite writable list, so those kits cannot be commanded until the writer supports their groups.

### Gap 77 resolved as environment; new finding
- Gap 77 cause: the integration gateway and NATS processes were no longer running (only server, worker, simulator and AppHost were). The 503 body was DEPENDENCY_UNAVAILABLE "The integration gateway could not be reached." After restarting the stack, resolve-inputs worked and the Autonomous scheduled configuration saved and validated. Open point: nothing in the UI says the gateway is down before the assignment fails with a bare 503; a health indicator or a clearer message would help.
- Gap 78: with "RT Recommend scheduled - MEIN" active on the same assets, the Autonomous revision's "Activate reviewed revision" button stays disabled with no reason shown. The API gives the reason (configured_logic_asset_overlap: the assets already belong to an active configuration). The UI should show it. Worked around by adding revision 2 (Autonomous) to the active configuration and activating it.

### ForeSite code review (setpoint writability)
- ForeSiteService (SurveillanceService.Setpoints.Net10.cs): writability is decided by ForeSite per data group (IsWritable = the group has a UISSendCommandName) and per element (IsReadOnly in the group's SetPointsList). Groups other than the primary one are returned as "other setpoint data groups", each with its own IsWritable. Per-controller groups and elements come from controller configuration, not code; there is no fixed writable list.
- So gap 69's remaining part (rod buckling Sec4ScaSpd/Sec5ScaSpd, unico DMAXSPM/DMINSPM/UMAXSPM/UMINSPM) is our adapter's limit: ForeSiteSetpointWriter.WritableElements is a whitelist of 12 elements on the primary "SetPoints" group, and each catalogue command has a fixed quantity. ForeSite would accept writes to other groups and elements when the group is writable. Direction: derive the command from the module's setpoint quantity (group, ordinal, element) and let ForeSite's IsWritable/IsReadOnly decide, instead of the whitelist. Needs a design decision on how a command name maps to a non-primary group.
