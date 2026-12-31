import { test } from 'node:test';
import assert from 'node:assert/strict';
import { URL, fileURLToPath } from 'node:url';
import { oneLine, readStylesheet } from './lib/stylesheet.mjs';

// A run's status cell has two "awaiting decision" labels: the wide one beside the outcome and a compact one for the
// stacked card layout. Showing the compact one anywhere the wide one is still visible printed the label twice (with
// run details open on a wide screen), so the compact label may only appear in the block that hides the wide one.
test('the compact awaiting-decision label shows only where the wide outcome line is hidden', () => {
  const css = oneLine(readStylesheet(fileURLToPath(new URL('../src/views/operatorItems.css', import.meta.url))));
  const shows = [...css.matchAll(/([^{}]*\.run-pending-compact[^{}]*)\{([^}]*)\}/g)]
    .filter(([, , body]) => !/display:\s*none/.test(body));
  assert.ok(shows.length > 0, 'the compact label is shown somewhere');
  for (const [rule] of shows) {
    const at = css.indexOf(rule);
    const start = css.lastIndexOf('@container', at);
    // Inside a container block only if that block has not closed ("} }") before the rule.
    const inside = start >= 0 && !css.slice(start, at).includes('} }');
    const block = inside ? css.slice(start, css.indexOf('} }', at) + 1) : '';
    assert.match(block, /\.run-outcome-wide \{ display: none; \}/,
      `"${rule.trim()}" shows the compact label where the wide one can still show`);
  }
});
