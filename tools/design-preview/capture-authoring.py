"""Capture before/after real-browser evidence for module authoring.

Opens the drafts list and the mock's sample draft (tools/design-preview/mock-server.mjs) and screenshots the
Workflow tab at its inputs and rules parts, the Flow tab with a rule chosen, the Flow tab of a module just started (no
steps yet) and the Editor tab, at desktop, the common laptop, tablet
(landscape and portrait) and phone widths. Tablet and phone widths use a touch screen, where every control in the page's
main area must be at least the design system's touch target tall (and as wide when it has no words), and a rule tapped in
the Flow chart must bring its editor into view. No provider,
server, database or authentication secret is used. The base revision may not serve the draft yet, so only the head
revision is held to the checks: the Workflow outline must show, the page must never scroll sideways, and the test
panel must sit to the right of the work area once the workbench is wider than 64em (sticky there) and below it otherwise.
In the Flow tab the chart is wider than most work areas, so the panel sits below until the workbench is wider than 92em,
and the chart scrolls sideways inside its own region rather than the page.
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
# (state, address, what to open: None for the page as it opens, ("outline", part) or ("tab", name))
STATES = [
    ("drafts", "#authoring", None),
    ("workflow-inputs", DRAFT, None),
    ("workflow-rules", DRAFT, ("outline", "Rules")),
    ("flow", DRAFT, ("tab", "Flow")),
    ("flow-empty", EMPTY, ("tab", "Flow")),
    ("editor", DRAFT, ("tab", "Editor")),
]
# Mirrors the container query in src/web/src/views/authoringFlow.css that moves the test panel to the right.
PANEL_BESIDE_EM = 64
FLOW_PANEL_BESIDE_EM = 92
# Each page opens in Workflow: the tab last chosen is remembered in the browser, and the states share one context.
FORGET_MODE = "try { localStorage.removeItem('wsa.authoring.mode') } catch (error) { /* nothing remembered */ }"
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
  // Where the shared test panel sits against the work area, and how wide the workbench's content box is in its em.
  panel: (() => {
    const panel = document.querySelector('.authoring-test-panel');
    const work = document.querySelector('.authoring-workbench-main, .authoring-code-pane, .authoring-flow-pane');
    const bench = document.querySelector('.authoring-workbench');
    if (!panel || !work || !bench) return null;
    const p = panel.getBoundingClientRect();
    const w = work.getBoundingClientRect();
    const style = getComputedStyle(bench);
    const inner = bench.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight);
    return {
      placement: p.left >= w.right - 1 ? 'right' : p.top >= w.bottom - 1 ? 'below' : 'overlapping',
      position: getComputedStyle(panel).position,
      width: Math.round(p.width),
      workWidth: Math.round(w.width),
      workbenchEm: Math.round(inner / parseFloat(style.fontSize) * 10) / 10,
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
      chosen: region.querySelector('[aria-selected="true"]')?.getAttribute('aria-label') ?? null,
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
                                rule = page.locator('.authoring-flow-node[data-kind="rule"]').first
                                # A touch screen taps the step, as a person would; a mouse clicks it.
                                (rule.tap if touch else rule.click)()
                                page.locator(".authoring-flow-selected").wait_for(timeout=15000)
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
                    if revision == "after" and fragment in DRAFTS:
                        panel = audit["panel"]
                        if not panel:
                            raise AssertionError("the test panel or the work area is missing")
                        flow = part is not None and part[1] == "Flow"
                        beside = panel["workbenchEm"] > (FLOW_PANEL_BESIDE_EM if flow else PANEL_BESIDE_EM)
                        expected = ("right", "sticky") if beside else ("below", "static")
                        if (panel["placement"], panel["position"]) != expected:
                            raise AssertionError(f"test panel is {panel['placement']}/{panel['position']}, expected "
                                                 f"{expected[0]}/{expected[1]} at {panel['workbenchEm']}em")
                        if flow and fragment == EMPTY and not audit["chart"]:
                            raise AssertionError("the Flow chart did not draw for a module with no steps yet")
                        if flow and fragment == DRAFT and not (audit["chart"] and audit["chart"]["chosen"]):
                            raise AssertionError(f"the Flow chart did not draw or choose a rule: {audit['chart']}")
                        if flow and fragment == DRAFT and not audit["chosenInView"]:
                            raise AssertionError("the chosen rule's editor is not on screen after choosing it in the chart")
                        print(f"after {width} {state}: test panel {panel['placement']} ({panel['width']}px beside "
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
