import assert from 'node:assert/strict';
import { readFileSync, readdirSync } from 'node:fs';
import { resolve } from 'node:path';
import { test } from 'node:test';

const src = resolve(import.meta.dirname, '..', 'src');

test('styles.css only lists its parts, each one once, with the shared primitives last', () => {
    const index = readFileSync(resolve(src, 'styles.css'), 'utf8').replace(/\/\*[\s\S]*?\*\//g, '');
    const lines = index.split(/\r?\n/).filter((line) => line.trim() !== '');
    const imported = lines.map((line) => /^@import '\.\/styles\/([\w-]+\.css)';$/.exec(line)?.[1]);
    assert.ok(
        imported.every(Boolean),
        'put rules in a file under src/styles/, not in styles.css: ' + lines.join(' | '),
    );
    assert.deepEqual([...imported].sort(), readdirSync(resolve(src, 'styles')).sort());
    assert.equal(imported.at(-1), 'primitives.css');
});

test('the side panel is stacked above the page, so the account menu can open beside it', () => {
    const shell = readFileSync(resolve(src, 'styles', 'shell.css'), 'utf8');
    const navigation = /\n\.navigation \{([^}]*)\}/.exec(shell)?.[1] ?? '';
    assert.match(navigation, /position: sticky;/);
    assert.match(navigation, /z-index: \d+;/);
});
