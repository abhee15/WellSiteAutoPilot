# Execution modes

A Configured Logic revision carries one immutable operating mode. The mode is persisted on the revision, copied onto every
Execution it produces (manual or scheduled), and sent to the worker in the request. The mode only decides what the platform
does with a completed Execution's output; the worker never sends commands.

| | Shadow | Recommendation | Autonomous |
| --- | --- | --- | --- |
| Create / activate revision | yes | yes | yes |
| Scheduled execution | yes | yes | yes |
| Manual run | yes | yes | **never** (scheduler only) |
| Control intents | recorded in the result only | materialized as a `Recommendation` for an operator | materialized as a `Recommendation`, decided only by the autonomy gate |
| Advisory recommendations (module-authored advice) | recorded in the result only | materialized as a `Recommendation` with the reserved command `ADVISORY_REVIEW` | never materialized |
| Command to equipment | never | never | only through the gate, and only to the simulator today |

An advisory recommendation is advice for a person to read. It carries the reserved command `ADVISORY_REVIEW`, which has no
device action behind it: no autonomy policy may permit it, no module may emit it as a control command, and the gate refuses
an approved advisory recommendation with `GATE_ADVISORY_NOT_EXECUTABLE` and sends nothing.

## One policy, enforced at every layer

`ExecutionModePolicy` (Domain) is the single statement of what each mode may do:

- `IsSupported` — the modes the platform can govern (Shadow, Recommendation, Autonomous);
- `AllowsManualRun` — a person may start it (Shadow, Recommendation; never Autonomous);
- `MaterializesControlIntents` — its intents become `Recommendation` rows (Recommendation, Autonomous).

The policy is applied when:

- a revision is created (`ConfiguredLogicService`, repository draft validation) and when a review/activation is written;
- an Execution request is normalized (`ExecutionService`);
- a person starts a run (`PrepareManualShadowAsync`, the manual-request key match, the grant-checked request path);
- the scheduler picks candidates (the SQL candidate filter and the in-memory check use the same set);
- the live-read plan of an Execution is resolved for the Gateway;
- the worker accepts a request (`EXECUTION_MODE_NOT_SUPPORTED` otherwise);
- a completed Execution's intents are materialized.

SQL queries cannot call the policy, so the candidate filters in `ConfiguredLogicRepository` and `ScopedAccessQueries` spell
the names out. `ExecutionModeSafetyTests` forces a revision with an unrecognized mode into the table and fails if any path
dispatches it or grants manual run authority for it, and `SecurityPersistenceTests` does the same for Autonomous, so drift
between the SQL filters and the policy is caught.

## The autonomy gate

Only `AutonomousControlService` turns Autonomous intents into `ControlAction`s. After an Autonomous Execution's intents are
materialized, and on every scheduler sweep for any intent a crash left undecided, each intent passes, in order:

1. the global kill switch (re-read after the claim, so engaging it mid-pass still stops dispatch);
2. the deployment switch `Control:Autonomous:Enabled` (default **false**);
3. a per-configuration policy: command allowlist, unit match and inclusive numeric bounds;
4. recommendation expiry;
5. a per-configuration rate limit, claimed under an advisory lock.

Every refusal is a `Blocked` ControlAction plus an audit event, and a blocked Autonomous recommendation cannot be approved
by a person afterwards. An accepted intent is claimed atomically (`Created`→`Approved`, one `Requested` ControlAction per
recommendation) and handed to the sink. The provider sink is the Gateway sink; it commands only adapters named in `Control:Providers:AllowedAdapters`
(by default the simulator) and refuses any other with `REAL_PROVIDER_WRITES_DISABLED`. Provider writes are a separate, design-first workstream
(`docs/design/autonomous-real-sink-readiness.md`).

## Executing an approved recommendation

A Recommendation-mode run only advises. After a person approves one of its recommendations, a person with `control.manage`
may execute it through the same gate (`POST /control/recommendations/{id}/execute`). Approval is the authority, but nothing
else is waived:

- the configuration must have opted in (`AllowApprovedRecommendations`, off by default), on top of an enabled policy;
- the kill switch, deployment switch, command allowlist, unit, bounds, expiry and rate limit apply as for Autonomous;
- the approval must be a person's (the gate's own decisions never qualify) and must be fresh: older than
  `Control:Autonomous:ApprovedRecommendationMaxAgeMinutes` (default 30, 1 to 1440) it is refused, because it describes a
  plant that has since moved on;
- the revision must still be the active one and still in Recommendation mode;
- the caller must be able to decide that recommendation on its Assets (`control.manage` alone is deployment-wide), and a
  recommendation they cannot decide is reported as not found.

Until it is executed, a person's approval is open work, not a closed decision. A recommendation is **ready to execute**
while it is Approved by a person, has no control action, is not advice, has not expired and is no older than the approval
age above (`RecommendationExecutionReadiness`). The list and detail responses mark it with `readyToExecute`, and
`GET /recommendations/counts` counts it as `readyToExecute` instead of `decided`; the SQL total and the list share one
rule, held together by the recommendation persistence checks. The Recommendations page shows it by default beside the
recommendations awaiting a decision, so an approval never drops out of view before it is executed or too old to be.

A refusal is audited and leaves the recommendation Approved so the cause can be fixed and the execution retried. A
recommendation can only ever produce one `ControlAction` (unique per recommendation, serialized by the same advisory lock as
the rate limit), so a repeated or concurrent execute returns the existing action instead of sending twice. The action
records its `Origin` (`Autonomous` or `ApprovedRecommendation`).

## API

`POST /configured-logic` and `POST /configured-logic/{id}/revisions` accept an optional `mode` (`Shadow` default,
`Recommendation`, `Autonomous`). Responses report the mode.

| Endpoint | Policy | Notes |
| --- | --- | --- |
| `GET /control/kill-switch` | `RecommendationsRead` | global state, includes the deployment switch |
| `PUT /control/kill-switch` | `ControlManage` | audited |
| `GET /control/policies/{configuredLogicId}` | `RecommendationsRead` | scoped: needs read access to every Asset the configuration touches; a missing and a forbidden configuration look the same (404); a readable one with no policy yet answers 204, which permits no command |
| `PUT /control/policies/{configuredLogicId}` | `ControlManage` | simulator sink only; sets the approved-execution opt-in |
| `POST /control/recommendations/{recommendationId}/execute` | `ControlManage` | plus decide scope on the recommendation's Assets; see above |
| `POST /control/actions/{actionId}/verify` | `ControlManage` | plus decide scope on the action's recommendation; asks the sink what the target holds now |
| `POST /control/actions/{actionId}/resolve` | `ControlManage` | same scope; an operator attests `Applied` true or false with a required note; audited |
| `GET /control/actions` | `RecommendationsRead` | scoped in SQL before the limit, by the Asset of the originating recommendation |

## What happened after dispatch

A command that left the platform is not assumed to have worked, or to have failed. After the sink accepts it the gate asks
the sink to read the target back:

| Readback | Action becomes | Recommendation |
| --- | --- | --- |
| Applied, value matches the command | `Verified` (`READBACK_CONFIRMED`) | `Executed` |
| Applied, value differs | `Ambiguous` (`READBACK_MISMATCH`) | back to `Approved` |
| Not applied while `Dispatched` | `Ambiguous` (`READBACK_NOT_APPLIED`) | back to `Approved` |
| Unknown or the readback call fails | stays `Dispatched`; verify again later | `Executed` |

A sink exception during dispatch is `Ambiguous` (`SINK_AMBIGUOUS`), never `Failed`, because the command may have reached the
device. Verifying an ambiguous action ends it `Verified` if the target shows the value, or `Failed` if the target does not
and the sink never accepted the command; otherwise it stays ambiguous for a person to resolve. A person settles anything
else through `resolve`, which records their attestation and note (`OPERATOR_RESOLVED_APPLIED` / `_NOT_APPLIED`).
Ambiguous actions keep counting against the configuration's rate limit.

## Run state, audits and alarm intents

Declarative rules (`calculations` and `rules`) can carry more capabilities. None of them writes to a controller.

- **Audits.** `audits: [{id, elements, expected, onFail: {outcomeCode, reasonCode?, reason?, alarm?}}]` run before any
  calculation: every listed input must equal `expected` (an enum string or a number). A missing element is the distinct
  failure `AUDIT_ELEMENT_MISSING`. `auditMode: "first"` (the default) holds on the first failed audit; `"all"` reports every
  failed audit, and reasons may use `{Audit}`, `{Elements}`, `{Failed}` and `{Expected}`. A failed audit ends the run with
  its outcome; the trace and run evidence show which audit decided.
- **Run state.** `state: [{name, kind}]` declares values (`number`, `bool` or `text`) that a rule changes with
  `set: {Name: expression}` and any expression reads with `previous(Name)` and `hasPrevious(Name)`; a reason writes it as
  `{previous(Name)}` (module SDK 1.5), and fails the run like `previous` when there is none. The value is what the last
  **completed** run of the same configured logic, revision and asset left in `stateUpdates` of its output; failed, cancelled and
  in-flight runs never contribute, and nothing is committed until the run completes. A missing value fails the run closed
  unless the expression is guarded by `hasPrevious`. State is single-asset, needs no schema change, and is advanced by every
  completed run in every mode, including manual and Shadow runs.
- **Lookup tables.** `tables: [{id, keyColumn: {id, unit?, kind?}, columns: [{id, unit?}], match?, rows: [{key | keyText, values}]}]`
  holds engineering data the logic reads, such as a pumping unit's speed table (ADR-015). `lookup(Table, Column, key)` reads
  a value by the table's match (`exact`, `below` or `interpolate`) and `inTable(Table, key)` tests that a row is there. A key
  with no row fails the run closed with `RULES_TABLE_NO_ROW`. Tables are part of the reviewed revision; an assignment cannot
  change them, and a definition with tables needs module SDK 1.6.
- **Once per day.** A rule with `oncePer: "day"` decides at most once per UTC day for that asset (assets and revisions carry no
  time zone). A later run the same day skips the rule, with a `guard` step in the trace, and evaluates the rules after it.
- **Alarms.** The input capability `engineering.alarm` reads the count of active ForeSite alarms (`ActiveAlarmCount`, or
  `ActiveAlarmCount:<typeId>`), including suppressed ones, with quality Uncertain. Rules and audits request
  `alarm: {id, action: "set" | "clear"}` and a definition may list `clearAlarms`. These are recorded as `alarmIntents` in the
  run output and shown on the run as "Not sent - alarm writes are not enabled": the command seam carries setpoints only, so no
  alarm is ever written to ForeSite, whatever the mode.
- **Asset attributes.** The input capability `asset.attribute` reads a fact the adapter records about the asset as text,
  such as the controller's device type, from the attributes its descriptor declares (ForeSite: `DeviceType`, `WellType`).
  The input is an enum of the values the module handles (`values`), with no unit and no maximum age, since it is stamped when
  read. A value the module does not list fails the run with `EXECUTION_INPUT_ENUM_VALUE_UNKNOWN`, so a module never takes a
  branch meant for another controller; a value the provider does not know is the adapter's no-value code, which leaves an
  optional input out.
- **Action groups.** A rule may use group: {members, invariants} instead of 
ecommend to recommend 2-8 setpoints that are applied
  together. Each member is a recommendation (with currentValue required) and its setpoint is a name that invariants read as the
  proposed value, for example VFDMaxSPM - VFDMinSPM >= Window. Members that do not change (deadband, already at value or limits)
  keep their current value in the check. If any invariant is false the whole group is held: the run takes the invariant's
  outcomeCode, 
easonCode and rendered 
eason, and no member is emitted. Otherwise every changed member is emitted, never a
  part of the group, and a failure while working out any member fails the whole run. The output records each group in
  ctionGroups with its members, status (proposed or held), failed invariant and a **rollback plan**: the previous values
  captured from the inputs, in reverse order. The run shows it as "Applied together" with the rollback values. Diagnostics
  cover an unknown or duplicate setpoint, a setpoint that clashes with another name, a missing current value, mixing commands,
  a rule with both 
ecommend and group, and an invariant or reason that names something unknown.
- **Group invariants and constraints.** Invariants may read inputs, settings, calculations and member values; top-level
  `constraints` stay settings-only because they are checked when a setting is assigned.
- **Optional settings.** A number setting with `optional: true` and `default: null` has no value until it is chosen, and
  `hasValue(Setting)` tells a rule whether it was. An optional setting with a default, or a number or bool setting with neither a
  default nor `optional`, is a diagnostic.
- **Empty history window.** When a required input read through a history window has no samples in it, the run holds with the
  outcome `HISTORY_WINDOW_EMPTY`, proposes nothing, evaluates no rule and keeps the run state the last run left. The reason
  (the input that had no samples) is shown in the rules preview and scenario results; the run output carries the outcome code.
- **Saved scenarios.** A scenario may carry `previousState` (state values the last run left, by state name, for `previous()` and
  `hasPrevious`) and assert `expectedGroupStatus` (`proposed`, `held` or `NONE`), `expectedGroup` (the setpoints the group
  changes and their values) and `expectedState` (state values the run leaves). The submission and sample checks honour them;
  a previous state that names an undeclared value is refused.
- **Testing remembered values.** The rules preview takes the same `previousState` and returns `state`, the state the run
  leaves (declared state and `oncePer` days). The authoring Tests panel shows a "Previous run left" field for each declared
  state (a yes or no choice for `bool`, a number or text otherwise), shows the state each run leaves, and keeps both on a
  scenario. The expected state starts as what the run left, like the expected outcome, and the author can change it; a state
  left empty is not checked. Modules that declare no state show none of these fields. The live preview returns `state` too.
- **Checking more than the outcome.** A scenario may also assert `expectedCalculations` (calculated values by calculation id),
  `expectedReasonCode` (a code, or `NONE` when the run gives none) and `expectedAlarms` (per alarm id: `set`, `clear` or `none`,
  meaning the run asks nothing of it). A run kept as a scenario starts with all three as the run gave them, and the author can
  change or skip each under "More checks". A calculated value matches to twelve significant digits, because a value saved from
  the page passes through a JavaScript number. A calculation the run never reached (an audit held it) fails its expectation.
  An expectation naming a calculation or alarm the module does not have is refused as `GUIDED_RULES_CASES_INVALID`, and the
  Tests panel shows such a check marked as no longer in the module so it can be cleared. The rules preview returns the run's
  `alarms`, and reviewers see what else each scenario checked.
- **Run all.** `POST /guided-module-drafts/{id}/rules-cases-check` runs every scenario sent (saved or not) against the saved
  rules of that revision with the same checks as submission, and reports each one, passed or not, with its run, instead of
  stopping at the first failure. Only the draft's author can call it. A report shows on a scenario only while that scenario
  and the module it ran against are as they were when it ran.
- **Trying unsaved changes.** The typed preview (`rules-preview`) and Run all (`rules-cases-check`) take an optional
  `unsaved` definition: the manifest, source hints and rules exactly as Save would send them. The server prepares it with
  the same code Save uses (provider check, canonical form, revision and identity checks, content validation) and runs the
  result without storing it, so a try refuses what Save refuses, with the same codes, and gives exactly what the same try
  gives once the changes are saved (`GuidedRulesUnsavedPreviewChecks` proves this on every sample). An approved version's
  unsaved changes are refused as its save is. The live try on a real asset still reads the saved definition, because it
  reads the asset's provider by the saved inputs and checks the draft source again after reading.
- **Definition errors.** A definition that does not parse says where and what is missing, for example `rules[1]` needs `reason`.

## Known limits

- The live preview of a draft still reports a required history input with no samples as a failed input, not as the hold above.
- Alarm intents are evidence only until a provider alarm command exists; they never pass the autonomy gate.
- Rollback plans are evidence only: nothing restores the values, and the autonomy gate still decides each member's control intent separately, so a group is not applied atomically downstream. The rules preview trace shows group and invariant steps but not the group result.
- Run state is single-asset and `oncePer` uses the UTC day, not a site time zone.
- `control.manage` is deployment-wide and held by the protected Admin role; other roles opt in through the role catalog. It is not
  yet scoped to Assets or configurations.
- A person cannot approve an Autonomous recommendation the gate blocked.
- Provider commands (ForeSite setpoints, CygNet controller registry values) are not implemented; see workstream L in
  `docs/implementation/poc-master-plan.md` and gaps 20–22 in `docs/implementation/poc-gap-register.md`.
