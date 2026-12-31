"""Capture before/after real-browser evidence for module authoring.

Opens the drafts list and the mock's sample draft (tools/design-preview/mock-server.mjs) and screenshots the Workflow
tab at its inputs and rules parts, the Flow tab with a rule chosen, the Flow tab of a module just started (no steps yet)
and the Editor tab, at desktop, the common laptop, tablet (landscape and portrait) and phone widths. Tablet and phone
widths use a touch screen, where every control in the page's main area must be at least the design system's touch target
tall (and as wide when it has no words), and a rule tapped in the Flow chart must bring its editor into view. No
provider, server, database or authentication secret is used. The base revision may not serve the drafts yet, so only the
head revision is held to the checks: the Workflow outline must show, the page must never scroll sideways, and the side
panel (the tests, and in the Flow tab the chosen step as a second tab) must sit to the right of the work area once the
workbench is 56em wide (sticky there) and below it otherwise. The Workflow outline must be a row directly above the
editor below 80em and a column beside it, level with its top, from 80em, however tall the side panel is. In the Flow tab
the chosen rule's editor must be in the side panel when there is one (and a chosen calculation's fields one to a row
there, with its formula's values and functions folded away), and a module with no steps must show where its first steps
go and open on adding an input. The Flow tab is also captured with the chart fitted to its width and, where the side
panel sits beside the work, with that panel folded to a strip: with a mouse the whole chart must then show without
scrolling inside its region (a touch screen keeps each step a touch target tall instead), and folding must widen the
work area. In every Flow capture of the sample draft, no step's or line's outline may reach past the chart's edge.
"""
import json
import os
import sys
from pathlib import Path
from urllib.parse import urlparse

from playwright.sync_api import sync_playwright

OUT = Path(sys.argv[1])
BEFORE = sys.argv[2].rstrip("/")
AFTER = sys.argv[3].rstrip("/")
OUT.mkdir(parents=True, exist_ok=True)
for base in (BEFORE, AFTER):
    assert urlparse(base).hostname in ("127.0.0.1", "localhost"), "Use local mocks only"

DRAFT = "#authoring/draft%3A00000000-0000-4000-8000-000000001200"
# A module just started, with a name and a provider but no inputs or logic: where every author begins in the Flow tab.
EMPTY = "#authoring/draft%3A00000000-0000-4000-8000-000000001201"
DRAFTS = (DRAFT, EMPTY)
# An approved version copied from the sample: the header's read-only state (the name a heading, the status Approved,
# Copy as new module and Create new version as the actions) and its note about where the module came from.
APPROVED = "#authoring/draft%3A00000000-0000-4000-8000-000000001202"
# Mirror the container query in src/web/src/views/authoringHeader.css: below this width the header leaves out its note
# about the module, and from it the actions share the name's line.
HEADER_NOTE_EM = 57
# (state, address, what to open: None for the page as it opens, ("outline", part) or ("tab", name))
STATES = [
    ("drafts", "#authoring", None),
    ("workflow-inputs", DRAFT, None),
    ("workflow-rules", DRAFT, ("outline", "Rules")),
    ("flow", DRAFT, ("tab", "Flow")),
    # A calculation chosen in Flow: a step whose editor is a card of fields with a formula.
    ("flow-calculation", DRAFT, ("tab", "Flow")),
    ("flow-empty", EMPTY, ("tab", "Flow")),
    ("editor", DRAFT, ("tab", "Editor")),
    ("approved", APPROVED, None),
    # The chart fitted to its width, and the side panel folded to a strip where it sits beside the work.
    ("flow-fit", DRAFT, ("tab", "Flow")),
]
# Mirror sidePanelEm and outlineColumnEm in src/web/src/views/authoringLayout.ts (and the container queries in
# authoringFlow.css): from 56em the tests, and in Flow the chosen step, sit in a side panel on the right in every tab;
# from 80em the Workflow outline is a column on the left, and below it a row above the work area.
PANEL_BESIDE_EM = 56
OUTLINE_COLUMN_EM = 80
# Each page opens in Workflow: the tab last chosen is remembered in the browser, and the states share one context.
# The Flow side panel's fold is remembered the same way, so each page opens with the panel unfolded.
FORGET_MODE = ("try { localStorage.removeItem('wsa.authoring.mode'); localStorage.removeItem('wsa.authoring.flowPanel') } "
               "catch (error) { /* nothing remembered */ }")
# Desktop and the common laptop sizes (1536, 1440, 1366, 1280), then tablets and a phone.
WIDTHS = [(1920, 1080), (1536, 864), (1440, 900), (1366, 768), (1280, 800), (1024, 768), (900, 820), (768, 1024),
          (420, 850)]
# Tablets and phones: the browser reports a touch screen, so the page's (pointer: coarse) rules apply.
TOUCH_MAX_WIDTH = 1024
AUDIT = """() => ({
  documentWidth: document.documentElement.scrollWidth,
  viewportWidth: innerWidth,
  outline: Boolean(document.querySelector('.authoring-outline')),
  selected: document.querySelector('.authoring-outline [aria-pressed="true"]')?.textContent?.trim() ?? null,
  tabs: Array.from(document.querySelectorAll('[role="tab"]')).map(tab => tab.textContent?.trim()),
  // Where the side panel (the tests, and in Flow the chosen step) sits against the work area, how wide each is, and how
  // wide the workbench's content box is in its em.
  panel: (() => {
    const panel = document.querySelector('.authoring-workbench-side');
    const work = document.querySelector('.authoring-workbench-main, .authoring-code-pane, .authoring-flow-pane');
    const bench = document.querySelector('.authoring-workbench');
    if (!panel || !work || !bench) return null;
    const p = panel.getBoundingClientRect();
    const w = work.getBoundingClientRect();
    const style = getComputedStyle(bench);
    const inner = bench.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight);
    const tabs = Array.from(panel.querySelectorAll('[role="tab"]')).map(tab => tab.textContent?.trim());
    return {
      placement: p.left >= w.right - 1 ? 'right' : p.top >= w.bottom - 1 ? 'below' : 'overlapping',
      position: getComputedStyle(panel).position,
      width: Math.round(p.width),
      workWidth: Math.round(w.width),
      workbenchEm: Math.round(inner / parseFloat(style.fontSize) * 10) / 10,
      tabs,
      testsVisible: Boolean(panel.querySelector('.authoring-test-panel')?.checkVisibility?.()),
      folded: Boolean(panel.querySelector('.authoring-side-rail')),
    };
  })(),
  // Where the Workflow outline sits against the editor: a row above it or a column beside it.
  outlinePlacement: (() => {
    const outline = document.querySelector('.authoring-outline');
    const main = document.querySelector('.authoring-workbench-main');
    if (!outline || !main) return null;
    const o = outline.getBoundingClientRect();
    const m = main.getBoundingClientRect();
    // A row sits directly above the editor: a gap wider than the workbench's own row gap means something stretched
    // the outline's grid row (a tall side panel spanning both rows did, at laptop widths), so the editor looks empty.
    const rowGap = parseFloat(getComputedStyle(outline.parentElement).rowGap) || 0;
    if (o.right <= m.left + 1) return Math.abs(o.top - m.top) <= 1 ? 'column' : `column offset ${Math.round(m.top - o.top)}px`;
    if (o.bottom > m.top + 1) return 'overlapping';
    return m.top - o.bottom <= rowGap + 1 ? 'row' : `row ${Math.round(m.top - o.bottom)}px above the editor`;
  })(),
  // In Flow: whether the chosen step is in the side panel, and whether a new module shows where its first steps go and
  // opens on adding an input.
  flowStep: (() => {
    const chosen = document.querySelector('.authoring-flow-selected');
    const start = document.querySelector('.authoring-flow-start');
    const adding = Array.from(document.querySelectorAll('[role="group"][aria-label]'))
      .map(group => group.getAttribute('aria-label')).filter(label => label === 'Add an input');
    return {
      chosenInSide: Boolean(chosen?.closest('.authoring-workbench-side')),
      start: Boolean(start),
      addingInput: adding.length > 0,
    };
  })(),
  // The chosen step's fields in Flow: how wide each is against its card, and whether the values and functions a formula
  // may use start folded away.
  stepFields: (() => {
    const chosen = document.querySelector('.authoring-flow-selected');
    if (!chosen) return null;
    const narrowest = Array.from(chosen.querySelectorAll('.authoring-card-body')).flatMap(body => {
      const width = body.getBoundingClientRect().width;
      return Array.from(body.children)
        .filter(child => child.checkVisibility?.() ?? true)
        .map(child => Math.round(child.getBoundingClientRect().width / width * 100) / 100);
    });
    const folds = Array.from(chosen.querySelectorAll('.authoring-palette-fold'));
    return {
      narrowestShare: narrowest.length ? Math.min(...narrowest) : null,
      folds: folds.length,
      foldsOpen: folds.filter(fold => fold.open).length,
    };
  })(),
  // The Flow chart's drawn width against its region's, and the step chosen in it.
  chart: (() => {
    const region = document.querySelector('.authoring-flow-chart');
    const drawing = region?.querySelector('svg');
    if (!region || !drawing) return null;
    return {
      drawn: Math.round(drawing.getBoundingClientRect().width),
      region: Math.round(region.clientWidth),
      scrolls: region.scrollWidth > region.clientWidth,
      fitted: region.parentElement?.querySelector('.authoring-flow-fit')?.getAttribute('aria-pressed') === 'true',
      chosen: region.querySelector('[aria-selected="true"]')?.getAttribute('aria-label') ?? null,
      // Every step or line whose outline reaches past the drawing's edge, where the browser cuts it off. An outline is
      // centred on its shape's edge, so half of its stroke lies outside the shape; measured in the drawing's own units,
      // so it holds at any zoom.
      clipped: (() => {
        const view = drawing.viewBox.baseVal;
        return Array.from(drawing.querySelectorAll('.authoring-flow-node rect, .authoring-flow-edge'))
          .filter((shape) => {
            const box = shape.getBBox();
            const half = (parseFloat(getComputedStyle(shape).strokeWidth) || 0) / 2;
            return box.x - half < view.x - 0.01 || box.y - half < view.y - 0.01
              || box.x + box.width + half > view.x + view.width + 0.01
              || box.y + box.height + half > view.y + view.height + 0.01;
          })
          .map((shape) => shape.closest('.authoring-flow-node')?.getAttribute('aria-label') ?? 'a line');
      })(),
    };
  })(),
  // Whether the page sees a touch screen, and every visible control in the main area that is smaller than a touch target.
  // Links inside a sentence are left out (WCAG 2.5.8 excepts them), and so is the code editor's own text surface.
  touch: (() => {
    const coarse = matchMedia('(pointer: coarse)').matches;
    const probe = document.createElement('span');
    probe.style.cssText = 'position:absolute;visibility:hidden;height:var(--size-touch-target)';
    document.body.append(probe);
    const target = parseFloat(getComputedStyle(probe).height);
    probe.remove();
    const scope = document.querySelector('main') ?? document.body;
    const controls = Array.from(scope.querySelectorAll(
      'button, a[href], select, textarea, summary, [role="tab"], [role="option"], input:not([type="hidden"]):not([type="checkbox"]):not([type="radio"])'))
      .filter(el => !el.closest('.cm-editor'))
      .filter(el => !(el.tagName === 'A' && getComputedStyle(el).display === 'inline'));
    const small = controls.flatMap(el => {
      const box = el.getBoundingClientRect();
      const style = getComputedStyle(el);
      // Not drawn, or hidden from sight the visually-hidden way (a one-pixel clip) for screen readers only.
      if (box.width <= 1 || box.height <= 1 || style.visibility === 'hidden' || el.closest('[aria-hidden="true"]')) return [];
      const wordless = !(el.textContent || '').trim() && el.tagName !== 'INPUT' && el.tagName !== 'SELECT' && el.tagName !== 'TEXTAREA';
      if (box.height >= target - 0.5 && (!wordless || box.width >= target - 0.5)) return [];
      return [{
        element: (el.tagName.toLowerCase() + '.' + String(el.className?.baseVal ?? el.className).split(' ').filter(Boolean).slice(0, 3).join('.')).slice(0, 80),
        label: (el.getAttribute('aria-label') || el.textContent || '').trim().slice(0, 40),
        width: Math.round(box.width), height: Math.round(box.height),
      }];
    });
    return { coarse, target, controls: controls.length, small: small.slice(0, 12), smallCount: small.length };
  })(),
  // Whether the Flow tab's chosen step shows on screen after the chart was tapped.
  chosenInView: (() => {
    const chosen = document.querySelector('.authoring-flow-selected');
    if (!chosen) return null;
    const box = chosen.getBoundingClientRect();
    return box.top < innerHeight && box.bottom > 0;
  })(),
  // The module header: whether anything in it runs past its width, whether everything on the name's line is level with
  // the name, whether the actions share that line, whether its note about the module shows, and how tall it is. The base
  // revision's header is measured for its height only, as evidence.
  header: (() => {
    const header = document.querySelector('.authoring-header');
    const legacy = document.querySelector('.authoring-workbench-header');
    if (!header) return legacy ? { legacy: true, height: Math.round(legacy.getBoundingClientRect().height) } : null;
    const h = header.getBoundingClientRect();
    const shown = el => { const b = el.getBoundingClientRect(); return b.width > 1 && b.height > 1; };
    const centre = el => { const b = el.getBoundingClientRect(); return (b.top + b.bottom) / 2; };
    const describe = el => (el.tagName.toLowerCase() + '.' + String(el.className?.baseVal ?? el.className).split(' ')
      .filter(Boolean).slice(0, 2).join('.')).slice(0, 60);
    const title = header.querySelector('.authoring-header-title');
    const name = title?.querySelector('input') ?? title?.firstElementChild;
    if (!name) return { missing: 'name' };
    const nameBox = name.getBoundingClientRect();
    const onNameLine = el => { const b = el.getBoundingClientRect(); return b.top < nameBox.bottom && b.bottom > nameBox.top; };
    const back = header.querySelector('.authoring-header-identity > a');
    const facts = Array.from(header.querySelectorAll('.authoring-header-facts > *')).filter(shown);
    const actions = Array.from(header.querySelectorAll('.authoring-header-actions > *')).filter(shown);
    const note = header.querySelector('.authoring-header-note');
    return {
      em: Math.round(h.width / parseFloat(getComputedStyle(header).fontSize) * 10) / 10,
      height: Math.round(h.height),
      back: Boolean(back && shown(back)),
      overflow: Array.from(header.querySelectorAll('*')).filter(shown)
        .filter(el => { const b = el.getBoundingClientRect(); return b.right > h.right + 1 || b.left < h.left - 1; })
        .slice(0, 5).map(el => ({ element: describe(el), right: Math.round(el.getBoundingClientRect().right), edge: Math.round(h.right) })),
      misaligned: [back, ...facts, ...actions].filter(el => el && shown(el) && onNameLine(el) && Math.abs(centre(el) - centre(name)) > 2)
        .map(el => ({ element: describe(el), offset: Math.round(centre(el) - centre(name)) })),
      actionsOnNameLine: actions.length > 0 && actions.every(onNameLine),
      notePresent: Boolean(note),
      noteShown: Boolean(note && shown(note)),
    };
  })(),
  // The outermost elements that reach past the right edge, so a sideways scroll names its cause.
  overflowing: Array.from(document.querySelectorAll('body *'))
    .filter(el => el.getBoundingClientRect().right > innerWidth + 1
      && !(el.parentElement && el.parentElement.getBoundingClientRect().right > innerWidth + 1))
    .slice(0, 8)
    .map(el => ({
      element: (el.tagName.toLowerCase() + '.' + String(el.className).split(' ').filter(Boolean).slice(0, 3).join('.')).slice(0, 80),
      right: Math.round(el.getBoundingClientRect().right),
      width: Math.round(el.getBoundingClientRect().width),
      text: (el.textContent || '').trim().slice(0, 40),
    })),
})"""
report = []
failures = []

with sync_playwright() as p:
    browser = p.chromium.launch(headless=True, executable_path=os.environ.get("WSA_CHROMIUM_PATH"))
    for revision, base in [("before", BEFORE), ("after", AFTER)]:
        for width, height in WIDTHS:
            touch = width <= TOUCH_MAX_WIDTH
            context = browser.new_context(viewport={"width": width, "height": height}, has_touch=touch,
                                          device_scale_factor=1, reduced_motion="reduce")
            context.add_cookies([{"name": "persona", "value": "Admin", "url": base}])
            context.add_init_script(FORGET_MODE)
            for state, fragment, part in STATES:
                page = context.new_page()
                target = f"{base}/{fragment}"
                try:
                    response = page.goto(target, wait_until="networkidle", timeout=30000)
                    if not response or response.status >= 400:
                        raise AssertionError(f"HTTP {response.status if response else 'none'} for {target}")
                    if fragment == APPROVED:
                        page.locator(".authoring-header").wait_for(timeout=15000)
                        page.wait_for_load_state("networkidle")
                    if fragment in DRAFTS:
                        outline = page.locator(".authoring-outline")
                        outline.wait_for(timeout=15000)
                        if part and part[0] == "outline":
                            outline.locator("button", has_text=part[1]).first.click()
                        elif part and part[1] == "Flow":
                            page.get_by_role("tab", name="Flow", exact=True).click()
                            page.locator(".authoring-flow-chart").wait_for(timeout=15000)
                            # The sample draft has rules to choose; a module just started has none yet.
                            if fragment == DRAFT:
                                kind = "calculation" if state == "flow-calculation" else "rule"
                                rule = page.locator(f'.authoring-flow-node[data-kind="{kind}"]').first
                                # A touch screen taps the step, as a person would; a mouse clicks it.
                                (rule.tap if touch else rule.click)()
                                page.locator(".authoring-flow-selected").wait_for(timeout=15000)
                            if state == "flow-fit":
                                before = page.evaluate(AUDIT)["panel"]
                                page.get_by_role("button", name="Fit width", exact=True).click()
                                hide = page.get_by_role("button", name="Hide step and tests", exact=True)
                                if hide.count():
                                    hide.click()
                                    page.locator(".authoring-side-rail").wait_for(timeout=15000)
                        elif part:
                            page.get_by_role("tab", name=part[1], exact=True).click()
                            page.locator(".authoring-code-pane").wait_for(timeout=15000)
                        page.wait_for_load_state("networkidle")
                    page.mouse.move(0, 0)
                    page.evaluate("document.fonts.ready")
                    page.wait_for_timeout(400)
                    # Audit the page as the person sees it, before the full-page screenshot resizes the browser to
                    # the page's height; whether the pointer is still coarse afterwards is kept as evidence.
                    audit = page.evaluate(AUDIT)
                    filename = OUT / f"{revision}-{width}-{state}.png"
                    page.screenshot(path=str(filename), full_page=True, animations="disabled")
                    audit["coarseAfterScreenshot"] = page.evaluate("matchMedia('(pointer: coarse)').matches")
                    report.append({"revision": revision, "viewport": f"{width}x{height}", "state": state,
                                   "touchScreen": touch, "screenshot": filename.name, **audit})
                    if revision == "after" and touch:
                        print(f"after {width} {state}: touch screen, pointer coarse {audit['touch']['coarse']} "
                              f"(after the screenshot {audit['coarseAfterScreenshot']}), {audit['touch']['controls']} "
                              f"controls, {audit['touch']['smallCount']} under {audit['touch']['target']}px")
                        if not audit["touch"]["coarse"]:
                            raise AssertionError("the touch screen did not make the page's pointer coarse")
                        if audit["touch"]["smallCount"]:
                            raise AssertionError(f"{audit['touch']['smallCount']} controls are under the "
                                                 f"{audit['touch']['target']}px touch target: "
                                                 f"{json.dumps(audit['touch']['small'])}")
                    if revision == "after" and audit["documentWidth"] > audit["viewportWidth"]:
                        raise AssertionError(f"page scrolls sideways ({audit['documentWidth']} > {audit['viewportWidth']}): "
                                             f"{json.dumps(audit['overflowing'])}")
                    if revision == "after" and part and part[0] == "outline" and not (audit["selected"] or "").startswith(part[1]):
                        raise AssertionError(f"outline shows {audit['selected']!r}, expected {part[1]!r}")
                    if revision == "after" and fragment in DRAFTS + (APPROVED,):
                        head = audit["header"]
                        if not head or head.get("legacy") or head.get("missing"):
                            raise AssertionError(f"the module header is missing or incomplete: {head}")
                        if not head["back"]:
                            raise AssertionError("the header has no way back to All modules")
                        if head["overflow"]:
                            raise AssertionError(f"the header runs past its width: {json.dumps(head['overflow'])}")
                        if head["misaligned"]:
                            raise AssertionError(f"items on the name's line are not level with the name: "
                                                 f"{json.dumps(head['misaligned'])}")
                        wide = head["em"] >= HEADER_NOTE_EM
                        if wide and not head["actionsOnNameLine"]:
                            raise AssertionError(f"the actions should share the name's line at {head['em']}em")
                        if head["notePresent"] and head["noteShown"] != wide:
                            raise AssertionError(f"the note about the module should {'' if wide else 'not '}show at "
                                                 f"{head['em']}em")
                        if fragment == APPROVED and not head["notePresent"]:
                            raise AssertionError("the approved copy should carry a note about where it came from")
                        print(f"after {width} {state}: header {head['height']}px tall at {head['em']}em, actions "
                              f"{'beside' if head['actionsOnNameLine'] else 'under'} the name, note "
                              f"{'shown' if head['noteShown'] else 'left out'}")
                    if revision == "after" and fragment in DRAFTS:
                        panel = audit["panel"]
                        if not panel:
                            raise AssertionError("the test panel or the work area is missing")
                        flow = part is not None and part[1] == "Flow"
                        beside = panel["workbenchEm"] >= PANEL_BESIDE_EM
                        expected = ("right", "sticky") if beside else ("below", "static")
                        if (panel["placement"], panel["position"]) != expected:
                            raise AssertionError(f"side panel is {panel['placement']}/{panel['position']}, expected "
                                                 f"{expected[0]}/{expected[1]} at {panel['workbenchEm']}em")
                        fit = state == "flow-fit"
                        if fit:
                            chart = audit["chart"]
                            # A touch screen keeps each step a touch target tall (the touch check above holds it to
                            # that), so there Fit may stop short of the region and the chart scrolls sideways.
                            if not chart or not chart["fitted"] or (not touch and (chart["scrolls"]
                                                                                   or chart["drawn"] > chart["region"])):
                                raise AssertionError(f"Fit width did not fit the chart to its region: {chart}")
                            if beside and not (panel["folded"] and panel["workWidth"] > before["workWidth"]):
                                raise AssertionError(f"folding the side panel did not widen the work ({before['workWidth']}"
                                                     f"px before, {panel['workWidth']}px after, folded {panel['folded']})")
                        tabs_ok = fit and beside or (len(panel["tabs"]) == 2 and panel["tabs"][0] == "Step"
                                   and panel["tabs"][1].startswith("Tests")) if beside else not panel["tabs"]
                        if flow and not tabs_ok:
                            raise AssertionError(f"the Flow side panel's tabs are {panel['tabs']} at {panel['workbenchEm']}em")
                        if not flow and panel["tabs"]:
                            raise AssertionError(f"only the Flow tab has side panel tabs, found {panel['tabs']}")
                        if not flow and not panel["testsVisible"]:
                            raise AssertionError("the tests are not shown beside the Workflow or Editor tab")
                        if state.startswith("workflow"):
                            want = "column" if panel["workbenchEm"] >= OUTLINE_COLUMN_EM else "row"
                            if audit["outlinePlacement"] != want:
                                raise AssertionError(f"the outline is a {audit['outlinePlacement']}, expected a {want} "
                                                     f"at {panel['workbenchEm']}em")
                        if flow and fragment == DRAFT and audit["chart"] and audit["chart"]["clipped"]:
                            raise AssertionError(f"the Flow chart cuts off the outline of {audit['chart']['clipped']}")
                        if flow and fragment == DRAFT and not fit:
                            if not (audit["chart"] and audit["chart"]["chosen"]):
                                raise AssertionError(f"the Flow chart did not draw or choose a step: {audit['chart']}")
                            if not audit["chosenInView"]:
                                raise AssertionError("the chosen step's editor is not on screen after choosing it in the chart")
                            if audit["flowStep"]["chosenInSide"] != beside:
                                raise AssertionError(f"the chosen rule's editor is {'' if beside else 'not '}expected in "
                                                     f"the side panel at {panel['workbenchEm']}em")
                        if flow and state == "flow-calculation":
                            fields = audit["stepFields"]
                            if not fields or not fields["folds"] or fields["foldsOpen"]:
                                raise AssertionError(f"the chosen calculation's formula should offer its values and "
                                                     f"functions folded away: {fields}")
                            if fields["narrowestShare"] is None:
                                raise AssertionError("the chosen calculation shows no fields")
                            # Beside the chart the panel is narrow, so the step's fields stack one to a row.
                            if beside and fields["narrowestShare"] < 0.95:
                                raise AssertionError(f"a field of the chosen calculation is "
                                                     f"{fields['narrowestShare']:.0%} of its card's width in the side "
                                                     f"panel; they should stack one to a row")
                        if flow and fragment == EMPTY:
                            if not audit["flowStep"]["start"] or not audit["flowStep"]["addingInput"]:
                                raise AssertionError(f"a new module should show where its first steps go and open on "
                                                     f"adding an input: {audit['flowStep']}")
                        print(f"after {width} {state}: side panel {panel['placement']} ({panel['width']}px beside "
                              f"{panel['workWidth']}px of work, workbench {panel['workbenchEm']}em)")
                except Exception as exc:
                    message = f"{revision} {width} {state}: {type(exc).__name__}: {exc}"
                    # The base may predate the mock draft; its gaps are evidence, not failures.
                    (failures if revision == "after" else report).append(
                        message if revision == "after" else {"revision": revision, "viewport": f"{width}x{height}",
                                                             "state": state, "error": message})
                finally:
                    page.close()
            context.close()
    browser.close()

(OUT / "authoring-audit.json").write_text(json.dumps(report, indent=2))
(OUT / "capture-errors.txt").write_text("\n".join(failures))
print(f"Captured {sum(1 for item in report if 'screenshot' in item)} screenshots; errors: {len(failures)}")
for failure in failures:
    print(f"ERROR {failure}")
if failures:
    sys.exit(1)
