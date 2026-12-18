import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import test from 'node:test';

const read = (path) => readFileSync(join(import.meta.dirname, '..', 'src', path), 'utf8');

test('the four-field setpoint form has its own layout, not the two-field one', () => {
    const flow = read('views/AuthoringInputs.tsx');
    const start = flow.indexOf("sourceKind === 'setpoint' && (");
    assert.ok(start >= 0, 'the setpoint form is in the input picker');
    const form = flow.slice(start, flow.indexOf('</form>', start));
    assert.match(form, /className="authoring-flow-setpoint"/);
    assert.doesNotMatch(form, /authoring-flow-reported/);
    const css = read('views/authoringFlow.css');
    assert.match(css, /\.authoring-flow-setpoint \{[^}]*grid-template-columns: minmax\(0, 1fr\)/);
    assert.match(css, /@container \(width >= 36em\)/);
});

test('saved-view fields stack on a phone instead of sharing a line in narrow columns', () => {
    const css = read('components/filterToolbar.css');
    assert.match(css, /\.data-saved-view-fields \{[^}]*var\(--layout-field-min\)/);
});
