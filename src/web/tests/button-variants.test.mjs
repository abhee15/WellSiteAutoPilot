import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readdirSync, readFileSync } from 'node:fs';
import { resolve } from 'node:path';

const styles = resolve(import.meta.dirname, '..', 'src', 'styles');
const controls = readFileSync(resolve(styles, 'controls.css'), 'utf8').replace(/\/\*[\s\S]*?\*\//g, '');

// A variant without its own box rule falls back to the browser's button: square corners and a 2px border. The Retire
// button shipped that way, so every variant must set the same box as the others, through tokens.
for (const variant of ['primary-button', 'secondary-button', 'danger-button']) {
  test(`.${variant} sets the shared button box`, () => {
    const rule = new RegExp(`(?:^|\\n)\\.${variant}\\s*(?:,[^{]*)?\\{([^}]*)\\}`).exec(controls)?.[1] ?? '';
    for (const property of ['border', 'background', 'color', 'border-radius', 'padding', 'min-height', 'cursor'])
      assert.match(rule, new RegExp(`(?:^|[\\s;])${property}:`), `.${variant} lacks ${property}`);
    assert.match(rule, /border-radius:\s*var\(--radius-6\)/);
    assert.match(rule, /border:\s*var\(--border-width-thin\)/);
  });
}

test('the destructive button is filled with the danger tokens, not the pale status colours', () => {
  const rule = /(?:^|\n)\.danger-button\s*\{([^}]*)\}/.exec(controls)?.[1] ?? '';
  assert.match(rule, /background:\s*var\(--color-surface-danger\)/);
  assert.match(rule, /color:\s*var\(--color-text-on-danger\)/);
});

// The button standard (ui-conventions.md, Buttons): as wide as its words and on one line. The shared rule keeps a button
// from stretching in a grid and ends a long label in an ellipsis; no page rule may turn wrapping back on.
const searchControls = readFileSync(resolve(import.meta.dirname, '..', 'src', 'components', 'searchControls.css'), 'utf8')
  .replace(/\/\*[\s\S]*?\*\//g, '');

test('a button keeps the width of its words and one line of text', () => {
  const rules = [...searchControls.matchAll(/(?:^|\n)\.ui-action-button\s*\{([^}]*)\}/g)].map(match => match[1]).join(';');
  assert.match(rules, /white-space:\s*nowrap/);
  assert.match(rules, /justify-self:\s*start/);
  assert.match(rules, /max-width:\s*100%/);
  assert.match(searchControls, /\.ui-action-button > span:not\(\.visually-hidden\)\s*\{[^}]*text-overflow:\s*ellipsis/);
});

test('no stylesheet wraps a button label onto a second line', () => {
  const sheets = [];
  const walk = dir => {
    for (const entry of readdirSync(dir, { withFileTypes: true })) {
      const path = resolve(dir, entry.name);
      if (entry.isDirectory()) walk(path);
      else if (entry.name.endsWith('.css')) sheets.push([path, readFileSync(path, 'utf8').replace(/\/\*[\s\S]*?\*\//g, '')]);
    }
  };
  walk(resolve(import.meta.dirname, '..', 'src'));
  const wrapping = /(?:ui-action-button|primary-button|secondary-button|danger-button|quiet-button)[^{}]*\{[^}]*white-space:\s*(?:normal|pre-wrap|pre-line)/;
  assert.deepEqual(sheets.filter(([, css]) => wrapping.test(css)).map(([path]) => path), []);
  assert.match('.tab-bar-action .ui-action-button { white-space: normal; }', wrapping, 'the guard sees a wrapping button rule');
});

test('no page repeats the shared rule that keeps a button to the width of its words', () => {
  // searchControls.css gives every ActionButton and ActionLink `justify-self: start`, so a page rule that says it
  // again only drifts: it is one more place to forget when the standard changes.
  const sheets = [];
  const walk = dir => {
    for (const entry of readdirSync(dir, { withFileTypes: true })) {
      const path = resolve(dir, entry.name);
      if (entry.isDirectory()) walk(path);
      else if (entry.name.endsWith('.css') && entry.name !== 'searchControls.css')
        sheets.push([path, readFileSync(path, 'utf8').replace(/\/\*[\s\S]*?\*\//g, '')]);
    }
  };
  walk(resolve(import.meta.dirname, '..', 'src'));
  const repeated = /(?:ui-action-button|-button|\bbutton|multi-select-clear)\s*\{[^}]*justify-self:\s*start/;
  assert.deepEqual(sheets.filter(([, css]) => repeated.test(css)).map(([path]) => path), []);
  assert.match('.detail-section > .ui-action-button { justify-self: start; }', repeated, 'the guard sees a repeated rule');
  assert.match('.setup-form > fieldset > button { justify-self: start; }', repeated, 'and one on a bare button selector');
  assert.doesNotMatch('.attention-action { justify-self: start; }', repeated, 'a non-button element may still place itself');
});
