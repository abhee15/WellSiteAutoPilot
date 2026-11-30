import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { isStylePart, readStylesheet } from './lib/stylesheet.mjs';

const files = [];
const walk = dir => {
  for (const name of readdirSync(dir)) {
    const path = join(dir, name);
    if (statSync(path).isDirectory()) walk(path);
    else if (path.endsWith('.css') && !isStylePart(path)) files.push(path);
  }
};
walk(fileURLToPath(import.meta.resolve('../src')));

test('every CSS custom property that is used is defined by the design tokens', () => {
  const defined = new Set();
  const used = [];
  for (const file of files) {
    const css = readStylesheet(file);
    for (const match of css.matchAll(/(--[\w-]+)\s*:/g)) defined.add(match[1]);
    for (const match of css.matchAll(/var\((--[\w-]+)/g)) used.push([match[1], file]);
  }
  const missing = used.filter(([name]) => !defined.has(name)).map(([name, file]) => `${name} in ${file}`);
  assert.deepEqual(missing, []);
});

test('every design token is used, so the token file does not collect dead values', () => {
  const sources = [];
  const collect = dir => {
    for (const name of readdirSync(dir)) {
      const path = join(dir, name);
      if (statSync(path).isDirectory()) collect(path);
      else if (/\.(css|tsx?)$/.test(name)) sources.push(readFileSync(path, 'utf8'));
    }
  };
  collect(fileURLToPath(import.meta.resolve('../src')));
  const all = sources.join('\n');
  const defined = [...readFileSync(fileURLToPath(import.meta.resolve('../src/tokens.css')), 'utf8')
    .matchAll(/^\s*(--[\w-]+)\s*:/gm)].map(match => match[1]);
  const unused = defined.filter(name => !new RegExp(`${name}(?![\\w-])(?!\\s*:)`).test(all));
  assert.deepEqual(unused, [], 'Remove the token, or use it');
});

test('sizes, spacing, radii and timings come from design tokens, not raw lengths', () => {
  // Only src/tokens.css may hold raw lengths. Media- and container-query breakpoints are exempt because CSS
  // cannot use custom properties in them.
  const offenders = [];
  for (const file of files) {
    if (file.endsWith('tokens.css')) continue;
    const css = readStylesheet(file).replace(/\/\*[\s\S]*?\*\//g, '').replace(/@(media|container)[^{]*/g, '');
    css.split('\n').forEach((line, index) => {
      for (const match of line.matchAll(/(?<![\w.-])-?\d*\.?\d+(px|rem|em|ms|s)\b/g)) {
        offenders.push(`${file.split('/src/')[1]}:${index + 1} ${match[0]}`);
      }
    });
  }
  assert.deepEqual(offenders, [], 'Use a token from src/tokens.css (add one there if none fits)');
});

test('fading, the base button reset and form captions stay on the shared primitives', () => {
  const read = name => readStylesheet(fileURLToPath(import.meta.resolve(`../src/${name}`)));
  const styles = read('styles.css');
  // A literal opacity would drift from the one disabled look (--opacity-disabled in tokens.css).
  const literal = files
    .filter(file => !file.endsWith('tokens.css'))
    .flatMap(file => [...readStylesheet(file).matchAll(/opacity:\s*(0?\.\d+)\s*;/g)]
      .map(match => `${file.split('/src/')[1]} opacity ${match[1]}`));
  assert.deepEqual(literal, [], 'Use var(--opacity-disabled), or add a token');
  // `button { font: inherit }` has type specificity and beats the :where() button primitive, leaving bare
  // buttons at the browser's 16px instead of the control size. The reset has to stay zero-specificity.
  assert.match(styles, /:where\(button, a\)\s*\{\s*font:\s*inherit/);
  assert.doesNotMatch(styles, /^button, a\s*\{/m);
  // Feature forms take their field box from the shared primitives, so they must not restyle it again.
  for (const name of ['views/configuredLogicSetup.css', 'views/assetCreation.css']) {
    const css = read(name).replace(/\/\*[\s\S]*?\*\//g, '');
    const restyled = [...css.matchAll(/([^{}]+)\{([^}]*)\}/g)]
      .filter(([, selector, body]) => /(?<![\w-])(input|select|textarea)(?![\w-])/.test(selector.replace(/:is\([^)]*\)/g, m => m))
        && !/:focus-visible/.test(selector) && /(padding|border|background|font)/.test(body))
      .map(([, selector]) => selector.trim());
    assert.deepEqual(restyled, [], `${name} should only lay fields out`);
  }
});

test('sizes are rem so they grow with the reader\'s text size; px is only for hairlines, strokes, shadows and the measured pane offset', () => {
  const tokens = readFileSync(files.find(file => file.endsWith('tokens.css')), 'utf8');
  const allowed = /^--(border-width[\w-]*|focus-ring-[\w-]+|radius-pill|shadow-[\w-]+|pane-top)$/;
  const offenders = [];
  for (const match of tokens.matchAll(/^\s*(--[\w-]+):\s*([^;]*\d+px[^;]*);/gm)) {
    if (!allowed.test(match[1])) offenders.push(`${match[1]}: ${match[2]}`);
  }
  assert.deepEqual(offenders, [], 'spacing, control, radius and layout tokens are rem (value / 16)');
});

test('!important is not used, except the two declarations that let an empty-state cell win over every table layout', () => {
  // `.empty-state` must beat each table's cell padding and alignment in every layout, including the narrow card layouts
  // that restyle td. Specificity alone cannot do that without depending on stylesheet order, so these two are the
  // only allowed exception. A new one means the cascade is being fought: fix the selector instead.
  const found = [];
  for (const file of files) {
    for (const match of readStylesheet(file).matchAll(/^[^\n]*!important[^\n]*$/gm)) {
      found.push(`${file.split(/[\\/]/).pop()}: ${match[0].trim()}`);
    }
  }
  assert.deepEqual(found, [
    'styles.css: padding: var(--space-28) var(--space-16) !important;',
    'styles.css: text-align: center !important;',
  ]);
  assert.match('a { color: red !important; }', /!important/, 'the scan sees an inline declaration');
});

test('one class, one stylesheet: the health row and status page are styled only in styles.css', () => {
  // These were split, with flex-wrap and the warning/error tones living in connections.css; keep one owner.
  const owners = file => /\.(?:health-row|health-row-end|status-page)\b/.test(readStylesheet(file));
  assert.deepEqual(files.filter(owners).map(file => file.split(/[\\/]/).pop()), ['styles.css']);
  assert.ok(owners.call(null, files.find(file => file.endsWith('styles.css'))), 'the owner really styles them');
});
