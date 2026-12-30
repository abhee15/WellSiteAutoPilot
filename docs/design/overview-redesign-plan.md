# Overview redesign: clearer numbers and where logic runs

Status: **Plan; step 1 follows as its own change.** Date: 2026-12-14. Target: `develop`.

Mockups (with the options we compared): the "Group by connection" design canvas, boards "Overview recommended" and "Row anatomy". Runs and Recommendations follow after Overview, one page at a time.

## Problem

- The page shows four small counts (assets, logic, recent runs, services) that do not say how much of the estate runs logic. With about 2000 imported assets and 10 wells with active logic, the operator cannot see those 10 from Overview.
- There is no connections count or connection health on Overview, although connections are checked on a schedule.
- Latest runs lists individual runs. One configuration on a 60 second schedule fills the list with identical rows, and the asset name carries the connection in brackets.
- Overview does not refresh when connections or configured logic change.

## Research that shaped this (summary)

- High-performance HMI guidance (ISA-101): neutral screens, colour only for abnormal states, hierarchical screens, actionable information not raw data.
- Alarm management (ISA-18.2, EEMUA 191): long unprioritised lists get ignored; keep few priorities and fold duplicates.
- Dashboards: overview first, then filter, then detail on demand.
- Tables: limit grouping depth, keep actions visible on the row, keep the parent row for context, behave the same on every page.

## Layout (top to bottom)

Today the KPI row sits above Needs attention (a deliberate earlier choice in `overview.css`). Step 1 keeps that order; whether attention should move to the top is an open question for review of step 1.

1. **Needs attention.** Flat, prioritised list. Each line says what, which module and well, and the action. Grouped by connection only when more than one connection has items.
2. **KPI row, grouped by meaning:** Connections, Assets, Assets running logic, Runs (24 h), Services. Connections and Services are separate: connections are data sources, Services is platform health.
3. **Assets running logic.** A short list of wells with active logic: well, module and mode, status chip. "See all" opens the full list.
4. **Latest runs.** One row per configuration (module, mode, well or "N wells", last run, result). Individual runs stay one click away on Runs.

Colour is used for status only. Row rules (each fact once, the connection beside a name only to resolve ambiguity, module version and revision in the detail) are the shared table rules for all pages.

## Definitions

- **Connections:** count of connections the user can read; detail is how many have a failed last check, with "checked N min ago" from the oldest check time. The monitor checks every 5 minutes by default (minimum 60 seconds); the tile must not claim to be instant.
- **Assets:** total from the owners' own counts (the workspace list is capped).
- **Assets running logic:** distinct assets bound to **active** configurations, any mode (Shadow, Recommendation, Autonomous), with the mode shown per asset. Drafts, validated-only and superseded revisions are not counted.
- **Services:** unhealthy platform services; "All healthy" when none, the count otherwise. Unchanged permission rule.

## Live updates

Overview refreshes on the existing change areas: Connections (new), Executions, Configured logic (new), plus the current Assets, Recommendations and Control. When live updates are down the existing polling fallback applies.

## Steps

| Step | Scope | Needs server |
| --- | --- | --- |
| 1 | KPI row (Connections, Assets, Assets running logic from active configurations bound directly to assets, Runs, Services), Latest runs per configuration, clearer attention lines, new change-area subscriptions | No |
| 2 | Assets running logic panel with status chips; honest label while wells bound through saved views cannot be counted in the UI | No |
| 3 | Revised: no server work. Wells bound through a saved view are already expanded into the active revision's bindings, so the count and list include them. "Show all" expands the full list in place (first five, then up to 50). A "Logic: active" filter on the Assets page is deferred: that page filters a capped client list and has no way to carry a filter from a link. | No |

## Decisions

- Active configurations only, any mode, with the mode split visible.
- "Show all N" expands the list in place on Overview, which can show run status; the Assets page filter is deferred.
- Connections and Services stay separate tiles.

## Verification

Unit tests for the counts and the per-configuration grouping; interaction tests for refresh on each change area; the real-browser accessibility gate at standard and large screens; check the light, night and sun themes; token and contrast guards stay green.

## Out of scope

Runs and Recommendations (next, one page at a time), a live connection status beyond the monitor, a "Logic: active" filter on the Assets page (needs a server-side asset set and filter links).
