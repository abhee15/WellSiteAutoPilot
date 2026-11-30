import assert from 'node:assert/strict';
import { readFileSync, readdirSync } from 'node:fs';
import { resolve } from 'node:path';
import { test } from 'node:test';
import { contrastRatio, resolveToken, themes } from './lib/theme-tokens.mjs';
import { oneLine, readStylesheet } from './lib/stylesheet.mjs';

const root = resolve(import.meta.dirname, '..', 'src');
const tokens = readFileSync(resolve(root, 'tokens.css'), 'utf8');
const css = oneLine(readStylesheet(resolve(root, 'styles.css')));

// Every check below runs once per theme defined in tokens.css.
const all = themes(tokens);

function frontendCss(dir) {
  return readdirSync(dir, { withFileTypes: true }).flatMap(item => {
    const filename = resolve(dir, item.name);
    return item.isDirectory() ? frontendCss(filename)
      : item.isFile() && filename.endsWith('.css') && item.name !== 'tokens.css'
        ? [filename] : [];
  });
}

const color = (vars, name) => resolveToken(vars, name);

test('text meets 4.5:1 on every surface it is drawn on', () => {
  const surfaces = ['canvas', 'panel', 'input', 'detail', 'table-head', 'row-hover', 'navigation-active',
    'secondary-hover', 'control-hover', 'code', 'disabled'].map(name => '--color-surface-' + name);
  const text = ['primary', 'muted', 'secondary', 'subtle', 'tertiary', 'detail-label',
    'navigation', 'control', 'link', 'selected', 'warning', 'warning-strong', 'disabled', 'placeholder'].map(name => '--color-text-' + name);
  for (const { name: theme, vars } of all) {
    for (const surface of surfaces) {
      for (const foreground of text) {
        // Muted/hint text is not drawn on the hover/active fills of controls.
        const decorativePair = /secondary-hover|control-hover/.test(surface) &&
          /muted|tertiary|subtle|detail-label|navigation|warning|link|selected/.test(foreground);
        if (decorativePair) continue;
        assert.ok(contrastRatio(color(vars, foreground), color(vars, surface)) >= 4.5,
          `${theme}: ${foreground} on ${surface} is below 4.5:1`);
      }
    }
  }
});

test('status text meets 4.5:1 on its own status surface', () => {
  for (const { name: theme, vars } of all) {
    const ratio = (foreground, background) => contrastRatio(color(vars, foreground), color(vars, background));
    for (const status of ['success', 'error', 'warning', 'info']) {
      const value = ratio('--color-text-status-' + status, '--color-surface-status-' + status);
      assert.ok(value >= 4.5, `${theme}: ${status} status text is ${value.toFixed(2)}:1`);
    }
    assert.ok(ratio('--color-text-warning-strong', '--color-surface-status-warning') >= 4.5, theme);
    assert.ok(ratio('--color-text-selected', '--color-surface-panel') >= 4.5, theme);
    for (const fill of ['accent', 'accent-hover']) {
      assert.ok(ratio('--color-text-on-accent', '--color-surface-' + fill) >= 4.5,
        `${theme}: text on the ${fill} button fill is below 4.5:1`);
    }
  }
});

test('control, focus and selection boundaries meet 3:1 on the surfaces they sit on', () => {
  for (const { name: theme, vars } of all) {
    for (const surface of ['panel', 'canvas', 'input']) {
      for (const boundary of ['--color-border-control', '--color-focus-ring', '--color-border-selected']) {
        assert.ok(contrastRatio(color(vars, boundary), color(vars, '--color-surface-' + surface)) >= 3,
          `${theme}: ${boundary} on ${surface} is below 3:1`);
      }
    }
  }
});

test('semantic references only resolve through declared palette or foundational tokens', () => {
  for (const { name: theme, own, vars } of all) {
    assert.ok(vars.size > 40, 'Missing design token catalog');
    for (const [name, value] of own) {
      if (name.startsWith('--color-')) {
        assert.match(value, /^var\(--palette-[\w-]+\)$/, theme + ': ' + name);
        assert.match(resolveToken(vars, name), /^#/, theme + ': ' + name);
      }
    }
  }
});

test('frontend CSS never introduces a raw color outside tokens.css', () => {
  const hardcodedColor = /#[0-9a-f]{3,8}\b|\brgba?\s*\(|\bhsla?\s*\(/i;
  const files = frontendCss(root);
  assert.ok(files.some(p => p.endsWith('styles.css')));
  for (const file of files) {
    const source = readFileSync(file, 'utf8');
    assert.doesNotMatch(source, hardcodedColor,
      'Hard-coded color in ' + file + '; use a semantic token');
  }
  // The guard itself is regression-tested with a deliberate invalid color.
  assert.match('.bad { color: #ff0000; }', hardcodedColor);
  assert.match('div { background: rgba(0, 0, 0, .5); }', hardcodedColor);
  assert.doesNotMatch('.good { color: var(--color-text-primary); }', hardcodedColor);
});

test('critical text states retain WCAG AA contrast in every theme', () => {
  const pairs = [
    ['text-primary', 'surface-canvas'],
    ['text-muted', 'surface-panel'],
    ['text-navigation', 'surface-panel'],
    ['text-control', 'surface-input'],
    ['text-warning', 'surface-status-warning'],
    ['text-warning-strong', 'surface-status-warning'],
    ['text-link', 'surface-panel'],
    ['text-selected', 'surface-input'],
    ['text-subtle', 'surface-panel']
  ];
  for (const { name: theme, vars } of all) {
    for (const [foreground, background] of pairs) {
      const ratio = contrastRatio(color(vars, '--color-' + foreground), color(vars, '--color-' + background));
      assert.ok(ratio >= 4.5, `${theme}: ${foreground}/${background} is below WCAG AA text contrast: ${ratio}`);
    }
  }
});

test('critical UI text and keyboard focus retain explicit semantic tokens', () => {
  assert.match(css, /color:\s*var\(--color-text-primary\)/);
  assert.match(css, /outline:\s*var\(--focus-ring-width\) solid var\(--color-focus-ring\)/);
  // The shared Status indicator takes every tone's icon colour from a semantic status token.
  for (const tone of ['success', 'warning', 'error', 'info']) {
    assert.match(css, new RegExp(`\\.status-indicator\\[data-tone='${tone}'\\] \\.status-indicator-icon \\{ color: var\\(--color-text-status-${tone}\\)`));
  }
});
