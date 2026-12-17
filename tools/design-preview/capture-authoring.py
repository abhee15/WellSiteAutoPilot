"""Capture before/after real-browser evidence for module authoring.

Opens the drafts list and the mock's sample draft (tools/design-preview/mock-server.mjs) and screenshots the
Workflow tab at its inputs, rules and tests parts, at wide, laptop, tablet and phone widths. No provider, server,
database or authentication secret is used. The base revision may not serve the draft yet, so only the head
revision is held to the checks: the Workflow outline must show, and the page must never scroll sideways.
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
# (state, address, outline part to open or None for the page as it opens)
STATES = [
    ("drafts", "#authoring", None),
    ("workflow-inputs", DRAFT, None),
    ("workflow-rules", DRAFT, "Rules"),
    ("workflow-tests", DRAFT, "Tests"),
]
WIDTHS = [(1920, 1080), (1440, 900), (900, 820), (420, 850)]
AUDIT = """() => ({
  documentWidth: document.documentElement.scrollWidth,
  viewportWidth: innerWidth,
  outline: Boolean(document.querySelector('.authoring-outline')),
  selected: document.querySelector('.authoring-outline [aria-pressed="true"]')?.textContent?.trim() ?? null,
  tabs: Array.from(document.querySelectorAll('[role="tab"]')).map(tab => tab.textContent?.trim()),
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
            context = browser.new_context(viewport={"width": width, "height": height},
                                          device_scale_factor=1, reduced_motion="reduce")
            context.add_cookies([{"name": "persona", "value": "Admin", "url": base}])
            for state, fragment, part in STATES:
                page = context.new_page()
                target = f"{base}/{fragment}"
                try:
                    response = page.goto(target, wait_until="networkidle", timeout=30000)
                    if not response or response.status >= 400:
                        raise AssertionError(f"HTTP {response.status if response else 'none'} for {target}")
                    if fragment == DRAFT:
                        outline = page.locator(".authoring-outline")
                        outline.wait_for(timeout=15000)
                        if part:
                            outline.locator("button", has_text=part).first.click()
                            page.wait_for_load_state("networkidle")
                    page.mouse.move(0, 0)
                    page.evaluate("document.fonts.ready")
                    page.wait_for_timeout(400)
                    filename = OUT / f"{revision}-{width}-{state}.png"
                    page.screenshot(path=str(filename), full_page=True, animations="disabled")
                    audit = page.evaluate(AUDIT)
                    report.append({"revision": revision, "viewport": f"{width}x{height}", "state": state,
                                   "screenshot": filename.name, **audit})
                    if revision == "after" and audit["documentWidth"] > audit["viewportWidth"]:
                        raise AssertionError(f"page scrolls sideways ({audit['documentWidth']} > {audit['viewportWidth']}): "
                                             f"{json.dumps(audit['overflowing'])}")
                    if revision == "after" and part and not (audit["selected"] or "").startswith(part):
                        raise AssertionError(f"outline shows {audit['selected']!r}, expected {part!r}")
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
