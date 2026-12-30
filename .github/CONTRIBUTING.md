# Contributing

## Branch model

- `main` is stable and releasable.
- `develop` is the integration branch.
- Work is performed on `feature/*`, `fix/*`, or `chore/*` branches and merged through pull requests.
- Feature pull requests normally target `develop`.
- Release pull requests target `main`.

## Engineering rules

The architecture and code rules are in `docs/engineering-conventions.md` ("Project boundaries" and the sections
before it). This file covers how changes reach `develop` and what CI checks on the way.

## Pull request expectations

Each PR should include:
- a concise description of the change;
- tests appropriate to the change;
- architecture impact when a boundary or contract changes;
- migration notes when persistence changes;
- installer/deployment notes when runtime topology changes.

## Conventions review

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

## CI branches and pull requests

- Open a draft PR targeting `develop` when a feature branch is ready for CI. Draft PRs receive the full validation suite after each push, including PostgreSQL, JetStream, gateway, API/client, and installer checks.
- The CI workflow validates `main` and `develop` on push for post-merge confidence. Feature, fix, chore, and validation branches do not separately run the duplicate push suite; the PR event is the single source of pre-merge verification.
- Keep a PR draft while implementing; mark ready and merge only after its current head commit passes all required jobs and the feature's relevant regression tests.
- The workflow's per-PR concurrency cancels outdated runs when additional commits arrive, while preserving the latest verification.

## CI enforcement: guard definite violations, review semantic duplication

The lightweight **Engineering conventions** CI job runs for every pull request and for
pushes to `develop`/`main`. It has no third-party dependencies and:

- Checks production `.csproj` dependency boundaries using XML parsing (the layer rules in
  `docs/engineering-conventions.md`, "Project boundaries"). Missing and out-of-repository
  project references also fail.
- Rejects direct changes to generated TypeScript API clients in PR diffs. The generator
  must remain the source of truth; `src/web/src/api/generated/README.md` is exempt.
- Checks web app file and folder names against "File names (web app)" in
  `docs/engineering-conventions.md` (`tools/ci/check_file_names.py`, tested in
  `tests/ci/test_check_file_names.py`), and rejects tracked paths anywhere that differ only
  by letter case.
- Executes self-tests for the guard, including negative regression cases.

**Not blocking:** duplicate-line percentages, speculative generic abstractions,
or broad pattern matching over source files. These create false positives and cannot
distinguish an intentionally explicit authorization method from drift. Code reviewers
must use `.github/PULL_REQUEST_TEMPLATE.md` to check reuse of repository queries,
validation, saved-view storage, and message lifecycle helpers.

Continue using the existing blocking TypeScript strict checks, ESLint, frontend tests,
warnings-as-errors .NET build, PostgreSQL/JetStream tests, and installer validation.
Only turn on blocking `dotnet format` or `npm run format:check` after existing
formatting drift has been baselined in a separate, focused change. Add positive and
negative tests for every new convention rule; exceptions must be narrowly documented.

## Tooling rollout

1. Establish common whitespace/style conventions and document the expectations.
2. Identify the actual frontend workspace and add tool configurations alongside its package manifest and lockfile.
3. Baseline existing formatting and lint findings; then turn on CI verification in a focused follow-up change.
4. Tighten analyzer severity gradually; avoid introducing widespread unrelated code churn into feature PRs.

## Manual workflow: native Windows browser diagnostics

What the diagnostic proves is in `docs/testing/windows-browser-diagnostic.md`. This is how it runs on GitHub.

- `.github/workflows/windows-browser-diagnostics.yml` runs the fixture
  (`tools/ci/windows-browser/Invoke-WindowsFixture.ps1`) on a disposable GitHub-hosted Windows 2025
  runner, using the runner's PostgreSQL 17 installation.
- Run **Native Windows browser diagnostics** from Actions once GitHub has registered the workflow on the
  default branch. Alternatively, add the `run-windows-browser-diagnostics` label to a same-repository PR to
  request a run before default-branch registration; remove and re-add the label to request another run
  after changes. Pushes do not rerun it, regular CI does not execute the native fixture, and fork PRs
  cannot opt in.
- Diagnostic logging is allowed only in the `CI` hosting environment with native Negotiate
  authentication.
- After every run the workflow publishes the sanitized outcome as annotations and a job summary
  (`Write-DiagnosticSummary.ps1`), so the failing stage is readable from the run page or the check-runs
  API without downloading the artifact. Only the three named JSON reports are uploaded, for seven days.
