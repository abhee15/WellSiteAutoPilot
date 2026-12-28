# Test plan

Status: Done = scripted and passing, Manual = observed by hand only, Todo = not run.

| ID | Area | Case | Script | Status (2026-12-17) |
|----|------|------|--------|---------------------|
| T00 | Pages | Every nav page loads, no horizontal scroll, no client errors | 00-look | Done |
| T01 | Connections | Create both Kerberos connections | 01-connections | Done |
| T02 | Connections | Test connection returns Healthy for both | 02-test-connections | Done |
| T03 | Import | Discover 1404 wells; import 2 wells from each connection | 03-import-wells | Done (result check weak; verify on Assets page) |
| T04 | Views | A view per connection plus a one-well view; persist after reload | 04-views, 04b-view-one-well | Done |
| T05 | Views | Connection picker allows one connection per view | manual | Observed |
| T06 | Inventory | Search, connection, root, inactive filters; saved filter persists | 05-filters | Done |
| T07 | Authoring | Module with input and rule; Tests panel; kept scenarios | 06-author, 07-tests-panel, 07b-scenarios | Done |
| T08 | Authoring | Duplicate module name warning; duplicate rule name blocked; empty When blocks save; new version has no self name clash | 19-author-depth, 20-new-version | Done |
| T09 | Authoring | Unsaved-changes guard on navigation | ctx.go (all steps) | Done (Revert to saved, Back after Stay: Todo) |
| T10 | Review | Submit, withdraw, approve, return with reason, author sees reason | 08, 09, 11, 19b, 19c, 19d | Done |
| T11 | Authoring | Rules model generated from the contract | | Todo |
| T12 | Runs | Assign one module to views on two connections; validate, activate in shadow | 12-assign, 13-validate-activate, 14-activate | Done |
| T13 | Runs | Shadow run on each connection; run details name logic, assets, inputs | 15-run-shadow | Done |
| T14 | Overview/Runs | Overview counts; Runs grouped by connection; connection, asset, configuration filters | 16-runs-overview, 17-runs-page, 18-runs-filters | Done |
| T15 | Safety | No write path reachable; recommendations stay unapproved | | Manual (no writes sent, Recommendations empty) |
| T16 | Server | Server log free of exceptions | | Todo (service logs are not written to a file in dev) |
| T17 | DB tests | Persistence, security, recommendation, mode-safety, asset fan-out and configured-logic suites on a scratch database | dotnet run per tests project | Done (ExecutionPersistenceTests fails only when run after the others on the same database; passes on its own database) |
| T18 | Offline packaging | Python and .NET offline hosts; CLI validate, pack, deterministic pack, verify, preflight negatives, corrupt archive | 30-offline-packaging.ps1 | Done (18 checks) |
| T19 | Package upload | Upload stores Unverified; same bytes idempotent; changed bytes for same version rejected; garbage rejected | 31-package-upload | Done (the expected 409 and 400 console errors fail the no-errors check) |
| T20 | Package approval | Approve with reason; package publishes | 32-package-approve | Done |
| T21 | Package run | Manifest and compiled identity mismatch fails the run | 33-assign-package, 34-package-run | Done (failure is the expected result) |
| T22 | Package run | Correctly built package approved, assigned, run to completion | 35-offline-module-e2e | Done |
| T23 | Complex logic | Settings, calculation, state, alarm, three ordered rules authored and saved | 40-complex-logic-author | Done |
| T24 | Complex logic | First matching rule decides; state carried; three kept scenarios | 41-complex-scenarios | Done |
| T25 | Complex logic | Review page lists every section; approve; assign; live shadow run shows result, state update and alarm intent not sent | 42-complex-approve-run | Done |
| T26 | Recommendation | Setpoint rule with command; scenario shows the suggested change and limit check | 50-recommend-author | Done |
| T27 | Recommendation | Approve module, assign in Recommendation mode, validate, activate; no manual run is offered | 51-recommend-run | Done |
| T28 | Recommendation | Non-shadow overlap on the same asset is warned at assign time and blocked at activation | 52-recommend-overlap | Done |
| T29 | Recommendation | Scheduled recommendation run creates a pending recommendation for each well | 53-recommend-scheduled, 54-recommendations-page, 55-recommendation-review | Done (decision form opened and cancelled, nothing approved) |
| T30 | Autonomous | Autonomous gated: deployment off, kill switch, overlap warning | manual | Observed (Autonomous never activated) |
| T31 | Pages | Every nav page renders without error text | 56-admin-pages | Done |
| T32 | Authoring | Optional inputs, other input sources, Revert to saved, Back after Stay, Python-authored rules model | | Todo |
| C01 | CygNet | Connection form fields, domain suggestions, validation, 5-digit limit, bad SITE.SERVICE | cygnet/c01-connection-form | Done (2 findings: gaps 59, 60) |
| C02 | CygNet | Discover and import facilities on 27212, 9077, 9033 | cygnet/c02-discover-import | Done (import-result check is text based; gap 58) |
| C03 | CygNet | Views over CygNet facilities | cygnet/c03-views | Done |
| C04 | CygNet | Assign a CygNet module to a view; Autonomous shown as unavailable | cygnet/c04-assign | Done |
| C05 | CygNet | Validate, activate and Shadow run on 27212 (3 wells) and 9077 (2 wells) | cygnet/c05-activate-shadow | Done |
| C06 | CygNet | Activate in Recommendation mode (no write path; gap 56) | cygnet/c06-recommendation-mode | Done (scheduled run not done) |
| C07 | CygNet | Read, calculate and starter kits through the API (live preview, scenarios) | cygnet/api-checks.md | Done |
