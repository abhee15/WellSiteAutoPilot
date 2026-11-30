import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { test } from 'node:test';
import { resolveToken, themeProblems, themes } from './lib/theme-tokens.mjs';

const tokens = readFileSync(resolve(import.meta.dirname, '..', 'src', 'tokens.css'), 'utf8');

test('every theme redefines every colour and nothing else', () => {
    assert.deepEqual(themeProblems(themes(tokens)), []);
});

const fixture = `
:root {
  --palette-a: #ffffff;
  --palette-b: #000000;
  --color-surface-panel: var(--palette-a);
  --color-text-primary: var(--palette-b);
  --space-4: 0.25rem;
}
:root[data-theme='dark'] {
  --color-surface-panel: var(--palette-b);
  --space-4: 1rem;
}
`;

test('a theme overlays the light tokens and the guard reports what it forgot or should not set', () => {
    const [light, dark] = themes(fixture);
    assert.equal(resolveToken(light.vars, '--color-surface-panel'), '#ffffff');
    assert.equal(resolveToken(dark.vars, '--color-surface-panel'), '#000000');
    assert.equal(resolveToken(dark.vars, '--color-text-primary'), '#000000');
    assert.deepEqual(themeProblems([light, dark]), [
        'dark: missing --color-text-primary',
        'dark: --space-4 does not belong in a theme block',
    ]);
});

test('a token defined twice in one block, or a theme defined twice, is rejected', () => {
    assert.throws(() => themes(':root { --a: 1; --a: 2; }'), /Duplicate token/);
    assert.throws(
        () => themes(":root { --a: 1; }\n:root[data-theme='x'] { }\n:root[data-theme='x'] { }"),
        /Theme defined twice/,
    );
});

test('the theme script runs before the app, and every theme it can set has a block', () => {
    const html = readFileSync(resolve(import.meta.dirname, '..', 'index.html'), 'utf8');
    const init = html.indexOf('<script src="/theme-init.js"></script>');
    assert.ok(init > 0 && init < html.indexOf('type="module"'), 'theme-init.js must load before the app script');
    assert.ok(init < html.indexOf('</head>'));
    assert.deepEqual(
        themes(tokens).map((theme) => theme.name),
        ['light', 'dark', 'contrast'],
    );
});
