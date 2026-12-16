/* global URL */
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { oneLine, readStylesheet } from './lib/stylesheet.mjs';

// A page rule such as `.connection-form label { display: grid }` once put the required asterisk on its own line,
// under the label text. The shared label keeps itself a block so the mark always follows the text.
test('a field label stays a block, so the required mark sits after the label text', () => {
    const css = oneLine(readStylesheet(fileURLToPath(new URL('../src/components/forms.css', import.meta.url))));
    assert.match(css, /\.ui-field > \.ui-field-label \{ display: block; \}/);
});
