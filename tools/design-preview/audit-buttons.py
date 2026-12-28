"""Button review for every page, against the mock server: the button standard in docs/design/ui-conventions.md.

Every ActionButton (and ActionLink) on a page, and in the first record's details where the page has a list, is held to:

* One line. A button is never taller than its own minimum height: a label that would wrap ends in an ellipsis.
* The width of its words. A button wider than its label and padding has been stretched by its container (a grid track
  or a block parent); a layout that really wants a full-width button marks it with data-fill.
* One primary action per area. An area is a panel, a side panel (aside), the page header, the tab bar or a
  confirmation panel.

Usage: audit-buttons.py OUT BEFORE_URL AFTER_URL. Only the AFTER build is checked. No provider, database or secret.
"""
import json
import os
import sys
from pathlib import Path
from urllib.parse import urlparse

from playwright.sync_api import sync_playwright

OUT = Path(sys.argv[1])
BASE = sys.argv[3].rstrip('/')
OUT.mkdir(parents=True, exist_ok=True)
assert urlparse(BASE).hostname in ('127.0.0.1', 'localhost'), 'Use local mocks only'

ROUTES = ['overview', 'operations', 'recommendations', 'recommendations/actions', 'recommendations/settings',
          'assets', 'assets/types', 'logic', 'logic/modules', 'logic/schedules', 'authoring', 'authoring/new',
          'authoring/draft:00000000-0000-4000-8000-000000001200',
          'authoring/reviews', 'connections', 'connections/adapters', 'access', 'access/roles', 'access/grants',
          'access/activity', 'access/scheduler', 'status']
WIDTHS = [(1440, 1000), (1024, 900), (768, 1024), (390, 1400)]
# The first record in a list opens its details, so detail panes are reviewed too.
RECORD = 'main .row-link, main .asset-select'
CHECK = """() => {
  const shown = element => element.getClientRects().length > 0 && getComputedStyle(element).visibility !== 'hidden';
  const name = element => (element.getAttribute('aria-label') || element.textContent || '').trim().replace(/\\s+/g, ' ').slice(0, 50);
  const problems = [];
  const primaries = new Map();
  for (const button of document.querySelectorAll('main .ui-action-button')) {
    if (!shown(button) || button.closest('[hidden]')) continue;
    const style = getComputedStyle(button);
    const box = button.getBoundingClientRect();
    if (box.height > parseFloat(style.minHeight) + 2)
      problems.push(`"${name(button)}" wraps to ${Math.round(box.height)}px (one line is ${style.minHeight})`);
    if (!button.hasAttribute('data-icon-only') && !button.closest('[data-fill]')) {
      const label = button.querySelector(':scope > span:not(.visually-hidden)');
      const icon = button.querySelector(':scope > svg, :scope > .loading-spinner');
      const words = label ? label.scrollWidth : 0;
      const natural = words + (icon ? icon.getBoundingClientRect().width + parseFloat(style.columnGap || 0) : 0)
        + parseFloat(style.paddingLeft) + parseFloat(style.paddingRight) + parseFloat(style.borderLeftWidth) * 2;
      if (box.width > natural + 8 && box.width > natural * 1.25)
        problems.push(`"${name(button)}" is stretched to ${Math.round(box.width)}px (its words need ${Math.round(natural)}px)`);
    }
    if (button.matches('.primary-button')) {
      const area = button.closest('.panel, aside, .page-header, .tab-bar, .ui-confirm-panel, [role="dialog"], main');
      primaries.set(area, [...(primaries.get(area) ?? []), name(button)]);
    }
  }
  for (const [area, names] of primaries) {
    if (names.length > 1) problems.push(`${names.length} primary buttons in one ${area.className.split(' ')[0] || area.tagName.toLowerCase()}: ${names.join(', ')}`);
  }
  return problems;
}"""

failures = []
report = []
with sync_playwright() as p:
    options = {'headless': True}
    if os.environ.get('CHROMIUM_PATH'):
        options['executable_path'] = os.environ['CHROMIUM_PATH']
    browser = p.chromium.launch(**options)
    for width, height in WIDTHS:
        context = browser.new_context(viewport={'width': width, 'height': height})
        context.add_cookies([{'name': 'persona', 'value': 'Admin', 'url': BASE}])
        page = context.new_page()
        for route in ROUTES:
            for opened in (False, True):
                page.goto(f'{BASE}/#{route}')
                page.wait_for_timeout(900)
                if opened:
                    record = page.locator(RECORD).first
                    if record.count() == 0:
                        continue
                    try:
                        record.click(timeout=2000)
                    except Exception:
                        continue
                    page.wait_for_timeout(700)
                where = f'{route}{" (details)" if opened else ""}@{width}'
                problems = page.evaluate(CHECK)
                report.append({'page': where, 'problems': problems})
                failures += [f'{where}: {problem}' for problem in problems]
        context.close()
    browser.close()

(OUT / 'buttons.json').write_text(json.dumps(report, indent=2))
if failures:
    print('\n'.join(failures))
    sys.exit(1)
print(f'Button review passed: {len(report)} page states')
