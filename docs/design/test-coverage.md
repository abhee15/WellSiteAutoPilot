# Frontend test coverage

`npm run test:coverage` (in `src/web`) runs the interaction suite with V8 coverage and fails when it drops below the
thresholds in `vitest.config.ts`. CI runs it in place of the plain interaction run and prints the numbers in the run
summary.

| Measure | Floor |
|---|---|
| Lines | 83% |
| Statements | 79% |
| Functions | 78% |
| Branches | 69% |

These count the interaction suite only. The node tests in `tests/*.test.mjs` cover more (model and helper files such as
`assetInventory.ts` and `rulesModel.ts`), so the real figure is higher.

Rules: raise a floor when coverage goes up; never lower one to land a change. Generated API code is excluded.

Weakest files still worth a test: `grantAdministration.ts`, `schedulerReadAuthority.ts`, `roleCatalog.ts`,
`rulesEditorSymbols.ts`, `AuthoringRunState.tsx`, `OperationsViewControls.tsx`, `ConfiguredLogicSchedulePanel.tsx`.

Live ForeSite and CygNet runs are not possible in the cloud workspace; the offline adapter tests and the provider
simulator job in CI stand in for them.
