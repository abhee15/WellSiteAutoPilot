import { test } from 'node:test';
import { isStylePart, oneLine, readStylesheet } from './lib/stylesheet.mjs';
import assert from 'node:assert/strict';
import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative } from 'node:path';
import { fileURLToPath } from 'node:url';
import ts from 'typescript';

// Guards for the shared building blocks. Each one names the component to use instead, so a new screen that
// reaches for its own markup fails here with a pointer to the right place, rather than drifting from the rest.
// fileURLToPath, not URL.pathname: on Windows the pathname is "/D:/...", which is not a usable path.
const root = fileURLToPath(new URL('../src/', import.meta.url));
function walk(dir) {
  return readdirSync(dir).flatMap(name => {
    const path = join(dir, name);
    return statSync(path).isDirectory() ? (name === 'generated' ? [] : walk(path)) : [path];
  });
}
// The parts of styles.css are read through it, so every check sees one sheet.
const files = walk(root).filter(path => /\.(tsx|ts|css)$/.test(path) && !isStylePart(path));
const source = readStylesheet;
const rel = path => relative(root, path).replaceAll('\\', '/');
const code = files.filter(path => /\.tsx?$/.test(path) && !path.endsWith('localization.ts'));

function offenders(pattern, { except = [] } = {}) {
  return files.filter(path => !except.includes(rel(path)) && pattern.test(source(path))).map(rel);
}

test('navigation actions use ActionLink rather than raw button classes or compact Assets toolbar links', () => {
  assert.deepEqual(offenders(/<a\b[^>]*className=["'][^"']*\b(?:primary-button|secondary-button)\b/,
    { except: ['components/ActionButton.tsx'] }), []);
  const assets = source(join(root, 'views/AssetsPage.tsx'));
  assert.doesNotMatch(assets, /className="action-link"/,
    'Assets toolbar navigation belongs to ActionLink so it matches adjacent ActionButton controls');
});

test('states are shown with components/Status, never with ad-hoc pills or colour classes', () => {
  assert.deepEqual(offenders(/StatusPill|status-pill|health-state|\bstatus-(good|bad|warn|ok)\b/), []);
});

test('icon-only actions are ActionButton (iconOnly), not a second icon-button component', () => {
  assert.deepEqual(offenders(/\bIconButton\b|\bicon-button\b|execution-inspect-button/), []);
});

test('search boxes are SearchInput, so they look, size and clear the same everywhere', () => {
  assert.deepEqual(offenders(/<input[^>]*type=["']search["']/, { except: ['components/SearchInput.tsx'] }), []);
});

test('panel and page headers carry no eyebrow or subtitle; only detail panes label themselves', () => {
  assert.deepEqual(offenders(/className=["']eyebrow["']/, { except: ['views/AuditEventPanel.tsx', 'views/AssetDetail.tsx'] }), []);
  assert.deepEqual(offenders(/page-description/), []);
});

test('no browser dialogs: alert, confirm and prompt block the page and cannot be styled or tested', () => {
  assert.deepEqual(code.filter(path => /\b(window\.)?(alert|confirm|prompt)\(/.test(source(path))).map(rel), []);
});

test('no raw HTML injection', () => {
  assert.deepEqual(offenders(/dangerouslySetInnerHTML/), []);
});

test('user-facing text goes through t(): no hard-coded sentence in a button or heading', () => {
  const literal = /<(button|h1|h2|h3)\b[^>]*>\s*[A-Z][a-z]+(?: [a-z]+){1,}\s*<\//;
  const found = code.filter(path => literal.test(source(path))).map(rel);
  assert.deepEqual(found, []);
});

test('every stat/summary heading and table header on a shared page is a message key, not a literal (spot check)', () => {
  const overview = source(join(root, 'views/OverviewPage.tsx'));
  assert.ok(!/<SummaryCard[^>]*label="/.test(overview));
});

test('split layouts share space by ratio and give each pane the window height', () => {
  const css = source(join(root, 'views/splitLayout.css'));
  const base = css.match(/^\.split-panes \{[^}]*\}/m)?.[0] ?? '';
  assert.match(base, /\d+fr\)/, 'the list/details columns of .split-panes must be fr ratios, so wide windows are filled');
  assert.doesNotMatch(base, /layout-panel-max|\d+px/, 'do not cap the list column at a fixed width: use ratios');
  assert.match(css, /@media \(width > 56\.25em\) \{\s*\.split-panes \{\s*height:/,
    'each pane gets the window height and scrolls on its own, so the open details stay in view');
});

test('every list and detail page uses the same 2:3 columns, and an empty details pane is still a card', () => {
  const columns = /grid-template-columns: minmax\(var\(--layout-panel-min\), 2fr\) minmax\(0, 3fr\)/;
  for (const [file, selector] of [['views/splitLayout.css', '.split-panes'], ['views/connections.css', '.connections-layout']]) {
    const rule = source(join(root, file)).match(new RegExp(`^\\${selector} \\{[^}]*\\}`, 'm'))?.[0] ?? '';
    assert.match(rule, columns, `${selector} must give the list two parts and the details three`);
  }
  assert.match(source(join(root, 'views/splitLayout.css')),
    /\.split-layout:not\(\.split-shared\) > \.split-panes > \.split-selected \{ background: var\(--color-surface-panel\)/);
});

test('a pane draws one frame: a list and details inside another card share it, never a card inside a card', () => {
  // A descendant selector once framed every details pane under a list page, so a run history inside a configuration's
  // card drew a second card whose edges stopped short of the first. Pane frames take child combinators and skip
  // .split-shared; a nested history or the Activity list is .split-shared, and its panes are never .panel.
  const unscoped = css => [...css.replace(/\/\*[\s\S]*?\*\//g, '').matchAll(/([^{}]+)\{([^{}]*)\}/g)]
    .filter(([, , body]) => /(?:^|;)\s*border(?:-radius)?\s*:/.test(body))
    .flatMap(([, selectors]) => selectors.split(',').map(selector => selector.trim()))
    .filter(selector => /\.split-(?:selected|browse)$/.test(selector))
    .filter(selector => !/:not\(\.split-shared\) > \.split-panes > \.split-(?:selected|browse)$/.test(selector));
  assert.deepEqual(unscoped(source(join(root, 'views/splitLayout.css'))), []);
  assert.deepEqual(unscoped('.runs-layout:not(.activity-layout) .split-selected { border: 1px solid; }'),
    ['.runs-layout:not(.activity-layout) .split-selected'], 'the guard sees the old descendant rule');
  assert.deepEqual(unscoped('.split-layout:not(.split-shared) > .split-panes > .split-selected { border: 1px solid; }'), []);
  for (const file of ['views/ExecutionHistory.tsx', 'views/ActivityPage.tsx']) {
    const page = source(join(root, file));
    assert.match(page, /split-layout runs-layout split-shared/, `${file} sits inside a card, so its panes share it`);
    assert.doesNotMatch(page, /['"]panel split-(?:browse|selected)\b/, `${file}: a shared pane is not a .panel`);
  }
});

test('preformatted text is CodeBlock: one look from codeBlock.css, no page class and no raw <pre>', () => {
  // Seven pages each styled their own <pre>; the run output kept a class from an old wrapper and showed a border along
  // its top edge only. CodeBlock takes no className, so a page cannot give one block a look the others lack.
  assert.deepEqual(offenders(/<pre\b/, { except: ['components/CodeBlock.tsx'] }).filter(path => path.endsWith('.tsx')), [],
    'Use <CodeBlock label=...> from components/CodeBlock instead of <pre>');
  assert.deepEqual(code.filter(path => /<CodeBlock\b[^>]*\bclassName=/.test(source(path))).map(rel), [],
    'CodeBlock owns its look; place it with the container, not a class');
  assert.match(source(join(root, 'components/CodeBlock.tsx')), /className="code-block"/);
  assert.match('<pre className="x">', /<pre\b/);
  assert.doesNotMatch('<CodeBlock label="x">', /<pre\b/);
});

test('sections load their code on demand, while the styles stay one sheet in a fixed order', () => {
  const app = source(join(root, 'App.tsx'));
  const eager = [...app.matchAll(/^import \{[^}]*\} from '\.\/views\/(\w+)';/gm)].map(match => match[1]);
  // The shell needs these at once: the landing page and the snapshot it reads.
  assert.deepEqual(eager.filter(name => /Page|Workspace/.test(name) && !['OverviewPage', 'workspaceSnapshot'].includes(name)), [],
    'load a section with lazySection(), so the first screen does not wait for it');
  assert.match(source(join(root, '../vite.config.ts')), /cssCodeSplit: false/,
    'per-section style sheets would arrive in visiting order, and order settles ties between rules');
});

test('a detail card is white and the boxes inside it carry the tint, as on the Activity details', () => {
  const styles = source(join(root, 'styles.css'));
  const card = styles.match(/^\.execution-detail \{[^}]*\}/m)?.[0] ?? '';
  assert.match(card, /background: var\(--color-surface-panel\)/, 'the run/decision/logic detail card is a panel surface');
  const summary = source(join(root, 'views/executionSummary.css'));
  assert.match(summary.match(/^\.run-input \{[^}]*\}/m)?.[0] ?? '', /background: var\(--color-surface-detail\)/,
    'a box inside a detail card uses the tinted detail surface, not the card colour');
});

test('every search box says what to type, so none is left empty', () => {
  const bare = [];
  for (const path of code) {
    const text = source(path);
    for (const match of text.matchAll(/<SearchInput\b[\s\S]*?\/>/g)) {
      if (!/placeholder=/.test(match[0])) bare.push(`${rel(path)}:${text.slice(0, match.index).split('\n').length}`);
    }
  }
  assert.deepEqual(bare, [], 'Give the SearchInput a placeholder (a short example or what it searches: "Role name or key…")');
});

test('buttons are not restyled by where they sit: use ActionButton, not a container-specific button rule', () => {
  // No exceptions: the filter panel's own button rule (it gave Save and Delete a full-width, input-like look) is gone.
  const allowed = new Set();
  const styles = source(join(root, 'styles.css'));
  const found = [...styles.matchAll(/^\s*(\.[\w-]+ button)(?::[\w-]+(?:\([^)]*\))*)*\s*[{,]/gm)].map(match => match[1]);
  const offenders = [...new Set(found)].filter(selector => !allowed.has(selector));
  assert.deepEqual(offenders, [],
    'A rule like ".some-container button { ... }" gives one screen its own button look; use <ActionButton> (or the shared button classes)');
});

test('panels reuse the shared header action slot instead of screen-specific wrappers', () => {
  const examples = [
    'views/ConnectionsPage.tsx',
    'views/RoleCatalogPage.tsx',
    'views/GrantAdministrationPage.tsx',
    'views/OverviewPage.tsx',
  ];
  for (const path of examples) {
    const component = source(join(root, path));
    assert.match(component, /<PanelHeader\b/, path + ' should use the shared panel header');
  }
  for (const path of ['views/ConnectionsPage.tsx', 'views/RoleCatalogPage.tsx', 'views/OverviewPage.tsx']) {
    assert.doesNotMatch(source(join(root, path)), /className="panel-header"/,
      path + ' should not recreate the standard panel header');
  }
  const css = source(join(root, 'styles.css'));
  const actions = css.match(/\.panel-header-actions \{[^}]*\}/)?.[0] ?? '';
  assert.match(actions, /display: flex/);
  assert.match(actions, /flex-wrap: wrap/);
  assert.match(actions, /gap: var\(--space-10\)/);
  assert.doesNotMatch(css, /\.role-actions\b/, 'role header actions must not be styled separately');
});

test('Logic and Assets use the shared page navigation instead of local tab markup and CSS', () => {
  for (const name of ['LogicPage.tsx', 'AssetsPage.tsx']) {
    const code = source(join(root, 'views', name));
    assert.match(code, /<PageTabNav\b/, name + ' must use PageTabNav');
    assert.doesNotMatch(code, /role=["']tab(list)?["']|className=["']split-tabs["']/, name + ' must not implement its own tablist');
  }
  const shared = source(join(root, 'components/TabStrip.tsx'));
  assert.match(shared, /mode === 'navigation'/);
  assert.match(shared, /role="tablist"/);
  assert.doesNotMatch(source(join(root, 'views/splitLayout.css')), /\.split-tabs\b/);
  assert.doesNotMatch(source(join(root, 'styles.css')), /\.split-tabs\b/);
});

test('all page tabs and in-panel tabs have one semantic owner and one visual foundation', () => {
  for (const name of ['LogicPage.tsx', 'AssetsPage.tsx', 'AdministrationWorkspace.tsx']) {
    const page = source(join(root, 'views', name));
    assert.match(page, /<PageTabNav\b/, name + ' must use native-link page navigation');
  }
  const detail = source(join(root, 'views/ConfiguredLogicWorkspace.tsx'));
  assert.match(detail, /<SectionTabs\b/, 'Configured Logic must reuse controlled in-panel tabs');
  const allowed = new Set(['components/TabStrip.tsx', 'components/SectionTabs.tsx']);
  const offenders = code.flatMap(path => {
    const relativePath = rel(path).replace(/\\/g, '/');
    const value = source(path);
    const hasLocalTabs = /role\s*=\s*["']tab(?:list)?["']/.test(value);
    return hasLocalTabs && !allowed.has(relativePath) ? [relativePath] : [];
  });
  assert.deepEqual(offenders, [], 'role=tab and role=tablist belong to shared TabStrip/SectionTabs only');
  const cssOffenders = files.filter(path => path.endsWith('.css')).flatMap(path => {
    const value = source(path);
    return /\.(?:administration-tabs|split-tabs|detail-tabs|detail-tab)\b/.test(value) ? [rel(path)] : [];
  });
  assert.deepEqual(cssOffenders, [], 'legacy or page-local tab appearance must not reappear');
  assert.doesNotMatch(detail, /\bDetailTabs\b/);
  assert.doesNotMatch(source(join(root, 'views/AdministrationWorkspace.tsx')), /\badministration-tabs\b/);
});

test('table text starts on the same gutter as the panel headings and filters above it', () => {
  const styles = oneLine(source(join(root, 'styles.css')));
  assert.match(styles, /\.activity-table td:first-child \{ padding-inline-start: var\(--space-panel-inline\); \}/);
  assert.match(styles, /\.activity-table td:last-child \{ padding-inline-end: var\(--space-panel-inline\); \}/);
});

test('master-detail panes scroll on their own and the page does not (one shared rule, measured by a hook)', () => {
  const layout = source(join(root, 'views/splitLayout.css'));
  assert.match(layout, /\.split-panes \{\s*height: max\(var\(--layout-pane-height-min\), calc\(100dvh - var\(--pane-top\)/);
  // Both panes are also often a `.panel` (overflow: hidden, loaded later); the scroll rule must outrank it, so it is
  // written as children of .split-panes. A bare `.split-browse` rule silently turns scrolling off in the Runs list.
  assert.match(layout, /\.split-panes > \.split-browse, \.split-panes > \.split-selected \{[^}]*overflow-y: auto/);
  // No page re-introduces a sticky details pane or its own height cap: the shared rule is the only one.
  for (const file of ['views/activity.css', 'views/executionSummary.css', 'styles.css']) {
    assert.doesNotMatch(source(join(root, file)), /\.split-selected[^{]*\{[^}]*(position: sticky|max-height)/, file);
  }
  assert.match(source(join(root, 'App.tsx')), /useSplitPaneViewport\(mainRef\)/);
});

test('type scale: weights and line heights come from tokens, and only the three loaded Roboto weights exist', () => {
  const dir = join(root);
  const offenders = [];
  const walk = folder => {
    for (const entry of readdirSync(folder, { withFileTypes: true })) {
      const path = join(folder, entry.name);
      if (entry.isDirectory()) walk(path);
      else if (entry.name.endsWith('.css') && !entry.name.endsWith('tokens.css')) {
        const css = readFileSync(path, 'utf8');
        for (const match of css.matchAll(/font-weight:\s*([^;}]+)/g)) {
          if (!/^(var\(--font-weight-(regular|medium|bold)\)|inherit)$/.test(match[1].trim())) offenders.push(`${entry.name}: ${match[0]}`);
        }
      }
    }
  };
  walk(dir);
  assert.deepEqual(offenders, [], 'use --font-weight-regular/medium/bold; a raw 600 would render as the 700 Roboto file');
  const tokens = source(join(root, 'tokens.css'));
  for (const weight of ['400', '500', '700']) assert.match(tokens, new RegExp(`--font-weight-\\w+: ${weight};`));
  assert.doesNotMatch(tokens, /--font-weight-\w+: 600/);
});

test('closing a details pane is always the shared ✕ CloseButton, never a text button of its own', () => {
  // The one allowed exception: the form footer in ConfiguredLogicWorkspace, where Close sits beside the setup form.
  const allowed = new Set(['ConfiguredLogicWorkspace.tsx']);
  const offenders = [];
  for (const file of readdirSync(join(root, 'views'))) {
    if (!file.endsWith('.tsx') || allowed.has(file)) continue;
    const code = readFileSync(join(root, 'views', file), 'utf8');
    for (const match of code.matchAll(/<(\w+)[^>]*onClick=\{onClose\}/g)) {
      if (match[1] !== 'CloseButton') offenders.push(`${file}: <${match[1]} onClick={onClose}>`);
    }
  }
  assert.deepEqual(offenders, [], 'use <CloseButton onClick={onClose} /> so every pane closes the same way');
});

test('no unclassed, old-style <button>: use ActionButton (or a shared class) so every button looks and behaves the same', () => {
  const offenders = [];
  const walk = folder => {
    for (const entry of readdirSync(folder, { withFileTypes: true })) {
      const path = join(folder, entry.name);
      if (entry.isDirectory()) { walk(path); continue; }
      if (!entry.name.endsWith('.tsx') || entry.name === 'ActionButton.tsx') continue;
      const code = readFileSync(path, 'utf8');
      // A button with no className at all gets only the bare default look.
      for (const match of code.matchAll(/<button(?![^>]*className)[^>]*>/g)) offenders.push(`${relative(root, path)}: ${match[0].slice(0, 70)}`);
    }
  };
  walk(root);
  assert.deepEqual(offenders, [], 'use <ActionButton label=... /> for an action button');
});

test('controls share one height: border-box sizing and a control line height keep inputs, selects and buttons at --size-control', () => {
  const styles = oneLine(source(join(root, 'styles.css')));
  assert.match(styles, /:where\(input, select, textarea, button\) \{ box-sizing: border-box; \}/);
  assert.match(styles, /:is\(input, select, textarea\)[^{]*\{ line-height: var\(--line-height-control\); \}/);
});

test('the window never scrolls on tablets and wider: the page header stays put and the page body is the one scroll region', () => {
  const styles = source(join(root, 'styles.css'));
  const app = source(join(root, 'App.tsx'));
  assert.match(styles, /@media \(width >= 48em\)\s*\{[^@]*\.app-shell\s*\{[^}]*overflow:\s*hidden[^}]*\}[^@]*\.page-body\s*\{[^}]*overflow-y:\s*auto/);
  assert.match(app, /className="page-body"/);
});

test('refresh and reload actions are always the shared icon-only button', () => {
  const offenders = [];
  const walk = folder => {
    for (const entry of readdirSync(folder, { withFileTypes: true })) {
      const path = join(folder, entry.name);
      if (entry.isDirectory()) { walk(path); continue; }
      if (!entry.name.endsWith('.tsx')) continue;
      // The failure screen's recovery action reloads the whole page and must say so in words; an unlabelled icon is a
      // poor way to recover from an error. It is the one place a reload is not the data-refresh icon.
      if (entry.name === 'ErrorBoundary.tsx') continue;
      const code = readFileSync(path, 'utf8');
      for (const match of code.matchAll(/<ActionButton\b[^>]*label=\{[^}]*\b(?:refresh|reload)[A-Za-z]*'[^}]*\}[^>]*>/g)) {
        if (!/iconOnly/.test(match[0])) offenders.push(`${relative(root, path)}: ${match[0].slice(0, 80)}`);
      }
    }
  };
  walk(root);
  assert.deepEqual(offenders, [], 'Refresh/Reload is a RefreshCw icon-only ActionButton everywhere');
});

test('every list searches and filters through the shared FilterToolbar; the old bars and pane search boxes are gone', () => {
  const offenders = [];
  const walk = folder => {
    for (const entry of readdirSync(folder, { withFileTypes: true })) {
      const path = join(folder, entry.name);
      if (entry.isDirectory()) { walk(path); continue; }
      if (!/\.(tsx|css)$/.test(entry.name)) continue;
      const code = readFileSync(path, 'utf8');
      if (/FilterBar|filter-bar(?!-)|className="split-(search|filters)"|data-view-fields/.test(code.replace(/activity-filter-bar/g, ''))) offenders.push(relative(root, path));
    }
  };
  walk(root);
  assert.deepEqual(offenders, [], 'use <FilterToolbar> from components/FilterToolbar');
});

test('action buttons are the shared ActionButton, not <button className="primary-button|secondary-button">', () => {
  const offenders = [];
  const walk = folder => {
    for (const entry of readdirSync(folder, { withFileTypes: true })) {
      const path = join(folder, entry.name);
      if (entry.isDirectory()) { walk(path); continue; }
      if (!entry.name.endsWith('.tsx') || entry.name === 'ActionButton.tsx') continue;
      const code = readFileSync(path, 'utf8');
      // Tabs keep their button look; everything else that acts is an ActionButton.
      for (const match of code.matchAll(/<button\b(?![^>]*role="tab")[^>]*className="(?:primary|secondary)-button/g)) offenders.push(`${relative(root, path)}: ${match[0].slice(0, 70)}`);
    }
  };
  walk(root);
  assert.deepEqual(offenders, [], 'use <ActionButton label=... variant=... />');
});


test('breakpoints are in em (they follow the reader\'s text size) and use the range syntax, never px or rem', () => {
  const offenders = [];
  const walk = folder => {
    for (const entry of readdirSync(folder, { withFileTypes: true })) {
      const path = join(folder, entry.name);
      if (entry.isDirectory()) { walk(path); continue; }
      if (!entry.name.endsWith('.css')) continue;
      readFileSync(path, 'utf8').split('\n').forEach((line, index) => {
        if (/@(media|container)[^{]*\b(min|max)-width\s*:/.test(line) || /@(media|container)[^{]*\d(px|rem)/.test(line)) offenders.push(`${relative(root, path)}:${index + 1}`);
      });
    }
  };
  walk(root);
  assert.deepEqual(offenders, [], 'write (width <= 40em) / (width >= 48em); see docs/design/ui-conventions.md');
});

test('every localization key is used somewhere (dynamic families are listed), so dead copy does not pile up', () => {
  const loc = readFileSync(join(root, 'localization.ts'), 'utf8');
  const keys = [...loc.matchAll(/^\s*'([\w.]+)':/gm)].map(match => match[1]);
  let used = '';
  const walk = folder => {
    for (const entry of readdirSync(folder, { withFileTypes: true })) {
      const path = join(folder, entry.name);
      if (entry.isDirectory()) { walk(path); continue; }
      if (/\.(ts|tsx|mjs)$/.test(entry.name) && entry.name !== 'localization.ts' && entry.name !== 'consistency.test.mjs') used += readFileSync(path, 'utf8');
    }
  };
  walk(root);
  walk(join(root, '..', 'tests'));
  const dynamic = ['assets.createField.', 'moduleApproval.', 'setup.', 'nav.', 'autonomyPolicy.issue.'];
  const dead = keys.filter(key => !used.includes(`'${key}'`) && !used.includes(`"${key}"`) && !used.includes(`\`${key}\``) && !dynamic.some(prefix => key.startsWith(prefix)));
  assert.deepEqual(dead, [], 'delete the unused key, or add its dynamic prefix to this test');
});

test('a scrolling list is never also a .panel with a rule that loses to `.panel { overflow: hidden }`', () => {
  // View stylesheets load before styles.css, so a one-class scroll rule loses to .panel on an element that has both
  // classes and scrolling silently stops (the Runs list hid its older rows). Such a rule must be more specific.
  const panelClasses = new Set();
  for (const path of code.filter(p => p.endsWith('.tsx'))) {
    for (const [, value] of source(path).matchAll(/className="([^"]*)"/g)) {
      const names = value.split(/\s+/);
      if (names.includes('panel')) names.filter(n => n !== 'panel').forEach(n => panelClasses.add(n));
    }
  }
  const risky = [];
  for (const path of files.filter(p => p.endsWith('.css'))) {
    const css = source(path).replace(/\/\*[\s\S]*?\*\//g, '');
    for (const [, selectors, body] of css.matchAll(/([^{}@]+)\{([^{}]*)\}/g)) {
      if (!/overflow(-y|-block)?:\s*(auto|scroll)/.test(body)) continue;
      for (const selector of selectors.split(',').map(s => s.trim())) {
        const single = selector.match(/^\.([\w-]+)$/);
        if (single && panelClasses.has(single[1])) risky.push(`${rel(path)}: ${selector}`);
      }
    }
  }
  assert.deepEqual(risky, []);
});

test('label and value pairs share one type scale: a <dt> is never caption or tag sized', () => {
  // Labels set at 12px were hard to read beside 16px values (Logic "Live revision" row). The base rule in styles.css
  // sets dt/dd once; a component styles colour or layout, not a smaller label.
  const small = [];
  for (const path of files.filter(p => p.endsWith('.css'))) {
    const css = source(path).replace(/\/\*[\s\S]*?\*\//g, '');
    for (const [, selectors, body] of css.matchAll(/([^{}@]+)\{([^{}]*)\}/g)) {
      if (!/(^|[\s,>])dt\b/.test(selectors) || /:where\(/.test(selectors)) continue;
      if (/font-size:\s*var\(--font-size-(caption|tag)\)/.test(body)) small.push(`${rel(path)}: ${selectors.trim()}`);
    }
  }
  assert.deepEqual(small, []);
  assert.match(oneLine(source(join(root, 'styles.css'))), /:where\(dt\) \{ font-size: var\(--font-size-label\)/);
});

test('a tree row keeps its count and actions on the row: only the name flexes, and the row itself never wraps', () => {
  // With flex-wrap on the row and an auto-sized name, a long name pushed the child count onto a new line.
  const css = source(join(root, 'views/assetTree.css'));
  const row = css.match(/\.asset-tree-row \{([^}]*)\}/)?.[1] ?? '';
  assert.doesNotMatch(row, /flex-wrap:\s*wrap/);
  assert.match(css, /\.asset-tree-name \{ flex: 1 1 0; min-width: 0;/);
  assert.match(css, /\.asset-tree-row > small[^{]*\{ flex: none; \}/);
});

test('UI text is sentence case: only the first word and proper nouns are capitalized', () => {
  const source = readFileSync(new URL('../src/localization.ts', import.meta.url), 'utf8');
  // Words that stay capitalized mid-sentence: proper nouns, role names, and names of buttons quoted in help text.
  const allowed = new Set(['Windows', 'Python', 'Admin', 'Add', 'Create', 'Refresh', 'Discover', 'Shadow']);
  const offenders = [];
  for (const [, key, value] of source.matchAll(/^\s*'([\w.]+)': '((?:[^'\\]|\\.)*)'/gm)) {
    let start = true;
    for (const token of value.replace(/\{[^}]*\}/g, '{}').split(/\s+/)) {
      const word = token.replace(/^[“"(]+|[.,:;?!”")]+$/g, '');
      if (!start && /^[A-Z][a-z]+$/.test(word) && !allowed.has(word)) offenders.push(`${key}: ${word}`);
      start = /[.?!:·]$/.test(token) || token === 'e.g.' || token.endsWith('“');
    }
  }
  assert.deepEqual(offenders, [], 'use sentence case ("Add asset", not "Add Asset"); add real proper nouns to the allow list');
});


test('the Filters panel can actually close: its [hidden] rule comes after, and is as specific as, its display rule', () => {
  // `.filter-toolbar-panel.data-view-controls { display: grid }` beat `.filter-toolbar-panel[hidden] { display: none }`
  // (same specificity, later wins), so the panel never closed and the Filters button seemed to do nothing.
  const css = source(join(root, 'components/filterToolbar.css'));
  const grid = css.indexOf('.filter-toolbar-panel.data-view-controls {');
  const hidden = css.indexOf('.filter-toolbar-panel.data-view-controls[hidden] { display: none; }');
  assert.ok(grid >= 0 && hidden > grid, 'the [hidden] rule must follow the display rule and name the same classes');
});

test('narrow toolbars keep the Filters button beside the search as an icon with its count', () => {
  const css = source(join(root, 'components/filterToolbar.css'));
  assert.doesNotMatch(css, /@container[^{]*\{[^}]*filter-toolbar-row \{ flex-wrap: wrap/);
  assert.match(css, /@container \(width <= 28em\) \{[\s\S]*filter-toolbar-toggle > span:not\(\.filter-toolbar-badge\)/);
  assert.match(source(join(root, 'components/FilterToolbar.tsx')), /title=\{t\('filters\.toggle'\)\}/);
});

test('scroll regions contain their absolutely positioned helpers, so a long list never gives the window a scrollbar', () => {
  // `.visually-hidden` is position: absolute. With no positioned ancestor it is placed against the window, escapes every
  // overflow clip, and makes the whole document as tall as the longest list (a page-level scrollbar on Assets).
  const styles = oneLine(source(join(root, 'styles.css')));
  assert.match(styles, /\.page-body \{ position: relative;/);
  assert.match(source(join(root, 'views/splitLayout.css')), /\.split-panes > \.split-browse, \.split-panes > \.split-selected \{ position: relative;/);
});


test('detail panels do not restore retired schedule and observation boilerplate', () => {
  assert.deepEqual(offenders(/assetDetail\.scheduleHint|scheduleControl\.(?:matches|noRevision)|logicDetail\.observed/), [],
    'Show zones on timestamps and useful exceptions at their source; omit normal-state reassurance and repeated observation footers');
});

test('every table is DataTable: no page writes its own <table> or scroll wrapper, so each one is named and scrolls the same way', () => {
  // Raw tables had drifted: nine had no accessible name, one carried its own copy of the table CSS, and every page
  // repeated the scroll wrapper. DataTable owns the wrapper and requires the accessible name.
  const own = ['components/DataTable.tsx'];
  assert.deepEqual(offenders(/<table\b/, { except: own }).filter(path => path.endsWith('.tsx')), [],
    'Use <DataTable label=...> from components/DataTable instead of <table>');
  assert.deepEqual(offenders(/className=["']table-wrap["']/, { except: own }), [],
    'DataTable renders the scroll wrapper; do not add another');
  assert.match(source(join(root, 'components/DataTable.tsx')), /label: string;/, 'the accessible name must stay required');
  // Negative samples for the patterns above.
  assert.match('<div className="table-wrap"><table className="activity-table">', /<table\b/);
  assert.match('<div className="table-wrap">', /className=["']table-wrap["']/);
  assert.doesNotMatch('<DataTable label={x}>', /<table\b/);
});

test('table styling is shared: pages hook layout onto DataTable but do not restate its base look', () => {
  const styles = source(join(root, 'styles.css'));
  assert.match(styles, /\.activity-table th:first-child/);
  const embedded = source(join(root, 'components/dataTable.css'));
  assert.match(embedded, /\.data-table-embedded th, \.data-table-embedded td \{/);
  assert.deepEqual(files.filter(path => /\.css$/.test(path) && rel(path) !== 'components/dataTable.css')
    .filter(path => /^\.table-wrap\b|\.source-change-table\b/m.test(source(path))).map(rel), [],
  'The scroll wrapper and embedded table rules live in components/dataTable.css');
});

test('actions are ActionButton: the only raw asset-select / row-link buttons are record names, pinned per file', () => {
  // A name that selects a record inside a master-detail list is a button styled as text (ContextLink is for hash
  // destinations). Anything that does something else (Retry, Show more, Remove, Select) is an ActionButton.
  // The counts can only shrink; a new name button needs a deliberate entry here, a new action does not belong here.
  const nameButtons = {
    'views/AccessManagementPage.tsx': 1, 'views/ActivityPage.tsx': 1, 'views/AssetBrowser.tsx': 2, 'views/AssetDetail.tsx': 1,
    'views/AssetOwnerRow.tsx': 1, 'views/AssetTree.tsx': 1, 'views/AssetViewBrowser.tsx': 1, 'views/AssetsPage.tsx': 3,
    'views/ConfigurationList.tsx': 1, 'views/ExecutionHistory.tsx': 1, 'views/LogicPage.tsx': 1, 'views/OperationsPage.tsx': 1,
  };
  const raw = /<button\b(?:=>|[^>])*?className="[^"]*\b(?:asset-select|row-link)\b/g;
  const actual = Object.fromEntries(code.map(path => [rel(path), (source(path).match(raw) ?? []).length]).filter(([, count]) => count > 0));
  assert.deepEqual(actual, nameButtons,
    'use <ActionButton label=... /> for an action; if a name button was removed or migrated, lower its count here');
  assert.equal('<button type="button" className="asset-select" onClick={more}>'.match(raw)?.length, 1, 'the guard sees a raw action button');
  assert.equal('<ActionButton label="x" className="asset-select" />'.match(raw), null, 'ActionButton is not a raw button');
  assert.equal('<button\n  className="row-link"\n  onClick={() => go()}>'.match(raw)?.length, 1, 'it reads a multi-line button');
});

test('a fold is CollapsibleSection, so every one has the same chevron, title size and spacing', () => {
  // A bare <details> shows the browser's own triangle and whatever text size its page gives the summary. The owners
  // below build menus and pickers, not sections: ConnectionInventory's two are a facet's value picker and the found
  // wells grouped by asset. Its filters sit on FilterToolbar like every other list's.
  const owners = {
    'components/Section.tsx': 2 /* one in its doc comment */, 'components/MultiSelect.tsx': 1, 'components/UserMenu.tsx': 1,
    'components/ErrorBoundary.tsx': 1, 'views/ConnectionInventory.tsx': 2,
  };
  const raw = /<details\b/g;
  const actual = Object.fromEntries(code.map(path => [rel(path), (source(path).match(raw) ?? []).length]).filter(([, count]) => count > 0));
  assert.deepEqual(actual, owners, 'use <CollapsibleSection title=... /> (quiet for technical detail) from components/Section');
  assert.equal('<details className="x"><summary>Raw</summary></details>'.match(raw)?.length, 1, 'the guard sees a bare fold');
  assert.equal('<CollapsibleSection title="Raw schema" quiet>'.match(raw), null, 'the shared section is not a bare fold');
});

test('a step note folds behind Add note: useStepNote owns the note box, and each card places both of its parts', () => {
  // An empty note takes no room in module authoring, a written one always shows, and the two parts sit in the same
  // places on every step. A card that drew its own note box, or took the hook's box without its button, would drift.
  const owner = 'views/AuthoringCard.tsx';
  assert.deepEqual(offenders(/'flow\.note(?:Help)?'/, { except: [owner, 'localization.ts'] }), [],
    'draw a step note with useStepNote from views/AuthoringCard, never a TextAreaField of its own');
  const uses = code.filter(path => rel(path) !== owner && /\buseStepNote\(/.test(source(path)));
  let calls = 0;
  for (const path of uses) {
    const text = source(path);
    const names = [...text.matchAll(/const (\w+) = useStepNote\(/g)].map(match => match[1]);
    calls += names.length;
    assert.equal(names.length, (text.match(/\buseStepNote\(/g) ?? []).length, `${rel(path)}: keep useStepNote's result in a const`);
    for (const name of names) {
      assert.match(text, new RegExp(`actions=\\{\\s*<>\\s*\\{${name}\\.add\\}`), `${rel(path)}: ${name}.add goes first in CardHead's actions`);
      assert.match(text, new RegExp(`\\{${name}\\.field\\}`), `${rel(path)}: ${name}.field goes where the note box sits`);
    }
  }
  // Inputs, settings, tables, checks, derived values, rules, run state and decisions: eight cards.
  assert.ok(calls >= 8, `every step card takes its note from useStepNote (found ${calls})`);
  assert.match('actions={\n  <>\n    {note.add}', /actions=\{\s*<>\s*\{note\.add\}/, 'the guard sees the button first in the actions');
});

test('module authoring has one header, AuthoringHeader, for drafts built in the app and code drafts alike', () => {
  // The header had drifted into a row of fields, notices and buttons at different heights. One component now owns the
  // way back, the name, the facts, the status, the actions and the quiet line under them; a draft view that drew its own
  // All modules link or status notice beside its buttons would bring the drift back.
  for (const view of ['views/AuthoringFlow.tsx', 'views/AuthoringCodeDraft.tsx']) {
    const text = source(join(root, view));
    assert.match(text, /<AuthoringHeader\b/, `${view}: draw the module's header with AuthoringHeader`);
    assert.doesNotMatch(text, /<header\b/, `${view}: the header belongs to AuthoringHeader`);
  }
  assert.deepEqual(offenders(/authoring-workbench-header|authoring-flow-toolbar|authoring-flow-actions|authoring-identity\b/), [],
    'the old header classes are gone; style the header in views/authoringHeader.css');
  // A hidden label is only for a field that is itself the title of what the page edits.
  assert.deepEqual(offenders(/\bhideLabel\b/, { except: ['components/FormFields.tsx', 'views/AuthoringFlow.tsx'] }), [],
    'show every field\'s label; hideLabel is only for the module name in its own header');
  // Below 57em the note about the module is left out and only what the actions need stays; the real-browser review in
  // tools/design-preview/capture-authoring.py holds the rendered header to the same width.
  const css = oneLine(source(join(root, 'views/authoringHeader.css')));
  assert.match(css, /@container \(width < 57em\) \{ \.authoring-header-note \{ display: none; \} \}/);
  assert.doesNotMatch(css, /\.authoring-header-action-note \{[^}]*display: none/, 'the reason a button is unavailable always shows');
  const capture = readFileSync(new URL('../../../tools/design-preview/capture-authoring.py', import.meta.url), 'utf8');
  assert.match(capture, /^HEADER_NOTE_EM = 57$/m, 'capture-authoring.py must check the header at the stylesheet\'s width');
});

test('an empty list or pane is EmptyState (EmptyRow in a table), never a Notice or a page\'s own note', () => {
  // One look for "nothing here": muted and centred in the panel, with an optional hint and action. The class belongs
  // to the two components; a page that writes it, or puts the line in its own paragraph style, drifts.
  assert.deepEqual(offenders(/className=["'{`][^"'`]*\bempty-state\b/, { except: ['components/common.tsx'] }), []);
  assert.match('<p className="empty-state">None</p>', /className=["'{`][^"'`]*\bempty-state\b/, 'the guard sees a hand-written empty state');
});

test('a section title is DetailSection in a detail pane and Section in a form, never a bare <h4>', () => {
  // A bare <h4> takes the browser-default heading look, which matches neither the detail pane's small-caps label nor
  // a form's Section title. The files below still hold one: form steps waiting to move to Section (asset view editor,
  // logic setup, connection import, role editor), the run history's pane headers and the approval confirmation.
  // The counts can only shrink.
  const remaining = {
    'views/AssetViewEditor.tsx': 1, 'views/ConfiguredLogicSetupPanel.tsx': 1,
    'views/ConnectionImport.tsx': 1, 'views/ExecutionHistory.tsx': 2, 'views/ModuleApprovalControls.tsx': 1,
    'views/RoleCatalogPage.tsx': 1,
  };
  const bare = /<h4>/g;
  const actual = Object.fromEntries(code.map(path => [rel(path), (source(path).match(bare) ?? []).length]).filter(([, count]) => count > 0));
  assert.deepEqual(actual, remaining, 'use <DetailSection title=... /> in a detail pane or <Section title=... /> in a form');
  assert.equal('<h4>Used by</h4>'.match(bare)?.length, 1, 'the guard sees a bare heading');
  assert.equal('<h4 className="detail-section-title">Used by</h4>'.match(bare), null, 'a titled section heading passes');
});

test('table column headers go through t(), so their wording lives in one catalogue', () => {
  const literal = /<th\b[^>]*>\s*[A-Z][A-Za-z]*(?: [A-Za-z]+)*\s*<\/th>/;
  assert.deepEqual(code.filter(path => literal.test(source(path))).map(rel), [],
    "write <th>{t('page.colName')}</th> and add the key to localization.ts");
  assert.match('<th className="run-col-secondary">Last run</th>', literal, 'the guard sees a literal header');
  assert.doesNotMatch("<th>{t('operations.colStatus')}</th>", literal, 'a message key is allowed');
});

test('a status shown as text goes through statusLabel, never the raw server value', () => {
  // `value={run.status}` (an attribute) is fine: Status and statusLabel turn it into words. Text, `{x.status}`, is not.
  const raw = /(?<![=\w$])\{[A-Za-z_][\w.?]*\.status\}/;
  assert.deepEqual(code.filter(path => raw.test(source(path))).map(rel), [],
    'show statusLabel(x.status) as text, or the Status component; the raw value is a code such as NotReturned');
  assert.match('<option>{r.revisionNumber} · {r.status}</option>', raw, 'the guard sees raw status text');
  assert.doesNotMatch('<Status value={run.status} />', raw, 'an attribute is allowed');
  assert.doesNotMatch('{statusLabel(r.status)}', raw, 'the shared label is allowed');
});

test('a module version reads one way everywhere: moduleVersionLabel, never a bare or hand-prefixed value', () => {
  // The same version read "1.2.0" in one Recommendations row and "v1.2.0" in the next. A version shown as a fact goes
  // through moduleVersionLabel in components/moduleNames.ts ("v1.2.0"); a sentence uses its own message ("version 1.2.0").
  // A version in an attribute or an address is fine.
  const version = String.raw`[\w.?]*(?:moduleVersion|\.version)\b[^}]*`;
  const patterns = [
    new RegExp(String.raw`(?<![=\w$])\{\s*` + version + String.raw`\}`),
    new RegExp(String.raw`\bv\{\s*` + version + String.raw`\}`),
    new RegExp(String.raw`\bv\$\{\s*` + version + String.raw`\}`),
  ];
  const raw = text => text.split('\n').some(line => !/hashFor\(|href|encodeURIComponent|\/api\/|key=|value=/.test(line)
    && patterns.some(pattern => pattern.test(line)));
  assert.deepEqual(code.filter(path => raw(source(path))).map(rel), [],
    'show the version with moduleVersionLabel(version) from components/moduleNames.ts');
  assert.ok(raw('<small>{first.moduleVersion ?? \'—\'}</small>'), 'the guard sees a bare version');
  assert.ok(raw('<p>v{module.version}</p>'), 'and a hand-written prefix');
  assert.ok(raw('? `${moduleName(item.moduleId)} v${item.moduleVersion}`'), 'and one in a template');
  assert.ok(!raw('<small>{moduleVersionLabel(first.moduleVersion)}</small>'), 'the shared label is allowed');
  assert.ok(!raw('<option key={m.version} value={m.version}>'), 'an attribute is allowed');
});

test('a provider is shown by its own name through useProviderName, never as its adapter key', () => {
  // An adapter key ("foresite") or a reading's source ("cygnet:history") is an identifier; people read the name the adapter
  // gives itself ("ForeSite"). Every screen names a provider through useProviderName in components/providerNames.ts, so a
  // new provider is named everywhere by its own descriptor. A key in an attribute or an address is fine, and so is one
  // shown as <code> in Technical details. Only providerNames.ts itself may fall back to the key.
  const key = String.raw`[\w.?]*(?:adapterKey|AdapterKey|providerKey|providerId)`;
  const patterns = [
    new RegExp(String.raw`(?<![=\w$])(?<!<code>)\{\s*` + key + String.raw`\s*\}`),
    new RegExp(String.raw`\?\?\s*` + key + String.raw`\b`),
    new RegExp(String.raw`\bt\([^)]*:\s*` + key + String.raw`[\s,}?]`),
  ];
  // A key inside a template is text unless the line builds an address.
  const template = new RegExp(String.raw`\$\{\s*` + key + String.raw`\s*\}`);
  const raw = text => patterns.some(pattern => pattern.test(text)) ||
    text.split('\n').some(line => template.test(line) && !/hashFor\(|href|encodeURIComponent|\/api\//.test(line));
  assert.deepEqual(code.filter(path => rel(path) !== 'components/providerNames.ts' && raw(source(path))).map(rel), [],
    'name the provider with useProviderName() from components/providerNames.ts instead of showing its key');
  assert.ok(raw('<strong>{binding.requirementId}</strong> · {binding.providerId}'), 'the guard sees a key shown as text');
  assert.ok(raw('{provider?.displayName ?? providerKey}'), 'and a name that falls back to the key');
  assert.ok(raw("t('assignment.requiresAdapter', { adapter: manifest.requiredAdapterKey })"), 'and a key put in a message');
  assert.ok(raw("t('x', { adapter: candidate?.requiredAdapterKey ?? '' })"), 'with or without a default');
  assert.ok(raw('return `${name} (${connection.adapterKey})`;'), 'and a key in a template');
  assert.ok(!raw('<option key={item.adapterKey} value={item.adapterKey ?? ""}>'), 'an attribute is allowed');
  assert.ok(!raw("href={hashFor('authoring', `new:${chosen.adapterKey}`)}"), 'so is an address');
  assert.ok(!raw('<td><code>{binding.providerId}</code></td>'), 'and a key shown as code in Technical details');
  assert.ok(!raw('{providerName(item.adapterKey)}'), 'the shared name is allowed');
});

test('dates and times are formatted by format.ts, which always carries the time zone', () => {
  // executionDetail.ts adds the zone itself; auditPresentation.ts only builds the day labels that group a feed.
  const allowed = ['format.ts', 'views/executionDetail.ts', 'views/auditPresentation.ts'];
  // Number.toLocaleString() (byte counts, totals) is not a date and is fine; only date and time formatting is shared.
  const direct = /\.toLocale(?:Date|Time)String\(|new Date\([^)]*\)\.toLocaleString\(/;
  assert.deepEqual(code.filter(path => !allowed.includes(rel(path)) && direct.test(source(path))).map(rel), [],
    'use formatTimestamp (or formatTime) from format.ts so every time shows its zone; do not add to the allow list');
  assert.match('new Date(x).toLocaleDateString()', direct, 'the guard sees a zone-less date');
  assert.match('new Date(x).toLocaleString()', direct, 'and a zone-less date and time');
  assert.doesNotMatch('{limits?.maximumValueBytes?.toLocaleString()} bytes', direct, 'a grouped number is not a date');
});

test('no time zone is named in screen code: the choices come from the browser', () => {
  const named = /['"`](?:Africa|America|Antarctica|Arctic|Asia|Atlantic|Australia|Europe|Indian|Pacific)\/[A-Za-z_]+/;
  const stripped = path => source(path).replace(/\/\*[\s\S]*?\*\/|\/\/.*$/gm, '');
  assert.deepEqual(code.filter(path => named.test(stripped(path))).map(rel), [],
    'offer zones with timeZoneChoices() in views/assignmentSchedule.ts instead of naming one');
  assert.match("['UTC', 'America/Chicago']", named, 'the guard sees a named zone');
});

test('in a FormActions row the primary button comes last, so every form reads Cancel then the main action', () => {
  const blocks = text => [...text.matchAll(/<FormActions\b[^>]*>([\s\S]*?)<\/FormActions>/g)].map(match => match[1]);
  const primaryNotLast = text => blocks(text).some(body => {
    const buttons = [...body.matchAll(/<ActionButton\b[^>]*?(?:\/>|>)/g)].map(match => match[0]);
    const at = buttons.findIndex(tag => /variant="primary"/.test(tag));
    return at !== -1 && at !== buttons.length - 1;
  });
  assert.deepEqual(code.filter(path => primaryNotLast(source(path))).map(rel), [],
    'put Cancel or Discard first and the primary action last; a destructive action goes in FormActions leading');
  assert.equal(primaryNotLast('<FormActions><ActionButton variant="primary" label="a" /><ActionButton label="b" /></FormActions>'), true);
  assert.equal(primaryNotLast('<FormActions><ActionButton label="b" /><ActionButton variant="primary" label="a" /></FormActions>'), false);
});

test('on-screen words come from the catalogue, not from literals in the markup', () => {
  // Brand names and unit symbols are the same in every language.
  const allowed = new Set(['Weatherford', 'WellSite AutoPilot', 'psi']);
  const attributes = /^(title|label|aria-label|aria-description|placeholder|alt|hint|heading)$/;
  const literals = (name, text) => {
    const found = [];
    const visit = node => {
      if (ts.isJsxText(node)) found.push(node.text.trim());
      if (ts.isJsxAttribute(node) && attributes.test(node.name.getText()) && node.initializer) {
        const value = ts.isJsxExpression(node.initializer) ? node.initializer.expression : node.initializer;
        if (value && (ts.isStringLiteral(value) || ts.isNoSubstitutionTemplateLiteral(value))) found.push(value.text);
      }
      ts.forEachChild(node, visit);
    };
    visit(ts.createSourceFile(name, text, ts.ScriptTarget.Latest, true, ts.ScriptKind.TSX));
    return found.filter(word => /[A-Za-z]{3}/.test(word) && !allowed.has(word));
  };
  assert.deepEqual(code.filter(path => path.endsWith('.tsx'))
    .flatMap(path => literals(path, source(path)).map(word => `${rel(path)}: ${word}`)), [],
  "write {t('page.key')} and add the key to localization.ts");
  assert.deepEqual(literals('x.tsx', '<Panel title="Recent runs">{count} shown</Panel>'), ['Recent runs', 'shown'],
    'the guard sees a literal attribute and literal text');
  assert.deepEqual(literals('x.tsx', "<Panel title={t('a.b')}>{count}</Panel>"), []);
});

test('a counted noun picks its singular or plural from the number', () => {
  // Messages where the count is only ever more than one, or a separate one-item message exists.
  const allowed = ['configured.deployments', 'configured.assets', 'logicDetail.activeContext',
    'logicDetail.reviewedContext', 'grants.refineSearch'];
  const catalogue = source(join(root, 'localization.ts'));
  const messages = [...catalogue.matchAll(/^ {2}'([\w.]+)':\s*('(?:[^'\\]|\\.)*'|"(?:[^"\\]|\\.)*")/gm)];
  assert.ok(messages.length > 1000, 'the guard reads the catalogue');
  const fixedPlural = /\{(?:count|total|wells|groups)\} (?:(?:saved|recent|loaded|matching|retained|other|available) )?[a-z]+(?<!s)s\b/;
  assert.deepEqual(messages.filter(([, key, text]) => !allowed.includes(key) && fixedPlural.test(text)).map(([, key]) => key), [],
    "write '{count} {count|well|wells}'");
  assert.match('{count} wells selected', fixedPlural, 'the guard sees a fixed plural');
});

test("an authoring field's required mark comes from its step's description in fieldRequirements.ts", () => {
  // Gap 9: Save and the asterisk read the same description, so a mark is never set by hand beside it. The literal marks
  // left are pinned: NameField (every name is required), the alarm id (shown only when an alarm is chosen) and the
  // New module form's name and provider, which are not steps.
  const pinned = { 'AuthoringNames.tsx': 1, 'AuthoringLogic.tsx': 1, 'AuthoringFlow.tsx': 2 };
  const literal = /\brequired(?:=\{true\})?\s*$|\brequired=\{(?!isRequired\(|required\(|required\})/gm;
  const found = {};
  for (const file of readdirSync(join(root, 'views'))) {
    if (!/^Authoring\w*\.tsx$/.test(file)) continue;
    const count = [...readFileSync(join(root, 'views', file), 'utf8').matchAll(literal)].length;
    if (count > 0) found[file] = count;
  }
  assert.deepEqual(found, pinned,
    "mark a field with required={isRequired(<kind>Fields, '<field>', item, context)} so Save and the mark agree");
  assert.equal([...'  required\n  required={item.when === ""}\n  required={isRequired(a)}'.matchAll(literal)].length, 2,
    'the guard sees a bare mark and a hand-made condition');
});

test("a run's assets come from runAssetIds in runContext.ts, never from its configuration or a hand-made fallback", () => {
  // ADR-017: each run names the assets it ran for (one per run of a single-asset role). Reading the configuration's
  // bindings, or falling back from run.assetId by hand, made one run stand for every well of its logic.
  assert.deepEqual(offenders(/\b(?:run|execution|row|detail|selectedRow)\.assetId\s*(?:\?\?|\?\s*\[)/,
    { except: ['views/runContext.ts'] }), [], 'name a run\'s assets with runAssetIds(run)');
  // Line endings are normalised: a Windows checkout has CRLF, and the end of each function is found by "\n}\n".
  const context = source(join(root, 'views/runContext.ts')).replaceAll('\r\n', '\n');
  const body = name => context.slice(context.indexOf(`export function ${name}(`),
    context.indexOf('\n}\n', context.indexOf(`export function ${name}(`)));
  for (const name of ['runAssetIds', 'describeRunContext', 'executionAssetLabel'])
    assert.doesNotMatch(body(name), /assetBindings/, `${name} must not read the configuration's bindings for a run's assets`);
});

test("a binding's internal ids show only as code in technical detail, never as the name of an input or provider", () => {
  // A saved configuration pairs each input with each asset by the module's input id ("input-1"), the adapter key
  // ("foresite") and the provider's own asset id. People read an input by the name the module gives it
  // (views/revisionBindings.ts); the ids are technical detail, written as <code> under Technical details.
  const raw = /^(?:requirementId|providerId|providerAssetExternalId)$/;
  const shown = (name, text) => {
    const found = [];
    const visit = node => {
      if (ts.isJsxExpression(node) && node.expression && ts.isJsxElement(node.parent)) {
        const expression = node.expression;
        const property = ts.isPropertyAccessExpression(expression) ? expression.name.text : null;
        const tag = node.parent.openingElement.tagName.getText();
        if (property && raw.test(property) && tag !== 'code') found.push(`${name}: <${tag}>{${expression.getText()}}`);
      }
      ts.forEachChild(node, visit);
    };
    visit(ts.createSourceFile(name, text, ts.ScriptTarget.Latest, true, ts.ScriptKind.TSX));
    return found;
  };
  assert.deepEqual(code.filter(path => path.endsWith('.tsx')).flatMap(path => shown(rel(path), source(path))), [],
    'name the input with inputName (describeRevisionBindings), or show the id as <code> in a technical disclosure');
  assert.equal(shown('x.tsx', '<li><strong>{binding.requirementId}</strong> · {binding.providerId}</li>').length, 2,
    'the guard sees a raw id used as a name');
  assert.deepEqual(shown('x.tsx', '<td><code>{binding.requirementId}</code></td><strong title={o.requirementId}>{name}</strong>'), [],
    'an id in code or in a tooltip is allowed');
});

test('lists and tables name an asset with assetShortLabel; the connection-qualified identity is pinned to detail views', () => {
  // docs/design/asset-identity-presentation-audit.md: a list states each fact once and adds the Connection only to tell
  // same-named assets apart. The full identity (`assetIdentityLabel`) belongs to a run's detail, decision panes, the
  // editor's choices and a revision's technical details. A new caller is a choice to make on purpose: add it here.
  const pinned = {
    'views/runContext.ts': 4, 'views/ConfiguredLogicSetupPanel.tsx': 1, 'views/ExecutionDetailPanel.tsx': 4,
    'views/ActivityPage.tsx': 1, 'views/RecommendationsPage.tsx': 1, 'views/ConfiguredRevisionDetails.tsx': 1,
    'views/OverviewPage.tsx': 1, 'views/RunRecommendations.tsx': 1, 'views/ControlActionsPanel.tsx': 1,
  };
  const call = /\bassetIdentityLabel\(/g;
  const actual = Object.fromEntries(code.map(path => [rel(path), (source(path).match(call) ?? []).length]).filter(([, count]) => count > 0));
  assert.deepEqual(actual, pinned, 'name assets in a list, row or summary with assetShortLabel (or executionAssetLabel for a run)');
  for (const list of ['views/scheduleOverview.ts', 'views/ConfigurationList.tsx', 'views/ConfiguredLogicRevisionOverview.tsx'])
    assert.equal(actual[list], undefined, `${list} is a list or summary`);
});

test('a logic row looks the same on every page and says how its assets stand in one wording (ADR-017)', () => {
  // Runs and Recommendations both show a logic that ran, or proposed, for several assets as one row with the assets under
  // it. Its summary and toggle come from views/LogicRow.tsx, so the two pages cannot drift apart.
  assert.deepEqual(offenders(/className="run-logic-summary"/, { except: ['views/LogicRow.tsx'] }), [],
    'draw a logic row summary with LogicRowSummary');
  const toggles = Object.fromEntries(code.map(path => [rel(path), (source(path).match(/className="run-fold-toggle"/g) ?? []).length])
    .filter(([, count]) => count > 0));
  // OperationsPage keeps one toggle of its own: the earlier runs of one asset, which open in place.
  assert.deepEqual(toggles, { 'views/LogicRow.tsx': 1, 'views/OperationsPage.tsx': 1 }, 'open a logic row\'s assets with LogicRowToggle');
  // "1 of 3 assets failed" is one message family, used by every page that sums a logic's assets.
  const catalog = source(join(root, 'localization.ts'));
  const sums = [...catalog.matchAll(/^\s*'([\w.]+)':\s*'[^'\n]*\bof \{count\} \{count\|asset\|assets\}/gm)].map(match => match[1]);
  assert.ok(sums.length > 0, 'the guard sees the shared wording');
  assert.deepEqual(sums.filter(key => !key.startsWith('assetOutcome.')), [], 'word a logic\'s asset outcomes with assetOutcome.*');
  // Run and proposal outcomes speak of assets, as the Runs and Overview columns do; "wells" stays with views and import.
  const outcomeKeys = /^\s*'((?:logicRow|assetOutcome|operations|overview|inbox|logicDetail\.fanOut)[\w.]*)':\s*'([^'\n]*)'/gm;
  assert.deepEqual([...catalog.matchAll(outcomeKeys)].filter(match => /\bwells?\b/i.test(match[2])).map(match => match[1]), [],
    'say asset, not well, where runs and proposals are summed');
});
