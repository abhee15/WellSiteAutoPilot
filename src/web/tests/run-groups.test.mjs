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
