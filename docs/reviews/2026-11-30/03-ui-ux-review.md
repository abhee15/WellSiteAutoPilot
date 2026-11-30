# WellSite AutoPilot: UI/UX review

- **Date:** 2026-11-30
- **Scope:** `src/web` (React 19 / TypeScript / Vite 8), branch `architecture-review` = `develop @ 99843d14`
- **Method:** Static review of the source code: routes (`routing.ts`, `App.tsx`), pages and components under `src/web/src`,
  stylesheets and tokens, copy in `localization.ts` and `words.ts`, compared against `docs/design` (mainly `ux-plan.md` and
  `ui-conventions.md`). I did not run the UI. `node_modules` was missing, so I did not run `npm run build`, and I have no
  measured bundle sizes.
- **Reviewer role:** UI/UX review specialist. I changed no files other than this report.

---

## 1. Executive summary

The web app has an unusually disciplined design system for an internal industrial tool:
- one token file with Light, Dark and High-contrast themes plus `forced-colors` support
- shared primitives (`ActionButton`, `DataTable`, `Notice`, `Status`, `FormFields`, `TabStrip`)
- guard tests that stop drift (consistency, CSS tokens, contrast pairs, axe and phone-nav visual gates)
- careful "uncertain write" wording

Accessibility basics are strong: a skip link, an inert drawer, landmark labels, status shown as an icon plus a word, focus
rings from tokens, and every on-screen string comes from a message key.

The main weaknesses are in the **highest-consequence journeys**, not in polish:

1. **Safety cues for non-Shadow modes are incomplete or wrong.**
   - The activation confirmation always says "in shadow mode", even when the revision is Recommendation or Autonomous.
   - Turning on an autonomy policy (which lets commands go out without a person) is a plain Save with no confirmation and
     no reason, and shows as a green "success" state.
   - Kill-switch state and autonomous-control state are only visible inside the Recommendations section.
   - On compact layouts, and whenever a run's details are open, the run list hides the run mode.
2. **The operator queues do not scale.**
   - Recommendations shows proposals from only the **3 most recent runs**, one run at a time, chosen from a dropdown.
   - Runs shows only the **last 50 runs** and filters them in the browser.
   - With hundreds of wells on 5-minute schedules, operators will miss items.
3. **Information architecture follows the build history, not the job.**
   - Connecting a system and discovering wells (the first-run step) sits under **Administer**.
   - Modules are approved in two different places with two different interaction patterns.
   - Assigning logic to assets is one long form, not the guided steps in `ux-plan.md` §6.3.
4. **Terminology drift:**
   - Live vs Active, Validated, Superseded
   - Runs vs executions
   - "Provider" vs "Data source"
   - Shadow-specific copy left in multi-mode flows
   - Build-specific copy such as "Only the simulator can be commanded in this build"

### Journey ratings (1 = poor, 5 = excellent)

| # | Journey | Rating | One-line verdict |
|---|---|---|---|
| J1 | First run / connect a system | **2.5** | The connection form, test, discovery and import are solid, but the journey is hidden under *Administer*, empty states point to manual asset creation, and there is no setup checklist. |
| J2 | Discover and organize assets | **3.5** | Tree plus server-side browse, saved views, identity in each system's own words. Assigning many wells uses a native `<select multiple>`. |
| J3 | Author a module | **3.0** | A capable workbench (outline, code editor, diagnostics), but no visible progression from inputs to submit, "Provider" jargon, and notices that shift the header action row. |
| J4 | Test a module | **3.5** | Saved scenarios, a read-only "Try on a real well" preview, and Run-once for Shadow. There is no Run-once for Recommendation-mode revisions. |
| J5 | Approve and deploy (incl. Autonomous) | **2.0** | Wrong mode in the activation confirmation, autonomy policy enabled without confirmation, two module-approval paths, no guided promotion from Shadow to Recommendation to Autonomous. |
| J6 | Monitor runs | **3.0** | Good master-detail, translated failure codes, links to logic and assets. Capped at 50 runs, mode hidden on compact layouts, raw mode strings. |
| J7 | Act on recommendations / execute | **2.5** | Excellent "recorded ≠ executed" copy, acknowledgment checkboxes and gate refusals, but only 3 runs are reachable, no current value, and the key facts are collapsed. |
| J8 | Administer access | **4.0** | Users, Roles, Grants and Activity tabs in the URL, an awaiting-access page, a directory picker. |

---

## 2. Strengths

1. **Design tokens and theming.**
   - `src/tokens.css` uses a semantic layer over palettes, with Light, Dark and High contrast plus `forced-colors` rules.
   - I found no hard-coded hex or rgba values in any CSS outside `tokens.css`.
   - Muted text (`#5b6676` on white) is about 5.9:1, which passes WCAG AA.
   - `tests/contrast.test.mjs` and `contrast-pairs.json` pin the colour pairs.
2. **Guarded conventions.** `docs/design/ui-conventions.md` defines the rules, and `tests/*.test.mjs` enforces them: no
   literal `<th>`, no raw `{x.status}`, no direct `toLocale*String`, `em` breakpoints, one owner file per CSS class.
3. **Accessible shell** (`App.tsx`).
   - Skip link that moves focus.
   - `inert` main content while the drawer is open.
   - Labelled navigation groups.
   - `aria-current` links.
   - `document.title` follows the open section.
   - Focus returns to the page after following a drawer link.
4. **Status never relies on colour alone.** `components/Status.tsx` gives each tone a distinct shape and always shows
   the word.
5. **Honest feedback for uncertain writes.**
   - `setup.uncertain` / `setup.committed`, `killSwitch.unavailable` ("Treat commands as possibly enabled") and
     `control.execute` refusals follow `ux-plan.md` §10 rule 5: no blind retry.
   - After a write, the app reads the server state back before claiming success
     (`ConfiguredLogicWorkspace.tsx` 139–171).
6. **Decision ≠ execution.**
   - `decision.recordedNotice` ("Approving records your decision. It does not send a command.") appears in the
     decision panel.
   - Executing is a separate panel with a warning notice, an acknowledgment checkbox and an explanation of what the
     gate checks.
7. **Resilience.**
   - Each dataset keeps its last good copy when a refresh fails (`App.tsx` `fresh()`).
   - Live updates come over SignalR, with polling as the fallback.
   - Each section has its own `ErrorBoundary`.
   - An unsaved-changes guard runs on hash navigation.
   - Everything a user selects lives in the URL hash, so links can be shared.
8. **Performance hygiene.**
   - Each section loads on demand (`lazySection`).
   - CodeMirror loads lazily (`AuthoringFlow.tsx:69`).
   - `lucide-react` icons are imported one by one.
   - `keepIfSame` keeps list identity when nothing changed, so a refresh redraws nothing below.
   - `cssCodeSplit: false` is chosen on purpose, so style order is the same whichever section opens first.
9. **Test depth.** More than 120 interaction tests, including `accessibility.test.tsx` (axe),
   `control-accessibility.test.tsx`, `navigation-drawer.test.tsx`, `vocabulary.test.tsx`, and visual gates for phone
   navigation and large screens.

---

## 3. Findings

Severity:
- **Critical:** can mislead a user into an unsafe write.
- **High:** blocks or seriously degrades a core journey, or weakens a safety cue.
- **Medium:** clear friction or inconsistency.
- **Low:** polish.

| ID | Severity | Area / Journey | Evidence (file paths) | Impact on user | Recommendation | Effort |
|---|---|---|---|---|---|---|
| UX-01 | **Critical** | Safety / J5 Deploy | `src/web/src/localization.ts` key `setup.confirmText` ("Activate revision {number} in shadow mode? … automatic shadow runs."); used for any Validated revision in `views/ConfiguredLogicWorkspace.tsx` 250–257; `views/ConfiguredLogicSetupPanel.tsx` 361–365 allows saving Recommendation and Autonomous revisions | The final confirmation before going live tells the engineer they are activating **shadow** mode when the revision is Recommendation or **Autonomous**. The last safety cue before writes are possible is wrong. | Build the confirmation from `selected.mode`: the mode name and meaning (`modeSentence`), the number of assets, the schedule start, the revision it replaces, and the autonomy policy and kill-switch state. For Autonomous, require an acknowledgment checkbox and a reason (as in `ControlExecutionPanel`) and use `ConfirmPanel` with `focusOnOpen`. Add a test for each mode. | S |
| UX-02 | High | Safety / J5 Deploy | `views/AutonomyPolicyPanel.tsx` 150–151 (enabled shown with tone `success`), 185–237 (enable checkbox plus a plain Save, no confirmation or reason); `views/ConfiguredLogicWorkspace.tsx` 260 (policy panel shown only when the mode is not Shadow, separate from activation) | Turning on autonomous commanding is one ordinary form save, with no "what changes / who is affected / how to reverse" (breaks `ux-plan.md` §10 rule 6). Green "Enabled" reads as "all good", not "this can now write to equipment". | Treat enabling (and widening bounds or rate) as a consequential change: show a diff of the policy, require a reason and an acknowledgment, and explain how to turn it off (disable the policy or engage the kill switch). Use a warning or info tone for "Enabled", not success. | M |
| UX-03 | High | Safety / mode visibility | `components/PageHeader.tsx` (title, live status and refresh only); `views/KillSwitchPanel.tsx` is rendered only in `views/RecommendationsPage.tsx` 315; `views/OverviewPage.tsx` has no control state | The kill switch and "autonomous control enabled" are not visible on Overview, Runs or Logic. During an incident, an operator with `control.manage` must know to open *Recommendations → Command controls* to stop commands. | Add a persistent control-state indicator to the page header (`ux-plan.md` §5.4 "system indicator"): *Autonomous control: Off / On · Kill switch: Engaged / Released*, linking to the full controls. Show "N logic live in Autonomous" on Overview. | M |
| UX-04 | High | J7 Recommendations | `views/RecommendationsPage.tsx` 268 (`groupRecommendationRuns(visible).slice(0, 3)`), 336–346 (run picker), 291 (table shows the selected run's proposals only) | Summary cards count all awaiting items, but the table shows proposals from only one of the 3 newest runs. Pending items from older runs cannot be reached from this page, except through Overview deep links. Operators miss decisions, and recommendations can expire unseen. | Make the default view a flat queue of **all awaiting recommendations** (sorted by expiry, then asset), filterable by logic, run or asset, with paging. Keep "group by run" as an optional view. | M |
| UX-05 | High | J6 Monitor runs | `views/workspaceSnapshot.ts` 73 (`/api/v1/executions?limit=50`); `views/OperationsPage.tsx` (filters run in the browser over that list); `localization.ts` `views.count` ("Showing {shown} of {total} recent runs") | With many wells on short schedules, 50 runs covers minutes of history. Filtering by asset or logic often shows "No recent executions match" when older runs exist. Troubleshooting a well from yesterday is not possible from Runs. | Use server-side filtering (status, logic, asset, time range) with paging or "Load more", as `ux-plan.md` §6.5 plans. Say "Showing the latest 50" whenever the limit is reached. | L |
| UX-06 | Medium | Safety / J6 mode visibility | `views/OperationsPage.tsx` 161 (`{execution.mode}`, raw, in a `run-col-secondary` column); `views/operatorItems.css` 37–45 (secondary and logic columns hidden when the list is narrower than 48em, which includes **beside open details**); `views/ExecutionHistory.tsx` 106, 125 (raw mode); `views/OverviewPage.tsx` latest runs (no mode) | Breaks `ux-plan.md` §10 rule 1 ("Mode is shown on every logic and run"). On phones, tablets, and on desktop whenever a run is open, the list hides whether a run was Autonomous. | Show mode in the compact context line (`run-compact-context`) and in Overview rows, using `modeLabel()` with a distinct icon or badge for Autonomous. Add a guard against raw `.mode` in JSX, as there is for `.status`. | S |
| UX-07 | Medium | Safety / terminology | `localization.ts` `logicDetail.autonomousModeHint` ("…the kill switch is **off**…") vs `killSwitch.engaged` / `killSwitch.released`; `views/KillSwitchPanel.tsx` 115, 139 (Engaged = warning tone, Released = neutral) | "Off" is ambiguous: does a switch that is off stop commands or allow them? The tones also suggest that the safe state (Engaged) is the problem and the permissive state (Released) is calm. | Use one vocabulary: "Kill switch engaged (commands stopped)" and "Kill switch released (commands allowed)". Update the mode hint. Consider an info or neutral tone for Engaged and warning for Released while autonomous control is on. | S |
| UX-08 | Medium | Safety / build-specific copy | `localization.ts` `control.execute.notice` and `autonomyPolicy.scope` ("Only the simulator can be commanded in this build; no real equipment receives anything.") | Correct today, but it is a hard-coded promise in the most safety-critical copy. Once real sinks land (`docs/design/autonomous-real-sink-readiness.md`), it becomes a false reassurance unless someone remembers to remove it. | Drive it from server capability (for example the sink kind on the control-gate or health response): "Commands go to: Simulator / ForeSite (well X)". Add a test that fails if the static sentence ships with a real sink. | S |
| UX-09 | Medium | J5 Deploy / safety | `views/ConfiguredLogicWorkspace.tsx` 249–256 (inline `role="group"` confirmation without `ConfirmPanel` or focus move); compare `views/ConnectionsPage.tsx` 324 (`ConfirmPanel focusOnOpen`) | Clicking "Review activation" shows the question below the buttons without moving focus. Keyboard and screen-reader users are not told a confirmation appeared, and the pattern differs from Delete connection or Delete view. | Use `ConfirmPanel` with `focusOnOpen` and a heading, as `ui-conventions.md` requires for consequential confirmations. | S |
| UX-10 | Medium | Design system / destructive actions | `components/ActionButton.tsx` (variants `primary`, `secondary`, `quiet` only); `views/ConnectionsPage.tsx` 327–328 (Delete "Yes" is a secondary button); `views/KillSwitchPanel.tsx` 168 ("Release now" is **primary**, the same style as Save) | Destructive or risky confirmations look like ordinary actions. Releasing the kill switch uses the same visual weight as saving a form. | Add a `danger` variant (token-based, with a forced-colors rule) for irreversible or risk-increasing actions: Delete, Release kill switch, Activate Autonomous, Enable autonomy policy. Add a convention test. | S |
| UX-11 | Medium | J7 Decision content | `views/RecommendationDecisionReviewPanel.tsx` 117–130 (command, suggested value, expiry and reason code inside a `quiet` collapsed section); `views/decisionBrief.ts` (no current value); compare `ux-plan.md` §6.6 | The approver sees one sentence. The current value, time left, input freshness and the plain-language reason are not on one screen (time left shows only when `left` is present; the reason is the humanized code). The checkbox asks them to confirm they "reviewed … the proposed value, and expiry", and the expiry is inside the collapsed section. | Show *current → proposed (unit)*, time left, input age and quality, and the reason sentence above the form, not collapsed. Make the submit label follow the choice ("Approve recommendation" / "Reject recommendation") instead of "Submit decision". | M |
| UX-12 | Medium | IA / J1 First run | `App.tsx` 233–237 (Connections under the "Administer" group); `views/overview.ts` 54–56 (setup items point only to `#assets` and `#logic`); `localization.ts` `overview.noAssets`, `connections.empty` ("There are no connections yet.") | For production engineers, step one is "connect ForeSite or CygNet, then discover wells". It sits under Administer, and the Overview and empty states push manual asset creation instead. A new user has no path from "connect" to "discover" to "import" to "assign logic" to "Shadow" to "review". | Add a first-run checklist on Overview: Connect a system, Discover and import wells, Assign logic in Shadow, Review the first run. Each step links to its section and shows done or not done. Make `connections.empty` explain what a connection is and offer **Create connection**. Consider moving Connections to Configure, or adding "Import from a connection" as the main Assets empty-state action. | M |
| UX-13 | Medium | IA / J5 Module approval | `views/GuidedAuthoringPage.tsx` 202–219 (Approve module: a TextField reason plus a secondary button, no confirmation) vs `views/ModuleApprovalControls.tsx` (heading, explanation, reason validation, confirmation); `GuidedAuthoringPage.tsx` 172–184 (free-text "Review reference" `id/revision` input) | Approving a module happens in two places that behave differently. A reviewer opening a submission by typing an `id/revision` string is error-prone, and errors collapse to one generic message (`guided.error`). | Use one approval flow and component everywhere. Open reviews from the queue only (or a link), not from a typed reference. Show the specific error (code plus sentence). After approval, link straight to "Configure logic with this module". | M |
| UX-14 | Medium | J5 / J2 Assign logic | `views/ConfiguredLogicSetupPanel.tsx` 254–380 (one long form: module, roles, native `<select multiple>` per role, overrides, data sources, schedule, mode, review); `docs/design/ux-plan.md` §6.3 (guided steps) | Assigning logic to dozens of wells uses Ctrl/Shift-click in a native multi-select (hard on touch, easy to lose a selection, unreadable at scale). The review summary sits at the bottom of a long form, so users can miss the mode or the asset count. | Bring in the guided steps from §6.3, or at least: use the existing `MultiSelect` / view-based targeting for assets, pin a sticky review summary (mode, asset count, schedule) beside Save, and show the "why not eligible" reasons. | L |
| UX-15 | Medium | J5 Promotion path | `views/ConfiguredLogicWorkspace.tsx` 200, 202, 241–246 ("New draft" and "Run once" only for Shadow); `localization.ts` `logicDetail.authoringMode` ("…Authoring for other modes will be refined separately."), `setup.scheduleEnabled` ("…scheduled shadow runs…") | There is no visible path from Shadow to Recommendation to Autonomous for an existing logic. Recommendation and Autonomous revisions cannot be copied or run once, and the UI shows a developer note instead of guidance. Schedule copy says "shadow" in every mode. | Add an explicit "Promote to Recommendation / Autonomous" action with prerequisites (evidence from clean Shadow runs, a policy exists, approver). Rewrite mode-specific copy to use `{mode}`, and remove the roadmap note from the UI. | M |
| UX-16 | Medium | Terminology / docs drift | `src/web/src/words.ts` `statusLabel` (Active, Validated and Superseded are only space-split); `localization.ts` mixes "Live revision", "Run active revision", "Activate reviewed revision"; `ux-plan.md` §7 (Live / Checked / Replaced) | The same revision is called "Live" in one place and "Active" in the next, and run is called both "run" and "execution" (`views.noActivity`: "No execution activity…", `views.noMatches`: "…executions…"). This adds cognitive load and confuses new users. | Settle `ux-plan.md` open question 2, then map the server statuses in `STATUS_LABELS` and run a vocabulary sweep. Extend `tests/vocabulary.test.tsx` to reject "execution", "Active revision" and so on in user copy. | S |
| UX-17 | Medium | Terminology / J3 | `localization.ts` `flow.provider` ("Provider"), `flow.chooseProvider`, `OUTCOME_LABELS` in `words.ts` ("…requires a different provider…"); 35 occurrences of "provider" in copy; `ux-plan.md` §7 ("Data source", provider only in technical drill-down) | Authors pick a "Provider" when they mean "Which system will this module read from (ForeSite / CygNet)?" | Rename it to "Data source system" with a one-line explanation, and reserve "provider" for technical disclosures. | S |
| UX-18 | Medium | Localization / ownership drift | `views/decisionBrief.ts` (English sentences "Set … to …", "Expires in … min"); `views/logicSummary.ts` 31–35; `views/OperationsPage.tsx` `OutcomeCell` ("Queued for runtime", "In progress"); `words.ts` (all labels in English); two proposal formatters (`decisionBrief.proposalSentence` and `recommendationInbox.recommendationProposal`) | This breaks `ui-conventions.md` ("All on-screen words are message keys"; "a proposed change is worded by `recommendationProposal`"). The same proposal can read differently in the table, on Overview and in the decision panel, and it blocks translation. | Move these strings into `localization.ts`, merge them into one proposal formatter, and extend the consistency guard to string literals returned from view helpers. | S |
| UX-19 | Medium | J3 Authoring workbench | `views/AuthoringFlow.tsx` 428–490 (success, error and info notices rendered inside the header action row, next to the buttons; "Submit for review" is secondary and Save is primary, with no step state); outline order Inputs → Settings → Audits → Calculations → Rules → Run state → Tests (lines 122–128) | Notices appearing and disappearing in the header shift the buttons around. Authors cannot see how far along they are (which parts are empty or invalid, whether tests pass) or what still blocks submitting, unless `submitBlocker` shows up in the header. | Move notices under the header. Show a status chip on each outline item (empty, has issues, OK) and a "Ready to submit" checklist (`ux-plan.md` §8.2), and make Submit the primary action once it is ready. | M |
| UX-20 | Medium | IA / tab consistency | `views/ConnectionsPage.tsx` 65–67 (`SectionTabs`, tablist role, for URL-backed tabs); `views/RecommendationsPage.tsx` 309–313 (hand-built `TabStrip` anchors); `ui-conventions.md` "Page-level views: use the shared `PageTabNav` … not tablist/tab roles" | Screen readers announce page-level views as in-panel tabs on Connections. Keyboard behaviour differs between Connections, Recommendations and the other pages. The guard test the doc promises evidently does not catch these two. | Move both to `PageTabNav`, and tighten the tab-navigation guard. | S |
| UX-21 | Low | IA / naming | `routing.ts` (`#operations` shows "Runs"); `localization.ts` `nav.logic` "Logic setup" vs `logic.tabConfigured` "Configurations" vs `ux-plan.md` "Your logic"; `nav.assets` "Assets & views" | Shared links and page names do not match. "Logic setup → Configurations" and "Module authoring → Drafts / Reviews" blur the difference between a module and a configured logic. | Make the hashes match the labels (`#runs`, with a redirect from the old hash). Use one name for configured logic ("Logic") with the tab "Your logic". | S |
| UX-22 | Low | J1 Connections form | `views/ConnectionsPage.tsx` 136–137 (Create connection disabled when there are no adapters, with no reason given), 229–345 (save, test, discover, inventory, import, source changes and manage all in one form, with no heading for the selected connection) | Disabled buttons with no explanation, and a very long details pane with no title, make it hard to know which connection is open and what the next step is. | Add a heading with the connection name and status. Order the pane as steps (1 Settings, 2 Test, 3 Discover, 4 Import, 5 Keep in sync). Say why Create is disabled. | M |
| UX-23 | Low | Accessibility / tooltips | 92 `title={…}` uses in `.tsx`; meaningful content only in a tooltip, e.g. `views/ExecutionDetailPanel.tsx` 217 (mode meaning), `views/OverviewPage.tsx` latest-run `time` | Hover-only text cannot be reached on touch and is announced inconsistently. Mode meaning is safety-relevant. | Keep `title` for raw codes only (as documented). Show mode meaning as visible helper text or a focusable glossary popover (`ux-plan.md` §8.5). | S |
| UX-24 | Low | Accessibility / tables | `views/OperationsPage.tsx` 104–109 (`<th>` without `scope`); clickable `<tr>` rows (`RecommendationsPage.tsx` 92, `OperationsPage.tsx` 117) | Small inconsistencies with the rest of the tables, which use `scope="col"`. The row-click convenience is fine because a button exists in the row. | Add `scope="col"`, or let `DataTable` provide header semantics. | S |
| UX-25 | Low | Overview metrics | `views/OverviewPage.tsx` 404–411 ("Recent runs" = `executions.length`, at most 50), `detail=""` on three cards; `overview.recentRunsDetail` "From the most recent runs loaded" | A count that always tops out at 50 tells the user nothing (`ux-plan.md` §5.1 says "No KPI wall"). | Replace it with "Runs in the last 24 h" and "Failed in the last 24 h" from the server, or remove the card. | S |
| UX-26 | Low | Performance | `src/web/src/localization.ts` (about 143 KB of source, imported eagerly by about 100 modules); `App.tsx` workspace snapshot polls assets, executions, modules, configurations and system on every page (every 10 s without SignalR); no `visibilitychange` pause in `live/LiveUpdates.tsx` | Larger first load, and background load from hidden tabs left open in control rooms. Not measured here, because the build could not run. | Split messages by section (lazy namespaces). Pause polling when `document.visibilityState === 'hidden'`. Read only the datasets the open section needs. Add a bundle-size budget to `check:local`. | M |
| UX-27 | Low | Robustness / authoring | `views/GuidedAuthoringPage.tsx` 22, 49 (`JSON.parse` of a manifest during render); hard-coded `psi` and `%` units and a special case for the pressure entry point (lines 37–41, 189–205) | A malformed manifest crashes the review pane into the error boundary. Units are assumed instead of read from the manifest. | Parse safely with a fallback message, and take units from the manifest inputs. | S |

---

## 4. Drift from `docs/design`

| Doc rule | Status in code | Finding |
|---|---|---|
| `ux-plan.md` §10.1 "Mode is shown on every logic and run" | Hidden on compact run lists and Overview | UX-06 |
| §10.6 "Consequential dialogs state what changes, who is affected, how to reverse, capture a reason" | Missing for activation and autonomy policy | UX-01, UX-02, UX-09 |
| §5.4 Top bar with a system / attention indicator | Not built; no control-state indicator | UX-03 |
| §6.3 Configure as guided steps | One long form | UX-14 |
| §6.5 Runs filtered by time, asset and logic | Browser-side over 50 runs | UX-05 |
| §6.6 One decision screen (current → proposed, freshness, time left) | Partly done; key facts collapsed | UX-11 |
| §7 Vocabulary (Live, Checked, Replaced; Data source; Run) | Mixed | UX-16, UX-17 |
| §8.2 Readiness checklist component | Not present (no shared component) | UX-12, UX-19 |
| `ui-conventions.md` "All words are message keys"; single `recommendationProposal` owner | Hard-coded English in helpers; two formatters | UX-18 |
| `ui-conventions.md` Page-level tabs use `PageTabNav` | Connections and Recommendations differ | UX-20 |

---

## 5. Top 5 next steps

1. **Fix the deployment safety cues this sprint (UX-01, UX-09, UX-10, UX-07).**
   - Base the activation confirmation on the revision's mode, with an acknowledgment and a reason for Autonomous, inside
     `ConfirmPanel` with `focusOnOpen`.
   - Add a `danger` button variant.
   - Unify the kill-switch vocabulary.
   - Add a test for each mode. All of these are small.
2. **Make autonomy changes consequential (UX-02, UX-08, UX-15).**
   - Enabling or widening a policy should show a diff and require a reason and an acknowledgment.
   - Pick commands from the manifest instead of free text.
   - Replace "simulator in this build" with the sink reported by the server.
   - Design one explicit promotion path: Shadow → Recommendation → Autonomous.
3. **Add a global control-state indicator (UX-03, UX-06).** Show autonomous control and the kill switch in the page
   header, show mode on every run row and on Overview, and add an "N logic in Autonomous" line on Overview.
4. **Make the operator queues scale (UX-04, UX-05, UX-11).** Show one flat, server-paged queue of awaiting
   recommendations sorted by expiry. Give Runs server-side filters and paging. Put current → proposed, time left and
   freshness on the decision screen without collapsing them.
5. **Restructure first run and assignment around the job (UX-12, UX-14, UX-13, UX-16).** Add an Overview setup
   checklist (Connect → Discover/Import → Assign in Shadow → Review), move Connections (or a shortcut to it) under
   Configure, replace the native multi-select with view or `MultiSelect` targeting plus a sticky review summary, use one
   module-approval flow, and settle the vocabulary.
