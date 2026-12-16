# Text reduction plan

Goal: cut explanatory text on pages as far as the operator can still act safely. Less to read, faster to scan.

## Principles

Drawn from common UX-writing guidance (be concise, avoid long blocks, reveal detail only when needed) and from how this repo already works.

1. **The heading and the control say it.** No sentence that restates a title, a button or an empty state ("Create an asset using an approved type…" under "Create asset").
2. **Counts only when they add information.** "Showing N of N" appears when a filter is active or the list hit its load limit, never when everything is shown.
3. **Empty and "select one" states are one short line** ("Select an asset.").
4. **One place per fact.** If a mode, status or value is already shown, a paragraph repeating it goes.
5. **Safety and permission facts stay**, shortened to one sentence (for example, that execution is a separate step, or that a grant check is skipped).
6. **Rare guidance moves behind a disclosure or a tooltip**, not into the page body.
7. **Mark requirement on the field**, not in prose (asterisk and "Optional", see ui-conventions).

## Guard

`tests/text-budget.test.mjs` is a ratchet on interface strings of 18 or more words. It only ever goes down: when you shorten strings, lower `BUDGET` to the new count.

## Done in the first pass

- Create asset: removed the intro line, the validation footnote and the duplicate top Cancel.
- Scheduler: removed the intro; the Gateway note is three short sentences.
- Schedules overview: removed the intro line.
- Filter count lines (runs, recommendations, assets, configurations, modules, catalog) show only when filtered or at the load limit.
- Empty states: "Select an asset." and "Select a capability."
- Approval note shortened.

## Next passes, by remaining long strings

Authoring flow and logic setup were shortened in pass 2. Remaining: connections (7), adapter reference (6), module upload, source changes and module approval (5 each), control, logic detail, shadow, asset types, control actions, inventory (4 each). Each pass: list the strings, decide cut, shorten or disclose, update tests, lower the budget.
