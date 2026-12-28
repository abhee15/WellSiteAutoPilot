import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { describe, expect, it } from 'vitest';
import { ruleFunctions, ruleKeywords, ruleLimits } from '../../src/views/rulesContract.generated';
import {
  addParameter,
  alarmIdValid,
  functionNames,
  logicProblems,
  nameProblem,
  outcomeCodeValid,
  parameterProblems,
  parseRules,
  serializeRules,
  setParameterKind,
  updateParameter,
} from '../../src/views/rulesModel';

// The server checks this file is valid, uses every property of the published schema and reads back unchanged
// (RulesContractChecks), so the editor model reading and writing it unchanged means no field is lost on either side.
const complete = JSON.parse(
  readFileSync(resolve(__dirname, '../../../../tests/fixtures/rules-definition-complete.json'), 'utf8'),
) as { inputs: { name: string }[]; definition: Record<string, unknown> };

describe('the editor model follows the published rules contract', () => {
  it('reads and writes a definition that uses every field without losing or changing any', () => {
    const model = parseRules(JSON.stringify(complete.definition));
    expect(model).not.toBeNull();
    expect(JSON.parse(serializeRules(model!)!)).toEqual(complete.definition);
  });

  it('finds nothing missing in that definition', () => {
    const model = parseRules(JSON.stringify(complete.definition))!;
    const inputs = complete.inputs.map((input) => input.name);
    expect(parameterProblems(model, inputs).size).toBe(0);
    expect(logicProblems(model, inputs)).toEqual({
      calculations: false,
      rules: false,
      state: false,
      audits: false,
      tables: false,
    });
  });

  it('offers exactly the functions the server evaluates and reserves them and the keywords as names', () => {
    expect(functionNames).toEqual(ruleFunctions.map((item) => item.name));
    for (const name of [...functionNames, ...ruleKeywords])
      expect(nameProblem(name.toUpperCase(), new Set(), true)).toBe('name');
  });

  it('refuses the outcome code the engine keeps for itself', () => {
    expect(outcomeCodeValid('HOLD_SPEED')).toBe(true);
    expect(outcomeCodeValid('NO_RULE_MATCHED')).toBe(false);
    expect(outcomeCodeValid('A'.repeat(ruleLimits.maximumCodeLength + 1))).toBe(false);
    expect(alarmIdValid('high-fill')).toBe(true);
    expect(alarmIdValid('a'.repeat(ruleLimits.maximumAlarmIdLength + 1))).toBe(false);
  });

  it('flags a choice setting with a blank, too long or excess value, as the server would', () => {
    const base = setParameterKind(addParameter(parseRules(null)!, 'Mode'), 0, 'enum');
    const withValues = (values: string[]) => parameterProblems(updateParameter(base, 0, { values }), []).get(0);
    expect(withValues(['Hold', 'Push'])).toBeUndefined();
    expect(withValues(['Hold', ' '])).toBe('values');
    expect(withValues(['x'.repeat(ruleLimits.maximumEnumValueLength + 1)])).toBe('values');
    expect(withValues(Array.from({ length: ruleLimits.maximumEnumValues + 1 }, (_, at) => 'V' + at))).toBe('values');
  });
});
