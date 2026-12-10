import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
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
