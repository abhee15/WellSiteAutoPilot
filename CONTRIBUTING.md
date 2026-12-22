# Contributing

## Branch model

- `main` is stable and releasable.
- `develop` is the integration branch.
- Work is performed on `feature/*`, `fix/*`, or `chore/*` branches and merged through pull requests.
- Feature pull requests normally target `develop`.
- Release pull requests target `main`.

## Engineering rules

- Do not bypass backend authorization with UI-only checks.
- Do not allow Logic Modules to call CygNet, WAMI, PostgreSQL, or NATS directly.
- Do not allow Logic Workers to execute physical control commands directly.
- Do not hand-edit generated TypeScript API clients or transport DTOs.
- Do not run production EF migrations automatically during normal application startup.
- Do not commit credentials, certificates, customer data, or production endpoints.
- Keep provider-specific code behind integration contracts.
- Preserve correlation IDs across APIs, messaging, workers, and integrations.

## Pull request expectations

Each PR should include:
- a concise description of the change;
- tests appropriate to the change;
- architecture impact when a boundary or contract changes;
- migration notes when persistence changes;
- installer/deployment notes when runtime topology changes.

## Engineering conventions review

The PR template includes an explicit check for reuse of existing query, validation,
transport and UI components. Keep scoped and unrestricted APIs distinct; factor
identical mechanics privately only when their behavior is truly the same. Add parity
tests whenever a filter, ordering rule, scope check, or paging behavior changes.
The CI conventions guard enforces stable project boundaries and generated-client
protection; it cannot judge whether domain algorithms should be shared.

## CI guardrails

Require the single `CI passed` check in branch protection: it fails unless every other CI
job succeeded, and the conventions guard fails if a new job is not added to its `needs`.

- **Every project is built.** Every `.csproj` must be in `WellSiteAutoPilot.slnx` or
  `dev/WellSiteAutoPilot.Dev.slnx`, live-only validations included, so they cannot rot.
- **Every test is run.** A test project under `tests/` needs a step in `ci.yml` that runs it
  (`dotnet run --project tests/<name>`), or an entry in `tools/ci/test-inventory.json` that
  says why it can only run against live providers. A path filter or a path-filtered side
  workflow that names the project does not count.
  Frontend test files must match a runner glob, and Python test folders must be discovered
  by a workflow. `tools/ci/check_test_inventory.py` enforces all of this.
- **Every .NET run is measured.** Each .NET job starts a `dotnet-coverage` session; every
  `dotnet run` in `ci.yml` goes through `dotnet-coverage connect --nologo wsa-ci`.
- **Coverage only goes up.** The `Coverage ratchet` job merges the .NET reports from every
  job and fails if the line rate falls below `tools/ci/coverage-policy/baseline.json` by more
  than its tolerance; when coverage rises, its notice gives the new value to raise `lineRate`
  to. The frontend floor is `coverage.thresholds` in `src/web/vitest.config.ts`, enforced by
  `npm run test:coverage`. Lowering either floor, or widening the tolerance, requires changing
  `reason` in the baseline in the same PR.
  Every product assembly under `src/` must be loaded by some CI test; one that isn't is
  invisible to the line rate, so it fails the job unless `unmeasured` lists it with a reason.
- **Warnings are errors.** .NET builds treat warnings as errors, ESLint runs with
  `--max-warnings 0`, and `ruff check` (configured in `ruff.toml`) lints product and CI Python.
