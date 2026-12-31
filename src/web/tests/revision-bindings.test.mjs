import assert from 'node:assert/strict';
import { test, before, after } from 'node:test';
import { createServer } from 'vite';

let vite; let ctx;
before(async () => {
  vite = await createServer({ server: { middlewareMode: true }, appType: 'custom', logLevel: 'silent' });
  ctx = await vite.ssrLoadModule('/src/views/revisionBindings.ts');
});
after(async () => { await vite.close(); });

// An authored module: generated input ids, one neutral role, bound on two wells of one connection by one provider.
const manifest = (inputs, roles = [{ role: 'asset' }]) => JSON.stringify({ assetRequirements: roles, dataRequirements: inputs });
const spm = { id: 'input-1', assetRole: 'asset', quantity: 'CurrentSPM', canonicalUnit: 'SPM', requiredCapability: 'engineering.current' };
const fillage = { id: 'input-2', assetRole: 'asset', quantity: 'PumpFillage', alias: 'AvgFillage', canonicalUnit: '%',
  requiredCapability: 'engineering.history', aggregation: 'average', windowMinutes: 360, where: 'value > 0', required: false };
const binding = (requirementId, assetId, providerId = 'foresite') =>
  ({ requirementId, assetId, providerId, providerAssetExternalId: assetId.toUpperCase(), providerMappingJson: '{}' });
const assets = [
  { id: 'w9', name: 'RPOC-00009', ownerConnectionId: 'c1' },
  { id: 'w7', name: 'RPOC-00007', ownerConnectionId: 'c1' },
];
const owners = [{ connectionId: 'c1', name: 'ForeSite - MEINWESSWKS6 (Kerberos, https)' }];
const revision = {
  moduleManifestJson: manifest([spm, fillage]),
  assetBindings: [{ role: 'asset', assetId: 'w9', parameterOverridesJson: '{}' }, { role: 'asset', assetId: 'w7', parameterOverridesJson: '{}' }],
  dataBindings: [binding('input-1', 'w9'), binding('input-2', 'w9'), binding('input-1', 'w7'), binding('input-2', 'w7')],
};

test('inputs are the module\'s own, by name and what they read, once each rather than once per asset', () => {
  const { inputs } = ctx.describeRevisionBindings(revision, assets, owners);
  assert.deepEqual(inputs, [
    { id: 'input-1', name: 'CurrentSPM', facts: ['Current values', 'SPM'], optional: false, unboundTargets: [], providers: [] },
    { id: 'input-2', name: 'AvgFillage', facts: ['Average, 6 h', 'PumpFillage', 'Only samples where value > 0', '%'],
      optional: true, unboundTargets: [], providers: [] },
  ]);
});

test('targets are named alone; the connection is added only to tell same-named assets apart', () => {
  const { targets, showRoles } = ctx.describeRevisionBindings(revision, assets, owners);
  assert.deepEqual(targets.map((target) => target.label), ['RPOC-00009', 'RPOC-00007']);
  assert.equal(showRoles, false);
  const namesake = [...assets, { id: 'x9', name: 'RPOC-00009', ownerConnectionId: 'c2' }];
  const both = [...owners, { connectionId: 'c2', name: 'CygNet Test' }];
  assert.deepEqual(ctx.describeRevisionBindings(revision, namesake, both).targets.map((target) => target.label),
    ['RPOC-00009 (ForeSite - MEINWESSWKS6 (Kerberos, https))', 'RPOC-00007']);
});

test('a role is named only when the module declares several, and an input covers only targets of its own role', () => {
  const twoRoles = {
    moduleManifestJson: manifest([{ ...spm, assetRole: 'well' }, { id: 'header', assetRole: 'header', quantity: 'LinePressure' }],
      [{ role: 'well' }, { role: 'header' }]),
    assetBindings: [{ role: 'well', assetId: 'w9' }, { role: 'Header', assetId: 'w7' }],
    dataBindings: [binding('input-1', 'w9'), binding('header', 'w7')],
  };
  const result = ctx.describeRevisionBindings(twoRoles, assets, owners);
  assert.equal(result.showRoles, true);
  assert.deepEqual(result.targets.map((target) => [target.role, target.label]), [['well', 'RPOC-00009'], ['Header', 'RPOC-00007']]);
  assert.deepEqual(result.inputs.map((input) => input.unboundTargets), [[], []]);
});

test('an input missing on a target says where it is not read, and providers appear only when there are several', () => {
  const partial = { ...revision, dataBindings: [binding('input-1', 'w9'), binding('input-1', 'w7', 'wami'), binding('input-2', 'w9')] };
  const { inputs } = ctx.describeRevisionBindings(partial, assets, owners);
  assert.deepEqual(inputs.map((input) => [input.name, input.unboundTargets, input.providers]), [
    ['CurrentSPM', [], ['foresite', 'wami']],
    ['AvgFillage', ['RPOC-00007'], ['foresite']],
  ]);
});

test('a binding the pinned manifest no longer declares is kept under its id, and nothing breaks on an unreadable manifest', () => {
  const legacy = { ...revision, moduleManifestJson: manifest([spm]) };
  assert.deepEqual(ctx.describeRevisionBindings(legacy, assets, owners).inputs.map((input) => input.name), ['CurrentSPM', 'input-2']);
  const broken = { ...revision, moduleManifestJson: 'not json' };
  assert.deepEqual(ctx.describeRevisionBindings(broken, assets, owners).inputs.map((input) => input.name), ['input-1', 'input-2']);
  assert.deepEqual(ctx.describeRevisionBindings({}, [], []), { targets: [], showRoles: false, inputs: [] });
});

test('an input with no alias or quantity falls back to its id; unknown assets keep a short id', () => {
  const bare = { moduleManifestJson: manifest([{ id: 'input-9', assetRole: 'asset' }]),
    assetBindings: [{ role: 'asset', assetId: '123456789abcdef' }], dataBindings: [] };
  const result = ctx.describeRevisionBindings(bare, [], []);
  assert.equal(result.inputs[0].name, 'input-9');
  assert.deepEqual(result.inputs[0].unboundTargets, ['12345678…']);
  assert.deepEqual(result.targets.map((target) => target.label), ['12345678…']);
});

test('the summary names come from the same model', () => {
  assert.deepEqual(ctx.revisionInputNames(revision), ['CurrentSPM', 'AvgFillage']);
});
