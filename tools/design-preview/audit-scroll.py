"""Nested scrolling review for every page, against the mock server.

The convention (docs/design/ui-conventions.md, Scrolling): on tablets and wider the window never scrolls, the page
body is the one scroll region, and master-detail panes scroll on their own. A scroller inside another scroller, or a
window scrollbar beside a pane scrollbar, is a double scrollbar and fails here.

Browsers hide classic scrollbars in headless runs, which hides the few pixels they take from the layout. This review
keeps them (as on Windows) and measures each page loaded, with the first list item opened, at several window sizes.

Usage: audit-scroll.py OUT BEFORE_URL AFTER_URL. Only the AFTER build is checked. No provider, database or secret.
"""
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
SIZES = [(1920, 1080), (1440, 900), (1366, 768), (1280, 720), (1100, 700)]

NESTED = """() => {
  const scrolls = (e) => {
    const s = getComputedStyle(e);
    return (/(auto|scroll)/.test(s.overflowY) && e.scrollHeight > e.clientHeight + 1)
      || (/(auto|scroll)/.test(s.overflowX) && e.scrollWidth > e.clientWidth + 1);
  };
  const name = (e) => (e.tagName + '.' + String(e.className).split(' ').slice(0, 2).join('.')).slice(0, 60);
  const found = [];
  for (const e of [...document.querySelectorAll('body *')].filter(scrolls)) {
    for (let a = e.parentElement; a; a = a.parentElement) {
      if (scrolls(a)) { found.push(name(a) + ' contains ' + name(e)); break; }
    }
  }
  const page = document.scrollingElement;
  if (innerWidth >= 768 && page.scrollHeight > page.clientHeight + 1) found.push('the window scrolls');
  return found;
}"""
OPEN_FIRST = """() => {
  const item = document.querySelector('main tbody tr:not(.run-group-row) button, main .split-browse li button, main [role=option]');
  if (item) item.click();
  return Boolean(item);
}"""

problems = []
with sync_playwright() as p:
    browser = p.chromium.launch(executable_path=__import__('os').environ.get('CHROMIUM_PATH') or None,
                                ignore_default_args=['--hide-scrollbars'],
                                args=['--disable-features=OverlayScrollbar'])
    for width, height in SIZES:
        context = browser.new_context(viewport={'width': width, 'height': height})
        context.add_cookies([{'name': 'persona', 'value': 'Admin', 'url': BASE}])
        page = context.new_page()
        for route in ROUTES:
            page.goto(f'{BASE}/#{route}')
            page.wait_for_timeout(1500)
            for state in ('loaded', 'item open'):
                if state == 'item open':
                    if not page.evaluate(OPEN_FIRST):
                        break
                    page.wait_for_timeout(900)
                for found in page.evaluate(NESTED):
                    problems.append(f'{route} at {width}x{height} ({state}): {found}')
                    page.screenshot(path=str(OUT / f"{route.replace('/', '_')}-{width}x{height}-{state.replace(' ', '-')}.png"))
        context.close()
    browser.close()

if problems:
    print('Nested scrolling found:\n' + '\n'.join(sorted(set(problems))))
    sys.exit(1)
print(f'Scroll review passed: {len(ROUTES)} pages at {len(SIZES)} sizes')
