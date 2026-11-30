import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { test } from 'node:test';
import { contrastRatio, resolveToken, themes } from './lib/theme-tokens.mjs';

// WCAG 2.2 contrast for the colour tokens: 1.4.3 (text, 4.5), 1.4.11 (control boundaries, 3) and the focus
// indicator. jsdom cannot compute colour, so the proof lives here, against the token values themselves.
// Only declared pairs are checked: most text/surface combinations never occur and would only add noise.
const tokens = readFileSync(resolve(import.meta.dirname, '..', 'src', 'tokens.css'), 'utf8');
const { pairs, exempt } = JSON.parse(readFileSync(resolve(import.meta.dirname, 'contrast-pairs.json'), 'utf8'));

const all = themes(tokens);
const light = all[0].vars;

test('every declared colour pair meets its WCAG minimum', () => {
  const failures = [];
  for (const { name, vars } of all) {
    for (const { foreground, background, minimum, context } of pairs) {
      const ratio = contrastRatio(resolveToken(vars, foreground), resolveToken(vars, background));
      if (ratio < minimum)
        failures.push(`${name}, ${context}: ${foreground} on ${background} is ${ratio.toFixed(2)}:1, needs ${minimum}:1`);
    }
  }
  assert.deepEqual(failures, []);
});

test('every text, control-boundary and focus colour token is covered by a declared pair or exempted with a reason', () => {
  const covered = new Set(pairs.map(pair => pair.foreground));
  const needed = [...light.keys()].filter(name => /^--color-(text-|border-control$|focus-)/.test(name));
  const missing = needed.filter(name => !covered.has(name) && !exempt[name]);
  assert.deepEqual(missing, [], 'Add these tokens to tests/contrast-pairs.json (or list them under "exempt" with a reason)');
  for (const [name, reason] of Object.entries(exempt)) {
    assert.ok(light.has(name), 'Exempt token no longer exists: ' + name);
    assert.ok(typeof reason === 'string' && reason.length > 10, 'Give a real reason for exempting ' + name);
  }
});
