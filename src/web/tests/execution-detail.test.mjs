/* global AbortController, Response, DOMException */
import assert from 'node:assert/strict';
import { after, before, test } from 'node:test';
import { createServer } from 'vite';
import { createElement } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';

let vite;
let detail;
let panel;

before(async () => {
  vite = await createServer({
    server: { middlewareMode: true },
    appType: 'custom',
    logLevel: 'silent',
  });
  detail = await vite.ssrLoadModule('/src/views/executionDetail.ts');
  panel = await vite.ssrLoadModule('/src/views/ExecutionDetailPanel.tsx');
});

after(async () => {
  await vite?.close();
});

const id = 'd875c27a-8a9c-4f3d-85cb-24f097b956dc';
const secondId = 'c091e224-ff0e-4dbf-96d8-69303b289f07';
const response = {
  executionId: id,
  status: 'Completed',
  moduleId: 'weatherford.fillage',
  resultCode: 'SUCCESS',
};

test('execution inspection uses only the server-authorized detail endpoint', async () => {
  let called = 0;
  const controller = new AbortController();
  const loaded = await detail.fetchExecutionDetail(id, controller.signal, async (url, options) => {
    called++;
    assert.equal(url, '/api/v1/executions/' + id);
    assert.equal(options.method, 'GET');
    assert.equal(options.credentials, 'same-origin');
    assert.equal(options.cache, 'no-store');
    assert.equal(options.signal, controller.signal);
    return new Response(JSON.stringify(response), { status: 200 });
  });
  assert.deepEqual(loaded, response);
  assert.equal(called, 1);
});

test('invalid IDs never reach the server', async () => {
  let called = 0;
  await assert.rejects(detail.fetchExecutionDetail(
    '../outside', new AbortController().signal, async () => {
      called++;
      return new Response('{}');
    },
  ), { kind: 'invalidRequest' });
  assert.equal(called, 0);
});

test('expired access, missing records, and server failure fail closed', async () => {
  for (const [status, kind] of [
    [401, 'accessDenied'], [403, 'accessDenied'],
    [404, 'notFound'], [500, 'unavailable'],
  ]) {
    await assert.rejects(
      detail.fetchExecutionDetail(id, new AbortController().signal,
        async () => new Response('{}', { status })),
      { kind },
    );
  }
});

test('mismatched identity, invalid JSON and missing status never display stale data', async () => {
  for (const body of [
    JSON.stringify({ ...response, executionId: secondId }),
    JSON.stringify({ executionId: id }),
    'not-json',
    'null',
  ]) {
    await assert.rejects(
      detail.fetchExecutionDetail(id, new AbortController().signal,
        async () => new Response(body, { status: 200 })),
      { kind: 'invalidResponse' },
    );
  }
});

test('cancellation signal reaches fetch and abort propagates', async () => {
  const controller = new AbortController();
  controller.abort();
  await assert.rejects(
    detail.fetchExecutionDetail(id, controller.signal, async (_url, options) => {
      assert.equal(options.signal.aborted, true);
      throw new DOMException('Operation cancelled', 'AbortError');
    }),
    { name: 'AbortError' },
  );
});

test('output preview is bounded, plain text, and does not modify payloads', () => {
  assert.deepEqual(detail.previewExecutionOutput(null), { text: '', truncated: false });
  assert.deepEqual(detail.previewExecutionOutput('<script>x</script>'), {
    text: '<script>x</script>', truncated: false,
  });
  const longOutput = 'a'.repeat(detail.MAX_EXECUTION_OUTPUT_PREVIEW + 100);
  const preview = detail.previewExecutionOutput(longOutput);
  assert.equal(preview.text.length, detail.MAX_EXECUTION_OUTPUT_PREVIEW);
  assert.equal(preview.truncated, true);
  assert.equal(longOutput.length, detail.MAX_EXECUTION_OUTPUT_PREVIEW + 100);
  assert.equal(detail.formatDetailTimestamp('invalid'), '—');
  assert.match(detail.formatDetailTimestamp('2026-10-14T12:00:00Z'), /2026/);
});

test('panel initially displays a safe loading state, never stale detail', () => {
  const html = renderToStaticMarkup(createElement(panel.ExecutionDetailPanel, {
    executionId: id,
    onClose: () => {},
  }));
  assert.match(html, /role="region"/);
  assert.match(html, /Loading execution details/);
  assert.match(html, /Close/);
  assert.doesNotMatch(html, /SUCCESS/);
});

test('detail renderer escapes untrusted output and displays bounded operational metadata', () => {
  const html = renderToStaticMarkup(createElement(panel.ExecutionDetailContent, {
    detail: {
      ...response,
      correlationId: 'corr-123',
      trigger: 'Scheduled',
      mode: 'Shadow',
      requestContractVersion: 2,
      outputJson: '<img src=x onerror=alert(1)>',
    },
  }));
  assert.match(html, /corr-123/);
  assert.match(html, /Scheduled/);
  assert.match(html, /Shadow/);
  assert.match(html, /weatherford\.fillage/);
  assert.match(html, /&lt;img src=x onerror=alert\(1\)&gt;/);
  assert.doesNotMatch(html, /<img src=x/);
  const oversized = renderToStaticMarkup(createElement(panel.ExecutionDetailContent, {
    detail: { ...response, outputJson: 'a'.repeat(detail.MAX_EXECUTION_OUTPUT_PREVIEW + 200) },
  }));
  assert.match(oversized, /Preview limited to the first 4,096 characters/);
});


test('input observations fail closed on malformed or oversized output and cap visible telemetry', () => {
  assert.deepEqual(detail.executionInputObservations('null'), []);
  assert.deepEqual(detail.executionInputObservations('not json'), []);
  assert.deepEqual(detail.executionInputObservations(' '.repeat(1048577)), []);
  const row = { requirementId: 'fillage', assetId: id, quantity: 'PumpFillage',
    value: 82, unit: '%', quality: 'Good', timestampUtc: '2026-10-16T12:00:00Z', source: 'simulator' };
  assert.equal(detail.executionInputObservations(JSON.stringify({ inputObservations: Array(120).fill(row) })).length, 100);
  assert.deepEqual(detail.executionInputObservations(JSON.stringify({ inputObservations: [
    { ...row, value: null }, { ...row, source: 'x'.repeat(513) }, null
  ] })), []);
});

test('history provenance joins its input by requirement and asset and ignores malformed windows', () => {
  const row = { requirementId: 'fillage', assetId: id, quantity: 'PumpFillage',
    value: 82, unit: '%', quality: 'Good', timestampUtc: '2026-10-16T12:00:00Z', source: 'foresite' };
  const window = { windowStartUtc: '2026-10-16T11:00:00Z', windowEndUtc: '2026-10-16T12:00:00Z', sampleCount: 12,
    excludedSampleCount: 2, coveredSeconds: 3000, firstSampleUtc: '2026-10-16T11:10:00Z', lastSampleUtc: '2026-10-16T11:58:00Z' };
  const [joined] = detail.executionInputObservations(JSON.stringify({ inputObservations: [row],
    inputHistory: [{ requirementId: 'fillage', assetId: id, window }] }));
  assert.deepEqual(joined.history, window);
  assert.equal(detail.historySummary(joined.history), '12 samples covering 50 of 60 min · 2 bad-quality samples left out');
  const [bare] = detail.executionInputObservations(JSON.stringify({ inputObservations: [row],
    inputHistory: [{ requirementId: 'fillage', assetId: id, window: { ...window, sampleCount: -1 } }] }));
  assert.equal(bare.history, undefined);
});

test('failed input diagnostics show bounded missing/uncertain evidence without treating scan time as freshness', () => {
  const row = { requirementId: 'fillage', assetId: id, connectionId: secondId, quantity: 'PumpFillage',
    value: null, unit: null, quality: 'Unknown', timestampUtc: '2026-10-27T05:00:00Z',
    retrievedAtUtc: '2026-10-27T05:01:00Z', timestampKind: 'UnverifiedScan',
    outcomeCode: 'EXECUTION_INPUT_TIMESTAMP_UNVERIFIED', private: 'SECRET' };
  const outputJson = JSON.stringify({ inputDiagnostics: Array(100).fill(row) });
  const rows = detail.executionInputObservations(outputJson);
  assert.equal(rows.length, 64);
  assert.equal(rows[0].value, null);
  assert.equal(rows[0].source, secondId);
  assert.equal(rows[0].private, undefined);
  assert.deepEqual(detail.executionInputObservations(JSON.stringify({ inputDiagnostics: [{ ...row, outcomeCode: '<script>' }] })), []);
  const html = renderToStaticMarkup(createElement(panel.ExecutionDetailContent, {
    detail: { ...response, status: 'Failed', failureCode: row.outcomeCode, outputJson: JSON.stringify({ inputDiagnostics: [row] }) },
  }));
  assert.match(html, /Unverified scan time; measurement freshness is unknown/);
  assert.match(html, /EXECUTION_INPUT_TIMESTAMP_UNVERIFIED/);
  assert.match(html, /Retrieved at/);
});


test('a refused read shows what the provider itself said, on the input and beside the run failure (gap 42)', () => {
  const said = 'Failed to execute UIS command GETSPDATA on well 10 (UNIT05.UIS::AEPOC_00001).';
  const row = { requirementId: 'pumpoff', assetId: id, connectionId: secondId, quantity: 'SetPoints:POLoadSP',
    value: null, unit: null, quality: 'Unknown', timestampUtc: null, retrievedAtUtc: null, timestampKind: null,
    outcomeCode: 'FORESITE_SETPOINTS_ERROR', providerMessage: said };
  const [kept] = detail.executionInputObservations(JSON.stringify({ inputDiagnostics: [row] }));
  assert.equal(kept.providerMessage, said);
  // Only one bounded line of text is shown; anything else loses the message, never the row.
  for (const bad of ['two\nlines', 'x'.repeat(detail.PROVIDER_MESSAGE_MAXIMUM + 1), 42, '']) {
    const [rowOnly] = detail.executionInputObservations(JSON.stringify({ inputDiagnostics: [{ ...row, providerMessage: bad }] }));
    assert.equal(rowOnly.outcomeCode, 'FORESITE_SETPOINTS_ERROR');
    assert.equal(rowOnly.providerMessage, undefined);
  }
  assert.equal(detail.failureProviderMessage('FORESITE_SETPOINTS_ERROR', [kept]), said);
  assert.equal(detail.failureProviderMessage('EXECUTION_INPUT_STALE', [kept]), null);
  assert.equal(detail.failureProviderMessage(null, [kept]), null);
  const html = renderToStaticMarkup(createElement(panel.ExecutionDetailContent, {
    detail: { ...response, status: 'Failed', failureCode: row.outcomeCode, outputJson: JSON.stringify({ inputDiagnostics: [row] }) },
  }));
  assert.equal(html.split("Provider&#x27;s message").length - 1, 2, 'shown on the run summary and on the input');
  assert.match(html, /<dd>Failed to execute UIS command GETSPDATA on well 10 \(UNIT05\.UIS::AEPOC_00001\)\.<\/dd>/);
  const injected = renderToStaticMarkup(createElement(panel.ExecutionDetailContent, {
    detail: { ...response, status: 'Failed', failureCode: row.outcomeCode,
      outputJson: JSON.stringify({ inputDiagnostics: [{ ...row, providerMessage: '<img src=x onerror=alert(1)>' }] }) },
  }));
  assert.doesNotMatch(injected, /<img/);
});

test('a reading refused for its unit says what it came in and what the module declares (gap 62)', () => {
  const row = { requirementId: 'run', assetId: id, connectionId: secondId, quantity: 'TMRUNT',
    value: 78660, unit: 'second', quality: 'Good', timestampUtc: '2026-12-28T05:00:00Z', retrievedAtUtc: '2026-12-28T05:00:01Z',
    timestampKind: null, outcomeCode: 'EXECUTION_INPUT_UNIT_MISMATCH', declaredUnit: 's' };
  const [kept] = detail.executionInputObservations(JSON.stringify({ inputDiagnostics: [row] }));
  assert.equal(kept.unit, 'second');
  assert.equal(kept.declaredUnit, 's');
  assert.equal(detail.unitMismatchText('second', 's'), 'The reading came in second, but the module declares s.');
  assert.equal(detail.unitMismatchText('s', 's'), null);
  assert.equal(detail.unitMismatchText(null, 's'), null);
  // The declared unit is shown only beside a unit mismatch, and only as one short line.
  for (const other of [{ outcomeCode: 'EXECUTION_INPUT_STALE' }, { declaredUnit: 'x'.repeat(detail.UNIT_MAXIMUM + 1) }, { declaredUnit: 'a\nb' }]) {
    const [rowOnly] = detail.executionInputObservations(JSON.stringify({ inputDiagnostics: [{ ...row, ...other }] }));
    assert.equal(rowOnly.declaredUnit, undefined);
  }
  const html = renderToStaticMarkup(createElement(panel.ExecutionDetailContent, {
    detail: { ...response, status: 'Failed', failureCode: row.outcomeCode, outputJson: JSON.stringify({ inputDiagnostics: [row] }) },
  }));
  assert.match(html, /<dd>The reading came in second, but the module declares s\.<\/dd>/);
});

test('stale controller acquisition retains Good quality and scan provenance without an unverified warning', () => {
  const row = { requirementId: 'fillage', assetId: id, connectionId: secondId, quantity: 'PumpFillage',
    value: 82, unit: '%', quality: 'Good', timestampUtc: '2026-10-27T05:00:00Z',
    retrievedAtUtc: '2026-10-27T05:05:00Z', timestampKind: 'ControllerScan', outcomeCode: 'EXECUTION_INPUT_STALE' };
  const outputJson = JSON.stringify({ inputDiagnostics: [row] });
  const rows = detail.executionInputObservations(outputJson);
  assert.equal(rows.length, 1);
  assert.equal(rows[0].quality, 'Good');
  assert.equal(rows[0].timestampKind, 'ControllerScan');
  assert.deepEqual(detail.executionInputObservations(JSON.stringify({ inputDiagnostics: [{ ...row, timestampKind: 'PRIVATE' }] })), []);
  const html = renderToStaticMarkup(createElement(panel.ExecutionDetailContent, {
    detail: { ...response, status: 'Failed', failureCode: row.outcomeCode, outputJson },
  }));
  assert.match(html, /EXECUTION_INPUT_STALE/);
  assert.match(html, /82/);
  assert.match(html, /Good/);
  assert.doesNotMatch(html, /Unverified scan time/);
});


test('execution detail displays pinned package and saved connection revision rather than current catalog identity', () => {
  const provenance = { packageSha256: 'a'.repeat(64), connectionsTruncated: false,
    connections: [{ connectionId: secondId, revision: 7, assetCount: 2 }] };
  assert.equal(detail.executionProvenance({ ...response, provenance }).packageSha256, 'a'.repeat(64));
  assert.equal(detail.executionProvenance({ ...response, provenance: { ...provenance, packageSha256: '<script>' } }), null);
  const html = renderToStaticMarkup(createElement(panel.ExecutionDetailContent, { detail: { ...response, provenance } }));
  assert.match(html, /Pinned package SHA-256/);
  assert.match(html, /Saved source connections/);
  assert.match(html, /revision 7/);
  assert.match(html, /2 assets/);
  assert.match(html, new RegExp(secondId));
});


test('durations, input age and names read as plain words', () => {
  assert.equal(detail.formatDuration(45_000), '45 s');
  assert.equal(detail.formatDuration(185_000), '3 min 5 s');
  assert.equal(detail.formatDuration(3_720_000), '1 h 2 min');
  assert.equal(detail.formatDuration(-1), '—');
  assert.equal(detail.runDuration({ startedAtUtc: '2026-10-28T03:33:28Z', completedAtUtc: '2026-10-28T03:33:29Z' }), '1 s');
  assert.equal(detail.runDuration({ startedAtUtc: '2026-10-28T03:33:28Z', completedAtUtc: null }), null);
  assert.equal(detail.runDuration({ startedAtUtc: '2026-10-28T03:33:30Z', completedAtUtc: '2026-10-28T03:33:28Z' }), null);
  assert.equal(detail.ageWhenRead('2026-10-28T02:51:35Z', '2026-10-28T03:33:29Z'), '42 min old when read');
  assert.equal(detail.ageWhenRead('2026-10-28T04:00:00Z', '2026-10-28T03:33:29Z'), null);
  assert.equal(detail.ageWhenRead(null, '2026-10-28T03:33:29Z'), null);
  assert.equal(detail.humanizeName('pump-fillage'), 'Pump fillage');
  assert.equal(detail.humanizeName('PumpFillage'), 'Pump fillage');
});

test('a module result is split into its collections, bounded, and ignores values of the wrong shape', () => {
  const summary = detail.executionResultSummary(JSON.stringify({
    engineeringResults: [{ id: 'observed-value', assetId: 'a1', quantity: 'PumpFillage', value: 99.6, unit: '%' },
      { id: 'structured', value: { schemaId: 's', data: {} } }, { id: 'bad', value: Infinity }, null, 'x'],
    recommendations: [{ title: 'Raise', detail: 'Because', assetId: 'a1', suggestedValue: 60, unit: '%' }, { detail: 'no title' }],
    controlIntents: [{ command: 'SetTarget', assetId: 'a1', requestedValue: 60, unit: '%', reasonCode: 'LOW' }],
    stateUpdates: { 'last-checked': 'today', nested: { a: 1 } },
    alarmIntents: [{ alarmId: 'VSD_Minimum_Fillage', action: 'set', source: 'rule:Reduce' }, { alarmId: 'Old', action: 'toggle' }, { action: 'clear' }],
    actionGroups: [
      { groupId: 'Retune', status: 'proposed', reason: null, reasonCode: null, failedInvariant: null,
        members: [{ setpoint: 'Min', suggestedValue: 5, previousValue: 4, unit: 'spm', changed: true }, { setpoint: 'Max', suggestedValue: 'x', previousValue: 9 }],
        rollback: [{ setpoint: 'Min', value: 4, unit: 'spm' }] },
      { groupId: 'Held', status: 'held', reason: 'Window too small', reasonCode: 'WINDOW', failedInvariant: 'MinWindow', members: [], rollback: [] },
      { groupId: 'Odd', status: 'maybe' }],
    decisions: [{ decisionId: 'speed', outcomeCode: 'RAISE', ruleId: 'raise', reason: 'Fillage high', reasonCode: 'HIGH' },
      { decisionId: 'alarm', outcomeCode: 'NO_RULE_MATCHED', ruleId: null, reason: null }, { outcomeCode: 'X' }] }));
  assert.deepEqual(summary.decisions, [
    { decisionId: 'speed', outcomeCode: 'RAISE', ruleId: 'raise', title: null, reason: 'Fillage high', reasonCode: 'HIGH' },
    { decisionId: 'alarm', outcomeCode: 'NO_RULE_MATCHED', ruleId: null, title: null, reason: null, reasonCode: null }]);
  assert.equal(summary.rule, null);
  assert.deepEqual(summary.actionGroups, [
    { groupId: 'Retune', status: 'proposed', reason: null, reasonCode: null, failedInvariant: null,
      members: [{ setpoint: 'Min', suggestedValue: 5, previousValue: 4, unit: 'spm', changed: true }], rollback: [{ setpoint: 'Min', value: 4, unit: 'spm' }] },
    { groupId: 'Held', status: 'held', reason: 'Window too small', reasonCode: 'WINDOW', failedInvariant: 'MinWindow', members: [], rollback: [] }]);
  assert.deepEqual(summary.alarmIntents, [{ alarmId: 'VSD_Minimum_Fillage', action: 'set', source: 'rule:Reduce' }]);
  assert.deepEqual(summary.engineering, [{ id: 'observed-value', assetId: 'a1', quantity: 'PumpFillage', value: 99.6, unit: '%' }]);
  assert.deepEqual(summary.recommendations, [{ title: 'Raise', detail: 'Because', assetId: 'a1', value: 60, unit: '%' }]);
  assert.deepEqual(summary.controlIntents, [{ command: 'SetTarget', assetId: 'a1', value: 60, unit: '%', reasonCode: 'LOW' }]);
  assert.deepEqual(summary.stateUpdates, [{ label: 'Last checked', value: 'today' }]);
  const none = { engineering: [], recommendations: [], controlIntents: [], stateUpdates: [], alarmIntents: [], actionGroups: [], decisions: [], rule: null };
  for (const bad of [null, '', 'not json', '[1]', 'null', ' '.repeat(1048577)]) assert.deepEqual(detail.executionResultSummary(bad), none);
  assert.deepEqual(detail.executionResultSummary(JSON.stringify({ engineeringResults: 'x', stateUpdates: [1] })), none);
  assert.equal(detail.executionResultSummary(JSON.stringify({ engineeringResults: Array.from({ length: 100 }, (_, i) => ({ id: 'r' + i, value: i })) })).engineering.length, 64);
  assert.deepEqual(detail.describeExecutionOutput(JSON.stringify({ outcomeCode: 'X', engineeringResults: [], recommendations: [],
    controlIntents: [], stateUpdates: {}, decisions: [], rule: null, other: 1 })).map(row => row.label), ['Other']);
});

test('a run names the rule that decided it in the author\'s words, not the outcome code (gap 64)', () => {
  const outputJson = JSON.stringify({ outcomeCode: 'EFF_LOW_FAST', engineeringResults: [], recommendations: [], controlIntents: [],
    stateUpdates: {}, rule: { ruleId: 'LowEffFast', title: 'Low efficiency at high speed',
      reason: 'Efficiency is 31% at 9.2 SPM: slowing the pump should help.', reasonCode: 'EFF_LOW_FAST' } });
  assert.deepEqual(detail.executionResultSummary(outputJson).rule, { ruleId: 'LowEffFast', title: 'Low efficiency at high speed',
    reason: 'Efficiency is 31% at 9.2 SPM: slowing the pump should help.', reasonCode: 'EFF_LOW_FAST' });
  const html = renderToStaticMarkup(createElement(panel.ExecutionDetailContent, {
    detail: { ...response, resultCode: 'EFF_LOW_FAST', outputJson } }));
  assert.match(html, /<span title="EFF_LOW_FAST">Low efficiency at high speed<\/span>/);
  assert.match(html, /Efficiency is 31% at 9\.2 SPM: slowing the pump should help\./);
  assert.doesNotMatch(html, />Eff low fast</);
  // A rule with no title, or an output from before rules were named, still reads as the outcome in words.
  const untitled = renderToStaticMarkup(createElement(panel.ExecutionDetailContent, {
    detail: { ...response, resultCode: 'EFF_LOW_FAST', outputJson: JSON.stringify({ outcomeCode: 'EFF_LOW_FAST', rule: { ruleId: 'LowEffFast', title: null } }) } }));
  assert.match(untitled, /<span title="EFF_LOW_FAST">Eff low fast<\/span>/);
  assert.equal(detail.executionResultSummary(JSON.stringify({ rule: [1] })).rule, null);
  // Each of several decisions names its rule by title.
  const several = renderToStaticMarkup(createElement(panel.ExecutionDetailContent, {
    detail: { ...response, resultCode: 'DECISIONS_EVALUATED', outputJson: JSON.stringify({ outcomeCode: 'DECISIONS_EVALUATED',
      decisions: [{ decisionId: 'Speed', outcomeCode: 'SLOW', ruleId: 'Slow', title: 'Slow the pump', reason: 'Short.' }] }) } }));
  assert.match(several, /decided by rule Slow the pump/);
});

test('output is shown as labelled rows, bounded, without the input readings, and never as markup', () => {
  const rows = detail.describeExecutionOutput(JSON.stringify({ recommendedFrequency: 52.5, ok: true, nothing: null,
    nested: { a: 1 }, long: 'x'.repeat(300), inputDiagnostics: [{ a: 1 }], inputObservations: [] }));
  assert.deepEqual(rows.map(row => row.label), ['Recommended frequency', 'Ok', 'Nothing', 'Nested', 'Long']);
  assert.equal(rows[0].value, '52.5');
  assert.equal(rows[2].value, '—');
  assert.equal(rows[3].value, '{"a":1}');
  assert.equal(rows[4].value.length, 201);
  assert.equal(detail.describeExecutionOutput(JSON.stringify(Object.fromEntries(Array.from({ length: 30 }, (_, i) => ['k' + i, i])))).length, 20);
  for (const bad of [null, '', 'not json', '[1,2]', '"text"', 'null', ' '.repeat(1048577)]) assert.deepEqual(detail.describeExecutionOutput(bad), []);
  assert.equal(detail.prettyExecutionOutput('{"a":1}'), '{\n  "a": 1\n}');
  assert.equal(detail.prettyExecutionOutput('<b>plain</b>'), '<b>plain</b>');
  assert.equal(detail.prettyExecutionOutput(null), '');
});

test('structured evidence retains arrays and is displayed without numeric coercion', () => {
  const value = { schemaId: 'cards/v1', data: [{ position: [0, 1], load: [10, 20] }] };
  const output = JSON.stringify({ valueContractVersion: 2,
    inputObservations: [{ requirementId: 'cards', value }],
    engineeringResults: [{ id: 'curve', value }] });
  const entries = detail.structuredExecutionValues(output);
  assert.equal(entries.length, 2);
  assert.deepEqual(JSON.parse(entries[0].json), value.data);
  assert.deepEqual(detail.executionInputObservations(output), []);
  const html = renderToStaticMarkup(createElement(panel.ExecutionDetailContent,
    { detail: { ...response, outputJson: output } }));
  assert.match(html, /Structured inputs and results/);
  assert.match(html, /cards\/v1/);
  assert.deepEqual(detail.structuredExecutionValues('{bad'), []);
  assert.deepEqual(detail.structuredExecutionValues('x'.repeat(524289)), []);
});
