# Overview v2: evaluation

Status: proposal, not built. Companion to `overview-redesign-plan.md`, which covers steps 1 to 3 already shipped.
Mockups: the design canvas "Group by connection: Overview, Runs, Recommendations" (boards beginning "Overview v2").

## What we looked at

The Overview was rendered against a realistic estate: `OVERVIEW_ESTATE_PREVIEW=1 node tools/design-preview/mock-server.mjs`
(about 2,000 assets over three connections, ten wells with logic, seven approved modules, fifty proposals on one well,
twenty-six failures on one well). It reproduces what field testing showed.

## Findings

Presentation:

1. One well produces 50 proposals and 26 failures, and the page shows them as several near-identical rows.
2. Decisions and failed runs share one panel, separated only by a small caption. They are different jobs (approve or reject,
   against diagnose).
3. The connection is repeated on each row, and the three lower panels stack in one column until the container is 90 em wide,
   so rows on a 1,440 to 1,600 px screen stretch far apart.
4. On wide screens the right column left a gap under "Assets running logic".
5. "Recent runs 50" is the list cap, not a measure.
6. Approved modules appear nowhere on the Overview.

Data loading (`workspaceSnapshot.ts`, `recommendationInbox.ts`):

| Data | How it loads | Consequence |
| --- | --- | --- |
| Runs | `executions?limit=50`, one page | "Failed in 24 hours" counts failures among the latest 50 runs only |
| Recommendations | `recommendations?limit=50` | "Awaiting your decision 50" is the cap; the true count may be higher |
| Assets | `assets?limit=100`, owners give the total | Names and connections of assets outside the first 100 need a lookup |
| Connections | `connections`, polled and live through SignalR | Accurate |
| Modules | already in the app snapshot (`modules`) | Approved count is free |

The server has no count or summary endpoint. Honest KPI numbers for decisions and failures need one. Until then they must read
"50+" (the existing `cappedCount` helper) instead of presenting a cap as a total.

## Research

- Operational dashboards support time-sensitive action, so exception-based design ranks critical items first
  ([NN/g](https://www.nngroup.com/articles/dashboards-preattentive/),
  [Fuselab](https://fuselabcreative.com/get-inspired/network-operations-dashboard/)).
- Few: one screen, at a glance, with context for every number, and no more than about seven visual elements
  ([Why most dashboards fail](https://blogs.ischool.berkeley.edu/i247s13/files/2013/02/WhyMostDashboardsFail.pdf),
  [Esri summary](https://extranet.who.int/map/help/en/dashboards/11.1/reference/author-effective-dashboards.htm)).
- Four to six KPIs at the top, with progressive disclosure underneath
  ([BI text](https://ljkelly3141.github.io/bi-book/15.4-dashboard-design-principles.html),
  [Smashing](https://smashingmagazine.com/2025/09/ux-strategies-real-time-dashboards/)).
- Cards: one metric or a group of closely related ones, one border treatment, an optional top accent to give a row of cards
  hierarchy, and a link to the detail
  ([PatternFly dashboard](https://patternfly.org/patterns/dashboard/design-guidelines),
  [PatternFly cards](https://v4-archive.patternfly.org/v3/pattern-library/cards/base-card)).
- Colour sparingly and never red against green alone (Few, via the Esri guide above).
- Earlier research for this project: ISA-101 high-performance HMI (calm by default, colour means state) and ISA-18.2 and
  EEMUA 191 (alarms that need action, grouped, with a count).

## Options scored

Scale 1 (poor) to 5 (good).

| Criterion | Today | A: two panels by connection | B: tabs | C: connection cards |
| --- | --- | --- | --- | --- |
| Finds what needs me in five seconds | 2 | 5 | 3 | 3 |
| Each panel does one job | 1 | 5 | 3 | 1 |
| Stays short with many connections | 1 | 4 | 4 | 2 |
| Failure cannot hide behind a tab | 5 | 5 | 2 | 4 |
| Reuses on Runs and Recommendations | 1 | 5 | 2 | 3 |
| Build effort (5 is least) | 5 | 3 | 4 | 2 |
| Total | 15 | 27 | 18 | 15 |

## Recommendation

Option A, in three stages so each can merge alone:

1. Layout and structure, no server work: KPI tone rule and new tiles (Approved modules, Failed runs with an honest cap),
   decisions and failures as separate panels, a two-by-two grid, two columns from 60 em. Shared panel header.
2. Group by connection and fold repeats: a shared `GroupedList` (group header, row) used first on Overview. Group headers
   resolve the connection for every shown asset, not only the first 100.
3. Honest totals: a small server summary (pending decisions, failures in 24 hours, each by connection and asset), then
   "50+" labels become exact numbers and the Runs and Recommendations pages adopt `GroupedList`.

## Value

- Time to find what needs a person drops from reading a list to reading a tile and one row.
- Trust: no number on the first screen is a hidden cap.
- Consistency: one panel, group and row pattern shared by Overview, Runs and Recommendations.
- Cost: stage 1 and 2 are front-end only; stage 3 needs one server endpoint and a regenerated client.

## Decisions needed

1. Option A?
2. Approved modules means enabled, configurable modules (what Logic setup lists)?
3. Should stage 3 (server summary) be scheduled now, or after stages 1 and 2 are seen on real data?
