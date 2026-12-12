# Open gaps

**Open now: 37** (High 13, Medium 21, Low 3). Last updated 2026-12-11.

## How this list works

- Only open gaps are numbered, 1 to N down the whole page. The last number is the open count.
- A gap that is fixed, or no longer applies, leaves the tables and goes to **Completed** below, without a number. Then the open gaps are renumbered so the count stays exact and the header above is updated.
- A new gap takes the next number. It has no permanent id.
- **Ref** is the id the gap had in the test log. It is kept only so the full write-up can be found: search the log for that id. New gaps write their detail here instead.
- Severity: H blocks the task or loses work, M causes confusion or rework, L polish.
- The test log, `manual-test-2026-12-07.md`, is the as-found record and is not edited. Status lives here.

## Waiting for a decision (25)

| # | Ref | Sev | Gap |
|---|---|---|---|
| 1 | P195 | M | Run and Keep as scenario look like one step, but only Keep as scenario saves anything. Submit stays disabled until a scenario is kept and saved, and only a banner says so. |
| 2 | P197 | M | One person can submit and approve the same module, and approving is separate from publishing in the catalog with no link between them. |
| 3 | P202 | M | An active configuration with no schedule offers no way to add one, and nothing says a new revision is needed. |
| 4 | P203 | M | Current-reading inputs came out with a 25 h maximum age, or none, and the authoring page does not warn that a recommendation can rest on a stale reading. |
| 5 | P204 | M | A schedule is a live setting once it exists, but part of the immutable revision before that, so adding the first one needs a new revision. |
| 6 | P206 | M | A schedule that cannot succeed is accepted, validated, activated and shown as running. The problem appears only after the first missed start. |
| 7 | P211 | M | Button size, width and placement have no written standard and are not checked, so they differ from page to page. |
| 8 | P214 | M | The Autonomy policy panel does not fit authored modules, which declare no commands, or today's deployment where Autonomous is off. |
| 9 | P215 | H | The Edit rule block does not tell the user what a rule can do. Done so far: the field order (Name, When, What it does, Wording), the one-choice action select, and the rule kind/position hint on each rule card (#842). Left: a single outcome picker separating report from hold, starter rules and wording. |
| 10 | P216 | M | Left from P216 (the revision action row is done, #832): the Autonomy policy panel is a card inside the detail pane with its own border and body-size type, touches the action row, and shows for a draft that cannot run yet. Whether it becomes a section of the detail pane is still open (P217 is now fully done, so this is no longer tied to its outcome). |
| 11 | P219 | M | The Runs list is one flat table of the 50 latest runs with repeated text and no filter or grouping by connection, asset or configuration. Compare with Logic setup, Configurations first. |
| 12 | P220 | M | Required fields are marked in only a few places and the rules for them live in two places that can drift. Needs a shared per-field description. The problem markers from the P186 fix are a first step. |
| 13 | P221 | M | Authoring has no way to undo unsaved edits (only Save, Submit and Discard draft, which deletes it) and no warning when leaving with unsaved edits, unlike the other editors. The unsaved-changes guard is done (#828). Left for decision: Revert to saved (whole draft or per tab), undo for deleting a rule, calculation or input, and button names and placement together with #12 and #8. |
| 14 | P222 | H | Readings are offered regardless of the asset's well type, so a module can be set up on an asset that has no such reading and fails only at run time. Seen live: "Pump Fillage band check" on asset `b8dd7a7f` failed with `FORESITE_MEASUREMENT_MISSING` for `PumpFillage` while `CurrentSPM` on the same asset was accepted. The adapter already carries the valid well types per quantity, but the list is not filtered by them. Needed: filter or flag readings by the asset's well type at authoring and configuration time, and say so before the first run. |
| 15 | P223 | H | Setpoints are one global list, but ForeSite decides them per controller. The adapter's setpoint contract is a fixed 19 entries with no well type, controller type or data group dimension; an unsupported setpoint fails the read with `EXECUTION_INPUT_SETPOINT_MISSING`. Needed: list setpoints from the well's own data groups, and carry the data group and writable flag per setpoint. |
| 16 | P224 | M | The adapter can already ask ForeSite which readings exist on a well, but nothing in the product calls it, and the name-to-id mapping needs checking. Live checks across well and device types show well type alone does not decide availability; the device type matters too. Needed: decide whether availability comes from this call, from well type, or both. |
| 17 | P225 | H | The adapter reads every well's setpoints from a data group named `SetPoints`, but the name depends on the controller: wells on a WFordKS controller (ESP, GInj, GLift, NF in the test set) use `GLCtlParms` instead, and the PCP well has none and is not writable, so the fixed name asks for a group that does not exist there. Needed: take the group type from the well's own data-group list, and carry it with the setpoint so reads and writes use it. |
| 18 | P226 | M | A module is written before any asset exists, so the author cannot see what is available. The existing asset-compatibility live preview is late and per input, and the reading and setpoint pickers do not use it. Combines P222 to P225. Needed: the author declares what the module needs (a reading name; a setpoint's element id, data group and whether it must be writable) with no asset, and configuration checks that against the chosen asset's real readings and data groups before the first run. |
| 19 | P227 | H | The latest well test shows only seven fixed fields, but well tests live in ForeSite's own well test table (about 140 fields), and which columns apply depends on the well type (confirmed live: 10 to 26 applicable fields per well type) and how ForeSite is configured. Only the latest test is offered, with no latest-valid choice and no date range. Needed: offer the fields that apply to the well's type, and decide latest versus latest-valid test, whether a date range is needed, and how fields are declared without an asset. |
| 20 | P229 | H | Setpoint choices cannot be a fixed list: they belong to a data group, which depends on the controller (device id, data group type and an ordinal in CygNet terms). The author should type the data group name, then a setpoint (data group element) and its unit, the same shape for ForeSite and CygNet; the CygNet adapter today has no data-group or DDS support at all. Needed: the typed setpoint declaration, which fields are required, and whether to build the CygNet DDS read before the ForeSite changes. |
| 21 | P230 | H | Well test input needs a "which test" choice (Latest, or Latest valid well test), and maybe a test kind, before picking from the full field set (extends P227). ForeSite's own definition of "valid" is not one rule; it differs by read, well type and tuning status, so the screen must be explicit about the rule it uses. Needed: the selector wording, whether a test kind is offered, the validity rule, and the empty-result behavior. |
| 22 | P231 | H | A copy of an approved module that the author renames through "Create new version" keeps the same module id, so it is still grouped with the original on the Modules page rather than becoming its own module. Reproduced live by API: a renamed new version groups under the original module id, with the old version shown disabled alongside it. Needed: decide between a separate "Copy as new module" action and blocking the rename on a version bump, and the name of the new action. |
| 23 | P232 | M | The canned samples sit in a section below the author's module list rather than their own tab, even though a sample is a starter kit, not a module. Tester has decided the tab is named "Templates" and shown only to users with authoring access. Remaining: confirm "Templates", and that the page tab bar shows for author-only users (it must, or they cannot reach it). |
| 24 | P233 | H | There is no way to download an in-progress draft as .NET or Python code, and no test proves the app and the console build the same module the same way (nothing runs the whole app path end to end, nothing for "Create new version", and nothing cross-checks the two paths land in the same catalogue state). Needed: which download form (package, code, or both), whether Python is offered, and which tests come first. |
| 25 | P234 | H | A draft submitted for review has no way back to In progress: no withdraw, return or reject action exists in the API or the UI, and the server does not even lock the draft on submit, so an author can keep editing an already-submitted draft while only the stage label goes stale. Needed: an author "Withdraw from review", a reviewer "Return for changes" with a reason, and a decision on whether an edit made during review should auto-withdraw it. |

## Needs the ForeSite team or live access (7)

| # | Ref | Sev | Gap |
|---|---|---|---|
| 26 | P171 | H | Configured setpoint reads fail on this well (`GETSPDATA` and "Invalid transaction for data group SetPoints"), so every `setpoint.*` operation is unusable. Reproduced 2026-12-09 on USDCFSEAPPTS004: ForeSite itself answers "Failed to execute UIS command GETSPDATA on well 12646 (UNIT05.UIS::AEPOC_00001)", so the unit does not serve setpoints. The reader now reports that message (done, #830). The ForeSite team must say how a setpoint-capable well is configured. |
| 27 | P188 | M | "Decide at most once per day" is scoped to one configuration, revision and asset, so it does not coordinate several modules on one asset. |
| 28 | P189 | M | A skipped once-per-day rule shows only as a guard step in the run trace, and a borderline first reading can use up the rule. |
| 29 | P190 | M | The once-per-day window resets at 00:00 UTC and is not configurable. A cooldown or "only if the value changes" would fit better. |
| 30 | P191 | L | The once-per-day label does not say what is skipped, and repeat Shadow runs behave differently from the first. |
| 31 | P192 | M | Several modules can target the same setpoint on one asset and nothing detects or arbitrates the conflict. |
| 32 | P193 | L | A clean-test database was not clean (an old connection row), and the AppHost ignored a `Database__ConnectionString` override. |

## Parked for the ForeSite proof of concept (3)

| # | Ref | Sev | Gap |
|---|---|---|---|
| 33 | P170 | H | ForeSite had no write path. Done: the setpoint writer (#810). Left: a live end-to-end write, blocked by a 401 on the test server, and modules must declare a command to use Autonomous. |
| 34 | P172 | M | Reading names disagree with ForeSite (`PumpFillage` against `CurrentPumpFillage`). Renaming touches the contract, samples and golden hashes. |
| 35 | P174, P175 | H | The setpoint list is a fixed catalogue in our contract, but ForeSite's setpoint data groups are configured per controller (device type) and each group lists its own elements. The user cannot pick a group and a setpoint that exist on their well, and the rule Setpoint field is free text. Decided direction (`adapter-research\setpoint-data-groups.md`): the author types group, ordinal, element and unit, the same for ForeSite and CygNet modules, and the compatibility check validates them on each asset. Proof of concept is waiting on a working ForeSite login (the handshake now answers 401) and a well that serves setpoints. |

## Found in live testing (2)

Found 2026-12-09 against the running Trunk instance (ForeSite - USDCFSEAPPTS004, wells `AEPOC_ROTAFLEX_PU_WFT-00001` and `-00002`).

| # | Ref | Sev | Gap |
|---|---|---|---|
| 36 | live | L | Import preview on ForeSite - USDCFORSQLTS004 times out at 60 s and 100 s. The host is slow (root page 16 s against 1.5 s for USDCFSEAPPTS004). Needs the ForeSite team. |
| 37 | live | M | On both ForeSite wells `PumpFillage`, `CasingPressure`, `TubingPressure`, `PumpIntakePressure`, `MotorAmps`, `LoadFactor`, `DailyMaximumLoad` and `StrokesToday` return no value (`FORESITE_MEASUREMENT_MISSING`); only `CurrentSPM`, `AverageSPM`, `RunTimeToday` and `CardArea` are returned. ForeSite's own snapshot confirms it: its fields `CurrentPumpFillage`, `AveragePumpFillage`, `CasingPressure` and `TubingPressure` are empty on these wells (the two wells share one simulated source). Needs the ForeSite team to confirm what these wells publish. Related to #28. |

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
