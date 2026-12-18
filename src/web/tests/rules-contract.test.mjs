import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { outputFile, renderRulesContract } from '../scripts/generate-rules-contract.mjs';

// The C# side checks modules/authoring/schemas is current with the rules code (RulesContractChecks); this checks the web
// types generated from those files are current with them, so a server change reaches the editor only through both files.
test('the generated rules contract is current with modules/authoring/schemas', async () => {
  const current = readFileSync(outputFile, 'utf8').replaceAll('\r\n', '\n');
  assert.equal(current, await renderRulesContract(), 'Run: npm run generate-rules-contract (in src/web), then commit.');
});
