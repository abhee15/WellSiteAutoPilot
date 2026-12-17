/* global URL */
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { oneLine, readStylesheet } from './lib/stylesheet.mjs';

const here = path => fileURLToPath(new URL(path, import.meta.url));

// Connections once laid its list and form out in its own grid, outside the shared panes, so a long form made the whole
// page scroll. The shared panes give each side the height left in the window and scroll on their own.
test('the connections list and form sit in the shared panes', () => {
    const page = readFileSync(here('../src/views/ConnectionsPage.tsx'), 'utf8');
    assert.match(page, /className="split-panes connections-layout"/);
    assert.match(page, /className="panel split-browse"/);
    assert.match(page, /className="panel split-selected"/);
});

test('connections does not undo the panes stretching to the window height', () => {
    const css = oneLine(readStylesheet(here('../src/views/connections.css')));
    const rule = /\.connections-layout \{([^}]*)\}/.exec(css)?.[1] ?? '';
    assert.ok(rule.length > 0);
    assert.doesNotMatch(rule, /align-items|height|overflow/);
});
