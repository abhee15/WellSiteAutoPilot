# Rules contract

The server's rules model is the single source of truth for what a rules module
may contain. Two files in this folder are generated from it and checked in:

- `rules-definition.v1.schema.json`: a JSON Schema (2020-12) for a rules
  definition, exported from the C# records in
  `src/server/WellSiteAutoPilot.Application/Logic/Rules/` with every limit the
  engine enforces (lengths, counts, name and code patterns, allowed kinds).
- `rules-language.v1.json`: the expression language catalog: functions with
  their argument counts and signatures, operators, keywords, reserved outcome
  codes, kinds, patterns and limits.

The web editor does not hand-type any of this. `npm run generate-rules-contract`
in `src/web` turns both files into `src/web/src/views/rulesContract.generated.ts`,
which `rulesModel.ts` and the authoring views import.

## Regenerate after a rules model change

From the repository root:

```sh
dotnet run --project tools/WellSiteAutoPilot.Cli -- rules contract write
cd src/web && npm run generate-rules-contract
```

Commit the changed files with the C# change.

## What CI checks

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

## Building on this

A module project format can reference the definition schema by its `$id`,
`urn:wellsiteautopilot:rules-definition:v1`, for its rules file instead of
copying it. Offline validation commands belong beside `rules contract` in the
CLI. A breaking change to the definition gets a new `v2` file and `$id`; the
`v1` files stay until nothing reads them.
