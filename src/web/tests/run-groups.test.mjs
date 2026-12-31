import test from 'node:test';
import assert from 'node:assert/strict';
import { before, after } from 'node:test';
import { createServer } from 'vite';

let vite, groupRuns;
before(async () => {
    vite = await createServer({ server: { middlewareMode: true }, appType: 'custom', logLevel: 'silent' });
    ({ groupRuns } = await vite.ssrLoadModule('/src/views/runGroups.ts'));
});
after(async () => {
    await vite?.close();
});

const run = (id, asset, status, at) => ({
    executionId: id,
    assetId: asset,
    logicInstanceId: 'l1',
    status,
    requestedAtUtc: at,
});
const options = {
    connectionOf: (r) => (r.assetId === 'orphan' ? null : { id: r.assetId[0], name: r.assetId[0].toUpperCase() }),
    foldKey: (r) => `${r.assetId}|${r.logicInstanceId}`,
    awaitingDecision: () => false,
};

test('folds repeats, puts failures and urgent connections first, and keeps unknown connections last', () => {
    const groups = groupRuns(
        [
            run('1', 'a1', 'Completed', '2026-12-15T10:00:00Z'),
            run('2', 'b1', 'Failed', '2026-12-15T10:01:00Z'),
            run('3', 'b1', 'Failed', '2026-12-15T10:03:00Z'),
            run('4', 'orphan', 'Failed', '2026-12-15T10:04:00Z'),
            run('5', 'a2', 'Failed', '2026-12-15T10:02:00Z'),
        ],
        options,
    );
    assert.deepEqual(
        groups.map((g) => [g.name, g.runCount]),
        [
            ['A', 2],
            ['B', 2],
            [null, 1],
        ],
    );
    // Connection A holds a failure (a2) so it sorts with B by name; its failed fold leads its completed one.
    assert.deepEqual(
        groups[0].folds.map((f) => f.latest.executionId),
        ['5', '1'],
    );
    const b = groups[1].folds;
    assert.equal(b.length, 1);
    assert.deepEqual(
        b[0].runs.map((r) => r.executionId),
        ['3', '2'],
    );
});

test('a logic that ran for several assets is one row with each asset beneath it, the neediest first (ADR-017)', () => {
    const awaiting = new Set(['w3']);
    const groups = groupRuns(
        [
            {
                executionId: 'w1',
                assetId: 'a-1',
                logicInstanceId: 'speed',
                status: 'Completed',
                requestedAtUtc: '2026-12-15T10:00:00Z',
            },
            {
                executionId: 'w2',
                assetId: 'a-2',
                logicInstanceId: 'speed',
                status: 'Failed',
                requestedAtUtc: '2026-12-15T10:00:01Z',
            },
            {
                executionId: 'w3',
                assetId: 'a-3',
                logicInstanceId: 'speed',
                status: 'Completed',
                requestedAtUtc: '2026-12-15T10:00:02Z',
            },
            {
                executionId: 'w4',
                assetId: 'a-4',
                logicInstanceId: 'speed',
                status: 'Running',
                requestedAtUtc: '2026-12-15T10:00:03Z',
            },
            {
                executionId: 'solo',
                assetId: 'a-1',
                logicInstanceId: 'fill',
                status: 'Completed',
                requestedAtUtc: '2026-12-15T09:00:00Z',
            },
            // A run that combines several assets stays a row of its own.
            {
                executionId: 'combo',
                assetIds: ['a-1', 'a-2'],
                logicInstanceId: 'speed',
                status: 'Completed',
                requestedAtUtc: '2026-12-15T08:00:00Z',
            },
        ],
        {
            connectionOf: () => ({ id: 'c', name: 'C' }),
            foldKey: (r) => `${r.assetIds?.join(',') ?? r.assetId}|${r.logicInstanceId}`,
            awaitingDecision: (r) => awaiting.has(r.executionId),
            perAssetLogicOf: (r) => (r.assetIds?.length > 1 ? null : r.logicInstanceId),
        },
    );
    const entries = groups[0].entries;
    assert.deepEqual(
        entries.map((entry) => entry.kind),
        ['logic', 'fold', 'fold'],
    );
    const logic = entries[0];
    assert.equal(logic.logicId, 'speed');
    assert.deepEqual(
        logic.folds.map((fold) => fold.latest.executionId),
        ['w2', 'w3', 'w4', 'w1'],
    );
    assert.deepEqual(logic.summary, { failed: 1, awaiting: 1, pending: 1, healthy: 1 });
    assert.equal(logic.latest.executionId, 'w4');
    assert.deepEqual(
        entries
            .slice(1)
            .map((entry) => entry.fold.latest.executionId)
            .sort(),
        ['combo', 'solo'],
    );
    // Without the option every fold stays a row of its own, as before.
    const flat = groupRuns([], { connectionOf: () => null, foldKey: () => '', awaitingDecision: () => false });
    assert.deepEqual(flat, []);
});
