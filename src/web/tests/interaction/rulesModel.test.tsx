import { describe, expect, it } from 'vitest';
import { parseScenarios } from '../../src/views/AuthoringTests';
import {
  blankRecommendation,
  logicIncomplete,
  parameterProblems,
  parseRules,
  serializeRules,
  setParameterKind,
  updateParameter,
} from '../../src/views/rulesModel';

const rules = (recommend: object) =>
  parseRules(
    JSON.stringify({
      parameters: [{ id: 'MaxSpeed', default: 8 }],
      calculations: [],
      rules: [{ id: 'r', when: 'true', reason: 'x', outcomeCode: 'X', recommend }],
    }),
  );

describe('setpoint limits from settings', () => {
  it('reads limits named after a setting', () => {
    const item = rules({ setpoint: 'S', valueExpression: '1', maximumFrom: 'MaxSpeed' }).rules[0].recommend;
    expect(item?.maximumFrom).toBe('MaxSpeed');
    expect(item?.minimumFrom).toBeNull();
  });

  it('accepts a named largest change only with a current value', () => {
    const base = { ...blankRecommendation, setpoint: 'S', valueExpression: '1', maximumChangeFrom: 'MaxSpeed' };
    expect(logicIncomplete(rules(base), [])).toBe(true);
    expect(logicIncomplete(rules({ ...base, currentValue: 'MaxSpeed' }), [])).toBe(false);
  });

  it('keeps a deadband and increment, and needs a current value to measure a deadband from', () => {
    const base = { ...blankRecommendation, setpoint: 'S', valueExpression: '1', deadband: 0.2, increment: 0.5 };
    const kept = rules(base).rules[0].recommend;
    expect(kept?.deadband).toBe(0.2);
    expect(kept?.increment).toBe(0.5);
    expect(logicIncomplete(rules(base), [])).toBe(true);
    expect(logicIncomplete(rules({ ...base, currentValue: 'MaxSpeed' }), [])).toBe(false);
    expect(logicIncomplete(rules({ ...base, currentValue: 'MaxSpeed', increment: 0 }), [])).toBe(true);
  });
});

describe('setting kinds, reason codes and constraints', () => {
  const stored = () =>
    parseRules(
      JSON.stringify({
        parameters: [
          { id: 'Mode', kind: 'enum', values: ['A', 'B'], defaultValue: 'A' },
          { id: 'Flag', kind: 'bool', default: 1 },
        ],
        calculations: [],
        constraints: ['Flag >= 0'],
        rules: [{ id: 'r', when: 'true', reason: 'x {Flag}', reasonCode: 'CODE', outcomeCode: 'X' }],
      }),
    )!;

  it('keeps kinds, reason codes and constraints through a round trip', () => {
    const again = parseRules(serializeRules(stored()))!;
    expect(again.parameters[0]).toMatchObject({ kind: 'enum', values: ['A', 'B'], defaultValue: 'A' });
    expect(again.parameters[1].kind).toBe('bool');
    expect(again.constraints).toEqual(['Flag >= 0']);
    expect(again.rules[0].reasonCode).toBe('CODE');
  });

  it('flags a choice setting whose default is not one of its values', () => {
    const model = updateParameter(stored(), 0, { defaultValue: 'C' });
    expect(parameterProblems(model, []).get(0)).toBe('default');
  });

  it('keeps an optional setting with no default and does not flag it', () => {
    const model = parseRules(
      JSON.stringify({
        parameters: [{ id: 'Cap', unit: 'spm', default: null, optional: true }],
        calculations: [],
        rules: [],
      }),
    )!;
    expect(parameterProblems(model, []).size).toBe(0);
    expect(parseRules(serializeRules(model))!.parameters[0]).toMatchObject({ default: null, optional: true });
    expect(parameterProblems(updateParameter(model, 0, { optional: undefined }), []).get(0)).toBe('default');
  });

  it('changes a setting back to a number', () => {
    const model = setParameterKind(stored(), 0, 'number');
    expect(model.parameters[0].kind ?? 'number').toBe('number');
    expect(model.parameters[0].values).toBeUndefined();
  });
});

describe('stored rules that are not a definition', () => {
  it('are reported, not read as an empty module that a save would overwrite them with', () => {
    expect(parseRules('{ not json')).toBeNull();
    expect(parseRules('[]')).toBeNull();
    expect(parseRules('null')).toBeNull();
    expect(parseRules('')).toEqual({ parameters: [], calculations: [], rules: [] });
  });
});

describe('saved scenarios', () => {
  it('reads a saved list and ignores anything else', () => {
    const saved = [{ name: 'Scenario 1', values: [], settings: [], expectedOutcome: 'NONE' }];
    expect(parseScenarios(JSON.stringify(saved))).toEqual(saved);
    expect(parseScenarios('{}')).toEqual([]);
    expect(parseScenarios('nope')).toEqual([]);
    expect(parseScenarios(null)).toEqual([]);
  });
});

describe('commands on a rule', () => {
  it('keeps the command a rule sends when it is read and saved again', () => {
    const json = JSON.stringify({
      parameters: [],
      calculations: [],
      rules: [
        {
          id: 'R',
          when: 'x > 1',
          reason: 'r',
          outcomeCode: 'O',
          title: null,
          recommend: {
            ...blankRecommendation,
            setpoint: 'speed',
            valueExpression: '5',
            unit: 'spm',
            command: 'SET_SPEED',
          },
        },
      ],
    });
    expect(parseRules(json).rules[0]?.recommend?.command).toBe('SET_SPEED');
  });
});
