# ADR-017: Every run names the assets it ran for, and pages show and group runs by them

## Status

Proposed 2026-12-31. The owner asked for a careful review of how runs carry their asset, an audit of every place with the same
kind of gap, and a presentation that stays readable once each asset has its own rows.

## Context

A configured logic whose module takes one asset per role runs once per asset. `ConfiguredExecutionSnapshot.Create` builds one
command per bound asset (and, for a View-bound role, per current View member). Each run reads only its own asset's inputs,
writes only its own asset's recommendations and control intents, and loads only its own asset's previous state. A module with
several roles (a composition) runs once over all of its roles' assets.

The server already keeps the exact assets of every run: `operations.execution_asset_scopes` is written from the immutable request
snapshot when the run is staged, and authorization, asset-filtered run lists, the asset page's run history, previous state, the
overlap guard and scheduled-occurrence checks all read it. What is lost is the run's own record and its API shape:

- `ExecutionService.CreateConfiguredRequest` leaves `ExecutionRecord.AssetId` empty for every configured run. The column was
  meant to hold the one asset of a per-asset run: the unique index on `(ConfigurationRevisionId, ScheduledForUtc, AssetId)` says
  so in its comment, and with the column empty that index enforces nothing for configured runs (dedup rests only on the
  advisory lock and the in-transaction check).
- `ExecutionResponse` exposes only that column, never the run's scope.
- The web therefore falls back to the configuration revision's current bindings (`describeRunContext`), so a run "covers" every
  asset of its configuration.

### Where that shows (audit of develop on 2026-12-31)

| Place | What goes wrong | Severity |
| --- | --- | --- |
| Runs page rows and folding | Each run is labelled with all of the configuration's assets and folded by the first of them, so two or more assets' runs become one row ("RPOC-00009, RPOC-00007 · Show 1 earlier run"). | High |
| Runs page asset and connection filters, search, saved views | Filtering by one asset also shows every other asset's runs of the same configuration. | High |
| Overview, assets running logic | A run of one asset sets the run status of every asset of its configuration, so one failure flags healthy wells. | High |
| Overview, failed runs | Failures fold by logic alone and are grouped under the first asset's connection, so ten failing wells read as one line. | High |
| Overview, latest runs | Each run names all of the configuration's assets. | Medium |
| Run detail | "Assets" lists the configuration's current assets, not the run's. For a View-bound revision those can also differ from the run's frozen snapshot. | Medium |
| Logic grid and Schedules, last run | One status per configuration: the newest run of whichever asset ran last, hiding the others. | Medium |
| Configuration activity history | Rows show only the time, so ten runs of one tick cannot be told apart. | Medium |
| Scheduled-occurrence unique index | Not enforced for configured runs (see above). | Medium |
| Run request audit events | No asset, so an asset's activity misses its run requests. | Low |
| Design docs | `connections-workflow-design.md` still says per-well fan-out from a View is not implemented. | Low |

Checked and correct, no change: run authorization (`ScopedAccessQueries.Executions`), asset-filtered run lists and history,
the asset page's latest run per logic, previous state (per revision and asset, from the scope), the overlap guard,
recommendations and control intents (each carries its asset from the module output and is checked against the run's scope),
and the Recommendations page grouping.

### How others present one job run per target

- Orchestrators make each target its own run with its own status and name: GitHub Actions turns every matrix combination into
  its own job; Airflow's mapped tasks are separate task instances and can be named after their input (`map_index_template`)
  instead of an index.
- Monitoring and advisory tools group per-target results under the rule that produced them: a Datadog multi-alert monitor
  shows a status for each of its groups, and Azure Advisor lists each recommendation with its number of impacted resources,
  then the resources themselves.
- Table design systems keep hierarchy shallow. Cloudscape: use expandable rows for real parent and child records, grouped rows
  for records that only share a trait, and a details page rather than deep nesting; filtering keeps a matching child's parent
  for context and hides non-matching siblings; sorting applies within each level. Nielsen Norman Group: accordion rows clutter
  when left open, and a side panel keeps the list visible for detail. Accessible disclosure rows (Adrian Roselli) are
  user-toggled buttons with `aria-expanded`; nothing in that guidance has rows open or close on their own.

## Decision

### Identity (server and contract)

- A run made for one asset records that asset in `ExecutionRecord.AssetId`, as a V1 run already does. A composition run keeps it
  empty. `AssetExternalId` and `Quantity` stay V1-only, since a configured run reads several inputs.
- `ExecutionResponse` gains `assetIds`: the run's own assets from its immutable scope, in a stable order. `assetId` is the run's
  single asset whenever the scope holds exactly one, so runs made before this change read correctly without any data rewrite.
- The scheduled-occurrence unique index now protects per-asset runs, as it was meant to.
- A run request's audit event records the asset of a single-asset run.
- Nothing provider-specific is involved: the asset is the platform's asset id, whatever adapter its inputs come from.

### One rule on the web

- A run's assets are `run.assetIds` and nothing else. `describeRunContext` no longer reads configuration bindings for assets;
  every page that labels, filters, folds, groups or counts runs uses the run's own assets through it.

### Presentation: connection, then logic, then asset

The connection stays the group heading (a trait the rows share). Inside it, rows follow the real parent and child relationship,
kept to two levels:

- **One asset:** a logic on one asset is one row, as today.
- **Several assets:** a logic on several assets is a parent row with the logic name, the number of wells, the newest request time
  and a summary of each well's latest run ("2 failed · 1 awaiting decision · 7 completed"). Under it, one row per asset shows that
  asset's latest run and outcome. The parent starts open when any well needs a person, and closed otherwise. That first state is
  kept: a refresh never opens or closes a row under the person's eyes (only its summary changes), and their own choice wins.
- **Earlier runs** of an asset under a logic row open that asset and logic's run history (the existing history view)
  instead of a third level. A logic on one asset keeps expanding its earlier runs in place, which stays within two levels.
- **Composition runs** are one row naming the run's own assets.
- Sorting is per level (worst first, then name); a filter or search keeps a matching asset's parent and hides other wells; the
  page count still counts runs.

Other places follow the same rule: Overview counts and folds failures per asset and logic under each asset's own connection;
the Logic grid and Schedules show the latest run of each asset ("Completed" or "2 of 10 failed"); configuration history names the
asset on every row; the run detail lists the run's own assets.

## Consequences

- Each asset's outcome is visible and actionable on its own, and the page stays short because wells sit under their logic.
- Tests hold the rule: per-asset commands record their asset and composition runs do not; the response's `assetIds` equals the
  stored scope; a second scheduled run of the same asset and occurrence is refused by the database; the Runs grouping makes one
  row per asset with two assets and a parent for a multi-asset logic; Overview and filters count per asset; a consistency test
  stops run helpers from reading configuration bindings for a run's assets again.

## Delivery

1. Identity: server, contract, web helpers and every page above, Runs keeping its current single-level rows but one per asset.
2. Presentation: the parent rows on Runs and the per-asset roll-ups in the Logic grid and Schedules.
3. Separately: with run details open on a wide screen, "Awaiting decision" shows twice (two outcome labels are visible at
   once); a small layout fix of its own.
