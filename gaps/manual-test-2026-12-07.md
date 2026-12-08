# Manual end-to-end test, 2026-12-07 (gaps only, no code changed)

Fresh database, ForeSite connections on port 80, well RPOC_STANDARD_PU_Lufkin-00001 (ForeSite well Id 1, WellType 1 = RRL).
Goal: author a simple module, then approve, assign, Shadow, Recommendation and schedule it.
Rule for this log: we only identify gaps. Nothing is fixed while testing.

Numbering continues from P169 in `observations.md`. Severity: H blocks the task or loses work, M causes confusion or rework, L polish.

## ForeSite adapter

| # | Sev | Gap |
|---|---|---|
| P170 | H | ForeSite is read only. It has no command path, so Autonomous mode is unavailable (the module declares no command) and no recommendation can be applied to the well. Only Shadow and Recommendation can be tested. |
| P171 | H | Configured setpoint reads fail on this well. `SetPointsParams` returns "Failed to execute UIS command GETSPDATA on well 1" and `AllSavedSetPointParams` returns "Invalid transaction for data group SetPoints". Every `setpoint.*` operation, including `IdealPF`, is unusable here, and the failure is not surfaced to the author. Needs the ForeSite team to confirm which setpoint API works on this well. |
| P172 | M | Reading names disagree with ForeSite. The Current values list shows `PumpFillage` while the ForeSite field is `CurrentPumpFillage`, so "current" is lost from the name and it is hard to tell current from average. |
| P173 | M | The reading list is not explained. It is built from the Adapter Operations registry (43 current-value readings), already-added readings disappear from it, and nothing says where a reading comes from or that `IdealPF` is a setpoint rather than a reading. |
| P174 | M | The rule Setpoint field is free text. It accepted an input name (`CurrentSPM`) with no warning and does not offer the provider's setpoint list. `VFDMaxSPM` was only a guess from the adapter catalogue; nothing checks it exists on this well. |
| P175 | L | The setpoint catalogue (`UNICO:*`, `VSD_SPEED_CFG_2:*`) is marked provisional and has not been verified live. |

## Rules page

| # | Sev | Gap |
|---|---|---|
| P176 | H | Save is disabled with no reason. A partly built module cannot be saved, there is no autosave, and a refresh loses the work. Submit explains its blocker; Save does not. The blocking checks are: input quantity and capability, setting validity, every rule's When, Reason, Outcome code, Setpoint, Suggested value and Current value, and an unsaved change. |
| P177 | H | Required fields are hidden. Reason and Outcome code sit in "Wording and codes", a collapsed section inside the collapsed "Edit rule" section, and nothing marks them required. Edit rule also closes as soon as When has text, before the rule is complete. |
| P178 | M | A rule id cannot be renamed after Add rule. An invalid id (for example one with a space) is accepted when typed, blocks Save, and the only fix is to remove the rule and rebuild it. There is no duplicate action. |
| P179 | M | Outcome code accepts `_` or a value without a leading capital and shows no inline error. A new rule starts with empty Reason, Reason code and Outcome code, with no example or suggestion from the title. |
| P180 | M | Current value reverted to None between two screenshots and is silently required once Largest change is set. |
| P181 | M | The rule summary shows only When and Reason and never says whether the rule is complete. The card head shows no status badge. |
| P182 | M | Field order does not follow the author's thinking. Alarm, once-per-day and state setters come before the setpoint action, while Reason and codes are hidden. A clearer order is Trigger, Message and codes, Action, Advanced. |
| P183 | M | Single setpoint and several setpoints are mutually exclusive but shown as two independent checkboxes. |
| P184 | M | The recommendation block shows nine fields at once (limits, Largest change, Ignore moves smaller than, Round to, and three "from" dropdowns) with no grouping or help. Alarm defaulted to "Set an alarm" with an empty id, which also blocked Save. |
| P185 | M | Terms such as Reading, Current value, Largest change from, Reason code and Outcome code are unexplained, and a first-time user has no worked example of a finished rule. |
| P186 | M | Nothing shows progress across Inputs, Settings, Rules, Tests and Review. The page makes the user work out what is missing. |
| P194 | H | Typing in the When box collapses the whole "Edit rule" section after the first character, because it is open only while When is empty. The author loses focus mid-typing and has to reopen the section to continue. Also seen after adding a rule and starting to fill it in. |
| P195 | M | Run and Keep as scenario look like one step, but only Keep as scenario changes saved state. The Run result carries no hint that nothing is stored, and the earlier live preview offered a similarly worded "Add to Tests" button whose effect ("observed result as the expected result, for you to confirm") is unclear. Submit stays disabled until a scenario is kept and saved, and the only hint is the banner at the top. |
| P196 | H | After Submit for review the author stays on the draft editor, which has no approve control and no link to the Reviews tab. Approval lives only under Reviews (needs `logic.authoring.review` and `logic.manage`), and nothing tells the author where to go next. The module list shows "In review" with no action. |
| P197 | M | Approval does not need a second person, so one user can submit and approve the same module. Approving is also separate from publishing in the module catalog, and the success message does not link there. |
| P198 | M | The module detail subtitle ("WellSite AutoPilot · Runs on a schedule · Approved by your company · v1.0.0") is mostly noise or misleading. "Runs on a schedule" is the execution profile `ScheduledOneShot`, the only profile that exists, and it reads as if the module runs by itself although it can also run manually and in Shadow. The publisher comes from the manifest and names the product, not the author of a module the customer wrote. "Approved by your company" repeats the line below it. Only the version is useful. |
| P199 | M | The "Package delivery and runtime" section shows a six-item infrastructure checklist (archive, delivery, artifact, worker, gateway, runtime), an "Observed at" time, a disclaimer paragraph and an unlabelled refresh button. It polls every 5 seconds only while publication is pending, so a ready result goes stale and the button is the only way to update it. The disclaimer's last sentence (metadata-only modules and the "V2 path") is internal and irrelevant to a rules module. A user cannot act on any of it. |
| P200 | L | "Observed package preflight is ready for Shadow" is jargon and names only Shadow although the checks apply to every mode. A plain "Ready to run", with the checklist shown only when something fails, would be clearer. |
| P201 | H | The schedule is easy to miss when assigning a module to a well. It is one dropdown ("Run this logic: On demand / On a schedule") in a section titled "Run schedule", placed in the middle of a long form between Data sources and Run mode, and it defaults to On demand. The configuration was saved, validated and activated with `schedule: null`, and no step asked about the schedule again. |
| P202 | M | Once a configuration is active without a schedule, the Schedule control says "The live revision has no schedule" and offers no way to add one. Pause, Resume and Change frequency show only when a schedule already exists, so adding one needs a new revision, and nothing says so. A configuration's revisions are immutable once validated, so a schedule means a copy of the revision, then a new save, validation and activation. The user is not told this where they are stuck. |
| P203 | M | The Current-reading inputs authored in this test came out with a maximum age of 90000 s (25 h) on PumpFillage and no maximum age at all on CurrentSPM. A setpoint recommendation can therefore rest on a 25-hour-old or undated reading, and the authoring page does not warn about it. The module detail page shows "no older than 25 h" with no comment. |
| P204 | M | A schedule is handled inconsistently. Once a schedule exists it is a live setting (Pause, Resume and Change frequency work without a new revision, and the page shows "Live schedule changed - saved frequency ..." when the live value differs from the revision). Before one exists it is part of the immutable revision, so a user who changes nothing else must create revision 2, then save, validate and activate, just to add a schedule. This implies a configuration change that did not happen. Adding a schedule should be a live action beside the others. |
| P205 | H | Scheduled runs cannot read live ForeSite data on a fresh install: the scheduler read identity (`Scheduler:ReadAuthority:ServicePrincipalUserId`) is not set, so every scheduled start is blocked with "no service account is set up for scheduled reads. Ask an administrator to configure the scheduler read identity." The administrator has no screen for it. The only path in this build is the dev launcher variable `WSA_DEV_SCHEDULER_PRINCIPAL` (an environment variable that needs a restart), and the Configuration page and installer step described in ADR-010 are not in this build. The end-to-end schedule test cannot pass without developer help. |
| P206 | M | The schedule is accepted, validated and activated, and shown as running with a next start time, although it cannot succeed. The problem appears only after the first scheduled start is missed, as a notice on the Schedule control. Nothing warns at save or activation, and the system readiness check does not flag the missing identity. Local workaround used for the test: restart the stack with `WSA_DEV_SCHEDULER_PRINCIPAL` set to the tester's own security user id. |
| P187 | L | Reason code and Outcome code differ in meaning (why versus what was decided) but look identical. |

## Once per day flag

| # | Sev | Gap |
|---|---|---|
| P188 | M | "Decide at most once per day (UTC)" is scoped to one configured logic, revision and asset. With several modules on one asset it does not coordinate them, so it is hard to tell which module produced or skipped an update. |
| P189 | M | A skipped rule appears only as a guard step in the run trace. The run summary and operator view do not show it. A borderline first reading of the day uses up the rule and a real problem later that day is ignored. |
| P190 | M | The window resets at 00:00 UTC, which can fall mid-shift, and is not configurable. A cooldown, or "fire again only if the recommended value changes", would fit multi-module assets better. |
| P191 | L | The label does not say what is skipped. Repeat Shadow runs on the same day behave differently from the first run. |
| P192 | M | Several modules can target the same setpoint on one asset and nothing detects or arbitrates the conflict. |

## Environment

| # | Sev | Gap |
|---|---|---|
| P193 | L | The first run on a database named for a clean test was not clean: `wsa_fresh` held an old ForeSite connection row, and an environment override of `Database__ConnectionString` was ignored by the AppHost (only `appsettings.Local.json` is honoured). |

## Recommendations page

| # | Sev | Gap |
|---|---|---|
| P207 | L | The page still shifts slightly when the status filter changes. The summary row keeps a minimum height sized for a filter chip, but the "Clear filters" link next to the chip is a regular-size action button (36 px against a 30 px row), so the row is about 6 px taller whenever that link appears. The link is hidden for the default "Awaiting review" view and shown for any other status, so switching between Awaiting review and Expired or Decided moves the grid, while switching between Expired and Decided does not. The row height should be set for its tallest content, or the link should use a compact size. |

## Module detail page

| # | Sev | Gap |
|---|---|---|
| P209 | L | The "Retire this version..." button spans the full width of the detail panel. The approval block is a grid container, so its button stretches to the column width instead of sizing to its label, unlike the small Close button above it and the buttons elsewhere. A full-width bar reads as the page's main action, which is wrong for a rarely used one. The same block holds "Approve this version..." (the one step that makes a module usable) and renders it in the identical full-width style, so the two do not look different from each other. Alignment with the application: the same grid-with-a-button layout is used in at least a dozen other places (set-up form, autonomy policy, role editor, asset type, module upload, attribute fields, multi-select clear) and each one either sets `justify-self: start` on the button or puts it in the shared form-actions row, so the button keeps its natural size and sits at the left. The approval block is the exception. Once "Retire this version..." or "Approve this version..." is chosen, the confirm step does use the shared form-actions row (Cancel and the primary confirm button at natural size), so within this one section the first step and the second step are laid out in two different styles. |
| P210 | M | Retiring a version is permanent (the text says it cannot be used or approved again), yet the button uses the same neutral secondary style as harmless buttons. The button set has only primary, secondary and quiet variants, with no danger variant, so no irreversible action in the product can be marked as such. Only the "..." in the label and the confirm step that follows warn the user. |
| P211 | M | Button size, width and placement have no written standard and are not checked, so they differ from page to page. Observed so far: a full-width "Retire this version..." button (P209), a "Clear filters" link taller than the row that holds it (P207), and an irreversible action with no danger style (P210). Each time, the cause is the same: a button placed directly in a grid or block container takes the container's width and the standard 36 px height unless the page remembers to set `justify-self: start`, use the shared form-actions row, or choose a compact size. A static search of the views for buttons that are not inside an actions row, toolbar, header or form-actions group returns about 70 candidates (Authoring flow, Authoring logic, Authoring tests and parameters, Assets page and inventory controls, Asset view bar, Autonomy policy, Configured logic set-up, Activity, Adapters panel, and others), but a static search cannot tell which ones really stretch, because the result depends on the parent's layout. Needed: agree the button rules (natural width by default, when full width is allowed, when to use the compact size, how a destructive action looks, where a single action sits), then review each page in a real browser at normal and narrow widths. Every page where a button was seen to behave differently should be listed with a screenshot. No browser check is available in this environment. |
| P212 | M | A draft configured-logic revision cannot be deleted, and in Recommendation mode it cannot be edited. Found on Pump Fillage band check: revision 3 (Recommendation, Draft) sits unused beside the active revision 4. The server has create, update-draft, validate, activate and shadow operations for a revision, but no delete or discard. The screen offers Edit only when the revision is both a Draft and in Shadow mode, and "Create revision from this one" only for Shadow revisions, so a Recommendation draft can only be validated and activated as it stands, never changed or removed. A draft made by mistake therefore stays in the list for good, is counted among the revisions waiting, and may be mistaken for something to act on. Needed: decide whether drafts can be discarded (and by whom), and why editing is limited to Shadow mode. |
| P213 | M | After a draft revision is saved on Logic setup, Configuration tab, the next step ("Validate revision N") is hard to find. The tab lists the selected revision's full details first (the module, the asset and data bindings, the parameters and so on) and puts the revision's actions in one row underneath all of it, so on a normal screen the button is below the fold. Within that row the order does not follow priority either: "Copy revision N" comes first (rarely the intent for a fresh draft), then Edit (Shadow drafts only), then Validate, then, once validated, "Review activation of revision N". The primary action is the last item in a row at the bottom. The only pointer to it is the green notice at the top of the page, "Draft persisted and verified. Inspect its bindings before validation.", which tells the user to inspect but does not say that Validate follows, or where it is. The revision's state (Draft, then Validated, then Active) is shown as a small status label and nowhere as a sequence with the current step marked. This is the same order problem the whole product has: the next action should be placed with or above the data it acts on, the primary action should come first and look primary, and the rarely used ones should be last. Related: P196 and P197 (no path from submit to approval), P201 (schedule easy to miss), P209 and P211 (button placement and size). |

## Logic setup (module list)

| # | Sev | Gap |
|---|---|---|
| P208 | L | Each module row in the Logic setup list shows "Shown: v1.0.0" under the status, which does not say what is "shown". It is the version of the row's module that the detail panel will open: the row stands for a family of versions, so it displays one version, the selected one or else the first in the list. With one version it only repeats the "Versions: 1" line two lines to the left. With several, it is the only hint of which version the status badge describes, but the word "Shown" does not say that. The row therefore carries three small lines of secondary text (module id, "Versions: N", "Shown: vX"), plus "Matching versions: N" when a filter hides some. The wording and the redundancy for a single-version module need a decision. |

## Fix status

Fixes are made one per branch and PR in the product repo. This section records what has been fixed; the tables above stay as found.

| # | Status | PR |
|---|---|---|
| P170 | Partly addressed: ForeSite setpoint write path added. The module must still declare a command for Autonomous. | #810 |
| P176 | Fixed: a notice says why Save is unavailable. | #813 |
| P177 | Fixed: Reason and Outcome code are shown while unfinished and marked required. | #814 |
| P179 | Partly fixed: inline error for an invalid Outcome code. New rules still start with empty wording. | #814 |
| P194 | Fixed: the section keeps its open state while typing. | #811 |
| P198 | Fixed: the subtitle shows only the version. | #812 |
| P200 | Fixed: the notice reads "Ready to run." The checklist is still shown (P199 open). | #812 |
| P209 | Fixed: Approve and Retire buttons sit in the shared actions row at natural width. Not checked in a browser. | #815 |
