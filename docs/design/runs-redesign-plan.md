# Runs page redesign plan

Status: proposal for review. Follows the Overview v2 work (`overview-v2-evaluation.md`), which introduced grouping by connection and folding of repeated work.

## What the page does today

`OperationsPage` lists the newest 50 runs from the workspace snapshot in one flat table: Status, Asset (with the connection in parentheses), Logic module, Mode, Requested, Outcome. Filters and saved views sit above it; selecting a row opens the run inspector beside the list.

Checked against the estate mock (2088 assets, 3 connections, one asset failing every minute):

1. **Repeats drown everything.** 50 rows are the same asset and logic, each "Failed / Awaiting decision". Nothing else the estate did is visible.
2. **The connection is noise in every row.** "(ForeSite - USDCFSEAPPTS004)" repeats on each row, and the asset name is the longest text in the table.
3. **Two columns say the same thing.** Status "Failed" and Outcome "Awaiting decision" describe one run; the person has to read both to know what to do.
4. **No total.** "50 shown" and "Showing 50 of 50 recent runs" read as complete, but the list is capped at 50.
5. **Mode and Requested take width but rarely change the decision.** Mode is the same on almost every row; the exact timestamp is long.

## Proposal

One page at a time, same principles as Overview: simple, clean, clear; design tokens only; no new colours.

1. **Group by connection** with the shared group header (connection name and a count), so the connection leaves the asset text. Rows no longer show "asset (connection)".
2. **Fold repeats** to one row per asset and logic: latest status, "N runs, latest 3:47 PM", with the row opening the newest run. An expand control lists every run in the fold, so no run is hidden.
3. **One outcome column.** Status and Outcome merge: a failed run awaiting a decision reads "Failed · awaiting decision" with both icons, so colour is never the only signal.
4. **Shorter time.** Relative time ("2 minutes ago") with the exact timestamp in the tooltip and in the inspector; Requested column stays hidden on narrow widths as today.
5. **Honest totals.** "50+ recent runs" when the loaded list is full (`atLeast`), exact once the server summary exists.
6. **Default scope.** Keep the current filters and saved views. Add a "Problems first" ordering inside each group: failed, in doubt, awaiting decision, then the rest.
7. **Small screens.** Group header plus two-line rows, as the compact layout does today.

## Shared pieces

- `GroupedList` (group header, rows) extracted from the Overview `AttentionGroup`, then used by Overview, Runs and later Recommendations.
- `groupByConnection` and `groupFailures` generalised into a `foldRuns` helper that Overview also calls.

## Stages

1. Extract `GroupedList` and the fold helper; Overview adopts them (no visible change).
2. Runs page: grouping, folding, single outcome column, relative time, totals.
3. Server summary endpoint (counts by connection and status) so totals and group counts are exact; Overview and Runs adopt it.
4. Recommendations page, same pattern.

## Questions for review

- Should folded rows expand in place, or open a list in the inspector?
- Keep Mode as a column, or move it into the logic cell's second line?
- Group order: connections with problems first, or alphabetical?
