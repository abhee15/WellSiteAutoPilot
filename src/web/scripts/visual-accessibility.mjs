import { Buffer } from 'node:buffer';
import { readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { delay, root, startVisualBrowser } from './lib/visual-browser.mjs';

// Runs axe-core in a real browser against the visual pages. jsdom cannot compute colour or layout, so the checks it
// has to skip (colour contrast, landmark regions, hidden-by-layout content) are enforced here instead.
// Add a page or state to `cases` to put it under the gate. Do not turn a rule off to get green: fix the markup or
// token, or add a narrow, explained entry to `knownViolations`.
const cases = [
    ['run-history', '?nav=expanded', 1440],
    ['run-history', '?mode=list', 390],
    ['adapter-operations', '?nav=expanded', 1440],
    ['adapter-operations', '?mode=examples', 390],
    ['operator-review', '', 1440],
    ['operator-review', '', 901],
    ['operator-review', '?page=overview', 390],
    ['schedules', '', 390],
    ['schedules', '', 820],
    ['schedules', '', 1440],
    ['operator-review', '?page=overview', 820],
    ['operator-review', '?page=overview', 1440],
    ['module-panel', '', 390],
    ['module-panel', '', 1440],
    ...['runs', 'access', 'roles', 'asset-types', 'modules'].flatMap((name) =>
        [390, 820, 1440].map((width) => ['record-tables', `?page=${name}`, width]),
    ),
    ...['runs', 'modules'].flatMap((name) =>
        [390, 1440].map((width) => ['record-tables', `?page=${name}&open=1`, width]),
    ),
    ['shared-forms', '', 1440],
    ['shared-forms', '', 390],
    ['guided-authoring', '', 1440],
    ['guided-authoring', '', 768],
    ['guided-authoring', '', 390],
    ['guided-authoring', '?view=surface-cards', 1440],
    ['guided-authoring', '?view=surface-cards', 768],
    ['phone-nav', '', 390],
    ['phone-nav', '?open=1', 320],
    ['phone-nav', '?open=1', 390],
    ['phone-nav', '', 1440],
    // Large screens: [page, query, width, height]. The height matters, because the interface scales by the smaller side.
    ['operator-review', '?page=overview', 1920, 950],
    ['operator-review', '?page=overview', 2560, 1330],
    ['operator-review', '?page=overview', 3840, 2050],
    ['operator-review', '?page=overview', 5120, 1330],
    ['operator-review', '', 2560, 1330],
    ['operator-review', '', 3840, 2050],
    ['record-tables', '?page=runs&open=1', 2560, 1330],
    ['schedules', '', 3440, 1330],
];
/** The interface is the reader's own size up to 1920 x 1080 and grows to one and a half times that at 3840 x 2160. */
const largeScreenCheck = `(() => {
  const root = parseFloat(getComputedStyle(document.documentElement).fontSize);
  const expected = Math.min(24, Math.max(16, 8 + Math.min(innerWidth * 0.004167, innerHeight * 0.007407)));
  const failures = [];
  if (Math.abs(root - expected) > 0.1) failures.push('text size ' + root + 'px, expected ' + expected.toFixed(2));
  if (document.documentElement.scrollWidth > innerWidth) failures.push('the page scrolls sideways');
  const shown = element => element.getClientRects().length > 0;
  const content = document.querySelector('.content');
  const style = getComputedStyle(content);
  const start = content.getBoundingClientRect().left + parseFloat(style.paddingLeft);
  const end = content.getBoundingClientRect().right - parseFloat(style.paddingRight);
  const limit = 120 * root;
  // Every part of the page uses the room it has, up to the maximum, and sits in the middle of it. A scrollbar
  // gutter narrows the body, hence the tolerance.
  for (const part of document.querySelectorAll('.content > .page-header, .page-body > *')) {
    if (!shown(part) || ['absolute', 'fixed'].includes(getComputedStyle(part).position)) continue;
    const box = part.getBoundingClientRect();
    const name = part.className || part.tagName;
    if (box.width > limit + 1) failures.push(name + ' is wider than the page maximum');
    if (box.width < Math.min(limit, end - start) - 24) failures.push(name + ' is only ' + Math.round(box.width) + 'px wide');
    if (Math.abs((box.left - start) - (end - box.right)) > 24) failures.push(name + ' is off centre');
  }
  // A part that is narrower by its own rule starts where the page column starts; it is not centred on its own.
  const body = document.querySelector('.page-body');
  const probe = body.appendChild(document.createElement('div'));
  probe.style.cssText = 'max-inline-size: 20rem; block-size: 1px';
  const bodyBox = body.getBoundingClientRect();
  const bodyStyle = getComputedStyle(body);
  const inner = body.clientWidth - parseFloat(bodyStyle.paddingLeft) - parseFloat(bodyStyle.paddingRight);
  const column = bodyBox.left + parseFloat(bodyStyle.paddingLeft) + Math.max(0, (inner - limit) / 2);
  const offset = probe.getBoundingClientRect().left - column;
  probe.remove();
  if (Math.abs(offset) > 1) failures.push('a narrow part starts ' + Math.round(offset) + 'px from the page column');
  const attention = document.querySelector('.overview-decisions');
  const latest = document.querySelector('.overview-failures');
  if (document.querySelector('.overview-workspace')) {
    if (!attention || !latest) failures.push('overview panels missing');
    else if (latest.getBoundingClientRect().left < attention.getBoundingClientRect().right)
      failures.push('overview panels are not side by side');
  }
  const panes = document.querySelector('.operations-layout[data-has-selection="true"] > .split-panes');
  if (panes) {
    const [list, detail] = [...panes.children].map(pane => pane.getBoundingClientRect().width);
    if (list <= detail) failures.push('the runs table is narrower than the open run');
  }
  return failures;
})()`;
/**
 * Rules that cannot be judged on these pages. heading-order: each page renders one component without the heading
 * that frames it in the real application (for example a panel's h3 with no h2 above it), so the order is an
 * artifact of the fixture. record-tables and phone-nav frame whole pages under an h1, so every rule applies there.
 */
const fixtureRules = { 'heading-order': { enabled: false } };
/** `${page}${query}@${width}` -> { rule, reason }[] for violations that are understood and tracked, never for new ones. */
const knownViolations = {};

/**
 * Text that names a record must keep a readable box. A grid or table can squeeze it to one letter per line without
 * any axe violation or page overflow, so it is measured. An empty match fails too: the check must see the text.
 */
const readableText = {
    schedules: '.schedules-table td:first-child .action-link > span',
    'operator-review?page=overview': '.attention-asset, .attention-what',
};
const minimumTextWidth = 80;
const maximumTextLines = 4;

/** Panes that must hold their own content: an unbroken value can push controls out of view without page overflow. */
const containedPanels = {
    'module-panel': '.module-panel',
};

/** Record tables stack when narrow, so no column or row action sits off screen behind a sideways scroll. */
const fittingTables = new Set(['record-tables', 'schedules', 'operator-review']);

/**
 * Under a Windows contrast theme (emulated forced colors) fills and gradients are replaced, so each selected item
 * must still differ from its neighbours: by an outline, or for a tab by the colour of its bottom border.
 */
const forcedColorsCheck = `(async () => {
  await new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done)));
  const shown = element => element.getClientRects().length > 0;
  const selected = [...document.querySelectorAll(
    '[data-selected="true"], [aria-current]:not([aria-current="false"], .tab-strip-item), [aria-pressed="true"], ' +
    '.configuration-group[data-holds-selection="true"], .filter-toolbar-toggle[aria-expanded="true"]',
  )].filter(shown);
  const failures = selected.filter(element => getComputedStyle(element).outlineStyle === 'none')
    .map(element => 'no selection outline: ' + element.outerHTML.slice(0, 120));
  const isCurrent = tab => tab.matches('[aria-current="page"], [aria-selected="true"]');
  let tabs = 0;
  for (const strip of document.querySelectorAll('.tab-strip')) {
    const items = [...strip.querySelectorAll('.tab-strip-item')].filter(shown);
    const colour = tab => getComputedStyle(tab).borderBottomColor;
    for (const current of items.filter(isCurrent)) {
      tabs += 1;
      if (items.some(other => !isCurrent(other) && colour(other) === colour(current)))
        failures.push('selected tab looks like the others: ' + current.textContent.trim());
    }
  }
  return { checked: selected.length, tabs, failures };
})()`;
const forcedColorsSeen = { checked: 0, tabs: 0 };

const output = join(root, 'artifacts', 'visual-accessibility');
const session = await startVisualBrowser(output);
const { channel } = session;
const axeSource = readFileSync(join(root, 'node_modules', 'axe-core', 'axe.min.js'), 'utf8');
const problems = [];
const report = [];

async function evaluate(expression) {
    const result = await channel.send('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: true });
    if (result.exceptionDetails)
        throw new Error(result.exceptionDetails.exception?.description ?? 'Page script failed');
    return result.result?.value;
}

async function settled() {
    // The pages fetch mocked data and render asynchronously; wait until the text stops changing.
    let previous = -1;
    let stable = 0;
    for (let attempts = 0; attempts < 60 && stable < 3; attempts += 1) {
        await delay(250);
        const length = await evaluate('document.body.innerText.length');
        stable = length === previous && length > 0 ? stable + 1 : 0;
        previous = length;
    }
    if (stable < 3) throw new Error('The page never finished rendering');
}

try {
    for (const [page, query, width, height] of cases) {
        const key = `${page}${query}@${width}${height ? `x${height}` : ''}`;
        await channel.send('Emulation.setDeviceMetricsOverride', {
            width,
            height: height ?? 900,
            deviceScaleFactor: 1,
            mobile: false,
        });
        await channel.send('Page.navigate', { url: `${session.origin}/tests/visual/${page}.html${query}` });
        try {
            await settled();
        } catch (error) {
            problems.push(`${key}: ${error.message}`);
            continue;
        }
        if (page === 'guided-authoring' && query === '?view=surface-cards') {
            const plot = await evaluate(`(() => {
        const canvas = document.querySelector('.guided-surface-card canvas');
        if (!canvas || document.documentElement.scrollWidth > innerWidth) return false;
        return canvas.getContext('2d').getImageData(0, 0, canvas.width, canvas.height)
          .data.some((value, index) => index % 4 === 3 && value > 0);
      })()`);
            if (!plot) problems.push(`${key}: stored surface card chart is empty or overflows the page`);
        } else if (page === 'guided-authoring') {
            const layout = await evaluate(`(() => {
        const visible = selector => Boolean(document.querySelector(selector)?.getClientRects().length);
        return {
          review: visible('.guided-authoring-review'),
          evidence: [...document.querySelectorAll('td')].some(cell => cell.textContent === 'LOW_FILLAGE' && cell.getClientRects().length),
          approval: visible('.guided-authoring-approval'),
          overflow: document.documentElement.scrollWidth > innerWidth,
          navLabels: [...document.querySelectorAll('.navigation .nav-label')].every(label => {
            const range = document.createRange();
            range.selectNodeContents(label);
            return range.getClientRects().length === (innerWidth < 768 ? 0 : 1);
          }),
        };
      })()`);
            if (!layout.review || !layout.evidence || !layout.approval || layout.overflow || !layout.navLabels) {
                problems.push(`${key}: unexpected authoring layout ${JSON.stringify(layout)}`);
            }
        }
        if (page === 'record-tables' && query === '?page=runs') {
            // The group heading names the connection once; a row that repeats it after an asset name is the regression.
            const repeated = await evaluate(`(() => {
        const headings = [...document.querySelectorAll('.run-group-heading > span:first-child')].map(span => span.textContent);
        const labels = [...document.querySelectorAll('.row-link strong')].map(cell => cell.textContent);
        if (!headings.length || !labels.length) return ['no grouped runs rendered'];
        return labels.filter(label => headings.some(heading => heading && label.includes(heading)));
      })()`);
            if (!Array.isArray(repeated) || repeated.length)
                problems.push(`${key}: asset names repeat the group's connection ${JSON.stringify(repeated)}`);
            await evaluate('document.fonts.ready');
            const screenshot = await channel.send('Page.captureScreenshot', { format: 'png' });
            writeFileSync(join(output, `runs-${width}.png`), Buffer.from(screenshot.data, 'base64'));
        }
        if (page === 'guided-authoring') {
            await evaluate('document.fonts.ready');
            const screenshot = await channel.send('Page.captureScreenshot', { format: 'png' });
            const view = query.split('=')[1] ?? 'review';
            writeFileSync(
                join(output, `guided-authoring-${view}-${width}.png`),
                Buffer.from(screenshot.data, 'base64'),
            );
        }
        const selector = readableText[`${page}${query}`];
        if (selector) {
            const squeezed = await evaluate(`(() => {
        const found = [...document.querySelectorAll(${JSON.stringify(selector)})];
        if (!found.length) return ['nothing matched'];
        return found.flatMap(element => {
          const box = element.getBoundingClientRect();
          const lines = box.height / parseFloat(getComputedStyle(element).lineHeight);
          return box.width >= ${minimumTextWidth} && lines <= ${maximumTextLines + 0.5} ? []
            : [element.textContent.trim() + ' is ' + Math.round(box.width) + 'px wide, ' + Math.round(lines) + ' lines'];
        });
      })()`);
            if (squeezed.length) problems.push(`${key}: unreadable text: ${squeezed.join('; ')}`);
        }
        if (`${page}${query}@${width}` === 'operator-review?page=overview@1440') {
            // Related values line up down the attention list, whether or not a row offers an action.
            const columns = await evaluate(`['.attention-what', '.attention-notes'].map(selector => new Set(
        [...document.querySelectorAll(selector)].map(element => Math.round(element.getBoundingClientRect().left))).size)`);
            if (columns.some((count) => count !== 1))
                problems.push(`${key}: attention columns do not line up ${JSON.stringify(columns)}`);
        }
        if (page === 'operator-review' && query === '?page=overview' && width === 390) {
            // On a phone the text has the whole row; the action sits under it instead of squeezing it.
            const narrow = await evaluate(`[...document.querySelectorAll('.attention-row')].filter(row => {
        const text = row.querySelector('.attention-what').getBoundingClientRect().width;
        return text < row.getBoundingClientRect().width - 1;
      }).length`);
            if (narrow) problems.push(`${key}: ${narrow} attention row(s) share their text width with the action`);
        }
        // A required mark belongs on the line of its label text; a page rule once dropped it underneath.
        const stranded = await evaluate(`[...document.querySelectorAll('.ui-field-mark-required')].filter(mark => {
        const text = mark.previousSibling;
        if (!text || text.nodeType !== 3) return false;
        const range = document.createRange();
        range.selectNodeContents(text);
        const lines = range.getClientRects();
        return lines.length > 0 && mark.getBoundingClientRect().top >= lines[lines.length - 1].bottom - 1;
      }).length`);
        if (stranded) problems.push(`${key}: ${stranded} required mark(s) are not on the line of their label`);
        const container = containedPanels[page];
        if (container) {
            const spill = await evaluate(`(() => {
        const panel = document.querySelector(${JSON.stringify(container)});
        if (!panel) return 'nothing matched';
        const edge = Math.min(panel.getBoundingClientRect().right, document.documentElement.clientWidth);
        const widest = Math.max(...[...panel.querySelectorAll('*')].map(element => element.getBoundingClientRect().right));
        return widest <= edge + 1 ? '' : 'content ends ' + Math.round(widest - edge) + 'px past the pane';
      })()`);
            if (spill) problems.push(`${key}: ${spill}`);
        }
        if (fittingTables.has(page) && query !== '?page=overview' && !query.includes('open=1')) {
            const wide = await evaluate(`(() => {
        const found = [...document.querySelectorAll('.table-wrap')].filter(element => element.getClientRects().length);
        if (!found.length || !document.querySelector('.table-wrap tbody td')) return 'nothing matched';
        return found.filter(element => element.scrollWidth > element.clientWidth + 1)
          .map(element => 'table needs ' + element.scrollWidth + 'px in ' + element.clientWidth + 'px').join('; ');
      })()`);
            if (wide) problems.push(`${key}: ${wide}`);
        }
        if (page === 'phone-nav') {
            // Every destination has a visible label: in the open drawer on phones, in the side panel otherwise.
            const shown = width >= 768 || query === '?open=1';
            const navigation = await evaluate(`(() => {
        const seen = element => {
          const box = element.getBoundingClientRect();
          return box.width > 0 && box.height > 0 && box.left >= 0 && box.right <= innerWidth;
        };
        const labels = [...document.querySelectorAll('.navigation .nav-label, .navigation .nav-group-label')];
        return {
          labels: labels.length,
          visible: labels.filter(seen).length,
          menu: [...document.querySelectorAll('.nav-bar button')].some(seen),
          overflow: document.documentElement.scrollWidth > innerWidth,
        };
      })()`);
            // Nine destinations under three group headings.
            const expected = shown ? 12 : 0;
            if (
                navigation.labels !== 12 ||
                navigation.visible !== expected ||
                navigation.menu !== width < 768 ||
                navigation.overflow
            )
                problems.push(`${key}: unexpected navigation ${JSON.stringify(navigation)}`);
            const screenshot = await channel.send('Page.captureScreenshot', { format: 'png' });
            writeFileSync(
                join(output, `phone-nav-${query ? 'open' : 'closed'}-${width}.png`),
                Buffer.from(screenshot.data, 'base64'),
            );
        }
        if (height) {
            const failures = await evaluate(largeScreenCheck);
            if (failures.length) problems.push(`${key} (large screens): ${failures.slice(0, 5).join(' | ')}`);
            const screenshot = await channel.send('Page.captureScreenshot', { format: 'png' });
            writeFileSync(
                join(output, `large-${page}${query.replace(/\W+/g, '-')}-${width}.png`),
                Buffer.from(screenshot.data, 'base64'),
            );
        }
        await evaluate(axeSource);
        const violations =
            await evaluate(`axe.run(document, { resultTypes: ['violations'], rules: ${JSON.stringify(['record-tables', 'phone-nav'].includes(page) ? {} : fixtureRules)} }).then(result =>
      result.violations.map(v => ({ id: v.id, impact: v.impact, help: v.help, nodes: v.nodes.map(n => ({ target: n.target.join(' '), summary: n.failureSummary })) })))`);
        const allowed = new Set((knownViolations[key] ?? []).map((item) => item.rule));
        for (const violation of violations) {
            report.push({ key, ...violation });
            if (allowed.has(violation.id)) continue;
            problems.push(
                `${key}: ${violation.id} (${violation.impact}) ${violation.help}\n` +
                    violation.nodes
                        .slice(0, 5)
                        .map((node) => `    ${node.target}\n      ${node.summary.replace(/\n/g, ' ')}`)
                        .join('\n') +
                    (violation.nodes.length > 5 ? `\n    ... and ${violation.nodes.length - 5} more` : ''),
            );
        }
        if (width === 390 || width === 1440) {
            // The other themes only change colours, so they are judged on colour contrast, in place.
            for (const theme of ['dark', 'contrast']) {
                const found = await evaluate(`(async () => {
        document.documentElement.dataset.theme = ${JSON.stringify(theme)};
        await new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done)));
        const result = await axe.run(document, { runOnly: { type: 'rule', values: ['color-contrast'] } });
        return result.violations.flatMap(v => v.nodes.map(node => node.target.join(' ') + ': ' + node.failureSummary.split('\\n').join(' ')));
      })()`);
                const image = await channel.send('Page.captureScreenshot', { format: 'png' });
                writeFileSync(
                    join(output, `theme-${theme}-${page}${query.replace(/\W+/g, '-')}-${width}.png`),
                    Buffer.from(image.data, 'base64'),
                );
                if (found?.length) problems.push(`${key} (${theme}): colour contrast ${found.slice(0, 5).join(' | ')}`);
            }
            await evaluate('delete document.documentElement.dataset.theme');
            await channel.send('Emulation.setEmulatedMedia', {
                features: [{ name: 'forced-colors', value: 'active' }],
            });
            const forced = await evaluate(forcedColorsCheck);
            const image = await channel.send('Page.captureScreenshot', { format: 'png' });
            writeFileSync(
                join(output, `forced-colors-${page}${query.replace(/\W+/g, '-')}-${width}.png`),
                Buffer.from(image.data, 'base64'),
            );
            await channel.send('Emulation.setEmulatedMedia', { features: [] });
            forcedColorsSeen.checked += forced.checked;
            forcedColorsSeen.tabs += forced.tabs;
            if (forced.failures.length)
                problems.push(`${key} (forced colors): ${forced.failures.slice(0, 5).join(' | ')}`);
        }
        console.log(`${key}: ${violations.length} violation group(s)`);
    }
    // A check that matched nothing proves nothing.
    if (!forcedColorsSeen.checked || !forcedColorsSeen.tabs)
        problems.push(`forced colors: no selected item or tab was checked ${JSON.stringify(forcedColorsSeen)}`);
    console.log('forced colors:', JSON.stringify(forcedColorsSeen));
} finally {
    writeFileSync(join(output, 'report.json'), JSON.stringify(report, null, 2));
    await session.close();
}

if (problems.length) {
    console.error('Accessibility checks failed in a real browser:\n' + problems.map((item) => '- ' + item).join('\n'));
    process.exitCode = 1;
} else {
    console.log('Real-browser accessibility checks passed for', cases.length, 'page states.');
}
