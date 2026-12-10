import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import test from 'node:test';

const read = (path) => readFileSync(join(import.meta.dirname, '..', 'src', path), 'utf8');

test('disabled-action reasons are HelpText linked to their buttons, not Notice banners', () => {
  const flow = read('views/AuthoringFlow.tsx');
  assert.match(flow, /<HelpText id="authoring-submit-blocker">/);
  assert.match(flow, /<HelpText id="authoring-save-blocker">/);
  assert.match(flow, /aria-describedby=\{submitBlocker \? 'authoring-submit-blocker'/);
  assert.match(flow, /aria-describedby=\{saveBlocker \? 'authoring-save-blocker'/);
  assert.doesNotMatch(flow, /<Notice[^>]*>\s*\{(submit|save)Blocker\}/);
  const connections = read('views/ConnectionsPage.tsx');
  assert.match(connections, /<HelpText id="connection-check-blocker">/);
});
