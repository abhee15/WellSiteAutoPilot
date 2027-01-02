# Design preview

Renders the built frontend against representative mock API data and captures one
screenshot per section, so a design change can be reviewed visually before and after.
Local aid only; it is not part of the automated tests and never talks to a real server or database.

The web app imports the generated API client (`src/web/src/api/generated/v1`, not committed), so generate it first.
`npm run generate-api` reads `artifacts/openapi/v1/server.json`, which building the server produces.

```bash
cd src/web
npm run generate-api
npx vite build --outDir /tmp/wsa-preview --emptyOutDir
node ../../tools/design-preview/mock-server.mjs /tmp/wsa-preview 5199 &
python3 ../../tools/design-preview/capture.py /tmp/wsa-after http://127.0.0.1:5199
```

`capture.py` needs Python Playwright and a Chromium (set `CHROMIUM_PATH` if it is not at
`/opt/pw-browsers/chromium`). Edit the mock data in `mock-server.mjs` when a view needs more
states (empty, failed, long lists). Compare against the prototype under `acl/src` described in
`docs/development/design-tokens.md`.

## A realistic estate

`OVERVIEW_ESTATE_PREVIEW=1` swaps in about 2,000 assets across three connections, ten wells with active logic in four
configurations, seven approved modules, fifty proposals on one well and twenty-six failures on one well. Use it when judging
the Overview or any list, because short mock lists hide the repetition real data shows.

## Live updates

By default the mock has no `/hubs/changes`, so the page shows the polling fallback ("Checking every 10 s").
Start it with `MOCK_HUB=1` to serve a minimal long-polling SignalR hub; `POST /__mock/change?area=assets`
then pushes a change signal and the page shows "Live updates on". Real WebSocket and Windows Negotiate
behaviour are not simulated.

## Module authoring

The mock serves one authoring draft, started from the shipped `unico-target-fillage` sample and read from the server
source, with the ForeSite provider and an empty adapter operation catalogue. Open it at `#authoring/draft:00000000-0000-4000-8000-000000001200`
as a user with `logic.authoring.manage` (the `Admin` persona below). A third draft, `#authoring/draft:00000000-0000-4000-8000-000000001202`, is an approved copy of the sample with a long
name, opened by address only: the header's read-only state. `capture-authoring.py` screenshots the drafts list and
the Workflow tab's inputs and rules and the Editor tab at 1920, 1440, 900 and 420 px, before and after, in the Tab visual
review workflow. It fails when the head revision loses the outline, scrolls sideways, draws the module header past its edge or out of line, or puts the test panel anywhere but
to the right of the work area (sticky) on a workbench wider than 64em and below it otherwise.

## Matching the Server's API

The mock answers as the real Server would, or every screenshot and review judges an error state instead of the page.
When the checkout has the Server's API document (`artifacts/openapi/v1/server.json`, written by building the Server),
the mock checks each answer against it (`mock-contract.mjs`): every property the Server sends is there (only those it
leaves out when empty may be missing), nothing is invented or left over from an old contract, types and enum values
match, and the endpoint exists. It also notes each endpoint a page asked for that it answered only with its catch-all
empty list. `GET /__mock/contract` lists both.

`src/web/tests/preview-mock-contract.test.mjs` asks for every route the mock holds in each preview mode, and
`audit-contract.py`, run after the page reviews, fails on anything the pages themselves asked for. When a Server
contract changes, correct the mock data here in the same change.

## Roles

The mock can act as any built-in role. Set a `persona` cookie (`Admin`, `Engineer`, `Operator`, or `None` for a user with
no access); the permissions come straight from the server's `RolePermissionMap.cs`, and the mock answers 403 where the real
server would. `role-audit.py` drives the app as each role, page by page and tab by tab, and prints what each one is offered:

```bash
python3 ../../tools/design-preview/role-audit.py http://127.0.0.1:5199 /tmp/role-audit Operator Engineer Admin
```

The automated checks live in `src/web/tests/interaction/role-matrix.test.tsx` (every role against every section and the
main controls) and `src/web/tests/permission-catalog.test.mjs` (every permission the web app checks exists on the server).

## Cascade audit (priority conflicts)

jsdom ignores CSS, so unit tests cannot see a rule that loses to another at equal specificity. This audit runs in a real browser.
From `src/web`: `npx vite build -c ../../tools/design-preview/cascade/vite.unminified.mjs --outDir /tmp/wsa-cascade`,
then `node ../../tools/design-preview/cascade/split.mjs "$PWD/src/" /tmp/wsa-cascade/assets/index-*.css /tmp/segments.json`,
start the mock server, and `python3 ../../tools/design-preview/cascade/cascade-audit.py /tmp/segments.json`.
It reinstalls each source file as its own stylesheet in bundle order, walks every page, tab and the Filters panel at 1440 and 420 px,
and lists each element/property where two files tie on specificity and differ in value. Fix by raising the intended rule's specificity (e.g. `.a.b`), not by reordering imports.

## Shared native forms

The existing visual-review workflow builds `tests/visual/shared-forms.html` using the isolated
`shared-forms.vite.mjs` config, then runs `capture-shared-forms.py`. The fixture build has no API proxy
and does not enter the production bundle. The script serves it locally, checks computed typography
against the actual tokens, contrast, native control/choice sizes, focus and overflow at four widths,
and captures fields and notices. Optional local before/after mock URLs also exercise the recommendation
decision and execution flows without sending commands. The JSON audits and screenshots are uploaded
in the visual-review artifact.

From `src/web` (Python Playwright and Chromium required):

```bash
npx vite build --config ../../tools/design-preview/shared-forms.vite.mjs --outDir /tmp/wsa-form-fixture --emptyOutDir
python ../../tools/design-preview/capture-shared-forms.py /tmp/wsa-form-fixture /tmp/wsa-form-evidence
```

Set `CHROMIUM_PATH` only when using an existing local browser instead of Playwright's installed Chromium.

## Recommendations workspace

`capture-recommendations.py OUTPUT BEFORE_URL AFTER_URL` reviews local mock previews at
1440/900/420/320px plus a short desktop viewport. It captures pending, expired, approved,
read-only, unconfirmed-command and settings tasks, measures scroll ownership and overflow,
and checks detail/return focus, metadata disclosure and browser Back. It sends no commands;
the shared-form audit separately covers delayed decisions, retained input and execution refusals.
The visual-review workflow runs both and uploads their screenshots and JSON audits.

`capture-typography.py OUTPUT BEFORE_URL AFTER_URL` reviews all eight primary pages and
clear/unavailable/restricted Overview states at four widths. It compares computed section,
metric, compact-filter and supporting-text roles with tokens, checks loaded font faces,
responsive Overview grouping and horizontal overflow, and publishes screenshots with JSON evidence.

`capture-command-scroll.py OUTPUT BEFORE_URL AFTER_URL` checks a 30-command queue and expanded
resolution/release forms at seven viewport/text-scale combinations. It uses wheel, keyboard End
and Tab, intersects target bounds with every clipping ancestor and verifies the final controls are
reachable. Hidden panels cannot be a programmatic-scroll workaround. The workflow captures
before/after screenshots and geometry; the audit never submits a command or changes the kill switch.

`audit-spacing.py OUTPUT BEFORE_URL AFTER_URL` walks every page at desktop and phone width and fails when anything
under a panel heading is indented differently from the heading, a panel heading sits a different distance from its
card edge than the others, or a page leaves a different gap below its tab bar or title. It also lists, for review,
any form that stacks two short fields in a card wide enough to hold both.

`audit-links.py OUTPUT BEFORE_URL AFTER_URL` checks shared record/destination links in six populated
scenes at four widths, including selected Run/Logic/Asset details and Schedules. It compares computed
appearance, cue, contrast, fine/coarse targets, keyboard focus and long-label overflow, writes JSON
in the existing visual-review artifact and submits no actions.

`audit-loading.py OUTPUT BEFORE_URL AFTER_URL` withholds local mock GET responses in Connections,
Access and Status, checks the loading-region center/announcement/navigation scope and then releases
populated, empty or failed results at four widths (72 cases). It also verifies retained Status rows
during a held background refresh. It writes JSON in visual-review artifacts and submits no actions.

`audit-scroll.py OUTPUT BEFORE_URL AFTER_URL` loads every page at five desktop sizes with classic scrollbars on (as on Windows), loaded and with the first list item open, and fails when one scroller sits inside another or the window itself scrolls.

`audit-frames.py OUTPUT BEFORE_URL AFTER_URL` loads every page at three widths, loaded and with the first list item open,
plus a configuration's Activity tab and an asset's run history with a run open beside each. It fails when a framed panel
or pane sits inside another framed one (a card inside a card, whose edges never meet) or a code block has a border on
some sides only, and saves screenshots of the two run histories.
