# ADR-013: Module authoring describes providers through adapters, allows several decisions, and adds a Flow tab

## Status

Proposed. Needs owner approval before the first implementation branch. Each branch lands with its own tests and may refine the
details below; a change to a decision here needs a new ADR.

## Context

Module authoring happens in two places: in the app (Workflow and Editor modes over one guided draft) and offline (the starter
kit in `modules/authoring`, Python and .NET). Four facts shape the next round of work.

1. **A draft is written for one adapter.** `GuidedProviderCatalogue` lists the adapters whose descriptors declare current reads,
   and a draft keeps its `RequiredAdapterKey` for life. The offline kit predates this and has no notion of the adapter.
2. **Providers differ, and a new one may share nothing with the ones we have.** ForeSite and CygNet already differ in what they
   call an asset (well, facility), which readings exist, how readings are named and which readings apply to which asset type. Much of
   the read path is already descriptor-driven (`AdapterReadRule.FromDescriptor`), but some authoring and runtime code still assumes
   a known provider:
   - `GuidedAuthoringGuidance` offers ForeSite's surveillance catalogue and ForeSite well types to every draft.
   - `GuidedInputSupport` and `GuidedLivePreviewService` reason about ForeSite well-type abbreviations and ForeSite's live
     applicability read.
   - `AdapterReadRules` keeps a static table for `foresite`, `cygnet` and `simulator` that persistence, the server's connection
     mapping and the .NET worker look up by key (`AdapterReadRules.Find`).
   - `AdapterReadRule.ServesAlarmCount` parses ForeSite's alarm-count names.
   - `FromDescriptor` returns no rule when an adapter declares current reads on more than one resource kind, so a provider with
     several asset types cannot be authored against.
3. **A rules module makes one decision per run.** `wsa.declarative.rules.v1` is first-match-wins with one winning rule, which can
   recommend a setpoint, run an action group, raise an alarm and set state. Code modules already return lists through
   `LogicModuleExecutionResult`, so the single-decision limit belongs to the rules format, not the SDK. Real modules need more than
   one independent decision (for example pump speed and gas interference) from the same inputs.
4. **The page is hard to read as a whole.** Authors want to see how inputs, settings, checks, calculations and rules connect while
   they build. `docs/design/module-authoring-data-flow-ux.md` already asks for a dependency view derived from the draft, not a
   stored or freeform graph.

Drafts are private to their author until submitted (`GuidedModuleDraftRepository` filters on the owner and the
`GuidedDraftManage` grant; reviewers see only submissions). Nothing here changes that.

## Decision

### Providers are described by their adapters

- An adapter's descriptor is the only source of provider facts used by authoring, the offline kit and execution: the asset types it
  serves (each with its own noun), the readings it offers for each asset type, units, the capabilities behind each reading, and
  which readings apply to which asset type. ForeSite's surveillance catalogue and well-type applicability move behind the ForeSite
  adapter's descriptor; CygNet and the simulator describe themselves the same way.
- An adapter may serve more than one asset type. A draft still names one adapter, and each module input names the asset type
  (role) it reads from.
- Shared code does not branch on an adapter key. The static rule table in `AdapterReadRules` and provider-specific parsing in shared
  contracts are retired in favour of what the descriptor declares. Each removal keeps today's behaviour for ForeSite, CygNet and the
  simulator under test.
- Added 2026-12-22 (gap 52): facts an adapter records about an asset, such as a controller's device type, are reads like any
  other. The adapter declares each one as an asset attribute (capability `asset.attribute`, configuration data, a name, no
  unit, optional value examples that only suggest), and a module reads it as an enum input that lists the values it handles,
  so a module branches on the controller without naming a provider and fails a run on a value it does not list. ForeSite
  declares the device type and well type; the test adapter declares one of its own.
- CI carries a made-up test adapter with its own asset types, reading names and applicability. Authoring, preview, package build,
  offline download and worker execution must all work against it with no product code that names it.

### Rules format v2 allows several decisions

- A new entry point, `wsa.declarative.rules.v2`, holds 1 to 8 named decisions. Each decision has its own ordered rules and its own
  catch-all; inputs, settings, checks, calculations and state are shared by the module.
- A setpoint, a state key or an alarm is owned by one decision only, so decisions cannot contradict each other; the alarm intents of
  all decisions are reported together. Each decision's outcome is reported separately in previews, tests, review and run details.
  As built (PR 924), alarms joined setpoints and state keys as owned items, since two decisions setting and clearing one alarm in
  the same run is the same contradiction.
  As built (gap 64), a run's result names the rule that decided, with its title as the author wrote it and its reason: each
  decision's rule in `decisions`, and the one rule of a module that makes one decision in `rule`. Run details lead with that
  title and fall back to the outcome code in words when a rule has none. The host fills these, so no module or package changes.
- The item limit applies per decision. The whole definition may grow to 64 KB, subject to a worker timing check before the limit
  is raised.
- v1 packages stay valid and byte-identical. The editor upgrades a v1 draft to v2 only when the author adds a decision: the first
  one takes the module's rules, and each scenario's outcome, reason code and group status become what it expects of that decision,
  so the module still does what it did. Removing the only decision turns the draft back into v1 the same way.
- A v2 scenario expects the run to end with every decision made (`DECISIONS_EVALUATED`) or with an audit's code, and checks each
  decision's outcome, reason code and group status on its own.
- A calculation may be a yes or no (`"kind": "bool"`, a condition such as `PumpedOff = Fillage < Low`) as well as a number. Rules,
  checks, run state and reasons read it by name; it has no unit and is no limit or current value. Runs report conditions apart from
  numbers (`conditions` beside `calculations`), scenarios check them in `expectedConditions`, and the hosted run's engineering
  results still carry numbers with units only. A definition with a yes or no calculation needs module SDK 1.3 under either entry
  point; the worker refuses a package that declares an older SDK, and engines older than 1.3 refuse the unknown `kind` field.
- A check (audit) may be one yes or no formula (`"check": "MinSpeed < MaxSpeed"`) instead of inputs that must equal a value, so
  it can test a range, a relationship between inputs or a guarded optional input. Checks run before the calculations, so a formula
  reads inputs, settings and previous run state, never a calculation. An optional input read without `hasValue` and missing in the
  run fails the check as `AUDIT_ELEMENT_MISSING`, like a listed input. A formula check needs module SDK 1.3; a module whose checks
  all list inputs is unchanged.
- Every step (setting, check, calculation, rule, run state, decision) may carry a `note` of up to 280 characters on why it is
  there, and `inputNotes` holds one for each input by name, since the manifest's inputs are a contract shared with code modules.
  Notes are for authors and reviewers: the engine never reads them, validation only bounds them and refuses a note for a name
  that is not an input, and the package leaves them out, so notes need no newer SDK and an older worker runs the module unchanged.
- Units are labels the provider and the author give (an input's canonical unit, a setting's, a calculation's or a setpoint's),
  and a run never converts them. So a formula that adds % to spm, or works out in % where the author declared Hz, is a warning
  (`RULES_UNIT_MISMATCH`, `RULES_UNIT_DECLARED`) shown under the formula as it is typed and in the Editor tab's problems, never a
  validation issue: it saves and runs. `+`, `-`, comparisons, `if`'s two values and `min`, `max`, `avg` and `clamp` must agree;
  `*` and `/` can change the unit (dividing seconds by 3600 gives hours), so their result is not tracked and nothing built on it
  warns. The web check and the server's `RulesUnits` run the same cases (`tests/fixtures/rules-unit-warnings.json`).
- The C# rules model remains the single source of truth; the JSON schema, the language catalogue and the web's generated model are
  produced from it, as for v1 (`modules/authoring/schemas`).

### One module project format for download, import and the CLI

- A downloaded draft is a project folder with a manifest that records the adapter key and the version of the adapter description
  it was written against, the rules definition (or code), test cases, and a generated adapter stub for offline runs.
- Offline adapter stubs are generated from the adapter's descriptor, never written by hand per provider. Offline running stays
  available; testing against a real asset stays in the app.
- Import always creates a new draft owned by the importer. It never overwrites an existing draft. An import whose adapter is not
  installed, or whose description version is newer than the installed one, is refused with a precise reason.
- Download and import live in their own service and endpoint file so they do not collide with the draft service.
- Rules modules can be generated to .NET (first) and Python code so an author can move from rules to code without retyping.
- Generated code and the rules engine share one runtime in the module SDK (`WellSiteAutoPilot.ModuleSdk.Rules`): the engine binds
  each formula to the interpreter and generated code binds it to a method written from it, so the run mechanics exist once.
  Python, which has no production runtime, uses a port held to the engine by the same fixtures. Added 2026-12-18; the plan's
  "Rules to code" section has the reasons and branches.

### The Flow tab is a view, not a second model

- The tabs are Workflow, Flow and Editor, in that order. Flow sits between the guided view and the text view. It draws the draft's references (inputs to checks, calculations, decisions and
  outputs) from the saved definition. No graph is stored, and no edge exists that is not a reference in the draft.
- Shared components come first. Before any Flow work, the step editors (input, setting, check, calculation, rule, decision), the
  outline and the test panel are extracted from today's Workflow mode as shared components with their own tests, and Workflow is
  moved onto them with no visible change. Flow is then assembled from those components step by step.
- Selecting a node opens the same step editor. On a laptop or larger screen it opens in the side panel beside the chart (below);
  on a narrower screen it opens below the chart.
- Test cases and the live well test (an imported asset of the draft's adapter) sit in one shared test panel. On wide screens it is a
  panel to the right of the work area; on narrower screens it moves below. The switch is a container query on the page's work area,
  matching how the authoring styles already lay out, not a fixed device width.
- Amended 2026-12-21, after the Flow tab was used on a laptop. "Wide" is every laptop: from 56em of workbench (about a 1200 px
  window with the menu open) the side panel is on the right in all three tabs, a third of the width and never narrower than the
  narrowest screen the editors are built for. Before, it moved right at 64em in Workflow and Editor and only at 92em in Flow, so
  at 1280 and 1366 it was below in every tab and on every laptop below the chart in Flow. In Flow the side panel holds the
  chosen step and the tests as two tabs (Step, Tests), so a step chosen low in a tall chart opens beside it, not a screen below;
  the tests stay mounted while hidden, so a run's results and a chosen well survive moving between tabs and steps. Steps are
  added with one button per kind above the chart, which opens that kind's form where the editor goes. A module with no steps
  shows where its first steps go and opens on adding an input, with three steps to follow until it has a rule. The Workflow
  outline is a row above the editor below 80em and a column beside it from 80em, so the editor keeps its width on a laptop. A
  side panel taller than the page area scrolls with the page until its end is in view, then sticks, so all of it can be
  reached without a scroller inside the page's. The widths live in `authoringLayout.ts` and the real-browser review checks them
  at 1280, 1366, 1440, 1536 and 1920 and for a module with no steps.
- Amended 2026-12-22, after a large module (a Rotaflex port) was opened in Flow at 1280: the side panel left the chart about
  600 px, so the chart was cut off two columns in, and choosing a widely read input drew a fan of lines across it. The side
  panel sits beside the chart only while the author wants it there: Hide folds it to a narrow strip (Show, Step, Tests) and
  gives the chart the width, the browser remembers the choice, and clicking a step, an add button or a strip button, or Enter
  on a step, opens it again. The arrow keys move through a folded chart without opening it, so a long chart can be read
  first. The tests stay mounted while folded. The chart has a view bar: zoom out and in (40% to 150%), the zoom level as a
  button back to 100%, and Fit width, which scales the chart to its region (never above 100%); plus and minus zoom while the
  chart has focus. On a touch screen it zooms out only as far as keeps each step a touch target tall. "Linked steps only" redraws the chart with just the chosen step's chain, every step it reads from and
  every step that reads it, with empty columns closed up; a state value's writer and reader are kept but not followed
  further, so a state value does not pull in the whole module. Drag to pan, a minimap and wheel zoom were left out: the page
  already scrolls, wheel zoom would fight the page's scroll, and at Fit width a minimap repeats the chart. The real-browser
  review also opens Flow fitted and folded at each width and fails unless the whole chart shows and folding widens the work.
- Building in Flow needs a tablet or larger screen. Phones can review and test. Every drag has a button alternative (Move up,
  Move down) to meet WCAG 2.5.7.
- A drawing library is chosen by a spike against our own SVG. Candidates must be free and permissively licensed (React Flow and
  dagre are MIT; elkjs is EPL-2.0 and heavy, so it is not preferred).

### Rollout order and file ownership

- Order: this design; shared step editors, outline and test panel first (page lane) alongside the project format and generated adapter stubs
  (offline lane); Workflow gaps and download/import; rules v2 starting with decisions; provider self-description; then the Flow
  tab and code generators. `docs/design/module-authoring-flow-and-offline-plan.md` lists the branches.
- One branch per feature. When two lanes need the same file, one branch owns the change and the other waits; `Program.cs` gets
  one registration line per branch and localization gets new keys only.

## Consequences

- Adding a provider means writing its adapter and descriptor; authoring, the offline kit and the worker need no change. The test
  adapter in CI proves this on every build.
- Retiring the static rule table touches persistence, connection mapping and the worker. Those branches must show that ForeSite,
  CygNet and simulator behaviour is unchanged.
- Existing v1 modules, packages and approvals are untouched. v2 adds work in the materializer, previews and review screens to show
  more than one decision per run.
- The Flow tab adds no dependency: the spike chose our own SVG layout over React Flow with dagre, because Flow's columns and
  rows carry meaning (the order a run meets steps and the order rules are tried) that a general graph layout would reorder,
  and keyboard use is one tab stop with arrow keys rather than a tab stop per node.
- CI gains guards: round-trip equality for download and import, parity between generated .NET and Python code and the rules
  engine on shared fixtures, and drift checks between the C# rules model, the schema and the web model.
- Offline authors cannot test against a real asset. That is intentional; they import the project and test in the app.
