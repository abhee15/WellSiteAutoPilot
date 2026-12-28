# Module authoring: Flow tab, offline parity and provider-neutral rollout plan
Status: proposed plan · 2026-12-17 · target: `develop` · decisions: [ADR-013](../adr/ADR-013-module-authoring-provider-neutral-decisions-and-flow.md)

This plan joins two efforts that change the same files: making offline authoring (Python and .NET) as capable as in-app
authoring, and redesigning the in-app page around shared step editors and a Flow tab. It also covers describing providers through
their adapters, so a new provider needs no change outside its adapter.

## Goals

- An author sees the whole module while building it: what each input is, where it is used, which decision it feeds and what the
  module will do.
- A module can make several independent decisions in one run.
- A draft can be downloaded, worked on offline in Python or .NET, and imported back as a new draft with nothing lost.
- A new provider, with its own asset types, readings and naming, can be authored against and run without changing authoring,
  the offline kit or the worker.
- Nothing already built is undone. Workflow and Editor stay; Flow is added beside them.

## What the code shows today (develop, 2026-12-17)

| Area | Today | Gap |
| --- | --- | --- |
| Draft privacy | Owner-only drafts, revision checks, reviewers see submissions only (`GuidedModuleDraftRepository`, `GuidedModuleReviewLifecycleChecks`) | None |
| Provider choice | Adapters listed from descriptors; a draft pins `RequiredAdapterKey` (`GuidedProviderCatalogue`) | None |
| Provider facts | Read operations come from the descriptor (`AdapterReadRule.FromDescriptor`) | ForeSite catalogue and well types in shared authoring code; static `AdapterReadRules` table used by persistence, connection mapping and the worker (retired by `chore/retire-adapter-read-table`); ForeSite alarm-count parsing in shared contracts; one resource kind per adapter |
| Results per run | Code modules return lists (`LogicModuleExecutionResult`); the materializer makes one recommendation per control intent | Rules v1 makes one decision per run |
| Rules contract | C# model is the source; schema, language catalogue and web model are generated (`modules/authoring/schemas`) | No v2 yet |
| Offline kit | Python and .NET starters, fixtures and tests (`modules/authoring`) | No adapter in the contract, no download/import, no rules support |
| Sizes | Largest sample `unico-target-fillage` is 14,132 bytes with 17 rules; the limit is 32,768 bytes and 32 items per list | Several decisions need per-decision counting and a larger total |

## Shape of the page

```text
Module title · Draft · revision                                   Save   Validate   Submit
Workflow | Flow | Editor
────────────────────────────────────────────────────────────────┬─────────────────────────
Inputs ─▶ Checks ─▶ Calculations ─▶ Decision: Pump speed ─▶ ... │ Test panel
                                └─▶ Decision: Gas interference  │ Run with: Test cases |
────────────────────────────────────────────────────────────────│           Live well
Selected step editor (the same component Workflow mode uses)    │ Result per decision
                                                                │ All tests: 5 of 6 pass
────────────────────────────────────────────────────────────────┴─────────────────────────
```

On narrower screens the test panel moves below the step editor. Since 2026-12-21 (see "Laptop layout" below) the right side of
Flow is one panel with two tabs, Step and Tests, from 56em of workbench, which is every laptop.

- **Tab order:** Workflow, Flow, Editor. **Workflow** keeps its section-by-section editing. **Flow** draws the draft's references
  and opens the selected step's editor in the side panel on a laptop or larger screen, below the chart on a narrower one.
  **Editor** keeps the text view.
- **Test panel** is shared by all three tabs: test cases and the live well test against an imported asset of the draft's adapter,
  read-only. On wide screens it is a panel to the right of the work area and stays in view while the page body scrolls (sticky,
  not a scroll area of its own, because the UI conventions forbid a scroller inside a scroller); on narrower screens it moves below.
  The switch is a container query in `em` on the work area, kept in the authoring stylesheet like the existing authoring styles.
- **Decisions** appear as lanes. Each lane shows its rules in order and its catch-all; test results show one outcome per decision.
- **Adding** happens from the outline or a node's menu (Add input, setting, check, calculation, rule, decision), never by drawing
  edges. Edges come only from references.
- **Screen sizes:** build on tablet and larger; review and test on phones. Every drag has Move up and Move down buttons.
- **Provider words:** the page uses the adapter's own nouns and reading names (a well in ForeSite, a facility in CygNet) and offers
  only readings the adapter declares for the chosen asset type.


### Laptop layout

Measured in a real browser on 2026-12-21, before this change (workbench width in its em, where the test panel sat):

| Window | Workbench | Workflow and Editor | Flow |
| --- | --- | --- | --- |
| 1920 | 98.6em | right | right |
| 1536 | 74.6em | right | below the chart |
| 1440 | 68.6em | right, beside a 405 px editor | below the chart |
| 1366 | 63.9em | below | below the chart |
| 1280 | 58.6em | below | below the chart |

What the review of the whole page found, and what changed:

- **Tests never on the right on a laptop in Flow, and not at 1366 or 1280 in any tab.** The side panel is on the right from 56em in
  every tab: `clamp(--layout-page-min, 32%, --layout-form)` wide, sticky, with the work area taking the rest.
- **Workflow's editor narrower than the tests at 1440** (outline 240 px, editor 405 px, tests 420 px). The outline is a wrapping
  row above the editor below 80em and a column from 80em, so at 1280 the editor is about 600 px instead of 380.
- **A tall chart pushes the chosen step's editor out of sight** (the fillage sample has 21 inputs and settings and 17 rules). In
  Flow the side panel holds the step and the tests as two tabs; choosing a step or pressing an add button shows Step, and Enter
  on the chosen step moves focus to its editor. The tests stay mounted while hidden, so results and a chosen well are kept.
- **Adding was a full-width form under the chart behind a "Kind of step" list.** One button per kind sits above the chart, the
  open kind reads as pressed, its form opens where the editor goes, Close gives focus back to its button, and adding a step
  closes the form and opens the new step's editor.
- **A new module showed a thin, nearly empty chart with no next step.** It shows the chart's columns with a button where each
  first step goes, opens on adding an input, and keeps three steps in view (add an input, add a rule, try it) until it has a
  rule.
- **A side panel taller than the page area could not be scrolled to its end while sticky.** `useStickyPanelTop` lets it scroll
  with the page until its end is in view and then stick.

Reviewed again on 2026-12-22 with a large port (a Rotaflex module) at 1280, where the side panel leaves the chart about 600 px:

- **The chart was cut off two columns in.** Hide folds the side panel to a strip with Show, Step and Tests buttons and gives the
  chart the width; the choice is remembered in the browser (`wsa.authoring.flowPanel`). Clicking a step, an add button or a
  strip button, or Enter on a step, opens it again; the arrow keys walk a folded chart without opening it. The view bar above
  the chart zooms from 40% to 150% (plus, minus and 0 while the chart has focus), and Fit width scales it to its region, never
  above 100%. On a touch screen the chart zooms out only as far as keeps each step a touch target tall (`--size-touch-target`).
- **A widely read input fanned lines across the chart.** "Linked steps only" draws only the chosen step's chain (what it reads,
  what reads it, transitively), closing up empty columns; a state value's writer and reader are kept but not followed.
- **The chosen step's editor was crowded in the side panel** (reviewed 2026-12-28 on an audit of the same port). Every
  formula listed all its values and functions as buttons, over 40 in a large module, which pushed the step's codes and
  reason a screen down, and the step's fields sat two to a row in the narrow panel, which cut their text short. The values
  and functions are folded under "Values and functions" with their count and a box that narrows them as you type; a
  formula takes its card's whole width; and where the step is narrower than 30em, as beside the chart, its fields stack one
  to a row.
- **Left out:** drag to pan, a minimap and wheel zoom. The page already scrolls, wheel zoom fights it, and at Fit width a
  minimap repeats the chart.

The widths are in `authoringLayout.ts` (`sidePanelEm`, `outlineColumnEm`) and the stylesheet's container queries;
`capture-authoring.py` checks them at 1920, 1536, 1440, 1366, 1280, 1024, 900, 768 and 420 wide, for the sample draft and a
module with no steps, and fails if the side panel, the outline or the Flow step is not where these rules put it, or if
Flow fitted and folded does not show the whole chart and widen the work.

## Checks before code

These run on the first branches of each lane and their results are written back here.

1. Render the recommendations list, review screen and execution details with a two-decision fixture to find every place that
   assumes one outcome per run.
2. Time the .NET worker on a 64 KB rules module with 8 decisions before raising the size limit.
3. Confirm the rules contract generator (`rules contract write` and `npm run generate-rules-contract`) handles a list of decisions
   and a second entry point.
4. Build the offline kit samples against generated adapter stubs for ForeSite, CygNet and the test adapter.
5. List every call of `AdapterReadRules.Find` and every place that compares an adapter key, with the descriptor field that
   replaces it. Result (`chore/retire-adapter-read-table`): persistence pinning, configure-time source checks and the test
   projects called `Find`; the .NET worker compared the `foresite` key for structured cards and re-checked scalar quantities
   against the table. The Server now reads each adapter's rules from the Gateway's descriptions (`IAdapterReadRuleSource`,
   cached 60 seconds, a failed read retried after 5 seconds) and picks a rule by the binding's resource kind, so an adapter with
   several asset types pins per type. The worker trusts the Server's pin and the Gateway checks the quantity again at read time.
   `AdapterReadRules` keeps only shared vocabulary. When the Gateway cannot be read, a dispatch that reads an imported asset or a
   direct-source revision fails with the Gateway's reason; other inputs stay unpinned, which the worker already refuses. `feature/authoring-guidance-from-adapter` then
   retired the ForeSite-only authoring guidance endpoint: the adapter operations response carries each adapter's asset types,
   their classification and each read's classes (`appliesTo`), and the inputs editor offers the draft adapter's own classes
   (with its own label) and checks a named point against the adapter's own whole-name pattern. The live preview gates a
   classified reading on the asset type's description, not the ForeSite key. `feature/preview-snapshot-from-adapter` then
   retired ForeSite's surveillance route: the preview's **Current values** source reads the named current readings of any
   adapter through the Gateway's neutral current snapshot route (see the adapter capability reference).
6. Spike the Flow drawing: React Flow with dagre against our own SVG, measured on a 12-step, 3-decision draft at 1440, 1024 and
   768 CSS px, with keyboard navigation. Result (`spike/flow-rendering`): our own layout. The graph (`flowGraph.ts`) is built
   from the same reads a rename follows (`logicReads`), and the layout (`flowLayout.ts`) puts steps in the columns a run meets
   them (sources, checks, calculations by how deep they read, rules in one lane per decision, decisions) and keeps the logic's
   own order in each column, so a decision's rules read top to bottom in the order they are tried. dagre orders rows to cross
   fewer lines, which would hide that order, and React Flow (MIT, 87 KB gzipped, plus 17 KB for dagre; CodeMirror is 116 KB)
   makes every node a tab stop and moves selected nodes with the arrow keys, while Flow stores no positions. The spike's draft
   is six columns: 1344 px wide at full size (184 px steps) and 1004 px compact (144 px), 460 px tall. With a 15rem navigation
   rail the work area is about 1150 px at 1440, about 900 px at 1024 (rail collapsed) and about 650 px at 768. So the chart
   scrolls sideways inside its own region below full width, with its column headings drawn above the columns, and the test
   panel sits below the chart in Flow until the work area is wider than the chart plus the panel. The chart is one tab stop;
   arrow keys move between steps along columns and rows, Home and End go to the first and last (`flowNeighbor`). Tested in
   `flow-layout.test.tsx`. `feature/authoring-flow-tab` then added the tab: the chart draws at full size when its region is
   wide enough and compact otherwise (names cut short keep their full name as a tooltip and in the step's accessible name),
   it is a list of steps whose choice follows the arrow keys, the chosen step's lines are highlighted and its links are
   also written out in words, and its editor (`AuthoringStepEditor`, decisions included) opens below the chart. In Flow the
   test panel moves to the right once the workbench is wider than 92em, where the compact chart and the panel fit side by
   side; `capture-authoring.py` checks both placements and that the page never scrolls sideways.
   `feature/authoring-flow-adding` added **Add a step** under the chart: one list of every kind of step, then the same form
   the Workflow tab uses for that kind (the input picker `AddInput` in `AuthoringInputs.tsx`, `AddNamedStep` for settings,
   state, audits and calculations, `AddRule` with its starters, and `AddDecisionForm` with its limit), so a name, a starter
   or a reading is checked the same way wherever it is added. A rule goes to the decision chosen in the chart unless another
   is picked. Once the chart draws the new step, it is chosen and its editor opens.
   `feature/authoring-small-screens` moved **Add a step** below the chosen step, so the step's editor sits right under the
   chart at every width, and a step chosen with a tap or just added is scrolled into view (the arrow keys leave the page
   still, so the chart stays in sight). `capture-authoring.py` now also runs at 1024 and 768 CSS px (tablet landscape and
   portrait) and, at those and phone widths, uses a touch screen and fails when any control in the page's main area is under
   `--size-touch-target` (as wide too when it has no words) or when a tapped rule's editor is off screen. The outline's parts
   restate the touch-screen minimum, since their own height outranks the shared `(pointer: coarse)` rule.
   `design/flow-laptop-layout` (after Abhi used Flow on a laptop, 2026-12-21) is described under "Laptop layout".

## Shared components first

Flow is built from parts that already work in Workflow mode, so each Flow step is assembly, not new editing logic.

1. Extract the step editors (input, setting, check, calculation, rule; decision once v2 lands), the outline and the test panel
   from `AuthoringFlow.tsx` and its neighbours into shared components with their own tests.
2. Move Workflow mode onto them with no visible change, proven by the existing web tests and screenshots.
3. Only then build Flow, one step at a time: chart, select a node to open its editor, add from the chart, decisions as lanes.

## Branches

One branch per feature, each a pull request to `develop`. Lanes run side by side; a step waits for the step above it.

1. `chore/authoring-flow-design`: this plan and ADR-013.
2. Two lanes:
   - Page: `chore/authoring-step-editors` (extract shared step editors and outline), `chore/authoring-test-panel` (shared test
     panel, right of the work area on wide screens).
   - Offline: `feature/module-project-format` (project file `wsa-project.json` with adapter key and description version, reader
     and writer shared by download, import and the CLI, `module project validate`), `feature/offline-starter-kit-adapters`
     (generated adapter stubs). Every adapter starts at description version 1; `feature/adapter-asset-types` adds the check that
     fails CI when a descriptor's authoring surface changes without raising it.
3. Provider: `feature/adapter-asset-types` (descriptor declares asset types, readings per type and applicability; several resource
   kinds per adapter; the Gateway refuses an ambiguous description; ForeSite's well types become its declared classification and
   move to description version 2; the manifest is unchanged, because the asset type a role reads from is settled per asset at
   configure time through its binding's resource kind), then `chore/retire-adapter-read-table` (replace `AdapterReadRules.Find` and key comparisons), then
   `feature/authoring-guidance-from-adapter` (authoring guidance and live preview gating from the draft adapter's description), then
   `chore/gateway-adapter-connectors` (each adapter registers how it tests a connection, lists what it holds and suggests setting
   values, so the Gateway has no key branches for them; the Gateway's composition moves to `GatewayHost` so a host can add an
   adapter), then `feature/adapter-test-provider` (made-up adapter run end to end in CI), then
   `feature/adapter-read-failure-meanings` (each adapter declares which of its read failure codes mean "no value", "invalid value"
   or "not served", so preview, the compatibility check and runs leave an optional input out for any provider, not a fixed list
   of ForeSite and CygNet codes), then `feature/preview-snapshot-from-adapter` (the live preview's surveillance snapshot read
   through the draft adapter's description instead of ForeSite's route).
4. Workflow gaps: `feature/scenario-assertions`, `feature/rules-preview-unsaved`, `feature/rules-reference-graph`, alongside
   `feature/authoring-download-import` (own service and endpoint file). The reference graph (`rulesReferences.ts`) finds every
   place a definition reads a name. Settings, calculations, run state and rules are renamed in their card, and the rename reaches
   formulas, reasons, limits, audits, constraints, input history windows and the scenarios' values and checks. A typed name takes
   effect only once it is free and valid, so reads never point at a half-typed or taken name. Removing an input, setting,
   calculation or run state that something still reads is refused with a list of what reads it; otherwise the values the
   scenarios recorded for it go with it. Renaming a group setpoint follows into its invariants (done in `feature/rules-conditions`).
5. Rules v2: `feature/rules-decision-blocks` first (PR 924: decisions in the engine, contract, package, editor, scenarios, live
   preview, review and run details), then `feature/rules-conditions` (yes or no calculations rules read by name; formulas checked
   as typed with each setting's and input's kind; renaming a group setpoint follows into its invariants and the scenarios),
   `feature/rules-formula-checks` (a check is either inputs that equal a value or one yes or no formula over inputs, settings
   and previous state; renames follow into it; SDK 1.3 when used),
   `feature/rules-step-notes` (a note on why on every step and input, shown on its card and in the review; the review shows
   each decision's rules in their own table; packages leave notes out), `feature/rules-unit-warnings` (a formula that mixes
   units, or works out in another unit than its own, is warned about as typed and in the Editor tab; never refused).
6. Two lanes:
   - Page: `spike/flow-rendering`, `feature/authoring-flow-tab`, `feature/authoring-flow-adding`, `feature/authoring-small-screens`,
     `design/flow-laptop-layout`.
   - Offline: `chore/rules-runtime-in-sdk`, `feature/rules-to-dotnet-generator`, `feature/code-module-drafts`,
     `feature/rules-to-python-generator` (see Rules to code).
7. Which tab opens by default is decided after Flow has been used.

## Rules to code

An author can turn a rules draft into a .NET or Python module and keep building in code. The generated module must give the
same result as the rules engine, today and after every later change to either.

**Decision: one rules runtime, two ways in.** The run half of `RulesEngine` (settings and their limits, constraints, previous
state, audits, calculations, rules in order per decision, recommendation limits, deadband and increment, groups with invariants
and rollback, alarms, once-per, state written, and the module result) moves into the module SDK as
`WellSiteAutoPilot.ModuleSdk.Rules`. It takes each formula as a function of the run's named values instead of as text. The
engine binds each formula to the interpreter, so preview and the worker behave as today; generated code binds each formula to a
C# method written from it. Validation, the definition's JSON model, units and authoring checks stay in the Application.

- Why not write everything out as plain code: the run mechanics (groups, rollback, alarms, once-per, state) would then exist
  twice, and a fix to one would silently miss the other. With one runtime, parity rests only on the formulas, which a fixed
  translation from five kinds of expression node (value, name, unary, binary, call) covers and CI checks.
- Why not embed the definition and call the engine: the author would get JSON, not code, so nothing would be easier to change.
- What the author edits: each calculation, condition, check, rule test, recommended value, state written and invariant is a
  named method; the module's shape (settings, steps, rules and decisions) is one readable C# object. Replacing a method body, or
  the whole `ExecuteAsync`, is ordinary code.
- The SDK grows from contracts to contracts plus the rules runtime. Its version rises to 1.4.0; generated modules declare it, and
  older rules packages keep their own minimum. The runtime has no provider, transport or storage code.
- Python has no production runtime (the Python worker is a scaffold), so the Python generator writes the same shape against a
  Python port of the runtime shipped in the offline kit (`wsa_rules.py`, standard library only). It is held to the engine by
  the same fixtures.
- A rules draft generates code; code does not turn back into rules. Code is imported as a code module draft
  (`feature/code-module-drafts`).

Branches, in order:

1. `chore/rules-runtime-in-sdk`: move the run half into the SDK behind formula functions; the engine binds the interpreter. Every
   existing rules, preview and worker test passes unchanged.
   `chore/rules-module-host-in-sdk` follows it: the module's input reading and result building move into the SDK too, and a
   .NET module built for SDK 1.4.0 receives optional, enum and empty-history inputs as a rules module does.
2. `feature/rules-to-dotnet-generator`: write the C# module (project, manifest, entry point, formulas) from a definition and offer
   it as a second download format. CI builds the generated module for every sample draft and runs each of its
   scenarios through both the engine and the generated code, which must agree on every outcome, value, recommendation, alarm and
   state written (`RulesCodeParityChecks`).
3. `feature/code-module-drafts`: import a .NET or Python project as a new code module draft, private to the importer, built into
   a package the same way an uploaded module is.
4. `feature/rules-to-python-generator`: the Python port and generator, held to the same fixtures as the engine's output.

`chore/rules-runtime-in-sdk` moved the run into `WellSiteAutoPilot.ModuleSdk.Rules`: `RulesRuntime.Run` runs a `RulesProgram`
whose formulas are `RuleFormula` functions of `RuleValues`, and the functions formulas call (`RuleMath`), the reason template and
the result records moved with it. `RulesProgramBinder` binds a definition to the interpreter, parsing each formula when it is
worked out, so the engine fails at the same step as before. A check that reads a value the run lacks now names it from the
failure itself rather than from its position in the text. `RulesRuntimeChecks` runs a module written in code beside the
engine on the same logic and requires the same result.

`chore/rules-module-host-in-sdk` moved the rest of a rules module's run into the SDK, so a generated module needs nothing of the
Application: `RulesModuleHost` reads the run's inputs by name (an optional input with no value and a required history window with
no samples left out, an enum input as its text), reads the settings, runs the program and builds the module result. The app's
rules module calls it with the app's own input and settings checks; a generated module calls it with none, since the worker has
checked both. The worker and assignment used to treat only a rules module that way, so a module generated from rules would have
failed where its rules draft ran. A .NET code module whose manifest needs SDK 1.4.0 or later now receives its inputs as declared
too (`OptionalInputs.ReceivesDeclaredInputs`); a module built for an older SDK keeps the contract it was written against.
`RulesModuleHostChecks` holds the host to the app's rules module, and `RulesOptionalReadChecks` runs a code package beside the
rules package in the worker.

`feature/rules-to-dotnet-generator` writes the C# module. Download on the modules list now asks which project to save: a rules
project, which imports back as a draft, or a .NET project (`GET /guided-module-drafts/{id}/project?format=dotnet`). The .NET
project is a code project rather than the rules project with code beside it, because a project holds one definition: two that
could drift apart would leave the author unsure which one runs. A .NET download needs rules that pass the checks a submitted
draft passes (`RulesPackageBuilder.ExecutableManifestAsync`), since the code is written from the module that would be packed.
`RuleCSharp` writes each formula as one C# expression that reads the same values in the same order as `RuleEvaluator`, stops
and/or and `if` as early, divides with `RuleMath.Divide` and compares text ordinally. `RulesCSharpModule` writes the module from
the bound `RulesProgram` itself, record by record through each record's constructor, so a field added to the program later is
written without a change here and a type it does not know stops the writing instead of being dropped. The project compiles
against the SDK it carries in `code/sdk` and leaves it out of its output, because the worker runs every module with its own
copy. `RulesCodeParityChecks` writes, builds and loads the module for every sample and for two fixtures under
`tests/WellSiteAutoPilot.ModuleSdkTests/rules-to-code` (every kind of step and field; several decisions), requires the same
shape as the engine's, runs every scenario through both, and fails when the fixtures stop using some function, operator, kind
of literal or program field, so the language and the program cannot grow past what is checked.

`feature/rules-to-python-generator` writes the Python module, the third choice under Download
(`GET /guided-module-drafts/{id}/project?format=python`). Python has no production runtime, so the project carries the rules
runtime it runs on: `wsa_rules.py`, a port of `WellSiteAutoPilot.ModuleSdk.Rules` (the program, run and result records, the
runtime and the rules host) with the standard library only, kept once in the offline kit (`modules/authoring/python`) and
embedded in the app, which writes it into every Python project. Its numbers are `Num`, a decimal that works every operation
out the way .NET's decimal does: 28 decimals and a 96-bit coefficient at most, halves rounded to even, a quotient exact at its
natural scale or as long as it fits with its trailing zeros dropped, the scale .NET gives a zero product, and overflow failing
with the engine's code. A float would round 0.1 and a Python `Decimal` keeps scales .NET does not, so either would give an
author a result the app never would. The module is `logic_module.py` (its shape as one `SHAPE` value and `execute(context)`,
the entry point `logic_module:execute`) and `logic_formulas.py` (each formula as a function). `RulePython` writes each formula
as one Python expression with the same order of reading and early stops as `RuleEvaluator`, brackets every comparison operand
that is not arithmetic (Python chains comparisons) and every `not` operand, and writes text with escapes so the string Python
reads is the text. `RulesPythonModule` writes the shape through the same record walk as the C# writer (`RulesShapeWriter`, one
walker with a C# and a Python language), so a field added to the program reaches both. `RulesPythonParityChecks` writes the
project for every sample and both fixtures, runs it with Python 3.10 or later (it fails, never skips, without one), and
requires the engine's shape record by record, the SDK's record fields, defaults and constants in `wsa_rules.py`, the engine's
result or failure for every scenario, the SDK host's module result for every scenario and for contexts the host refuses, and
.NET's answer on 20,000 seeded arithmetic cases. The Python manifest is scalar and needs every declared input, like any
non-.NET runtime (`OptionalInputs`); the runtime itself handles optional, enum and empty-history inputs as the SDK host does.

`feature/offline-starter-kit-refresh` fits the offline kit (`modules/authoring`) to the round trip. Its guide starts from a
draft downloaded from the app (the three projects, the pinned adapter, import as a new private draft, Update from project) as
well as from the starters, and no longer reads as ForeSite-only. Both local runners take `--project <folder>` and run a
project as the author unzipped it under its own manifest's input policy: the .NET runner loads the project's last build with
its own copy of the SDK, as the worker does, and the Python runner imports the manifest's `module:function` from `code/`,
reading numbers as exact decimals for a module on `wsa_rules.py`. The Python runner's policy now gives the worker's codes in the
worker's order (history inputs accepted, a unit mismatch named apart from a quantity mismatch, a missing time refused).
`RulesCodeParityChecks` and `RulesPythonParityChecks` run each runner on every sample's written project and require the SDK
host's result. A runner is not a test against a well: that, and checking saved scenarios, stays in the app.

### Code module drafts

`feature/code-module-drafts` lets an author bring code written offline back into the app: importing a code project (a .NET
project, such as one downloaded from rules, or a Python one) makes a new code module draft, private to the importer like any
draft, which can be downloaded again, submitted, reviewed and approved. A draft holds rules or code, never both.

- **What a code draft holds:** the project's manifest, which must already be executable, and the text files under `code/`
  (UTF-8, at most 200 files and 1 MiB). The module SDK a downloaded .NET project carries in `code/sdk` is not kept, because the
  app always builds and runs against its own copy; a download puts the app's copy back. Any other binary file is refused.
- **Changing it:** a code draft is changed offline and brought back with **Update from project** on the draft's page, which
  saves the project as the draft's next revision once it builds. It must be the same module and version in the same runtime,
  and the draft must not be in review (withdraw it first); after a reviewer asks for changes, the same revision cannot be
  submitted again, only an updated one. A withdrawn revision can be submitted again as it is: the app saves it unchanged as
  the next revision, because a revision is submitted once. Importing the project instead makes a separate new draft. The
  rules editors, scenario checks, preview, live test and the .NET download do not apply to it and refuse it by name; the
  draft's page shows the source read only. Testing stays in the app for rules; code cannot run before it is reviewed, so a
  code draft is submitted with no scenario results. A new version is made offline too, because the version is written in the
  code.
- **Decision: the app builds the package from the source, with the C# compiler and never with MSBuild.** The package a
  reviewer approves is built by the app from the very files the reviewer reads, and it carries them: a .NET package holds the
  module's assembly and its source under `payload/source/`, and a Python package is its source. A package the author built and
  attached would leave the reviewer unable to tell whether it matches the source. MSBuild runs whatever targets and tasks a
  project names, so building the way `dotnet build` does would run the author's code on the server before anyone reviewed it.
  The C# compiler (Roslyn 5.0.0, the compiler of the .NET 10 SDK) reads C# and writes an assembly; the app loads no analyzer,
  source generator or package from the project. It compiles every `.cs` file beside and below the project's one `.csproj`
  (outside `bin` and `obj`) against the .NET runtime's own assemblies and the module SDK, which is all the worker gives a
  module, deterministically, so a revision always builds the same bytes. The project file is read for the settings that
  change what the compiler makes (target framework, which must be the SDK's; nullable; implicit usings; warnings as errors;
  assembly name; root namespace; language version) and refused, naming the element, when it holds anything else: package or
  project references, a reference other than the SDK, targets, imports, tasks or unsafe code. Then a project never builds one
  way offline and another in the app. A module that needs more is packed offline with the SDK and uploaded under Logic modules,
  as before.
- **When it builds:** on import, so a project that does not compile is refused on arrival with the compiler's first errors by
  file and line, and on submit, which builds the revision being submitted. One build runs at a time and each stops after 30
  seconds. Python has nothing to compile: the import checks that the entry point's module file is there.
- The compiler lives in its own project, `WellSiteAutoPilot.ModuleBuild`, behind `IModuleCodeCompiler`, so neither the
  Application nor the worker carries it. It is a library inside the server: it compiles against reference assemblies shipped
  as a package (`Basic.Reference.Assemblies.Net100`), so the server needs no .NET SDK, MSBuild, .NET Framework or Windows
  component, and builds the same on Linux and Windows. It adds about 16 MB to the server's files. Python is not compiled.
- **On screen:** the module list names a code draft's runtime beside its provider and downloads it straight away, since it has
  one project to give back; the draft's page shows its facts, its source files, Download, Update from project, Submit and
  Withdraw; a reviewer reads the same source files from the submitted package.

CI builds the .NET project downloaded from every sample draft through the app's builder, runs the package in the worker's
package host beside the rules package, and requires the same result; refuses each kind of project file the builder does not
support; imports, downloads and submits code projects in both runtimes; and updates a code draft from its project through each
refusal (in review, another user, an old revision, a rules project, another module, a rules draft, a build error) before it
succeeds, then withdraws and resubmits it (`CodeDraftChecks`). The live HTTP check (`verify_grant_administration.py`) runs
the same journey against the server and a real database: import, submit, review with the source, request changes, update,
resubmit, withdraw and resubmit unchanged, with the access and content-type refusals on each route.

## Keeping the lanes apart

| File or area | Owner | Others |
| --- | --- | --- |
| `GuidedModuleDraftService`, `GuidedModuleDraftRepository` | Page and rules branches | Download/import uses its own transfer service |
| `Program.cs` | Any branch | One registration line per branch |
| `localization.ts` | Any branch | New keys only; no renames in feature branches |
| `AuthoringFlow.tsx` | Step editor extraction, then Flow | Workflow-gap branches wait for the extraction |
| Rules model (`Logic/Rules`) and generated contract files | Rules v2 branches | Others regenerate, never hand-edit |
| `AdapterDescriptor`, `AdapterReadRules` | Provider branches | Others read through the descriptor |
| `modules/authoring` | Offline branches | Page branches do not touch it |

## Repo standards every branch follows

Each branch is checked against the repository's own rules before its pull request leaves draft, and the pull request says how.
Nothing here is new; it names the rules this work must not drift from.

- **UI conventions** ([ui-conventions.md](ui-conventions.md)): shared components only (`ActionButton`, `FormFields`, `Section`,
  `Notice`, `HelpText`, `PanelHeader`, `ConfirmPanel`); the three tabs stay `SectionTabs`, with manual activation and Left, Right,
  Home and End; no page-specific tab or button CSS; tokens and `rem` from `tokens.css`; breakpoints and container widths in `em`;
  every word through `t()`; one scroll region; selection marked with `aria-pressed`, `aria-current` or `data-selected` so it
  survives forced colours, and any mark drawn only with colour on the Flow chart gets its own `forced-colors` rule.
- **Definition of done for a screen** ([control-ui-audit.md](control-ui-audit.md) section 5): specified first, shared parts only,
  every class has a rule, works at every size and by keyboard, the whole page rendered before and after with screenshots in the
  pull request, and a structural test. The Flow tab and the moved test panel are new screens and answer every point.
- **Tab navigation contract** ([tab-navigation-design-system-phase1.md](tab-navigation-design-system-phase1.md)): adding Flow
  extends the existing `SectionTabs` set and stored mode; it adds no second tab component.
- **Provider-neutral authoring** ([provider-neutral-authoring-alignment.md](provider-neutral-authoring-alignment.md)) and the
  quality gates there: no provider name, field or well-only identifier in a reusable module, and another provider must satisfy
  the same steps through its own adapter without changes to the page.
- **Engineering conventions** ([engineering-conventions.md](../engineering-conventions.md)) and `CONTRIBUTING.md`: remove code once
  its replacement is complete, with no parallel legacy path or speculative feature flag; extract components only where the change
  needs them; generated clients and contract files are regenerated, never hand-edited; provider code stays behind integration
  contracts; draft pull requests to `develop`, merged only on the owner's word with every check green.
- **Guards** in `src/web/tests` (consistency, CSS coverage, tokens, help text, field rows) run on every branch; a new rule
  introduced by this work arrives with its own guard and a negative test.

## CI guards added along the way

- Download then import of every sample draft yields an equal definition, downloads again to the same bytes, and leaves the
  original untouched (`ModuleProjectTransferChecks`).
- Every route is reviewed for its permission, including routes kept in endpoint files beside `Program.cs`: such a file must be
  one extension on the v1 group registered once in `Program.cs` (`tools/ci/check_api_authorization.py`).
- The web's name finder reads the same names, at the same places and in the same namespace (a value or run state), as the
  server's expression parser and reason templates on shared cases (`tests/fixtures/rules-expression-names.json`, checked by
  `RulesExpressionNameFixtureChecks` and `rules-references.test.tsx`), so a rename never misses a read or rewrites text that
  is not one.
- Generated .NET and Python code gives the same result as the rules engine on shared fixtures.
- The C# rules model, the schema, the language catalogue and the web model stay in step (extends today's checks to v2).
- The test adapter runs authoring, preview, package build, download and worker execution with no product code naming it.
- The catalog refuses an adapter whose discovery handler and description disagree, or that marks a setting as having
  suggestions without a way to give them; an adapter a host registers is tested, listed and offered values through the
  Gateway's own routes and gets no commands (`HostedAdapterChecks`). The Gateway route checks read `GatewayHost.cs` and fail
  when they find no routes, so moving the routes can never make them pass without checking anything.
- New test projects are listed in `WellSiteAutoPilot.slnx` and run by their own step in `.github/workflows/ci.yml`.
- A made-up adapter goes the whole way in CI. The Shadow end-to-end job runs the Gateway as
  `tests/WellSiteAutoPilot.TestAdapterGateway`: the shipped composition plus a test bench of compressors and a tank, with its own
  key, setting, asset types, a classification (how a compressor is driven) with a reading for one class only, a family of
  readings named by tag, and a history read. `AssetApiTests --test-adapter-e2e` connects to it (an unreachable bench says so),
  imports from it, writes a module pinned to it, previews with typed and live values, checks that a gas compressor cannot read a
  motor temperature and a tank serves none of the readings, reads history, downloads the project and imports it again, then
  reviews, approves, configures and runs it in Shadow mode. Nothing in that check names a shipped adapter, so code that still
  assumes ForeSite, CygNet or the simulator fails there.
- Read rules derived from every shipped adapter description cover ForeSite, CygNet and the simulator, give one rule per asset
  type, drop an adapter key claimed twice, and fail closed when the Gateway cannot be read (`AdapterReadRuleSetChecks`).
- Every shipped adapter's operations response names asset types, and no read names a class its adapter does not declare
  (`tools/ci/verify_grant_administration.py`); the inputs editor offers a made-up adapter's own classes and patterns
  (`inputs-reading-help.test.tsx`, `adapter-guidance.test.tsx`).

## Out of scope

- Testing offline against a real asset. Testing stays in the app.
- A freeform canvas or a stored graph.
- Python production hosting of modules.
