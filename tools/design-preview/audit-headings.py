"""Heading outline review for every page and its first record, against the mock server.

Headings never skip a level (h1, then h2, then h3), including on a phone, where the list pane is hidden and only the
record's details show: the details pane then needs a heading of its own (visually hidden) so its record title does not
jump from the page's h1 to an h3. Screen reader users move through a page by its headings, and a skipped level reads as
a missing section. Usage: audit-headings.py OUT BEFORE_URL AFTER_URL. Only the AFTER build is checked.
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
          'authoring/draft:00000000-0000-4000-8000-000000001200', 'authoring/draft:00000000-0000-4000-8000-000000001202',
          'authoring/reviews', 'connections', 'connections/adapters', 'access', 'access/roles', 'access/grants',
          'access/activity', 'access/scheduler', 'status']
WIDTHS = [(1440, 1000), (390, 1400)]
RECORD = 'main .row-link, main .asset-select'
# Headings a person can reach: shown, or hidden visually but kept for screen readers (.visually-hidden).
OUTLINE = """() => {
  const reachable = heading => !heading.closest('[hidden], [aria-hidden="true"], [inert]')
    && (heading.getClientRects().length > 0 || heading.matches('.visually-hidden'));
  const headings = [...document.querySelectorAll('h1, h2, h3, h4, h5, h6')].filter(reachable);
  const problems = [];
  if (headings.filter(heading => heading.tagName === 'H1').length !== 1) problems.push('the page has ' + headings.filter(h => h.tagName === 'H1').length + ' h1');
  let previous = 0;
  for (const heading of headings) {
    const level = Number(heading.tagName[1]);
    if (level > previous + 1) problems.push(`h${previous || 0} is followed by h${level} "${heading.textContent.trim().slice(0, 50)}"`);
    previous = level;
  }
  return problems;
}"""

failures = []
report = []
with sync_playwright() as p:
    options = {'headless': True}
    if os.environ.get('CHROMIUM_PATH'):
        options.update(executable_path=os.environ['CHROMIUM_PATH'], args=['--no-sandbox'])
    browser = p.chromium.launch(**options)
    for width, height in WIDTHS:
        context = browser.new_context(viewport={'width': width, 'height': height})
        context.add_cookies([{'name': 'persona', 'value': 'Admin', 'url': BASE}])
        page = context.new_page()
        for route in ROUTES:
            for state in ('list', 'details'):
                page.goto(f'{BASE}/#{route}')
                page.wait_for_timeout(900)
                if state == 'details':
                    record = page.locator(RECORD).first
                    if record.count() == 0:
                        continue
                    try:
                        record.click(timeout=2000)
                    except Exception as error:  # A state that cannot be reached is a failure, not a pass.
                        failures.append(f'{route} (details)@{width}: could not open: {error}')
                        continue
                    page.wait_for_timeout(700)
                problems = page.evaluate(OUTLINE)
                where = f'{route} ({state})@{width}'
                report.append({'page': where, 'problems': problems})
                failures += [f'{where}: {problem}' for problem in problems]
        context.close()
    browser.close()

(OUT / 'headings.json').write_text(json.dumps(report, indent=2))
if failures:
    print('\n'.join(failures))
    sys.exit(1)
print(f'Heading review passed: {len(report)} page states')
