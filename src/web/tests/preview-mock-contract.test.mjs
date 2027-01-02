import { test } from 'node:test';
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import process from 'node:process';
import { URL, fileURLToPath } from 'node:url';
import { checkResponse, loadSpec, validate } from '../../../tools/design-preview/mock-contract.mjs';

// The design preview draws every page from the mock in tools/design-preview. When the mock drifts from the Server's API
// (a field the page now needs is missing, an endpoint is answered with an empty list) the browser reviews quietly
// review an error state instead of the page. These tests hold the mock to the Server's OpenAPI document, which the
// Server build writes before the web tests run; without it (a web-only checkout) they are skipped.
const spec = loadSpec();
const mock = fileURLToPath(new URL('../../../tools/design-preview/mock-server.mjs', import.meta.url));

const tiny = {
  paths: {
    '/api/v1/things': { get: { responses: { 200: { content: { 'application/json': {
      schema: { type: 'array', items: { $ref: '#/components/schemas/Thing' } } } } } } } },
    '/api/v1/things/{id}': { get: { responses: { 200: { content: { 'application/json': {
      schema: { $ref: '#/components/schemas/Thing' } } } } } } },
  },
  components: { schemas: {
    Thing: { type: 'object', additionalProperties: false, properties: {
      name: { type: 'string', nullable: true }, count: { type: 'integer' }, kind: { type: 'string', enum: ['A', 'B'] },
      noun: { $ref: '#/components/schemas/Noun' }, note: { type: 'string', nullable: true } } },
    Noun: { type: 'object', additionalProperties: false, properties: { singular: { type: 'string', nullable: true } } },
  } },
};
Object.defineProperty(tiny, 'omittedWhenNull', { value: new Set(['note']) });

test('the contract check finds what a page would trip over', () => {
  const good = { name: null, count: 2, kind: 'A', noun: { singular: 'well' } };
  assert.deepEqual(validate(tiny, tiny.paths['/api/v1/things/{id}'].get.responses[200].content['application/json'].schema, good), []);
  assert.deepEqual(checkResponse(tiny, 'GET', '/api/v1/things/7', 200, { ...good, noun: null }), [], 'an object may be null');
  const problems = checkResponse(tiny, 'GET', '/api/v1/things', 200, [{ name: 'x', count: 1.5, kind: 'C', extra: true }]);
  assert.deepEqual(problems, [
    'GET /api/v1/things $[].count: is number, the API sends a whole number',
    'GET /api/v1/things $[].kind: "C" is not one of A, B',
    'GET /api/v1/things $[].noun: is missing, the API always sends it',
    'GET /api/v1/things $[].extra: is not part of the API',
  ], 'a property the Server leaves out when null (note) may be missing; others may not');
  assert.deepEqual(checkResponse(tiny, 'GET', '/api/v1/things', 200, {}), ['GET /api/v1/things $: is object, the API sends a list']);
  assert.deepEqual(checkResponse(tiny, 'GET', '/api/v1/gone', 200, []), ['GET /api/v1/gone: the Server has no such endpoint']);
});

// Node's own fetch; this test file runs in Node only.
const fetch = (...args) => globalThis.fetch(...args);

async function startMock(env) {
  const dist = mkdtempSync(join(tmpdir(), 'wsa-mock-'));
  const child = spawn(process.execPath, [mock, dist, '0'], { env: { ...process.env, ...env }, stdio: ['ignore', 'pipe', 'inherit'] });
  const port = await new Promise((resolve, reject) => {
    child.once('error', reject);
    child.once('exit', code => reject(new Error(`the mock stopped (${code})`)));
    child.stdout.on('data', chunk => { const ready = /mock ready (\d+)/.exec(String(chunk)); if (ready) resolve(Number(ready[1])); });
  });
  const base = `http://127.0.0.1:${port}`;
  return { base, stop: () => { child.kill(); rmSync(dist, { recursive: true, force: true }); } };
}

// The preview modes the reviews use: the default, the one the visual review runs (several configurations) and the estate.
for (const [label, env] of [['default', {}], ['several configurations', { LOGIC_CONFIGURATIONS_PREVIEW: '1' }],
  ['realistic estate', { OVERVIEW_ESTATE_PREVIEW: '1' }]]) {
  test(`every answer the ${label} preview gives matches the Server's API`, { skip: spec === null && 'build the Server to write its API document' }, async () => {
    const { base, stop } = await startMock(env);
    try {
      const routes = await (await fetch(`${base}/__mock/routes`)).json();
      assert.ok(routes.length > 20, 'the mock lists the routes it answers');
      for (const route of routes) await (await fetch(base + route)).text();
      const { checked, problems } = await (await fetch(`${base}/__mock/contract`)).json();
      assert.equal(checked, true, 'the mock read the API document');
      assert.deepEqual(problems, [], 'correct the mock data in tools/design-preview/mock-server.mjs to match the Server');
    } finally {
      stop();
    }
  });
}
