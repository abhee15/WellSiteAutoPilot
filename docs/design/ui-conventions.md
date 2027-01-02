# UI conventions

The rules the web app follows so every page looks and behaves the same. Each rule has a guard test in
`src/web/tests/` so a new page cannot quietly drift. Sources: Carbon, Atlassian, SAP Fiori and
Material guidance on dense data applications.

## Components (use these, never restyle a button or box per page)

| Need | Use |
|---|---|
| Any button | `ActionButton` (`primary` once per area, `secondary`, `danger`, `quiet`; `iconOnly` for symbols). `danger` is a filled red button for the step that cannot be taken back (retire, delete): it uses `--color-surface-danger`, so it follows every theme. Never colour a button red by hand |
| Table | `DataTable` (`label` is required and becomes the accessible name; `variant="embedded"` for a small fact table inside running content). It owns the scroll wrapper; `stack="compact"` or `"wide"` turns rows into labelled cards when the table is too narrow (label each cell with `data-label`); pages add layout hooks through `className` only |
| Preformatted technical text (raw output, schemas, code files, audit records) | `CodeBlock` (`label` is required and names its focusable scroll region). Its look lives in `components/codeBlock.css` alone: a tinted surface with no frame, because it always sits inside a card or a fold that has one. It takes no class from the page; spacing comes from its container. Never style a `pre` in a page stylesheet |
| Standalone contextual destination in a row/card | `ContextLink`; use `appearance="record"` for record names/timestamps in tables and fact lists. Inline prose links stay native and underlined; workflow entry beside buttons uses `ActionLink` |
| A list, panel or pane with nothing to show | `EmptyState` from `components/common.tsx` (`EmptyRow` inside a table): one muted, centred line, with an optional `hint` and an `action` such as a link to where the first item comes from. Not a `Notice` (a Notice is an outcome or a warning) and not a page's own paragraph style. A "none" line inside a detail section is content, not an empty state |
| Initial panel content is unavailable | `PanelLoading`; center within the affected panel, keep navigation usable, retain populated content on background refresh |
| Why an action is unavailable | `HelpText` (plain muted line) directly under the buttons, with an `id` that the button names in `aria-describedby`. Not a `Notice`: a Notice is a box for an outcome or a warning, and a persistent prerequisite ("Save your changes before submitting for review") in a bordered banner between buttons competes with the buttons it explains and is not read with them. Say what to do, not only what is wrong. |
| Navigation presented alongside action buttons | `ActionLink` from `ActionButton.tsx`; same shared action styles and sizing, native anchor semantics. Never use the compact `.action-link` row style for toolbar actions. |
| Panel heading, optional count and controls | `PanelHeader` (`title`, optional `count`, `actions`, and `level=3` only for nested editors); actions share one wrapping token-based layout |
| Close a details pane | `CloseButton` (✕ icon, tooltip, accessible name) |
| Search | `SearchInput` (always with a placeholder) |
| Filters | `FilterBar` / `FilterField` (`trailing` slot for the refresh icon) |
| Copy | `CopyButton` |
| Status | `Status` |
| Native labelled fields | `TextField`, `NumberField`, `TextAreaField`, `SelectField` from `FormFields`; helper/error IDs, required, disabled and read-only state belong to the component |
| Choices | `CheckboxField` and `RadioGroup`; native keyboard behavior, visible labels and a fieldset/legend for the group |
| Titled part of a record's detail pane | `DetailSection` (`components/Section.tsx`): a quiet small-caps title (the pane's own title carries the weight) and one spacing rhythm, with an optional `hint`. A revision or sub-record heading inside a detail pane uses its title class, `detail-section-title`. Never a bare `<h4>`, which matches neither look |
| Titled part of a form, collapsible or not | `Section` and `CollapsibleSection` (`components/Section.tsx`). One heading size, one divider, one chevron marker; a collapsible one is a native `<details>`, so the browser owns keyboard and find-in-page. `quiet` is for technical detail most people never open. Never put a bare `<details>` anywhere in a view, or a raw `<h4>` step in a form; `tests/consistency.test.mjs` lists the few components that own a fold of their own (menus and pickers). A button in a section keeps the width of its words |
| Form actions / existing consequential confirmation | `FormActions` and non-modal `ConfirmPanel`. One row, Cancel or Discard first and the primary action last (guarded). A destructive action goes in `FormActions leading`, apart from the primary one. A yes/no confirmation is also Cancel (No) then the action (Yes) |
| Several fields in one form | One column by default. Related fields may share a line, at most two with a sentence of help each (a name and its unit, a group and its ordinal), and fall back to one column when the container is narrow (`@container`, not a fixed count of auto columns). Never put a grid designed for two fields around more, because the extra fields land in squeezed auto columns and their help text wraps a word at a time. Baymard and Harvard guidance agree: one column unless fields depend on each other |
| Required and optional fields | Never write "(required)" or "(optional)" in a label. Pass `required` to a field for a red asterisk (colour plus a symbol, hidden from screen readers because the control already says `required`), or `optional` for the muted word "Optional" (part of the accessible name). The asterisk explains itself on hover; forms carry no key line, to keep text off the page. Colour is never the only cue (WCAG 1.4.1, failure F81). Every field that stops Save or Submit while blank carries the asterisk, and no other field does; a select that always holds a choice can't be blank, so it is plain. Use `optional` only where a field would otherwise be ambiguous; a field with neither mark is plain. A test fails any message that writes the mark by hand: "(optional)", "(optional, up to 200 characters)" or a " · optional" suffix; a field's limit goes in its `helper` |
| Required fields in module authoring | Which fields of each step Save needs is written once, per step kind, in `views/fieldRequirements.ts`; a field can be required only when other choices say so (a setpoint change needs its current value once a change limit is set, an audit needs a formula or a list depending on how it is written). The completeness checks in `rulesModel.ts` count a required field left blank as a problem, and the editors pass `required={isRequired(<kind>Fields, '<field>', item, context)}`. What a filled field must hold (a valid name, a code pattern, a positive limit) is checked as before and shows as the field's error. `field-requirements.test.tsx` walks every field of every kind and fails when blanking a required field doesn't stop Save, blanking another field does, or the editor's asterisks differ from the description. A guard in `consistency.test.mjs` pins the few hand-set marks left (`NameField`, the alarm id, the New module form) |
| A step's note in module authoring | `useStepNote` from `views/AuthoringCard.tsx`. Most steps never get a note, so an empty one takes no room: the card's head offers a quiet "Add note" button (words and an icon, first among the card's actions, named "Add note to <step>" for screen readers because cards repeat), and the note box opens under the step's fields only when it is pressed, with the focus in the box. A written note always shows, so nobody misses it behind a closed control; the review shows every note as before. A box left empty folds again when the focus leaves it, and Escape in an empty box folds it and returns the focus to "Add note". The box stays open while it has the focus, so clearing it never pulls it away mid-edit. A card never draws its own note box; `consistency.test.mjs` checks that every card places both parts, and `rules-step-notes.test.tsx` walks every step kind |
| Spacing inside a panel | A panel's heading text sits `--space-panel-inline` (18 px) from the card edge, and everything under the header (rows, lists, notices, tables, toolbars) starts at that same line. A row with a left accent takes the accent's width out of its padding so its text does not move. Every tabbed page leaves the same gap below its tab bar; a page with a row gap in its container already adds `--space-12`, so a block page adds it itself (`.page-body > .tab-bar`). Never give a panel its own gutter (24 px on one page, 18 px elsewhere). A details pane with no panel header keeps the same line for everything in it, a note included. `tools/design-preview/audit-spacing.py` checks all of this on every page and its first record's details (and Connections as a person who can only read them), and lists stacked short fields for review |
| Context / progress / outcomes | `Notice`; static guidance uses `announce={false}`, runtime error uses error tone/alert, progress/success uses status |
| Summary metric / filter | `SummaryCard`: linked cards have a chevron; filter cards have a filter/check cue; optional semantic tone is reserved for meaningful nonzero attention counts |
| A logic that ran, or proposed, for several assets | One logic row with the assets under it, drawn with `LogicRowSummary` and `LogicRowToggle` from `views/LogicRow.tsx` on Runs and Recommendations alike: how the assets stand, worst first, then a toggle reading "3 assets". It starts open while an asset needs a person and then keeps the state the person left it in. A logic on one asset is a plain row. Where a page sums a logic's assets in a sentence it uses the `assetOutcome` wording ("1 of 3 assets failed"), and run and proposal outcomes say asset, not well (ADR-017) |

**Buttons.** One standard for every `ActionButton` and `ActionLink`, checked in a real browser by
`tools/design-preview/audit-buttons.py` (Tab visual review) on every page and the first record's details, at laptop,
tablet and phone widths:

- **Width of its words.** A button never stretches to its container: the shared rule sets `justify-self: start`, so a
  grid track or a section body cannot widen it. A layout that really needs a full-width button marks the button, or
  its container, with `data-fill` and says why beside it.
- **One line, one height.** Labels never wrap. A button is `--size-control` tall (the touch target on coarse
  pointers); a label longer than the room it has ends in an ellipsis, so pass the whole label as `title` where that
  can happen (a label that names a record). A tab bar's action keeps its words, up to half the bar, and the tabs scroll.
- **One primary per area.** An area is a panel, a side panel, the page header, the tab bar or a confirmation panel.
  Everything else is `secondary`, or `quiet` when repeated inside rows.
- **Red only for what cannot be undone.** `danger` is for retire, delete and the like, and sits apart from the main
  action (`FormActions leading`).
- **Where actions sit.** A form's actions are one `FormActions` row, Cancel first and the primary action last. A single
  action under a section sits at the start of the section, at natural width.

**Icon or text?** Icon-only for universally understood actions (close, refresh, copy, expand/collapse, overflow), always
with a tooltip and accessible name. Text for primary and commit actions (Save, Approve, Configure Logic), anything with a
consequence, and anything whose icon is ambiguous.

**Actions versus record names.** Retry, Show more, Remove and Select wells are actions: `ActionButton` (`quiet` for a
low-emphasis action repeated inside a row or notice, `secondary` for a standalone one). A record's name that selects it in a
master-detail list is the one raw button, `asset-select` or `row-link`, because `ContextLink` is only for hash destinations.
`tests/consistency.test.mjs` pins how many of those each file may hold; the count can only shrink. A shared record-name button
would retire the list.

## Appearance (themes)

The account menu offers Light (default), Dark, High contrast and System. The choice is stored in this browser.
`public/theme-init.js` applies it before the first paint and `src/theme.ts` keeps it current; both must resolve the
same way (guarded by `tests/interaction/theme.test.tsx`). Style with semantic tokens and never test the theme in a
component. A drawing that reads token values into script (a canvas) redraws when `useTheme()` changes.

Windows contrast themes (`forced-colors`) replace colours and drop gradients and shadows. State must survive that:
mark selection with `data-selected`, `aria-current` or `aria-pressed` so the shared outline applies, and give any new
mark drawn only with a background or gradient its own `@media (forced-colors: active)` rule beside it, using system
colour keywords. The real-browser accessibility gate emulates this mode.

## Tab and page-section navigation (migration contract)

See [Tab navigation design-system inventory and contract — Phase 1](tab-navigation-design-system-phase1.md) for the source audit, proposed component APIs, behavioral preservation matrix, responsive decisions, and future guard requirements. **Phase 3 implementation:** `TabStrip`, `PageTabNav`, and `SectionTabs` are shared throughout Logic, Assets, Administration, and Configured Logic details. URL-addressable sections are links; local detail panels are manual-activation tabs. The old `DetailTabs` component and page-specific tab CSS have been removed. The global consistency guard rejects duplicate tab markup and legacy tab CSS.

- **Page-level views:** use the shared `PageTabNav` for URL-addressable sections (Assets, Logic, Administration). It renders labeled native links and `aria-current="page"`, **not** tablist/tab roles. Preserve hashes, counts, permissions and Add/Create actions (the latter remain ordinary `ActionButton` controls outside the navigation strip).
- **Within a record's detail pane:** use the shared `SectionTabs` for real content tabs and matching tabpanels. Roving keyboard focus must use Left/Right/Home/End; Enter/Space commits a manual-activation tab, especially when selecting it fetches remote history. Preserve draft-edit locks, controlled selection and access filtering.
- **Appearance:** both use one private `TabStrip` visual foundation, the existing semantic tokens, shared selected/focus/hover styles and the 14px control type scale. Do not add page-specific tab CSS or a parallel tab library.
- **Responsiveness:** maintain the existing 2:3 master/detail layout. Put page navigation above the panes, inspector tabs inside the selected pane; size to available pane width and provide horizontally reachable overflow without wrapping labels. Add/Create actions must remain visible. Check desktop, tablet, phone, zoom, keyboard and touch.
- **Prevention:** after migration, guard tests must reject ad-hoc tablist markup or tab-strip CSS outside shared components and remove old exceptions. A CSS class merely having a rule or using design tokens is **not** sufficient evidence of component consistency.

See [Phase 4 component consistency audit](design-system-consistency-phase4.md) for the cross-screen inventory, ownership, first header migration and remaining form/notice/selection work. Form fields and notices follow the existing [Control UI audit](control-ui-audit.md) D1 ownership; do not build a competing kit.

## Page header and headings

- "Updated" and Refresh for a whole page sit in the page header: pages that own their data use `PageRefresh`. A button
  that reloads one panel stays on that panel.
- Headings do not skip levels, including when a phone shows only the detail pane (give the pane a visually hidden `h2`).
  The list and detail panes have different accessible names. A page whose title is a field (a module being authored)
  keeps a visually hidden heading with the same words, and a tab panel whose sections are `h4` names the open tab with a
  visually hidden `h3`. `tools/design-preview/audit-headings.py` walks every page and its first record at laptop and
  phone widths and fails on a skipped level or a page without exactly one `h1`.

## Module authoring header

A module being authored, built in the app or written as code, has one header, `AuthoringHeader`
(`views/AuthoringHeader.tsx`), so the top of the page stays one aligned row instead of fields, notices and buttons at
different heights:

- **One row:** a back arrow to All modules (an icon with its name as the tooltip), the module's name, then what it is
  and where it stands: the provider as a quiet tag, the language of a code module, the version, and a `Status` (Draft,
  In review, Changes requested, Approved). The actions sit on the right, level with the name: secondary first, the one
  primary action last.
- **The name:** a heading when it cannot change (approved or in review), never a greyed-out field. While it can change it
  is the name field with its label hidden (`TextField hideLabel`): the field is the page's own title, and a label row
  above it would cost a row to say the obvious. Screen readers still read the label. No other field hides its label.
- **One quiet line under the row**, only when there is something to say. On the left, under the name: the name field's
  own message (a name already taken), which always shows, and a note about the module (where it came from, what its
  state means), which is left out when the header is narrower than 57em, about a 1024 screen with the menu open or not.
  On the right, under the buttons: why an action is unavailable, or that a save went through, which always shows,
  because a greyed-out button needs its reason.
- **Under the header:** only what must be read in full: an error, a reviewer's requested changes, an update's outcome,
  and a confirmation.
- **Narrow widths:** the row wraps by the header's own width, not the window's. The actions move under the name, still
  on the right; on a phone the facts go under the name and the actions start their own line.

`tests/consistency.test.mjs` checks that both draft views use the header and that only it hides a label, and
`tools/design-preview/capture-authoring.py` checks the rendered header at every width from 1920 to 420: nothing runs past
its edge, everything on the name's line is level with the name, the actions share that line from 57em, and the note shows
only from 57em.

## Layout

Panel headers, edge table cells, filters and content states share `--space-panel-inline`. Do not override shared action, tab, link or loading appearance in a page stylesheet. See [panel loading, link, border and alignment contracts](panel-loading-link-border-contracts.md) for behavior, border roles, guards and remaining migration scope.

- Master-detail pages (`split-layout`): on screens wider than 900px the panes fill the window under the header and each
  scrolls on its own; the page does not scroll. `useSplitPaneViewport` measures the offset, `splitLayout.css` holds the one
  shared rule. On phones list and details replace each other.
- Beside an open item the list gets 2 parts and the details 3 (ratios, never fixed widths).
- Lists are the shared table: Status first, whole row opens the item, selected row highlighted, the name stays a button for
  keyboard and screen readers.
- Details are one bordered, full-height card with a single frame. A list and details that sit inside a card already
  (Activity's panel, a run history on an asset page or in a configuration's Activity tab) share that card instead: the
  layout is `split-shared`, neither pane is a `.panel` or draws a frame, and one hairline divides them. A card never
  sits inside another card. Only `splitLayout.css` frames a pane, through child combinators, so a nested layout cannot
  inherit a second frame.
- Gutters: panel headings, filters and table text all start on `--space-18`.

## Stylesheets

One class has one owner file: its base rules, state tones and responsive variants live together, and a page stylesheet may
add layout hooks but not restate a shared class. `!important` is not used. The one exception is the `.empty-state` padding and
alignment, which must beat every table layout (including the narrow card layouts) without depending on stylesheet order;
`tests/css-tokens.test.mjs` pins it. The three narrow-screen table layouts (activity feed, operations, recommendations) differ
in structure on purpose and stay with their pages. Every other record table uses `DataTable`'s `stack`.

## Type

- Three weights from tokens: regular 400, medium 500, bold 700 (Roboto ships only these; 600 would render as 700).
  Headings, controls, tabs, column headers and list names are medium; bold is for emphasis in a sentence and big figures.
- Sizes: 12px caption/small, 14px controls/body-small/tabs/navigation, 16px body, 20px metric, 24-32px headings.
- Line height 1.45 body, 1.25 headings.

## Detail copy

Lead with record identity, current state, values and available actions. Each sentence must help the user
identify the record, understand a meaningful exception or complete the current task.

- Include the zone in each formatted timestamp; do not add a paragraph explaining local-time display.
- Omit routine schedule-agreement reassurance and revision implementation notes. When the live schedule
  actually differs, show the saved frequency once beside the effective state and existing controls.
- Do not repeat a successful operational-read timestamp in a footer. Preserve refresh failure, stale/revision-change
  and unavailable messages, retry actions, field requirements and consequential-action acknowledgements.
- Keep the shared-view schedule scope: changing one view assignment affects its members, which matters to the task.
- Avoid moving essential instructions into tooltips. Technical provenance can use the existing disclosure.

This is a content decision, not a blanket rule to delete helper text. The retired boilerplate is guarded in
`tests/consistency.test.mjs`. Follow-up reviews must exercise failed, read-only and changed states as well as normal data.
Guidance: [Atlassian content](https://atlassian.design/foundations/content/),
[W3C cognitive accessibility: avoid too much content](https://www.w3.org/WAI/WCAG2/supplemental/patterns/o5p03-manageable-quantity/).

## Visible text earns its place

Every line on a screen helps the person identify something, decide or act. Detail copy above is one case of this rule;
it holds for every page, panel, menu and message. Leave out:

- **Self-evident state:** a value that can only ever read one way where it is shown, such as "Active" in a menu that
  only opens for an active person.
- **Counts without meaning:** a number the person cannot act on ("21 available capabilities"). Show what it stands for
  instead, such as the role.
- **Implementation notes and reassurance:** how the system works or that it checked itself ("server-side access rules
  remain authoritative", "saved and verified"). Say what happened, once.
- **Raw identifiers and technical strings in a primary view:** ids, keys, contract versions and internal names. Name the
  thing; keep the identifier in a quiet disclosure or tooltip for support.
- **Labels that repeat their heading or value,** and a heading over a single obvious item.

Keep errors, what to do next, field requirements, warnings before a consequential action and real exceptions.
`tests/visible-copy.test.mjs` fails on new implementation words, "and verified" reassurance and `{id}` names in the
message catalog; its lists of existing cases may only shrink. Guidance:
[SAP Fiori user menu](https://www.sap.com/design-system/fiori-design-web/v1-145/ui-elements/user-menu/usage),
[Appian: avoiding clutter](https://docs.appian.com/suite/help/26.10/sail/ux-avoiding-clutter.html).

## Units

`rem` for spacing, control, radius, layout and font sizes (value / 16); `px` only for hairlines (borders, focus ring),
spinner strokes, shadows, the pill radius and the measured `--pane-top`. Everything goes through `src/tokens.css`.

## Scrolling

On tablets and wider (>= 48em) the window never scrolls. The navigation and page header stay put and the page body is
the one scroll region; master-detail pages give each pane its own scroll instead. Never put a scroller inside another
scroller (nested scroll areas are hard to use with keyboard, screen readers and magnifiers). Phones scroll the page. A wide table stacks its rows below `--layout-table-min` (55 em) instead of adding a horizontal scrollbar inside a pane. `tools/design-preview/audit-scroll.py` fails on any nested scroller or window scrollbar, with classic scrollbars on, at five desktop sizes.

## Search and filters

Every list uses `FilterToolbar`: one search box and a Filters button (with the active count) on a row, the fields in a panel
that opens in place, a chip per applied filter, Clear filters and a result count. Saved views live in a collapsed section of
the panel. The toolbar adapts to its own width (container query), so a narrow list pane stacks like a phone.

Asset hierarchy controls opt into `FilterToolbar`'s `sticky` behavior above the split-pane breakpoint. The compact search/filter toolbar stays at the top of its own scroll pane. Opening Filters returns the toolbar to normal flow and resets only that pane to the top, keeping tall filter and saved-view forms reachable without nested scroll regions. Escape closes the panel and returns keyboard focus to Filters. On smaller screens controls stay in normal page flow; the existing container-responsive layout remains in use.

## Words, dates and time zones

Wording and formatting have one owner each, so the same value reads the same on every screen:

- **All on-screen words** are message keys. A counted noun picks its form from the number: `{count} {count|well|wells}`.
- **Module names** come from `useModuleName()`, which shows the identifier only when no name is known; a proposed change is
  worded by `recommendationProposal` and `proposalCommand`.
- **Module versions** come from `moduleVersionLabel()` in `components/moduleNames.ts` wherever a version stands as a fact,
  beside a name or on its own: "v1.2.0", in a row, a header, a list of versions or a choice. A sentence says "version 1.2.0"
  through its own message.
- **Provider names** come from `useProviderName()` in `components/providerNames.ts`: the name each installed adapter gives
  itself ("ForeSite", "CygNet"), never its key ("foresite") or a reading's source ("cygnet:history"). The names are read once
  for the whole app, and the Server keeps the last names it read while the Integration Gateway is briefly unreachable. A
  screen that already holds its own adapter list passes it in. The key shows only for an adapter no longer installed, and
  as `<code>` in Technical details.
- **Table column headers** are message keys, `<th>{t('page.colName')}</th>`, never literal text. Keys are scoped to the page
  that owns the table (`operations.colStatus`), not borrowed from a form label that happens to read the same.
- **A status shown as text** goes through `statusLabel` in `words.ts` (`NotReturned` reads "Not returned"). A status badge
  is the `Status` component. The raw server value is never printed; keep it in a tooltip or disclosure if support needs it.
- **Dates and times** are formatted by `formatTimestamp` in `format.ts`, which always carries the time zone. Screens do not
  call `toLocaleDateString`, `toLocaleTimeString` or `toLocaleString` themselves.
- **Time zone choices** come from `timeZoneChoices()` in `views/assignmentSchedule.ts`: the saved zone first, the browser's
  zone, UTC, then every zone the browser lists. No screen names a zone.

Guards in `tests/consistency.test.mjs` fail on a literal `<th>`, a raw `{x.status}`, an adapter key shown as text, a module
version shown bare or with a hand-written "v", a direct
`toLocale*String` call outside the formatters, and a named time zone; `tests/schedule-time-zones.test.mjs` covers the zone list.

## Breakpoints

In `em`, range syntax: `(width <= 40em)` phone, `(width < 48em)` / `(width >= 48em)` tablet, `(width <= 56.25em)` /
`(width > 56.25em)` split panes, `(width <= 68.75em)` wide forms. A guard test rejects px and rem breakpoints.

Those widths are for `@media` (the window). `@container` widths belong to the one component that declares them: choose the
width at which that component's own content stops fitting, keep it in `em`, and keep it in the component's stylesheet.
Reuse a value already used by the same component before adding another.

## List and detail pages

The list takes two parts and the details three (`.split-panes`, `.connections-layout`), never a fixed list width. The
details pane is a card even when nothing is selected, and says what to choose with `.empty-state`. Page tabs sit inside
`.split-layout`, so the first panel starts at the same height everywhere. The one exception: from `105em` an open run
takes two fifths of the width, so the runs table stops wrapping.

## Large screens

- The interface grows with the window: `--font-size-root` is the person's own size up to 1920 x 1080 and 150% at
  3840 x 2160. Size things in `rem` or `em` through tokens so they grow with it. The smaller of width and height
  decides, so an ultrawide screen keeps enough rows. Browser zoom still makes everything larger.
- Page header and body stop at `--layout-page-max` (120rem) and sit in the middle.
- Paragraphs in a page stop at `--layout-line-max` (80 characters); `.empty-state` stays centred in its panel.
- From `90em` of content the Overview shows "Needs your attention" and "Latest runs" side by side.
- The `large screens` checks in the real-browser gate cover 1920, 2560, 3440 and 3840 wide.

## Loading sections

Every section except the Overview is loaded with `lazySection()` in `App.tsx`, inside one `Suspense` that shows the
shared loading indicator. A section that cannot be fetched offers **Reload page**. Styles are built into one sheet (`cssCodeSplit: false`), so which section is opened first never
changes which rule wins.

## Navigation shell

- Tablets and wider (>= 48em) show the side panel; the person can collapse it to an icon rail.
- Phones (< 48em) show a bar with a labelled **Menu** button. It opens the side panel as a drawer with every label and
  group heading; there is no icon-only navigation on phones. While the drawer is open the page is `inert`. The close
  button, the backdrop and Escape close it and return focus to **Menu**; following a link closes it and focuses the page.
- Anything that sticks to the top of the window uses `top: var(--inset-sticky-top, 0)` so the phone bar cannot cover it.
- The `phone-nav` cases in the real-browser gate check that every destination has a visible label at every size.
- The account menu at the foot of the side panel shows who is signed in (name, then sign-in name and role as quieter
  lines), Appearance and, for people who manage access, **Manage access and roles**. Nothing else.

## Definition of done for a screen

A screen is reviewed against the list in `control-ui-audit.md` section 5: specified first, shared components only, every
class has a style rule (`css-coverage.test.mjs`), tokens not values, text through `t()`, works at every size and by
keyboard, seen rendered, and guarded by a test. A new screen is not accepted until each point is answered in its review.

## Backlog

- Pin the detail header (title and actions) while the details body scrolls. It needs the detail panels restructured so the header sits outside the scrolling body; a sticky header inside the current wrappers ends early.
- Audit events could name the user and role of a grant; the server records only their ids, so the server would need to add names to the event details first.

See [visual hierarchy and task-flow review](visual-flow-review.md) for page order, compact row context, border checks and evidence limits. Summary card appearance belongs to `components/summaryCard.css`; pages may position cards but not override their visual rules.

Shared forms and notices migrate through the shared form and notice foundation; see [component contract and first recommendation migration](shared-form-notices.md). Recommendation decision and explicit execution are migrated first. The explicit legacy field/notice inventory in tests can only shrink; a migrated screen cannot reintroduce raw controls or notices. Specialized search/filter/multi-select components keep their existing ownership.

Where and how a loading indicator appears follows one contract: [loading states](loading-states.md). Initial
content of a panel, pane or detail uses `PanelLoading`; a read inside a section is small and left-aligned in the
section; append progress is small and inline. The guard rejects a default-size block spinner in any view. See also
[initial panel loading adoption](panel-loading-adoption.md) for the reproduced gutter mismatch and rendered
delayed-read/terminal-state checks.

## Application style sheet

`src/styles.css` only imports the parts under `src/styles/`, in order. Add a rule to the part it belongs to, never to
`styles.css`, and do not reorder the imports: order settles ties, and `primitives.css` stays last. Guards read the
parts as one sheet (`tests/lib/stylesheet.mjs`).

