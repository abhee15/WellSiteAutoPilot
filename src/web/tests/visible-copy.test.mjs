import assert from 'node:assert/strict';
import { test } from 'node:test';
import { englishMessages } from '../src/localization.ts';

// Visible text earns its place (docs/design/ui-conventions.md, "Visible text earns its place"): every sentence helps the
// person decide or act. Each kind below is text that does not, so a new message of that kind fails here. The lists are
// ratchets: they hold the messages that already break the rule, may only shrink, and must drop a key once it is fixed.
const kinds = {
  'implementation words the person cannot act on': {
    pattern: /\b(authoritative|server-side|idempotent|correlation|payload|endpoint|backend|persisted|immutable)\b/i,
    baseline: ['shadow.recoveryHint', 'shadow.submitting', 'setup.newRevision', 'setup.conflict', 'setup.uncertain',
      'setup.committed', 'setup.reload', 'setup.refreshed', 'setup.saved', 'grants.privileged', 'execution.correlation',
      'decision.saved', 'activity.field.correlation'],
  },
  'reassurance that a save was checked ("saved and verified"): say what happened, once': {
    pattern: /\band verified\b/i,
    baseline: ['setup.revisionDeleted', 'setup.activatedShadow', 'setup.activatedRecommendation',
      'setup.activatedAutonomous', 'setup.validated', 'setup.saved', 'grants.savedAssignment', 'grants.retired',
      'assets.createSuccess', 'roles.saved'],
  },
  'a raw identifier as the visible name of something: name it, keep the id for a disclosure or tooltip': {
    pattern: /\{id\}/,
    baseline: ['workspace.commandReference', 'assetDetail.runAt', 'assetDetail.inspect', 'assetDetail.selectedRunId',
      'execution.connectionUnnamed', 'access.roleId', 'access.unnamedAsset', 'inventory.sourceId', 'overview.runReference'],
  },
};

for (const [kind, { pattern, baseline }] of Object.entries(kinds)) {
  test(`visible copy: no new ${kind}`, () => {
    const matching = Object.entries(englishMessages).filter(([, text]) => pattern.test(text)).map(([key]) => key);
    assert.deepEqual(matching.filter(key => !baseline.includes(key)), [],
      'reword the message so it helps the person decide or act; see "Visible text earns its place" in ui-conventions.md');
    assert.deepEqual(baseline.filter(key => !matching.includes(key)), [],
      'these are fixed or gone: remove them from the baseline so the ratchet stays tight');
  });
}

test('the account menu stays retired: no session heading, account state, permission count or access-rule note', () => {
  // The menu opens only for a signed-in, active person, a count says nothing a role name does not, and the server
  // deciding access is a fact for developers. The role name replaced all three.
  const retired = /Operator session|available capabilit|access rules remain|\bremains? authoritative\b/i;
  assert.deepEqual(Object.entries(englishMessages).filter(([, text]) => retired.test(text)).map(([key]) => key), []);
  assert.equal(['session.heading', 'session.access', 'session.permissionCount', 'session.authNotice']
    .filter(key => key in englishMessages).length, 0);
});

test('the guard patterns see what they are meant to', () => {
  assert.match('Server-side access rules remain authoritative.', kinds['implementation words the person cannot act on'].pattern);
  assert.match('Role saved and verified.', Object.values(kinds)[1].pattern);
  assert.match('Saved connection {id}', Object.values(kinds)[2].pattern);
  assert.doesNotMatch('Saved connection {name}', Object.values(kinds)[2].pattern);
});
