import { describe, expect, it } from 'vitest';
import { contentKeys, draftBody, stableJson } from '../../src/views/authoringSavedCopy';
import type { AuthoringContent } from '../../src/views/authoringSavedCopy';
import { emptyRules } from '../../src/views/rulesModel';

const rule = { id: 'r1', when: 'x > 1', reason: 'High', outcomeCode: 'HIGH', title: null, recommend: null };
const content: AuthoringContent = {
  name: 'Pump check',
  manifest: JSON.stringify({ moduleId: 'm', displayName: 'Old', inputs: [{ id: 'a', optional: false }] }),
  hints: [
    { inputId: 'a', externalSource: 'scada' },
    { inputId: 'b', externalSource: 'historian' },
  ],
  rules: { ...emptyRules, rules: [rule] },
  scenarios: [{ name: 'High', values: [], settings: [], expectedOutcome: 'HIGH' }] as never,
};

describe('the saved copy of an authoring draft', () => {
  it('writes objects with their keys in a fixed order', () => {
    expect(stableJson({ b: 1, a: { d: 2, c: [{ f: 3, e: 4 }] } })).toBe('{"a":{"c":[{"e":4,"f":3}],"d":2},"b":1}');
  });

  it('sees no change when the same content was built up in another order', () => {
    const rebuilt: AuthoringContent = {
      ...content,
      name: '  Pump check ',
      manifest: JSON.stringify({ inputs: [{ optional: false, id: 'a' }], displayName: 'Other', moduleId: 'm' }),
      hints: [...content.hints].reverse(),
      rules: {
        ...emptyRules,
        rules: [{ recommend: null, title: null, outcomeCode: 'HIGH', reason: 'High', when: 'x > 1', id: 'r1' }],
      },
    };
    expect(contentKeys(rebuilt)).toEqual(contentKeys(content));
  });

  it('tells a definition change apart from a scenario change', () => {
    const renamed = contentKeys({ ...content, name: 'Pump check 2' });
    expect(renamed.definition).not.toBe(contentKeys(content).definition);
    expect(renamed.scenarios).toBe(contentKeys(content).scenarios);
    const fewer = contentKeys({ ...content, scenarios: [] });
    expect(fewer.definition).toBe(contentKeys(content).definition);
    expect(fewer.scenarios).not.toBe(contentKeys(content).scenarios);
  });

  it('compares what Save stores, so scenarios without rules count as nothing', () => {
    const noRules = { ...content, rules: emptyRules };
    expect(draftBody(noRules).scenariosJson).toBeNull();
    expect(contentKeys(noRules).scenarios).toBe(contentKeys({ ...noRules, scenarios: [] }).scenarios);
  });

  it('sends the trimmed name as the module name', () => {
    expect(JSON.parse(draftBody({ ...content, name: ' Pump ' }).manifestJson).displayName).toBe('Pump');
  });
});
