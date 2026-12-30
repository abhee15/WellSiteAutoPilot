# Rules contract

The server's rules model is the single source of truth for what a rules module
may contain. Two files in this folder are generated from it and checked in
(a third, the module project schema, is described under "Module projects"):

- `rules-definition.v1.schema.json`: a JSON Schema (2020-12) for a rules
  definition, exported from the C# records in
  `src/server/WellSiteAutoPilot.Application/Logic/Rules/` with every limit the
  engine enforces (lengths, counts, name and code patterns, allowed kinds).
- `rules-language.v1.json`: the expression language catalog: functions with
  their argument counts and signatures, operators, keywords, reserved outcome
  codes, kinds, patterns and limits, and a history input's window bounds and
  units (`historyWindow`).

The web editor does not hand-type any of this. `npm run generate-rules-contract`
in `src/web` turns both files into `src/web/src/views/rulesContract.generated.ts`,
which `rulesModel.ts` and the authoring views import.

## Several decisions

A definition may list `decisions` (1 to 8), and then every rule names its
`decision`. This is an addition to the same schema file, since every definition
without decisions keeps its meaning. Such a module is packaged under the
`wsa.declarative.rules.v2` entry point (module SDK 1.3), may be up to 64 KiB
(`x-maximumDecisionsBytes`) instead of 32 KiB, and allows 32 rules per decision.
Each setpoint, state key and alarm belongs to one decision. A run reports each
decision's outcome under `decisions`, and its own outcome is
`DECISIONS_EVALUATED` unless an audit stopped it.

## Yes or no calculations

A calculation may set `"kind": "bool"`: its expression must be true or false,
it has no unit, and rules, checks, run state and reasons read it by name like
any other value. `kind` is left out for a number. A definition with a yes or no
calculation needs module SDK 1.3 whichever entry point it uses; the worker
refuses a package that declares an older SDK. Runs list them under `conditions`
and scenarios check them under `expectedConditions`.

## Checks written as formulas

An audit either lists `elements` that must all equal `expected`, or sets
`check`: one formula that must be true, such as
`Fill >= 0 and Fill <= MaxFill` or `not hasValue(Torque) or Torque < 90`. A
formula check has no `elements`, `expected` or `mode`. Checks run before the
calculations, so a formula reads inputs, settings and `previous(...)` state but
no calculation. An optional input it reads without `hasValue`, and that has no
value in the run, fails the check with `AUDIT_ELEMENT_MISSING`. Its reason may
use `{Audit}`, `{Check}` and the required inputs and settings. A definition with
a formula check needs module SDK 1.3.

## Remembered values in reasons

A reason writes a value with `{Name}`: an input, a setting or a calculation,
and in an audit's reason the names listed for it. It writes the value a state
item had after the last completed run with `{previous(Name)}`, as
`previous(Name)` reads it in a formula; `previous` is written in any case, and
nothing else may stand inside the brackets. This works in a rule's reason, an
invariant's reason and an audit's reason. A state item written as `{Name}` is
refused with a hint to write `{previous(Name)}`, and a name that is no state
item is refused (`RULES_REASON_UNKNOWN_NAME`). A run with no previous value
for the item fails with `RULES_STATE_NO_PREVIOUS` when the reason is written,
so a rule that names one tests `hasPrevious(Name)` in its condition. A
definition whose reasons write a remembered value needs module SDK 1.5.

## How deep formulas nest

`maximumExpressionDepth` (32) counts how deep brackets and function calls
nest: `round(max(min(a, b), c), 1)` is three deep. Operators and their
precedence add no depth, so a sum or a comparison is as deep as the brackets
and calls inside it. Length (512 characters) and size (128 values, operators
and calls) are limited separately.

## Notes on steps

A parameter, audit, calculation, rule, state item or decision may have a
`note`: a sentence or two, at most 280 characters, on why it is there. Notes
for inputs go in `inputNotes`, keyed by the input's name, because inputs are
declared in the manifest. The engine never reads a note; validation refuses a
blank or too long note (`RULES_NOTE_INVALID`) and a note for a name that is not
an input (`RULES_NOTE_INPUT_UNKNOWN`). Packages are built without notes, so a
note never raises the module's SDK.

## Units

Units are labels: an input's canonical unit, a parameter's, a number
calculation's, a recommendation's or a group member's. A run never converts
them, so a formula that adds numbers in different units is not refused. The
editor and the Editor tab's problems warn instead: `RULES_UNIT_MISMATCH` where
`+`, `-`, a comparison, `if`'s two values or `min`, `max`, `avg` and `clamp`
meet two units, and `RULES_UNIT_DECLARED` where a calculation or suggested value
works out in another unit than its own. `*` and `/` can change the unit, so
their result is not tracked. `tests/fixtures/rules-unit-warnings.json` holds the
cases the web check and the server both run.

## History windows in minutes or hours

A history input reduces a window of one reading to a number. The window is
either fixed, `windowMinutes` in the manifest (the editor takes it in minutes
or hours and saves minutes), or chosen by a number setting named in
`windowMinutesFrom`. Such a setting's unit is the one unit a run converts:
`min` or `h`, from `historyWindow.settingUnits` in `rules-language.v1.json`. A
window setting with no unit is in minutes, as every window setting was before
hours were allowed. Its minimum, maximum and default must each give a whole
number of minutes from 5 minutes to 168 hours (`RULES_WINDOW_SETTING_RANGE`),
and any other unit is refused (`RULES_WINDOW_SETTING_UNIT`).

The package's manifest states the window in full for each such input:
`windowSettingUnit` is the setting's unit and `windowMinutes` its default in
minutes. A run reads the asset's own value for the setting, else the assigned
one, in that unit, and uses `windowMinutes` when neither is set, so it needs
nothing from the rules definition. An authored manifest may leave both out;
if it states them, they must be what the setting gives
(`RULES_WINDOW_SETTING_MISMATCH`). A code module, which has no rules
definition, states them in its own manifest.

## Regenerate after a rules model change

From the repository root:

```sh
dotnet run --project tools/WellSiteAutoPilot.Cli -- rules contract write
cd src/web && npm run generate-rules-contract
```

Commit the changed files with the C# change.

## What the tests check

- The execution contract V2 tests fail with "Rules contract file ... is out of
  date" when the checked-in files differ from what the C# model produces.
- `tests/rules-contract.test.mjs` fails when the generated TypeScript differs
  from these files.
- `rulesModel.ts` declares `RulesModelMirrorsServer`. When the editor's types
  and the generated server types stop having the same fields, the TypeScript
  build fails with "Type 'false' does not satisfy the constraint 'true'" at
  that declaration.
- `tests/fixtures/rules-definition-complete.json` uses every property in the
  schema. The C# tests validate it and check it round-trips unchanged; the web
  test parses and saves it and expects the same definition back. A field one
  side drops or renames fails on that side. A new schema property fails the C#
  test until the fixture uses it.

## Module projects

`module-project.v1.schema.json` (`$id` `urn:wellsiteautopilot:module-project:v1`)
describes `wsa-project.json`, the file that makes a folder a module project. It
is written beside the same limits the reader enforces
(`src/server/WellSiteAutoPilot.Application/Logic/Projects/ModuleProjectFormat.cs`)
and regenerated by the same `rules contract write` command. A project folder holds:

| File | Holds |
| --- | --- |
| `wsa-project.json` | The format version, the adapter the module was written against (key, description version, name, external sources), `Rules` or `Code`, and inputs read from an external source. |
| `module.manifest.json` | The module's manifest, the same one a draft and a package use. Its `requiredAdapterKey` must be the project's adapter. |
| `module.rules.json` | A rules project's definition (this folder's definition schema). Optional while the module is being built. |
| `scenarios.json` | A rules project's test cases. Optional; needs rules. |
| `code/**` | A code project's source. |
| `adapter.json` | The generated adapter stub: the adapter, its asset types and what can be read from each. Optional; see [../adapters](../adapters/README.md). |

Anything else, such as a README, is not read; the reader lists it back so a
misnamed file is noticed. Check a project offline with:

```sh
dotnet run --project tools/WellSiteAutoPilot.Cli -- module project validate <project-folder>
```

The CLI uses the reader the app imports with. When the project has its adapter
stub, the CLI also checks every input against what the adapter can read from any
of its asset types, with the rule the app's live test uses, and names each input it cannot serve with the same
reason code (`GUIDED_LIVE_QUANTITY_UNREGISTERED` and the like). Inputs read from
one of the adapter's external sources are skipped, as in the app. An import never
reads the stub; it checks against the adapter installed there, so a project
downloaded by an older version of the app still imports.

An import also needs the project's
adapter installed at the same or a newer description version
(`AdapterDescriptor.DescriptionVersion`); otherwise it is refused with
`MODULE_PROJECT_ADAPTER_NOT_INSTALLED` or `MODULE_PROJECT_ADAPTER_NEWER`. A newer
project format is refused with `MODULE_PROJECT_FORMAT_UNSUPPORTED`.

### Download and import

A draft that is not yet approved downloads from the modules list (`GET
/api/v1/guided-module-drafts/{id}/project`) as one `.zip`: `wsa-project.json`,
the adapter stub for the draft's pinned adapter, the manifest, the rules and the
scenarios. Only the draft's author can download it, and the same draft always
downloads to the same bytes.

With `?format=dotnet` the draft downloads instead as a .NET code project written
from its rules (`<module>-<version>-dotnet.zip`): `wsa-project.json`, the adapter
stub, the manifest naming the written module as its entry point, and under
`code/` the C# project, `LogicModule.cs` (the module's shape), `Formulas.cs`
(every formula as a method), a README, and the module SDK it compiles against
in `code/sdk`. It gives the same result as the rules on every input; automated tests
build it for every sample and runs each scenario through both. Rules that do not yet pass
the checks of a submitted draft are refused with the failing check (a draft with
no rules with `GUIDED_RULES_MISSING`), and any other format with
`MODULE_PROJECT_FORMAT_UNKNOWN`. Build it with `dotnet publish code/<project>.csproj
-c Release -o payload` and pack the payload with `module pack`, or import it back
as a code draft (below). A code draft downloads as the code project it holds,
whatever the format asked for.

**Import project** on the same list (`POST /api/v1/guided-module-drafts/import`,
the `.zip` sent as `application/octet-stream`) always makes a new draft owned by
whoever imports it; no existing draft is changed. The archive may hold the project
inside one folder, as most tools zip a folder, and macOS resource forks are
skipped. The import is saved through the same checks as a draft saved in the app,
so a project the app accepts imports and downloads again unchanged. Inputs the
installed adapter cannot read do not stop an import: they come back with the new
draft, with the live test's reason, as do files nothing reads. A code project (a
.NET or Python one) becomes a code draft: the app builds it from its source on
import and again on submit, and refuses a project that does not compile with
`MODULE_CODE_BUILD_FAILED` (the compiler's first errors by file and line) and a
project file the app does not build with `MODULE_CODE_PROJECT_UNSUPPORTED`. A code
draft is changed by sending the changed project to `PUT
/api/v1/guided-module-drafts/{id}/project?expectedRevision=`, which saves it as the
next revision; it must be the same module, version, runtime and provider, and the draft must
not be in review. A rules project sent there is refused with
`MODULE_PROJECT_NOT_CODE`. A code draft is submitted with `POST
/api/v1/guided-module-drafts/{id}/code-submit`. A file that is not a readable zip,
or holds no `wsa-project.json`, with `MODULE_PROJECT_INVALID`; an archive over
16 MiB with `MODULE_PROJECT_TOO_LARGE`.

## Building on this

A breaking change to the definition gets a new `v2` file and `$id`; the `v1`
files stay until nothing reads them. The same holds for the project format:
a new `projectFormat` number and schema file, with the reader still taking
every older format it can.
