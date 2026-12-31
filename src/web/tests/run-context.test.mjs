import assert from 'node:assert/strict';
import { test, before, after } from 'node:test';
import { createServer } from 'vite';

let vite; let ctx;
before(async () => {
  vite = await createServer({ server: { middlewareMode: true }, appType: 'custom', logLevel: 'silent' });
  ctx = await vite.ssrLoadModule('/src/views/runContext.ts');
});
after(async () => { await vite.close(); });

const configuration = { id: 'cfg', name: 'ESP optimizer', revisions: [
  { id: 'rev1', revisionNumber: 1, assetBindings: [{ role: 'well', assetId: 'a1' }] },
  { id: 'rev2', revisionNumber: 2, assetBindings: [{ role: 'well', assetId: 'a1' }, { role: 'well', assetId: 'a2' }, { role: 'well', assetId: 'a1' }] },
] };
const assets = [{ id: 'a1', name: 'North Well' }, { id: 'a2', name: 'South Well' }];

test('a run is named from its configuration revision and the assets it ran for', () => {
  const result = ctx.describeRunContext({ logicInstanceId: 'cfg', configurationRevisionId: 'rev2', assetId: 'a2', assetIds: ['a2'] }, [configuration], assets);
  assert.deepEqual(result, { logicName: 'ESP optimizer', revisionNumber: 2, assetLabels: ['South Well'], assetIds: ['a2'] });
});

test('a run never takes its assets from the configuration it belongs to (ADR-017)', () => {
  // rev2 is set up for two wells; a run that reports none names none, rather than both.
  const silent = ctx.describeRunContext({ logicInstanceId: 'cfg', configurationRevisionId: 'rev2', assetId: null }, [configuration], assets);
  assert.deepEqual(silent.assetIds, []);
  // A run that combines several roles names exactly the assets it ran for.
  const combined = ctx.describeRunContext({ logicInstanceId: 'cfg', configurationRevisionId: 'rev2', assetId: null, assetIds: ['a1', 'a2'] }, [configuration], assets);
  assert.deepEqual(combined.assetLabels, ['North Well', 'South Well']);
  assert.deepEqual(ctx.runAssetIds({ assetId: 'a1' }), ['a1']);
  assert.deepEqual(ctx.runAssetIds({ assetId: 'a1', assetIds: ['a1'] }), ['a1']);
  assert.deepEqual(ctx.runAssetIds({ assetId: null, assetIds: null }), []);
});

test('a run that names its own asset uses it; unknown ids stay short rather than blank', () => {
  const own = ctx.describeRunContext({ logicInstanceId: 'cfg', configurationRevisionId: 'rev1', assetId: 'a2' }, [configuration], assets);
  assert.deepEqual(own.assetLabels, ['South Well']);
  const unknown = ctx.describeRunContext({ logicInstanceId: 'gone', configurationRevisionId: 'x', assetId: '123456789abcdef' }, [], []);
  assert.deepEqual(unknown, { logicName: null, revisionNumber: null, assetLabels: ['12345678…'], assetIds: ['123456789abcdef'] });
});

test('long asset lists are summarised', () => {
  assert.equal(ctx.summarizeAssetLabels(['A', 'B']), 'A, B');
  assert.equal(ctx.summarizeAssetLabels(['A', 'B', 'C', 'D']), 'A, B +2 more');
});

test('asset labels name the own assets of a combined run, without losing legacy fallbacks', () => {
  const configured = { logicInstanceId: 'cfg', configurationRevisionId: 'rev2',
    assetId: null, assetIds: ['a1', 'a2'], assetExternalId: null };
  const context = ctx.describeRunContext(configured, [configuration], assets);
  assert.equal(ctx.executionAssetLabel(configured, context, assets, []), 'North Well, South Well');

  const legacy = { ...configured, assetId: 'a1', assetExternalId: 'source-well-01' };
  assert.equal(ctx.executionAssetLabel(legacy, ctx.describeRunContext(legacy, [configuration], assets), assets, []), 'source-well-01');

  const missing = { ...configured, assetIds: [], logicInstanceId: 'unknown', configurationRevisionId: 'unknown' };
  assert.equal(ctx.executionAssetLabel(missing, ctx.describeRunContext(missing, [], assets), assets, []), '—');
  const unlisted = { ...missing, assetId: '123456789abcdef' };
  assert.equal(ctx.executionAssetLabel(unlisted, ctx.describeRunContext(unlisted, [], []), [], []), '12345678…');
});

// Runtime TS modules must be loaded through Vite in this Node test.

test('configuration asset labels cover every revision, once, by name', () => {
  const config = { revisions: [
    { assetBindings: [{ assetId: 'a1' }, { assetId: 'a2' }] },
    { assetBindings: [{ assetId: 'a1' }, { assetId: 'a3-long-unknown-identifier' }] },
  ] };
  const assets = [{ id: 'a1', name: 'North' }, { id: 'a2', name: 'South' }];
  assert.deepEqual(ctx.configurationAssetLabels(config, assets), ['North', 'South', 'a3-long-…']);
  assert.deepEqual(ctx.configurationAssetLabels({}, assets), []);
});

test('configured grid labels use active-revision assets and distinguish matching names by Connection', () => {
  const logic = { activeRevisionId: 'active', revisions: [
    { id: 'old', revisionNumber: 1, assetBindings: [{ assetId: 'old-well' }] },
    { id: 'active', revisionNumber: 2, assetBindings: [
      { assetId: 'asset-a' }, { assetId: 'asset-b' }, { assetId: 'asset-a' }] },
    { id: 'pending', revisionNumber: 3, assetBindings: [{ assetId: 'new-well' }] },
  ] };
  const ids = ctx.configurationTargetAssetIds(logic);
  assert.deepEqual(ids, ['asset-a', 'asset-b']);
  const named = [
    { id: 'asset-a', name: 'RPOC_0002', ownerConnectionId: 'c1' },
    { id: 'asset-b', name: 'RPOC_0002', ownerConnectionId: 'c2' },
  ];
  const owners = [{ connectionId: 'c1', name: 'ForeSite Production' }, { connectionId: 'c2', name: 'CygNet Test' }];
  assert.equal(ctx.configuredTargetLabel(ids, named, owners), 'RPOC_0002 (ForeSite Production), RPOC_0002 (CygNet Test)');
  assert.deepEqual(ctx.configurationTargetAssetIds({ ...logic, activeRevisionId: null }), ['new-well']);
  assert.equal(ctx.configuredTargetLabel(['missing-identifier-12345'], [], []), 'missing-…');
  assert.equal(ctx.configuredTargetLabel(['asset-a'], named, []), 'RPOC_0002 · asset-a');
  const duplicate = [...named, { id: 'asset-a-second', name: 'RPOC_0002', ownerConnectionId: 'c1' }];
  assert.equal(ctx.configuredTargetLabel(['asset-a'], duplicate, owners), 'RPOC_0002 (ForeSite Production) · asset-a');
  assert.equal(ctx.configuredTargetLabel([], named, owners), '—');
});

test('configured grid names distinct assets without their Connection, as every list does', () => {
  const named = [{ id: 'a1', name: 'RPOC-00009', ownerConnectionId: 'c1' }, { id: 'a2', name: 'RPOC-00007', ownerConnectionId: 'c1' }];
  const owners = [{ connectionId: 'c1', name: 'ForeSite - MEINWESSWKS6 (Kerberos, https)' }];
  assert.equal(ctx.configuredTargetLabel(['a1', 'a2'], named, owners), 'RPOC-00009, RPOC-00007');
});

test('configured grid keeps remaining target counts without reading obsolete revision IDs', () => {
  const ids = ['a1', 'a2', 'a3', 'a4'];
  const named = ids.map(id => ({ id, name: id.toUpperCase() }));
  assert.equal(ctx.configuredTargetLabel(ids, named, []), 'A1, A2 +2 more');
});

test('latest run per configuration ignores undated or unlinked runs', () => {
  const map = ctx.latestRunByConfiguration([
    { logicInstanceId: 'c1', requestedAtUtc: '2026-10-01T00:00:00Z', status: 'Succeeded' },
    { logicInstanceId: 'c1', requestedAtUtc: '2026-10-02T00:00:00Z', status: 'Failed' },
    { logicInstanceId: 'c1', requestedAtUtc: 'not a date', status: 'Succeeded' },
    { requestedAtUtc: '2026-10-03T00:00:00Z', status: 'Succeeded' },
  ]);
  assert.deepEqual([...map.keys()], ['c1']);
  assert.equal(map.get('c1').status, 'Failed');
});

test('last run of a configuration counts each asset\'s own latest run, never one asset for all (ADR-017)', async () => {
  const map = ctx.latestRunByConfiguration([
    { logicInstanceId: 'c1', assetIds: ['a1'], requestedAtUtc: '2026-10-01T00:00:00Z', status: 'Failed' },
    { logicInstanceId: 'c1', assetIds: ['a1'], requestedAtUtc: '2026-10-02T00:00:00Z', status: 'Completed' },
    { logicInstanceId: 'c1', assetIds: ['a2'], requestedAtUtc: '2026-10-02T00:00:01Z', status: 'Failed' },
    { logicInstanceId: 'c1', assetIds: ['a3'], requestedAtUtc: '2026-10-01T00:00:00Z', status: 'Running' },
  ]);
  assert.deepEqual(map.get('c1'), { requestedAtUtc: '2026-10-02T00:00:01Z', status: 'Failed', assetCount: 3,
    failed: 1, pending: 1, healthy: 1 });
  const { lastRunLabel } = await vite.ssrLoadModule('/src/views/lastRun.ts');
  assert.match(lastRunLabel(map.get('c1')), /· 1 of 3 assets failed$/);
  assert.match(lastRunLabel({ ...map.get('c1'), failed: 0 }), /· 1 of 3 assets running$/);
  assert.match(lastRunLabel({ ...map.get('c1'), failed: 0, pending: 0, healthy: 3 }), /· all 3 assets healthy$/);
  assert.doesNotMatch(lastRunLabel({ ...map.get('c1'), assetCount: 1 }), /assets/);
});

test('a run keeps its full identity for detail views, while its list cell names the asset alone', () => {
  const asset = { id: 'a1', name: 'RPOC_0002', ownerConnectionId: 'c1' };
  const owners = [{ connectionId: 'c1', name: 'ForeSite Production' }];
  const run = { logicInstanceId: 'cfg', configurationRevisionId: 'rev1', assetId: 'a1', assetIds: ['a1'], assetExternalId: null };
  const context = ctx.describeRunContext(run, [configuration], [asset], owners);
  assert.deepEqual(context.assetLabels, ['RPOC_0002 (ForeSite Production)']);
  assert.equal(ctx.executionAssetLabel(run, context, [asset], owners), 'RPOC_0002');
  assert.equal(ctx.executionAssetLabel(run, context, [asset], owners, { shownConnectionId: 'c1' }), 'RPOC_0002');
  assert.equal(ctx.executionAssetLabel({ ...run, assetExternalId: 'external-123' }, context, [asset], owners), 'external-123');
  assert.equal(ctx.executionAssetLabel({ assetId: null }, { assetIds: [] }, [], []), '—');
  assert.equal(ctx.executionAssetLabel({ assetId: '123456789abcdef' }, { assetIds: [] }, [], []), '12345678…');
});

test('configured multi-asset executions keep the full target count with owner-qualified names', () => {
  const named = [
    { id: 'a1', name: 'North', ownerConnectionId: 'c1' },
    { id: 'a2', name: 'North', ownerConnectionId: 'c2' },
    { id: 'a3', name: 'South', ownerConnectionId: 'c2' },
  ];
  const owners = [{ connectionId: 'c1', name: 'CygNet' }, { connectionId: 'c2', name: 'ForeSite' }];
  const config = { id: 'cfg', revisions: [{ id: 'rev', assetBindings: named.map(asset => ({ assetId: asset.id })) }] };
  const run = { logicInstanceId: 'cfg', configurationRevisionId: 'rev', assetId: null, assetIds: named.map(asset => asset.id) };
  const context = ctx.describeRunContext(run, [config], named, owners);
  // With no connection shown, namesakes are told apart by their connections; a unique name stays plain.
  assert.equal(ctx.executionAssetLabel(run, context, named, owners), 'North (CygNet), North (ForeSite) +1 more');
  const two = { ...context, assetIds: ['a2', 'a3'] };
  assert.equal(ctx.executionAssetLabel(run, two, named, owners), 'North (ForeSite), South');
  // Under the ForeSite heading its own assets need no connection; the CygNet namesake is the one that differs.
  assert.equal(ctx.executionAssetLabel(run, two, named, owners, { shownConnectionId: 'c2' }), 'North, South');
  assert.equal(ctx.executionAssetLabel(run, context, named, owners, { shownConnectionId: 'c2' }),
    'North (CygNet), North +1 more');
});

// Runs and Overview group rows under a connection heading. The heading names the connection once, so a row repeating
// it after every asset ("RPOC-00007 (ForeSite - HOST (Kerberos, https)), RPOC-00009 (…)") states one fact many times.
test('rows under a connection heading never repeat that connection after an asset name', () => {
  const connection = 'ForeSite - HOST (Kerberos, https)';
  const owners = [{ connectionId: 'fs', name: connection }, { connectionId: 'other', name: 'Second source' }];
  const named = [
    { id: 'r7', name: 'RPOC-00007', ownerConnectionId: 'fs' },
    { id: 'r9', name: 'RPOC-00009', ownerConnectionId: 'fs' },
    // The same wells imported through another connection must not pull the heading's name back into the row.
    { id: 'r7-other', name: 'RPOC-00007', ownerConnectionId: 'other' },
    { id: 'r9-other', name: 'RPOC-00009', ownerConnectionId: 'other' },
  ];
  const run = { assetId: null, assetExternalId: null };
  const label = ctx.executionAssetLabel(run, { assetIds: ['r7', 'r9'] }, named, owners, { shownConnectionId: 'fs' });
  assert.equal(label, 'RPOC-00007, RPOC-00009');
  assert.ok(!label.includes(connection));
  assert.equal(ctx.executionAssetLabel(run, { assetIds: ['r7'] }, named, owners, { shownConnectionId: 'fs' }), 'RPOC-00007');
});

test('a short label adds only what tells an asset apart where it is shown', () => {
  const owners = [{ connectionId: 'c1', name: 'Source one' }, { connectionId: 'c2', name: 'Source two' }];
  const named = [
    { id: 'well-a-0000000001', name: 'Well A', ownerConnectionId: 'c1' },
    { id: 'well-a-0000000002', name: 'Well A', ownerConnectionId: 'c1' },
    { id: 'well-b', name: 'Well B', ownerConnectionId: 'c1' },
    { id: 'well-b-two', name: 'Well B', ownerConnectionId: 'c2' },
    { id: 'well-c', name: 'Well C', ownerConnectionId: 'c2' },
    { id: 'well-d', name: 'Well D', ownerConnectionId: null },
  ];
  const short = (id, shownConnectionId) => ctx.assetShortLabel(id, named, owners, { shownConnectionId });
  // A unique name is the whole label, whatever heading it sits under.
  assert.equal(short('well-c'), 'Well C');
  assert.equal(short('well-c', 'c2'), 'Well C');
  // Namesakes in the shown connection are told apart by short ID, not by repeating the heading.
  assert.equal(short('well-a-0000000001', 'c1'), 'Well A · well-a-0…');
  // A namesake in another connection is already told apart by its own heading.
  assert.equal(short('well-b', 'c1'), 'Well B');
  // An asset of another connection than the heading's names its own connection.
  assert.equal(short('well-b-two', 'c1'), 'Well B (Source two)');
  // With no connection shown, a shared name adds the connection (and the short ID if that still collides).
  assert.equal(short('well-b'), 'Well B (Source one)');
  assert.equal(short('well-a-0000000002'), 'Well A (Source one) · well-a-0…');
  // An asset with no known owner keeps its name; unknown ids stay short.
  assert.equal(short('well-d', 'c1'), 'Well D');
  assert.equal(short('missing-identifier-12345', 'c1'), 'missing-…');
  assert.equal(ctx.assetShortLabel(null, named, owners), '—');
});
