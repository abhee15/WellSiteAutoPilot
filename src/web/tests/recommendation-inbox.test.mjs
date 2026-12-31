/* global AbortController, Response */
import assert from 'node:assert/strict';
import { before, after, test } from 'node:test';
import { createServer } from 'vite';
import { createElement } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';

let vite, inbox, page, controls;
before(async () => {
  vite = await createServer({ server: { middlewareMode: true },
    appType: 'custom', logLevel: 'silent' });
  inbox = await vite.ssrLoadModule('/src/views/recommendationInbox.ts');
  page = await vite.ssrLoadModule('/src/views/RecommendationsPage.tsx');
  controls = await vite.ssrLoadModule('/src/views/RecommendationInboxControls.tsx');
});
after(async () => { await vite?.close(); });

const nowUtc = Date.parse('2026-10-14T12:00:00Z');
const items = [
  { id: 'b', assetId: 'asset-1', status: 'Created', code: 'PUMP',
    moduleId: 'wfd.fill', createdAtUtc: '2026-10-14T10:00:00Z',
    expiresAtUtc: '2026-10-15T12:00:00Z' },
  { id: 'a', assetId: 'asset-2', status: 'Pending', code: 'PRESSURE',
    moduleId: 'wfd.pressure', createdAtUtc: '2026-10-14T11:00:00Z',
    expiresAtUtc: '2026-10-14T11:59:59Z' },
  { id: 'c', assetId: 'asset-1', status: 'Rejected', code: 'PUMP',
    moduleId: 'wfd.fill', createdAtUtc: '2026-10-14T09:00:00Z',
    expiresAtUtc: null },
  { id: 'd', assetId: 'asset-1', status: 'Pending', code: 'PUMP',
    moduleId: 'wfd.fill', createdAtUtc: '2026-10-14T08:00:00Z',
    expiresAtUtc: null },
  // Approved by a person and not yet sent: still open work until someone executes it (gap 70).
  { id: 'e', assetId: 'asset-1', status: 'Approved', code: 'PUMP', readyToExecute: true,
    moduleId: 'wfd.fill', createdAtUtc: '2026-10-14T07:00:00Z',
    expiresAtUtc: '2026-10-15T12:00:00Z' },
  // Approved, but the server no longer marks it ready (sent, advice or too old): a closed decision.
  { id: 'f', assetId: 'asset-1', status: 'Approved', code: 'PUMP', readyToExecute: false,
    moduleId: 'wfd.fill', createdAtUtc: '2026-10-14T06:00:00Z',
    expiresAtUtc: null },
];
const criteria = { search: '', filters: [], sort: 'newest' };
const ids = rows => rows.map(item => item.id);

test('filters outstanding separately from stale and terminal decisions', () => {
  assert.deepEqual(inbox.inboxCounts(items, nowUtc), {
    awaiting: 2, ready: 1, expired: 1, decided: 2,
  });
  assert.deepEqual(ids(inbox.filterRecommendationInbox(items,
    { ...criteria, filters: ['awaiting'] }, nowUtc)), ['b', 'd']);
  assert.deepEqual(ids(inbox.filterRecommendationInbox(items,
    { ...criteria, filters: ['expired'] }, nowUtc)), ['a']);
  assert.deepEqual(ids(inbox.filterRecommendationInbox(items,
    { ...criteria, filters: ['decided'] }, nowUtc)), ['c', 'f']);
  assert.deepEqual(ids(inbox.filterRecommendationInbox(items,
    { ...criteria, filters: ['ready'] }, nowUtc)), ['e']);
});

test('an approval waiting to be executed is shown by default with those awaiting a decision, until it expires', () => {
  assert.deepEqual(ids(inbox.filterRecommendationInbox(items,
    inbox.DEFAULT_RECOMMENDATION_INBOX_CRITERIA, nowUtc)), ['b', 'd', 'e']);
  const lapsed = { ...items[4], expiresAtUtc: '2026-10-14T11:00:00Z' };
  assert.equal(inbox.recommendationIsReadyToExecute(lapsed, nowUtc), false);
  assert.equal(inbox.recommendationIsReadyToExecute({ ...items[4], readyToExecute: undefined }, nowUtc), false);
  assert.equal(inbox.recommendationNeedsPerson(items[4], nowUtc), true);
  assert.equal(inbox.recommendationNeedsPerson(items[2], nowUtc), false);
});

test('several review states can be chosen together', () => {
  assert.deepEqual(ids(inbox.filterRecommendationInbox(items,
    { ...criteria, filters: ['awaiting', 'decided'] }, nowUtc)), ['b', 'c', 'd', 'f']);
});

test('search and deterministic sorting never mutate the authorized subset', () => {
  assert.deepEqual(ids(inbox.filterRecommendationInbox(items,
    { ...criteria, search: 'ASSET-1' }, nowUtc)), ['b', 'c', 'd', 'e', 'f']);
  assert.deepEqual(ids(inbox.filterRecommendationInbox(items,
    { ...criteria, search: 'pressure' }, nowUtc)), ['a']);
  assert.deepEqual(ids(inbox.filterRecommendationInbox(items,
    { ...criteria, sort: 'oldest' }, nowUtc)), ['f', 'e', 'd', 'c', 'b', 'a']);
  assert.equal(items[0].id, 'b');
});

test('unknown expiry metadata cannot be considered safely awaiting', () => {
  const bad = { ...items[0], expiresAtUtc: 'not-a-date' };
  assert.equal(inbox.recommendationIsAwaiting(bad, nowUtc), false);
  assert.equal(inbox.recommendationIsExpired(bad, nowUtc), true);
});

test('inbox uses only same-origin uncached, abortable scoped endpoint', async () => {
  const controller = new AbortController();
  const received = await inbox.fetchRecommendationInbox(controller.signal, async (url, init) => {
    assert.equal(url, '/api/v1/recommendations?limit=50');
    assert.equal(init.method, 'GET');
    assert.equal(init.cache, 'no-store');
    assert.equal(init.credentials, 'same-origin');
    assert.equal(init.signal, controller.signal);
    return new Response(JSON.stringify(items));
  });
  assert.equal(received.length, items.length);
});

test('unauthorized and malformed responses never restore stale recommendations', async () => {
  for (const status of [401, 403]) {
    await assert.rejects(inbox.fetchRecommendationInbox(
      new AbortController().signal, async () => new Response('{}', { status })),
    /RECOMMENDATION_INBOX_ACCESS_DENIED/);
  }
  for (const body of ['{}', 'not-json', '[{"id":"x"}]', 'null']) {
    await assert.rejects(inbox.fetchRecommendationInbox(
      new AbortController().signal, async () => new Response(body)),
    /RECOMMENDATION_INBOX_INVALID_RESPONSE/);
  }
  await assert.rejects(inbox.fetchRecommendationInbox(
    new AbortController().signal, async () => new Response('{}', { status: 500 })),
  /RECOMMENDATION_INBOX_UNAVAILABLE/);
});

test('inbox SSR is read-only and cannot trigger a decision', () => {
  const html = renderToStaticMarkup(createElement(page.RecommendationInboxTable, {
    items, nowUtc,
  }));
  assert.match(html, /asset-1/);
  assert.match(html, /wfd\.fill/);
  assert.match(html, /Expired, do not act/);
  assert.equal(html.includes('<button'), false);
});

test('filter controls show authorized-window counts and accessible labels', () => {
  const html = renderToStaticMarkup(createElement(controls.RecommendationInboxControls, {
    criteria, onChange: () => {}, matchingCount: 2, loadedCount: 4,
  }));
  assert.match(html, /Recommendation inbox filters/);
  assert.match(html, /role="group"/);
  assert.match(html, /Showing 2 of 4 loaded recommendations/);
});

test('inbox page initially shows loading without displaying old suggestions', () => {
  const html = renderToStaticMarkup(createElement(page.RecommendationsPage, {
    userId: null,
  }));
  assert.match(html, /Recommendations overview/);
  assert.match(html, /Loading recommendations/);
  assert.doesNotMatch(html, /asset-1/);
});

test('decision visibility follows server permission even for a custom role name', () => {
  const deciding = renderToStaticMarkup(createElement(page.RecommendationsPage, {
    userId: 'custom-reviewer', permissions: ['recommendations.decide'],
  }));
  const readOnly = renderToStaticMarkup(createElement(page.RecommendationsPage, {
    userId: 'named-admin', permissions: [],
  }));
  assert.doesNotMatch(deciding, /Read-only review/);
  assert.match(readOnly, /Read-only review/);
});

test('the four count cards are filter buttons for the list beneath them, like the Runs cards', () => {
  const html = renderToStaticMarkup(createElement(page.RecommendationsPage, { userId: null }));
  assert.equal(html.match(/class="summary-card summary-card-action"/g)?.length, 4);
  assert.match(html, /Ready to execute/);
  assert.match(html, /aria-pressed="false"/);
});

test('a proposal reads in words and says its quantity once', async () => {
  assert.equal(inbox.recommendationProposal({ command: 'Set pump speed', quantity: 'PumpSpeed', suggestedValue: 58, unit: 'Hz' }),
    'Set pump speed: 58 Hz');
  assert.equal(inbox.recommendationProposal({ code: 'REDUCE_SPEED', quantity: 'DriveFrequency', suggestedValue: 48, unit: 'Hz' }),
    'Reduce speed: Drive frequency · 48 Hz');
  const { t } = await vite.ssrLoadModule('/src/localization.ts');
  assert.equal(t('inventory.selected', { count: 1, noun: 'facility' }), '1 facility selected');
  assert.equal(t('inventory.selected', { count: 2, noun: 'facilities' }), '2 facilities selected');
  assert.equal(t('assets.showOfType', { count: 1, name: 'Pad' }), 'Show 1 Pad asset');
});

test('a schedule interval of one uses the singular unit', async () => {
  const { intervalText } = await vite.ssrLoadModule('/src/views/logicSummary.ts');
  assert.equal(intervalText(1, 'Hours'), '1 hour');
  assert.equal(intervalText(2, 'Hours'), '2 hours');
});

test('proposals are listed under their connection and logic, awaiting first, unknown connection last', async () => {
  const { groupProposalsByLogic } = await vite.ssrLoadModule('/src/views/recommendationGroups.ts');
  const now = Date.parse('2026-12-31T12:00:00Z');
  const item = (id, asset, logic, connection, minutesAgo, status = 'Created') => ({ id, assetId: asset, configuredLogicId: logic,
    moduleId: 'm', status, connection, createdAtUtc: new Date(now - minutesAgo * 60000).toISOString(),
    expiresAtUtc: new Date(now + 3600000).toISOString() });
  const connectionOf = (r) => (r.connection ? { id: r.connection, name: r.connection.toUpperCase() } : null);
  const groups = groupProposalsByLogic([
    item('1', 'w1', 'L1', 'a', 5, 'Approved'), item('2', 'w2', 'L1', 'a', 4), item('3', 'w3', 'L1', 'a', 1),
    item('4', 'w4', 'L2', 'a', 0, 'Approved'), item('5', 'x1', 'L3', null, 2), item('6', 'w5', 'L4', 'b', 3),
    item('7', 'w6', 'L4', 'b', 6),
  ], connectionOf, now);
  assert.deepEqual(groups.map((g) => [g.name, g.awaiting, g.logics.map((l) => [l.key, l.assetCount, l.awaiting, l.items.map((i) => i.id)])]), [
    ['A', 2, [['logic:L1', 3, 2, ['3', '2', '1']], ['logic:L2', 1, 0, ['4']]]],
    ['B', 2, [['logic:L4', 2, 2, ['6', '7']]]],
    [null, 1, [['logic:L3', 1, 1, ['5']]]],
  ]);
});

test('server totals are read as whole non-negative numbers or not at all', async () => {
  const original = globalThis.fetch;
  const read = async (body, ok = true) => {
    globalThis.fetch = async () => ({ ok, json: async () => body });
    return inbox.fetchRecommendationCounts(new AbortController().signal);
  };
  try {
    assert.deepEqual(await read({ awaiting: 120, readyToExecute: 2, expired: 3, decided: 40 }),
      { awaiting: 120, ready: 2, expired: 3, decided: 40 });
    assert.equal(await read({ awaiting: -1, readyToExecute: 0, expired: 0, decided: 0 }), null);
    assert.equal(await read({ awaiting: 1.5, readyToExecute: 0, expired: 0, decided: 0 }), null);
    assert.equal(await read({ awaiting: 1, expired: 0, decided: 0 }), null);
    assert.equal(await read([]), null);
    assert.equal(await read({}, false), null);
  } finally { globalThis.fetch = original; }
});
