import test from 'node:test';
import assert from 'node:assert/strict';
import { before, after } from 'node:test';
import { createServer } from 'vite';

let vite, attentionItems, cappedCount, assetTotalLabel, failedRunsTrend, oldestWaitingUtc;
before(async () => {
    vite = await createServer({ server: { middlewareMode: true }, appType: 'custom', logLevel: 'silent' });
    ({ attentionItems, cappedCount, assetTotalLabel, failedRunsTrend, oldestWaitingUtc } =
        await vite.ssrLoadModule('/src/views/overview.ts'));
});
after(async () => {
    await vite?.close();
});

const now = Date.parse('2026-10-18T12:00:00Z');
const base = {
    permissions: ['recommendations.read', 'executions.read', 'assets.read', 'configured-logic.read'],
    executions: [],
    recommendations: [],
    assets: [{ id: 'a' }],
    configuredLogic: [{ id: 'c1' }],
    nowUtc: now,
};

test('nothing needs attention when everything is quiet', () => {
    const quiet = {
        ...base,
        executions: [{ logicInstanceId: 'c1', status: 'Completed', requestedAtUtc: '2026-10-18T11:00:00Z' }],
    };
    assert.deepEqual(attentionItems(quiet), []);
});

test('awaiting recommendations and recent problem runs are counted, old ones are not', () => {
    const items = attentionItems({
        ...base,
        recommendations: [
            { id: 'r1', status: 'Pending', expiresAtUtc: '2026-10-19T00:00:00Z' },
            { id: 'r2', status: 'Approved' },
        ],
        executions: [
            { logicInstanceId: 'c1', status: 'Failed', requestedAtUtc: '2026-10-18T10:00:00Z' },
            { logicInstanceId: 'c1', status: 'TimedOut', requestedAtUtc: '2026-10-10T10:00:00Z' },
        ],
    });
    assert.deepEqual(
        items.map((i) => [i.kind, i.count]),
        [
            ['decide', 1],
            ['failedRuns', 1],
        ],
    );
});

test('families the person cannot read never appear', () => {
    const items = attentionItems({
        ...base,
        permissions: ['assets.read'],
        assets: [],
        recommendations: [{ id: 'r1', status: 'Pending' }],
        executions: [{ status: 'Failed', requestedAtUtc: '2026-10-18T11:00:00Z' }],
    });
    assert.deepEqual(
        items.map((i) => i.kind),
        ['noAssets'],
    );
});

test('setup nudges: no assets, then no logic, then logic that never ran', () => {
    assert.deepEqual(
        attentionItems({ ...base, assets: [] }).map((i) => i.kind),
        ['noAssets'],
    );
    assert.deepEqual(
        attentionItems({ ...base, configuredLogic: [] }).map((i) => i.kind),
        ['noLogic'],
    );
    assert.deepEqual(
        attentionItems(base).map((i) => i.kind),
        ['idleLogic'],
    );
});

test('counts from a cut-off list say "at least" and owner totals win over the capped list', () => {
    assert.equal(cappedCount(40, 100), '40');
    assert.equal(cappedCount(100, 100), '100+');
    assert.equal(assetTotalLabel([{ assetCount: 443 }, { assetCount: 1737 }], 100, 100), '2180');
    assert.equal(assetTotalLabel([], 100, 100), '100+');
    assert.equal(assetTotalLabel(null, 12, 100), '12');
});

test('unconfirmed commands need attention only for people who may read recommendations', () => {
    const withOpen = { ...base, openControlActions: 2 };
    assert.ok(
        attentionItems(withOpen).some((i) => i.kind === 'inDoubt' && i.count === 2 && i.href === '#recommendations'),
    );
    assert.ok(!attentionItems({ ...withOpen, permissions: ['executions.read'] }).some((i) => i.kind === 'inDoubt'));
    assert.ok(!attentionItems({ ...withOpen, openControlActions: 0 }).some((i) => i.kind === 'inDoubt'));
});

test('logic coverage counts distinct assets in active revisions only, in any mode', async () => {
    const { logicCoverage } = await vite.ssrLoadModule('/src/views/overview.ts');
    const configurations = [
        {
            id: 'c1',
            activeRevisionId: 'r2',
            revisions: [
                { id: 'r1', mode: 'Shadow', assetBindings: [{ assetId: 'old' }] },
                { id: 'r2', mode: 'Recommendation', assetBindings: [{ assetId: 'a' }, { assetId: 'b' }] },
            ],
        },
        {
            id: 'c2',
            activeRevisionId: 'r3',
            revisions: [{ id: 'r3', mode: 'Shadow', assetBindings: [{ assetId: 'b' }, { assetId: 'c' }] }],
        },
        { id: 'draft', revisions: [{ id: 'r4', mode: 'Shadow', assetBindings: [{ assetId: 'd' }] }] },
    ];
    assert.deepEqual(logicCoverage(configurations), { assetCount: 3, modes: ['Recommendation', 'Shadow'] });
    assert.deepEqual(logicCoverage([]), { assetCount: 0, modes: [] });
});

test('latest runs fold a configuration to its newest run', async () => {
    const { latestRunPerConfiguration } = await vite.ssrLoadModule('/src/views/overview.ts');
    const runs = [
        { executionId: 'e1', logicInstanceId: 'c1', requestedAtUtc: '2026-12-14T10:00:00Z' },
        { executionId: 'e2', logicInstanceId: 'c1', requestedAtUtc: '2026-12-14T10:05:00Z' },
        { executionId: 'e3', logicInstanceId: 'c2', requestedAtUtc: '2026-12-14T09:00:00Z' },
        { executionId: 'e4', requestedAtUtc: '2026-12-14T08:00:00Z' },
        { requestedAtUtc: '2026-12-14T11:00:00Z' },
    ];
    assert.deepEqual(
        latestRunPerConfiguration(runs, 5).map((run) => run.executionId),
        ['e2', 'e3', 'e4'],
    );
    assert.deepEqual(
        latestRunPerConfiguration(runs, 1).map((run) => run.executionId),
        ['e2'],
    );
});

test('connection health counts failing and unchecked enabled connections and the oldest check', async () => {
    const { connectionHealth } = await vite.ssrLoadModule('/src/views/overview.ts');
    const check = (outcome, at, current = true) => ({
        isEnabled: true,
        lastTest: { outcome, testedAtUtc: at },
        lastTestIsCurrent: current,
    });
    const health = connectionHealth([
        check('Healthy', '2026-12-14T10:00:00Z'),
        check('Unreachable', '2026-12-14T10:04:00Z'),
        check('Healthy', '2026-12-14T09:00:00Z', false),
        { isEnabled: true, lastTest: null, lastTestIsCurrent: false },
        { isEnabled: false, lastTest: null, lastTestIsCurrent: false },
    ]);
    assert.deepEqual(health, { total: 5, failing: 1, unchecked: 2, oldestCheckUtc: '2026-12-14T09:00:00.000Z' });
});

test('assets with logic list active configurations only, needs-a-person first', async () => {
    const { assetsWithLogic } = await vite.ssrLoadModule('/src/views/overview.ts');
    const now = Date.parse('2026-12-14T12:00:00Z');
    const rev = (id, mode, ...assets) => ({ id, mode, assetBindings: assets.map((assetId) => ({ assetId })) });
    const configurations = [
        { id: 'c1', name: 'Pump fillage', activeRevisionId: 'r1', revisions: [rev('r1', 'Recommendation', 'a', 'b')] },
        { id: 'c2', name: 'SPM band', activeRevisionId: 'r2', revisions: [rev('r2', 'Shadow', 'b', 'c', 'd')] },
        { id: 'c3', name: 'Draft only', revisions: [rev('r3', 'Shadow', 'e')] },
    ];
    const recent = (hours) => new Date(now - hours * 3_600_000).toISOString();
    const rows = assetsWithLogic({
        configurations,
        nowUtc: now,
        recommendations: [{ id: 'x', assetId: 'a', status: 'Pending', expiresAtUtc: '2026-12-15T00:00:00Z' }],
        executions: [
            // SPM band runs once per well: only c's run failed, so d stays healthy (ADR-017).
            { executionId: 'e1', logicInstanceId: 'c2', assetIds: ['c'], status: 'Failed', requestedAtUtc: recent(1) },
            {
                executionId: 'e1d',
                logicInstanceId: 'c2',
                assetIds: ['d'],
                status: 'Completed',
                requestedAtUtc: recent(1),
            },
            {
                executionId: 'e2',
                logicInstanceId: 'c1',
                assetId: 'b',
                status: 'Completed',
                requestedAtUtc: recent(0.5),
            },
            { executionId: 'e3', logicInstanceId: 'c1', assetId: 'a', status: 'Completed', requestedAtUtc: recent(2) },
        ],
    });
    assert.deepEqual(
        rows.map((row) => [row.assetId, row.status]),
        [
            ['a', 'decide'],
            ['c', 'failed'],
            ['b', 'ok'],
            ['d', 'ok'],
        ],
    );
    assert.deepEqual(rows.find((row) => row.assetId === 'b').configurations, ['Pump fillage', 'SPM band']);
    assert.equal(
        rows.some((row) => row.assetId === 'e'),
        false,
    );
});

test('an asset whose active logic has not run yet says so, and an old failure is not an alarm', async () => {
    const { assetsWithLogic } = await vite.ssrLoadModule('/src/views/overview.ts');
    const now = Date.parse('2026-12-14T12:00:00Z');
    const configurations = [
        {
            id: 'c1',
            name: 'A',
            activeRevisionId: 'r',
            revisions: [{ id: 'r', mode: 'Shadow', assetBindings: [{ assetId: 'a' }, { assetId: 'b' }] }],
        },
    ];
    const rows = assetsWithLogic({
        configurations,
        recommendations: [],
        nowUtc: now,
        executions: [
            {
                executionId: 'e',
                logicInstanceId: 'c1',
                assetId: 'a',
                status: 'Failed',
                requestedAtUtc: '2026-12-10T00:00:00Z',
            },
        ],
    });
    assert.deepEqual(
        rows.map((row) => [row.assetId, row.status]),
        [
            ['b', 'noRuns'],
            ['a', 'ok'],
        ],
    );
});

test('a count from a full list reads "n+", and approved modules count once per module id', async () => {
    const { atLeast, approvedModuleCount } = await vite.ssrLoadModule('/src/views/overview.ts');
    assert.equal(atLeast(26, true), '26+');
    assert.equal(atLeast(3, false), '3');
    const manifest = (moduleId, version) =>
        JSON.stringify({ moduleId, version, executionProfile: 'Shadow', assetRequirements: [], dataRequirements: [] });
    const module = (moduleId, version, isEnabled) => ({
        moduleId,
        version,
        isEnabled,
        runtime: 'DotNet',
        manifestJson: manifest(moduleId, version),
    });
    assert.equal(
        approvedModuleCount([
            module('a', '1', true),
            module('a', '2', true),
            module('b', '1', true),
            module('c', '1', false),
        ]),
        2,
    );
    assert.equal(approvedModuleCount([]), 0);
});

test('groups work by connection and folds repeated failures', async () => {
    const { groupByConnection, groupFailures } = await vite.ssrLoadModule('/src/views/overview.ts');
    const connectionOf = (item) => (item.c ? { id: item.c, name: item.c.toUpperCase() } : null);
    const groups = groupByConnection([{ c: 'b' }, { c: null }, { c: 'a' }, { c: 'b' }], connectionOf);
    assert.deepEqual(
        groups.map((g) => [g.connectionId, g.items.length]),
        [
            ['b', 2],
            ['a', 1],
            [null, 1],
        ],
    );
    const run = (id, at, asset = 'w1') => ({
        executionId: id,
        assetId: asset,
        logicInstanceId: 'l1',
        requestedAtUtc: at,
    });
    // One logic that runs once per asset (ADR-017) reads as one line naming how many of its assets failed.
    const healthy = { ...run('4', '2026-12-15T09:00:00Z', 'w3'), status: 'Completed' };
    const folded = groupFailures(
        [run('1', '2026-12-15T10:00:00Z'), run('2', '2026-12-15T10:05:00Z'), run('3', '2026-12-15T10:01:00Z', 'w2')],
        [
            run('1', '2026-12-15T10:00:00Z'),
            run('2', '2026-12-15T10:05:00Z'),
            run('3', '2026-12-15T10:01:00Z', 'w2'),
            healthy,
        ],
    );
    assert.deepEqual(
        folded.map((g) => [g.latest.executionId, g.count, g.failedAssets, g.assetTotal]),
        [['2', 3, [['w1'], ['w2']], 3]],
    );
    // Runs with no configuration stay one line per asset and module.
    const adHoc = (id, at, asset) => ({ executionId: id, assetId: asset, moduleId: 'm', requestedAtUtc: at });
    assert.deepEqual(
        groupFailures([adHoc('a', '2026-12-15T10:00:00Z', 'w1'), adHoc('b', '2026-12-15T10:02:00Z', 'w2')]).map((g) => [
            g.latest.executionId,
            g.failedAssets.length,
            g.assetTotal,
        ]),
        [
            ['b', 1, 1],
            ['a', 1, 1],
        ],
    );
});

const hoursAgo = (hours) => new Date(now - hours * 3_600_000).toISOString();
const failedRun = (id, hours, status = 'Failed') => ({ executionId: id, status, requestedAtUtc: hoursAgo(hours) });

test('failed runs are compared with the day before', () => {
    const runs = [
        failedRun('a', 1),
        failedRun('b', 5, 'TimedOut'),
        failedRun('c', 30),
        { executionId: 'd', status: 'Completed', requestedAtUtc: hoursAgo(2) },
        failedRun('e', 60),
    ];
    assert.deepEqual(failedRunsTrend(runs, now, false), { difference: 1 });
    assert.deepEqual(failedRunsTrend([failedRun('a', 1)], now, false), { difference: 1 });
    assert.deepEqual(failedRunsTrend([failedRun('c', 30)], now, false), { difference: -1 });
    assert.deepEqual(failedRunsTrend([], now, false), { difference: 0 });
});

test('there is no comparison when the loaded runs stop at their limit', () => {
    assert.equal(failedRunsTrend([failedRun('a', 1)], now, true), null);
});

test('the oldest waiting proposal is found, and expired or decided ones are ignored', () => {
    const items = [
        { id: 'r1', status: 'Pending', createdAtUtc: hoursAgo(1), expiresAtUtc: '2026-10-19T00:00:00Z' },
        { id: 'r2', status: 'Pending', createdAtUtc: hoursAgo(3), expiresAtUtc: '2026-10-19T00:00:00Z' },
        { id: 'r3', status: 'Approved', createdAtUtc: hoursAgo(9) },
        { id: 'r4', status: 'Pending', createdAtUtc: hoursAgo(20), expiresAtUtc: hoursAgo(10) },
    ];
    assert.equal(oldestWaitingUtc(items, now), hoursAgo(3));
    assert.equal(oldestWaitingUtc([], now), null);
});
