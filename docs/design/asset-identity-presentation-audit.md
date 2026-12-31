# Asset identity presentation audit

The operator-facing identifier is the **Asset name** and, when authorized and known, the **owning Connection name**: `RPOC_00002 (ForeSite Production)`. The immutable Asset ID remains the identifier in persisted bindings, commands, links, scope checks, provenance and audit records. Do not derive identity by searching for a same-named well.

A run's detail, decision panes, editors and technical details show that full identity (`assetIdentityLabel`). Lists, tables and summaries (the Logic grid, Schedules, a configuration's Overview, Targets and Inputs) state each fact once and put the Connection beside a name only to resolve ambiguity (the shared table rules in `overview-redesign-plan.md`): `assetShortLabel` for one asset and `executionAssetLabel` for a run's assets, given the Connection the view already names, such as a group heading. Under a heading for the asset's own Connection, a namesake in another Connection needs nothing added and a namesake in the same Connection adds the short ID; an asset of another Connection than the heading's names its own. Search and filters still match the Connection name.

## Reviewed UI surfaces

| Surface | Decision | Implementation or follow-up |
|---|---|---|
| Logic / Your logic grid | Show the active revision's target assets, never a union of historical revisions. Fall back to the latest saved revision only when there is no active revision. Show up to two names (the Connection only to tell same-named assets apart) and an accurate remainder count. | `configurationTargetAssetIds`, `configuredTargetLabel` |
| Logic / selected revision overview | Name the targets as a list does, using the selected configuration's saved bindings, and name the module's inputs (never the adapter keys behind them). | `ConfiguredLogicRevisionOverview`, `revisionInputNames` |
| Logic / revision targets and inputs | **Targets** lists each asset by name (its role only when the module declares several). **Inputs** lists each input the module declares once, by the name the module gives it (alias, else quantity), with what it reads (source or history window, quantity behind an alias, filter, unit, optional), the targets it is not read on if any, and its provider only when inputs come from more than one. The saved pairs of input and asset are derived from each asset's own connection, so they are not repeated per asset. Requirement IDs, roles, provider IDs, provider asset IDs and the full asset identity stay in Technical details as distinct technical concepts. | `ConfiguredRevisionDetails`, `describeRevisionBindings` |
| Logic / revision editor | Use name and owner in choices, overrides and data binding headings, while the select `value` remains the unchanged Asset ID. | `ConfiguredLogicSetupPanel` |
| Logic / Schedules | Only the live revision's bound assets are relevant to a schedule, named as a table names them. | `scheduleOverview`, `SchedulesOverview` |
| Recommendations (review/execute) | The asset can be outside the initial snapshot. Use authorized asset resolution to show name and owner when available. The original ID stays in the detail tooltip. | `RecommendationsPage` |
| Overview / Latest runs and Runs / Operations | A configured execution can intentionally have no single Asset ID. Use its saved revision context; do not invent one. | Blank configured-run labels are addressed. The run's saved revision targets resolve by name and owning Connection, including out-of-snapshot authorized lookups, through one shared helper. |
| Assets inventory, tree, and views | Already use names for primary navigation, with Connection owners where a hierarchy needs disambiguation. | No replacement of navigation IDs |
| Access grants / scoped administration | Use authenticated grant-directory names where provided; keep exact IDs in grants for security decisions. The grant directory does not currently return owner Connection identity. | The protected grant directory adds optional Connection identity, displays owner-qualified names across selection and confirmations, and retains exact grant IDs and security checks |
| Execution technical details and audit events | Exact IDs and source identities are necessary for traceability. | Authorized names and Connection context complement selected audit Asset IDs while keeping exact recorded IDs and raw evidence visible |

## Safety and scale

- The workspace snapshot is capped at 100 assets. Missing from it **does not** mean an asset is absent, and must not cause the UI to show an incorrect name.
- Resolve extra labels using the existing asset-scoped `GET /api/v1/assets/{id}` and `GET /api/v1/assets/owners` APIs only with `assets.read`; permission revocation and live asset/connection changes invalidate the resolved display data.
- A missing, denied or failed lookup keeps the shortened ID, not a fabricated name. IDs remain in the API payload and links.
- Bound lookups to the first two displayed targets per configuration, with extra selected-revision targets capped and a total lookup bound of 100 IDs. Limit concurrent reads to four. This avoids fetching all 1,000+ wells solely to display a summary.
- If large installations show appreciable latency under this bounded fallback, add a dedicated **batched, asset-scoped identity endpoint** with a bounded request size and a SQL authorization predicate before result projection. Do not load the entire asset directory or issue an unbounded request fan-out.
- If two assets share name and owner in the currently known authorized set, append a short ID discriminator to avoid ambiguity.

## Action placement

`ConfiguredLogicWorkspace` had two separate rendering paths for actions: the loaded header used an icon-only Close while its error/empty path rendered a labeled Close button at the bottom, and Refresh sat separately in `setup-actions`. A single header action group now owns the icon-only Refresh and Close controls across the normal and failure states, using design tokens for spacing. Error handling itself is unchanged.

## Checks

- Pure labeling tests: live/draft/history revision selection, duplicates across and within Connections, unknown identity fallback, and a revision's targets and inputs (`revision-bindings.test.mjs`).
- Guards: `consistency.test.mjs` pins the files that use the full identity, so a new list or summary uses `assetShortLabel`, and allows a binding's internal IDs only as code in technical detail.
- Interaction tests: authorized out-of-snapshot name resolution, no directory calls without `assets.read`, configuration editor labels, and header alignment in load failure.
- Manual browser review in an environment with imported wells remains important.
