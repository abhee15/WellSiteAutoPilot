"""Frame review for every page, against the mock server: one frame per card (docs/design/ui-conventions.md).

A card inside another card draws two borders whose edges never meet: the inner one stops short of the outer one at the
bottom and beside the scroll bar. Every page, the first record's details where the page has a list, a configuration's
Activity tab with its first run open and an asset's run history are held to:

* No framed panel or pane inside another. A frame is a border on all four sides of a .panel, .split-browse or
  .split-selected; boxes inside a pane (notices, inputs, run inputs, code) are not panes and are not counted.
* A code block has a border on every side or on none, never a single edge.

Usage: audit-frames.py OUT BEFORE_URL AFTER_URL. Only the AFTER build is checked. No provider, database or secret.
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
# The mock's first well and configuration, which have runs.
RUN_HISTORY = ('operations/history?assetId=00000000-0000-4000-8000-000000000011'
               '&configuredLogicId=00000000-0000-4000-8000-000000000500')
WIDTHS = [(1440, 1000), (1024, 900), (390, 1400)]
RECORD = 'main .row-link, main .asset-select'
CHECK = """() => {
  const sides = ['Top', 'Right', 'Bottom', 'Left'];
  const shown = element => element.getClientRects().length > 0 && !element.closest('[hidden]');
  const framed = element => {
    const style = getComputedStyle(element);
    return sides.every(side => parseFloat(style[`border${side}Width`]) > 0 && style[`border${side}Style`] !== 'none');
  };
  const label = element => element.getAttribute('aria-label') || element.className;
  const problems = [];
  const frames = [...document.querySelectorAll('main .panel, main .split-browse, main .split-selected')]
    .filter(element => shown(element) && framed(element));
  for (const inner of frames) {
    const outer = frames.find(other => other !== inner && other.contains(inner));
    if (outer) problems.push(`"${label(inner)}" is a framed card inside the framed "${label(outer)}"`);
  }
  for (const block of document.querySelectorAll('main pre')) {
    if (!shown(block)) continue;
    const style = getComputedStyle(block);
    const widths = new Set(sides.map(side => style[`border${side}Width`]));
    if (widths.size !== 1) problems.push(`code block "${label(block)}" has a border on some sides only`);
  }
  return problems;
}"""


RUN_OPEN = 'main .execution-history-inspector .execution-detail'
STATE = """() => ({
  hash: location.hash,
  activityTab: document.querySelector('[id$="-tab-activity"]')?.getAttribute('aria-selected') ?? 'missing',
  historyRows: document.querySelectorAll('main .execution-history-row').length,
  inspectors: document.querySelectorAll('main .execution-history-inspector').length,
  notice: [...document.querySelectorAll('main .ui-notice, main .empty-state')].map(n => n.textContent.trim()).join(' | '),
})"""


def open_logic_activity(page):
    """A configuration's Activity tab, which opens its newest run beside the history."""
    page.locator('main .configuration-list .asset-select').first.click(timeout=3000)
    page.wait_for_timeout(700)
    page.get_by_role('tab', name='Activity').first.click(timeout=3000)


def wait_for_run(page):
    """The history loads, picks its newest run, and that run's details load: two requests after the tab opens."""
    try:
        page.wait_for_selector(RUN_OPEN, timeout=8000)
        return True
    except Exception:
        return False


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
        states = [(route, 'list') for route in ROUTES] + [(route, 'details') for route in ROUTES]
        states += [('logic', 'activity'), (RUN_HISTORY, 'history')]
        for route, state in states:
            page.goto(f'{BASE}/#{route}')
            page.wait_for_timeout(900)
            try:
                if state == 'details':
                    record = page.locator(RECORD).first
                    if record.count() == 0:
                        continue
                    record.click(timeout=2000)
                    page.wait_for_timeout(700)
                elif state == 'activity':
                    open_logic_activity(page)
            except Exception as error:  # A state that cannot be reached is a failure, not a pass.
                failures.append(f'{route} ({state})@{width}: could not open: {error}')
                continue
            where = f'{route.split("?")[0]} ({state})@{width}'
            if state in ('activity', 'history'):
                if not wait_for_run(page):
                    failures.append(f'{where}: no run opened beside the history, so its frames were not reviewed: '
                                    f'{json.dumps(page.evaluate(STATE))}')
                page.screenshot(path=str(OUT / f'{state}-{width}.png'))
            problems = page.evaluate(CHECK)
            report.append({'page': where, 'problems': problems})
            failures += [f'{where}: {problem}' for problem in problems]
        context.close()
    browser.close()

(OUT / 'frames.json').write_text(json.dumps(report, indent=2))
if failures:
    print('\n'.join(failures))
    sys.exit(1)
print(f'Frame review passed: {len(report)} page states')
