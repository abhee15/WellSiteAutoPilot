"""Spacing and indentation review for every page, against the mock server.

The checks are the ones a person notices by eye, made measurable:

* Under a panel header, everything lines up with the header's own text (the panel gutter), so a list, notice or
  table is never pushed in further than its heading. Icons count as content: the leftmost icon or text is measured.
* Every tabbed page leaves the same gap between its tab bar and its content, and every other page leaves the same gap
  below its title.
* A form that stacks two short fields in a card wide enough for both is listed for review. That one is a judgement
  (one column is the default), so it is reported, not failed.

Usage: audit-spacing.py OUT BEFORE_URL AFTER_URL. Only the AFTER build is checked. No provider, database or secret.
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
WIDTHS = [(1440, 1000), (390, 1400)]
GUTTER_TOLERANCE = 2
GAP_TOLERANCE = 4
# Rows and cards with their own box are measured by that box; toolbars lay out controls, so their first control counts.
CHECK = """() => {
  const shown = element => element.getClientRects().length > 0;
  const inset = [];
  // The leftmost thing a person sees in a block: its text and icons, or the edge of any card or control that has a
  // visible box of its own. A box that runs to the panel edge is a full-width row, so what is inside it is measured.
  const boxed = element => {
    const style = getComputedStyle(element);
    return parseFloat(style.borderLeftWidth) > 0 || style.backgroundColor !== 'rgba(0, 0, 0, 0)';
  };
  const leftmost = (root, panelLeft) => {
    let left = Infinity;
    const consider = rect => { if (rect && rect.width > 0) left = Math.min(left, rect.left); };
    const insideBox = node => {
      for (let element = node.nodeType === 3 ? node.parentElement : node.parentElement; element && element !== root.parentElement; element = element.parentElement) {
        if (shown(element) && boxed(element) && element.getBoundingClientRect().left > panelLeft + 1) return true;
      }
      return false;
    };
    const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT, {
      acceptNode: node => node.textContent.trim() && !node.parentElement.closest('[hidden], .visually-hidden, .empty-state')
        && getComputedStyle(node.parentElement).visibility !== 'hidden' && !insideBox(node) ? NodeFilter.FILTER_ACCEPT : NodeFilter.FILTER_REJECT });
    for (let node = walker.nextNode(); node; node = walker.nextNode()) {
      const range = document.createRange(); range.selectNodeContents(node); consider(range.getClientRects()[0]);
    }
    for (const element of [root, ...root.querySelectorAll('*')]) {
      if (!shown(element)) continue;
      if (element.matches('svg') && !insideBox(element)) consider(element.getBoundingClientRect());
      else if (boxed(element) && element.getBoundingClientRect().left > panelLeft + 1
               && !element.parentElement.closest('[hidden]') && !insideBox(element.parentElement ?? element)) consider(element.getBoundingClientRect());
    }
    return left === Infinity ? null : left;
  };
  const gutters = [];
  for (const panel of document.querySelectorAll('main .panel, main section')) {
    if (!shown(panel) || !boxed(panel) || panel.getBoundingClientRect().width < 300) continue;
    const head = panel.querySelector(':scope > .panel-header') || panel.querySelector(':scope > h2, :scope > h3');
    const title = head && (head.matches('h2, h3') ? head : head.querySelector('h2, h3'));
    // A heading kept for screen readers only is not part of the layout.
    if (!title || title.matches('.visually-hidden') || title.getBoundingClientRect().width < 2) continue;
    const range = document.createRange(); range.selectNodeContents(title);
    const titleLeft = range.getClientRects()[0].left;
    gutters.push([(panel.getAttribute('aria-label') || panel.className || 'section').toString().slice(0, 30),
                  Math.round(titleLeft - panel.getBoundingClientRect().left)]);
    for (const child of panel.children) {
      // Centred empty states (EmptyState, at any depth: their text is skipped above) and end-aligned toolbars are laid
      // out by their own rule.
      const childStyle = child === head || !shown(child) ? null : getComputedStyle(child);
      if (!childStyle || childStyle.textAlign === 'center' || ['flex-end', 'end', 'right'].includes(childStyle.justifyContent)) continue;
      const left = leftmost(child, panel.getBoundingClientRect().left);
      if (left === null) continue;
      if (Math.abs(left - titleLeft) > %(tolerance)d)
        inset.push((panel.getAttribute('aria-label') || panel.className).slice(0, 30) + ' > '
          + child.tagName.toLowerCase() + '.' + String(child.className).split(' ')[0] + ' is ' + Math.round(left - titleLeft) + 'px from the heading');
    }
  }
  // A details pane with no panel header (a record's own header sits inside it) still starts everything on the panel
  // gutter, measured from the inside of its border. A line outside the pane's content block lands on the card edge.
  const probe = document.createElement('div');
  probe.style.paddingLeft = 'var(--space-panel-inline)';
  document.body.append(probe);
  const gutter = parseFloat(getComputedStyle(probe).paddingLeft);
  probe.remove();
  for (const pane of document.querySelectorAll('main .split-selected')) {
    if (!shown(pane) || pane.querySelector(':scope > .panel-header') || pane.getBoundingClientRect().width < 300) continue;
    const edge = pane.getBoundingClientRect().left + parseFloat(getComputedStyle(pane).borderLeftWidth);
    for (const child of pane.children) {
      if (!shown(child) || child.matches('.visually-hidden, .split-back')) continue;
      const childStyle = getComputedStyle(child);
      if (childStyle.textAlign === 'center' || ['flex-end', 'end', 'right'].includes(childStyle.justifyContent)) continue;
      const left = leftmost(child, pane.getBoundingClientRect().left);
      if (left === null) continue;
      if (Math.abs(left - edge - gutter) > %(tolerance)d)
        inset.push((pane.getAttribute('aria-label') || pane.className).slice(0, 30) + ' > ' + child.tagName.toLowerCase()
          + '.' + String(child.className).split(' ')[0] + ' is ' + Math.round(left - edge) + 'px from the pane edge, not the ' + Math.round(gutter) + 'px gutter');
    }
  }
  const main = document.querySelector('main');
  const bar = [...main.querySelectorAll('.tab-bar')].find(shown);
  const title = document.querySelector('.page-header') || main.querySelector('h1');
  const anchor = bar || title;
  // The first thing below the title or tab bar: a card or panel, or a bare label or control.
  const below = anchor.getBoundingClientRect().bottom + 1;
  const tops = [...main.querySelectorAll('*')].filter(element => shown(element) && element.getBoundingClientRect().top >= below
      && ((boxed(element) && element.getBoundingClientRect().width > 120) || element.matches('label, h2, select, input, table')))
    .map(element => element.getBoundingClientRect().top);
  const gap = tops.length ? Math.round(Math.min(...tops) - anchor.getBoundingClientRect().bottom) : null;
  const stacked = [];
  for (const form of main.querySelectorAll('form, .panel')) {
    if (!shown(form)) continue;
    const fields = [...form.querySelectorAll(':scope > .ui-field, :scope > label')].filter(shown)
      .filter(field => field.querySelector('input:not([type=checkbox]):not([type=radio]), select') && !field.querySelector('textarea'));
    if (fields.length < 2) continue;
    const a = fields[0].getBoundingClientRect(), b = fields[1].getBoundingClientRect();
    const room = form.getBoundingClientRect().width;
    if (Math.abs(a.left - b.left) < 2 && b.top > a.bottom - 1 && room >= 2 * 15 * parseFloat(getComputedStyle(document.documentElement).fontSize))
      stacked.push((form.getAttribute('aria-label') || form.className || 'form').toString().slice(0, 30));
  }
  return { inset, gap, tabs: Boolean(bar), stacked, gutters };
}""" % {'tolerance': GUTTER_TOLERANCE}

failures = []
review = []
gaps = {}
gutters = []
READ_ONLY_ROUTES = ['connections']
RECORD = 'main .row-link, main .asset-select, main .connection-row'


def open_first_record(page):
    record = page.locator(RECORD).first
    if record.count() == 0 or not record.is_visible():
        return False
    record.click(timeout=2000)
    page.wait_for_timeout(600)
    return True


with sync_playwright() as p:
    options = {'headless': True}
    if os.environ.get('CHROMIUM_PATH'):
        options.update(executable_path=os.environ['CHROMIUM_PATH'], args=['--no-sandbox'])
    browser = p.chromium.launch(**options)
    for width, height in WIDTHS:
        page = browser.new_page(viewport={'width': width, 'height': height}, timezone_id='America/Chicago',
                                reduced_motion='reduce')
        page.context.add_cookies([{'name': 'persona', 'value': 'Admin', 'url': BASE}])
        for route in ROUTES:
            page.goto(f'{BASE}/#{route}', wait_until='networkidle')
            page.reload(wait_until='networkidle')
            page.get_by_role('heading', level=1).wait_for()
            page.wait_for_timeout(500)
            result = page.evaluate(CHECK)
            name = f'{route}@{width}'
            for line in result['inset']:
                failures.append(f'{name}: {line}')
            if result['gap'] is not None:
                gaps[name] = (result['tabs'], result['gap'])
            gutters.extend((name, label, size) for label, size in result['gutters'])
            for form in result['stacked']:
                review.append(f'{name}: {form}')
            # The first record's details: its pane has no panel header, so only the gutter check applies.
            if open_first_record(page):
                failures.extend(f'{name} (details): {line}' for line in page.evaluate(CHECK)['inset'])
        page.close()
        # The preview's own user may read connections but not change them (a custom role; no built-in role is read-only
        # there), which puts a note in the details pane instead of Save.
        page = browser.new_page(viewport={'width': width, 'height': height}, timezone_id='America/Chicago',
                                reduced_motion='reduce')
        for route in READ_ONLY_ROUTES:
            page.goto(f'{BASE}/#{route}', wait_until='networkidle')
            page.get_by_role('heading', level=1).wait_for()
            page.wait_for_timeout(500)
            failures.extend(f'{route}@{width} (read only): {line}' for line in page.evaluate(CHECK)['inset'])
            if open_first_record(page):
                failures.extend(f'{route}@{width} (read only, details): {line}' for line in page.evaluate(CHECK)['inset'])
        page.close()
    browser.close()

# Every panel heading sits the same distance from its panel's edge.
if gutters:
    standard = max({size for _, _, size in gutters}, key=[size for _, _, size in gutters].count)
    for name, label, size in gutters:
        if abs(size - standard) > GUTTER_TOLERANCE:
            failures.append(f'{name}: {label} heading is {size}px from the panel edge, other panels use {standard}px')

for tabs in (True, False):
    values = {name: gap for name, (is_tabs, gap) in gaps.items() if is_tabs == tabs}
    if values:
        # The most common gap is the page standard; any page that differs is the outlier.
        standard = max(set(values.values()), key=list(values.values()).count)
        for name, gap in values.items():
            if abs(gap - standard) > GAP_TOLERANCE:
                kind = 'tab bar' if tabs else 'page title'
                failures.append(f'{name}: {gap}px below the {kind}, other pages leave {standard}px')

(OUT / 'spacing-audit.json').write_text(json.dumps({'failures': failures, 'review': sorted(set(review))}, indent=2) + '\n')
for line in sorted(set(review)):
    print('review (stacked short fields in a wide card):', line)
if failures:
    raise SystemExit('Spacing review failed:\n' + '\n'.join(failures))
print(f'Spacing review passed: {len(ROUTES)} pages at {len(WIDTHS)} widths')
