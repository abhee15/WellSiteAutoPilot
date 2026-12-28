import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { describe, expect, it } from 'vitest';
import {
  expressionNames,
  forgetInScenarios,
  oncePerKey,
  renameInManifest,
  renameEverywhere,
  renameInScenarios,
  renameReads,
  templateNames,
  usesOf,
} from '../../src/views/rulesReferences';
import type { RuleRecommendation, RulesModel } from '../../src/views/rulesModel';
import type { Scenario } from '../../src/views/AuthoringTests';

// The same cases run through the server's parser (RulesExpressionNameFixtureChecks), so a rename follows the names the
// server reads and no others.
const fixture = JSON.parse(
  readFileSync(resolve(__dirname, '../../../../tests/fixtures/rules-expression-names.json'), 'utf8'),
) as {
  expressions: { expression: string; names: { name: string; start: number; state: boolean; table?: boolean }[] }[];
  templates: { template: string; names: { name: string; state: boolean }[] }[];
};

describe('the name finder reads what the server reads', () => {
  it.each(fixture.expressions)('$expression', ({ expression, names }) => {
    expect(
      expressionNames(expression).map(({ name, start, state, table }) => ({
        name,
        start,
        state,
        ...(table ? { table } : {}),
      })),
    ).toEqual(names);
  });

  it.each(fixture.templates)('$template', ({ template, names }) => {
    const found = templateNames(template);
    expect(found.map(({ name, state }) => ({ name, state }))).toEqual(names);
    for (const item of found) expect(template.slice(item.start, item.end)).toBe(item.name);
  });

  it('still finds the names in text the server would refuse', () => {
    expect(expressionNames('Mode == "Fil').map((item) => item.name)).toEqual(['Mode']);
    expect(expressionNames('Fill # Limit').map((item) => item.name)).toEqual(['Fill', 'Limit']);
    expect(expressionNames('previous(Cou')).toEqual([{ name: 'Cou', start: 9, end: 12, state: true, table: false }]);
    expect(expressionNames('previous(Count + 1)').map((item) => item.state)).toEqual([false]);
    expect(templateNames('Open {Fill and {Rate}')).toEqual([]);
    expect(templateNames('{previous( Peak)} {previous(Peak} {prev(Peak)} {previous()}')).toEqual([]);
  });
});

const limits = (patch: Partial<RuleRecommendation> = {}): RuleRecommendation => ({
  setpoint: 'Speed',
  valueExpression: 'Speed + 1',
  unit: null,
  currentValue: null,
  minimum: null,
  maximum: null,
  maximumChange: null,
  minimumFrom: null,
  maximumFrom: null,
  maximumChangeFrom: null,
  command: null,
  deadband: null,
  increment: null,
  ...patch,
});

/** A module that reads the setting Limit in every place a definition can read a name. */
const everywhere: RulesModel = {
  parameters: [
    { id: 'Limit', unit: null, default: 80, minimum: null, maximum: null, assignable: true },
    { id: 'Limiter', unit: null, default: 1, minimum: null, maximum: null, assignable: false },
  ],
  calculations: [{ id: 'Gap', expression: 'Limit - Fill + Limiter', unit: null }],
  rules: [
    {
      id: 'Low',
      when: 'Fill < Limit and Mode == "Limit"',
      reason: 'Fill {Fill} is under {Limit}; {{Limit}} is a brace.',
      outcomeCode: 'LOW',
      title: null,
      recommend: limits({ valueExpression: 'Limit / 2', currentValue: 'Fill', minimumFrom: 'Limit' }),
      set: { Count: 'previous(Count) + Limit' },
    },
    {
      id: 'Both',
      when: 'true',
      reason: 'Both.',
      outcomeCode: 'BOTH',
      title: null,
      recommend: null,
      group: {
        members: [limits({ maximumFrom: 'Limit', currentValue: 'Fill' }), limits({ setpoint: 'Rate' })],
        invariants: [
          { id: 'Kept', expression: 'Speed <= Limit', reason: 'Speed stays under {Limit}.', outcomeCode: 'HELD' },
        ],
      },
    },
  ],
  constraints: ['Limit > 0', 'Limiter < 5'],
  audits: [
    {
      id: 'Online',
      elements: ['Fill'],
      expected: '1',
      onFail: { outcomeCode: 'OFFLINE', reason: 'Limit is {Limit}.' },
    },
  ],
  state: [{ name: 'Count', kind: 'number' }],
};

const inputs = ['Fill', 'Speed', 'Mode', 'Rate'];
const rename = (model: RulesModel, kind: 'setting' | 'calculation' | 'state' | 'rule', index: number, to: string) =>
  renameEverywhere({ rules: model }, inputs, kind, index, to).rules;

describe('a rename follows every read of the name', () => {
  it('rewrites a setting wherever the logic reads it and nowhere else', () => {
    const next = rename(everywhere, 'setting', 0, 'Cap');
    expect(next.parameters.map((item) => item.id)).toEqual(['Cap', 'Limiter']);
    expect(next.calculations[0].expression).toBe('Cap - Fill + Limiter');
    expect(next.rules[0].when).toBe('Fill < Cap and Mode == "Limit"');
    expect(next.rules[0].reason).toBe('Fill {Fill} is under {Cap}; {{Limit}} is a brace.');
    expect(next.rules[0].recommend).toMatchObject({
      valueExpression: 'Cap / 2',
      currentValue: 'Fill',
      minimumFrom: 'Cap',
    });
    expect(next.rules[0].set).toEqual({ Count: 'previous(Count) + Cap' });
    expect(next.rules[1].group?.members[0].maximumFrom).toBe('Cap');
    expect(next.rules[1].group?.invariants?.[0]).toMatchObject({
      expression: 'Speed <= Cap',
      reason: 'Speed stays under {Cap}.',
    });
    expect(next.constraints).toEqual(['Cap > 0', 'Limiter < 5']);
    expect(next.audits?.[0].onFail.reason).toBe('Limit is {Cap}.');
  });

  it('renames back to exactly what was there', () => {
    const there = rename(everywhere, 'setting', 0, 'Cap');
    expect(rename(there, 'setting', 0, 'Limit')).toEqual(everywhere);
  });

  it('keeps run state apart from values of the same name, as the server does', () => {
    const shared: RulesModel = {
      ...everywhere,
      parameters: [
        ...everywhere.parameters,
        { id: 'Count', unit: null, default: 1, minimum: null, maximum: null, assignable: false },
      ],
      calculations: [{ id: 'Next', expression: 'previous(Count) + Count', unit: null }],
    };
    const state = rename(shared, 'state', 0, 'Runs');
    expect(state.state).toEqual([{ name: 'Runs', kind: 'number' }]);
    expect(state.calculations[0].expression).toBe('previous(Runs) + Count');
    expect(state.rules[0].set).toEqual({ Runs: 'previous(Runs) + Limit' });
    const setting = rename(shared, 'setting', 2, 'Step');
    expect(setting.calculations[0].expression).toBe('previous(Count) + Step');
    expect(setting.rules[0].set).toEqual({ Count: 'previous(Count) + Limit' });
  });

  it('follows a run state into the reasons that write its previous value, and leaves a value of the same name', () => {
    const remembered: RulesModel = {
      ...everywhere,
      parameters: [
        ...everywhere.parameters,
        { id: 'Count', unit: null, default: 1, minimum: null, maximum: null, assignable: false },
      ],
      rules: [{ ...everywhere.rules[0], reason: 'Was {previous(Count)}, now {Count}; {PREVIOUS(Count)} again.' }],
      audits: [{ ...everywhere.audits![0], onFail: { outcomeCode: 'OFFLINE', reason: 'Last {previous(Count)}.' } }],
    };
    expect(usesOf({ rules: remembered }, 'state', 'Count')).toEqual([
      { kind: 'rule', name: 'Low' },
      { kind: 'audit', name: 'Online' },
    ]);
    const state = rename(remembered, 'state', 0, 'Runs');
    expect(state.rules[0].reason).toBe('Was {previous(Runs)}, now {Count}; {PREVIOUS(Runs)} again.');
    expect(state.audits?.[0].onFail.reason).toBe('Last {previous(Runs)}.');
    const setting = rename(remembered, 'setting', 2, 'Step');
    expect(setting.rules[0].reason).toBe('Was {previous(Count)}, now {Step}; {PREVIOUS(Count)} again.');
    expect(setting.audits?.[0].onFail.reason).toBe('Last {previous(Count)}.');
  });

  it('renames an input in the audits and limits that name it', () => {
    const next = renameReads(everywhere, 'input', 'Fill', 'Fillage');
    expect(next.audits?.[0].elements).toEqual(['Fillage']);
    expect(next.rules[0].recommend?.currentValue).toBe('Fillage');
    expect(next.rules[0].reason).toBe('Fill {Fillage} is under {Limit}; {{Limit}} is a brace.');
    expect(next.calculations[0].expression).toBe('Limit - Fillage + Limiter');
  });

  it('leaves a module that does not read the name as it was', () => {
    expect(renameReads(everywhere, 'calculation', 'Missing', 'Other')).toEqual(everywhere);
    expect(rename(everywhere, 'calculation', 5, 'Other')).toEqual(everywhere);
    expect(rename(everywhere, 'setting', 0, 'Limit')).toEqual(everywhere);
  });

  it('renames only the item when two share its name, since nothing tells whose reads are whose', () => {
    const twice: RulesModel = {
      ...everywhere,
      calculations: [...everywhere.calculations, { id: 'Limit', expression: '1', unit: null }],
    };
    const next = rename(twice, 'calculation', 1, 'Spare');
    expect(next.calculations.map((item) => item.id)).toEqual(['Gap', 'Spare']);
    expect(next.parameters[0].id).toBe('Limit');
    expect(next.constraints).toEqual(everywhere.constraints);
    expect(rename(everywhere, 'calculation', 0, 'Fill').calculations[0].expression).toBe(
      everywhere.calculations[0].expression,
    );
  });

  it('renames a rule, and the scenarios keep its once-a-day memory under the new name', () => {
    const content = {
      rules: everywhere,
      scenarios: [
        scenario({ previousState: { [oncePerKey('Low')]: 1, Count: 2 }, expectedState: { [oncePerKey('Low')]: 2 } }),
      ],
    };
    const next = renameEverywhere(content, inputs, 'rule', 0, 'Under');
    expect(next.rules.rules.map((item) => item.id)).toEqual(['Under', 'Both']);
    expect(next.rules.rules[0].when).toBe(everywhere.rules[0].when);
    expect(next.scenarios?.[0].previousState).toEqual({ [oncePerKey('Under')]: 1, Count: 2 });
    expect(next.scenarios?.[0].expectedState).toEqual({ [oncePerKey('Under')]: 2 });
  });

  it('carries the input windows and scenario values along with a setting', () => {
    const manifest = JSON.stringify({
      dataRequirements: [{ id: 'input-1', quantity: 'Fill', windowMinutesFrom: 'Limit' }],
    });
    const next = renameEverywhere(
      { rules: everywhere, manifest, scenarios: [scenario({})] },
      inputs,
      'setting',
      0,
      'Cap',
    );
    expect(next.manifest).toContain('"windowMinutesFrom":"Cap"');
    expect(next.scenarios?.[0].settings).toEqual([{ name: 'Cap', value: 70 }]);
  });
});

const scenario = (patch: Partial<Scenario>): Scenario => ({
  name: 'Low fill',
  values: [{ name: 'Fill', value: 40 }],
  settings: [{ name: 'Limit', value: 70 }],
  expectedOutcome: 'LOW',
  ...patch,
});

describe('what uses a name', () => {
  it('lists each part that reads it once, in reading order', () => {
    expect(usesOf({ rules: everywhere }, 'setting', 'Limit')).toEqual([
      { kind: 'calculation', name: 'Gap' },
      { kind: 'rule', name: 'Low' },
      { kind: 'rule', name: 'Both' },
      { kind: 'constraint', number: 1 },
      { kind: 'audit', name: 'Online' },
    ]);
    expect(usesOf({ rules: everywhere }, 'state', 'Count')).toEqual([{ kind: 'rule', name: 'Low' }]);
    expect(usesOf({ rules: everywhere }, 'input', 'Fill')).toEqual([
      { kind: 'calculation', name: 'Gap' },
      { kind: 'rule', name: 'Low' },
      { kind: 'rule', name: 'Both' },
      { kind: 'audit', name: 'Online' },
    ]);
    expect(usesOf({ rules: everywhere }, 'calculation', 'Gap')).toEqual([]);
  });

  it('counts an input window read from a setting and a scenario that checks a result, not a recorded value', () => {
    const manifest = JSON.stringify({
      dataRequirements: [{ id: 'input-1', quantity: 'Fillage', alias: 'FillMax', windowMinutesFrom: 'Window' }],
    });
    const rules = {
      ...everywhere,
      parameters: [{ id: 'Window', unit: null, default: 60, minimum: null, maximum: null, assignable: true }],
    };
    expect(usesOf({ rules, manifest }, 'setting', 'Window')).toEqual([{ kind: 'input', name: 'FillMax' }]);
    const scenarios = [
      scenario({ expectedCalculations: { Gap: 10 } }),
      scenario({ name: 'Second run', previousState: { Count: '2' } }),
      scenario({ name: 'Counts', expectedState: { Count: '3' } }),
    ];
    expect(usesOf({ rules: everywhere, scenarios }, 'calculation', 'Gap')).toEqual([
      { kind: 'scenario', name: 'Low fill' },
    ]);
    expect(usesOf({ rules: everywhere, scenarios }, 'state', 'Count')).toEqual([
      { kind: 'rule', name: 'Low' },
      { kind: 'scenario', name: 'Counts' },
    ]);
    expect(usesOf({ rules: everywhere, scenarios }, 'setting', 'Limiter')).toEqual([
      { kind: 'calculation', name: 'Gap' },
      { kind: 'constraint', number: 2 },
    ]);
  });
});

describe('scenarios and inputs follow a rename', () => {
  const scenarios = [
    scenario({
      textValues: [{ name: 'Mode', value: 'Auto' }],
      textSettings: [{ name: 'Band', value: 'High' }],
      expectedCalculations: { Gap: 10 },
      previousState: { Count: '2', 'oncePer:Low': '2026-12-17' },
      expectedState: { Count: '3' },
    }),
  ];

  it('renames recorded values and checks by kind', () => {
    expect(renameInScenarios(scenarios, 'input', 'Fill', 'Fillage')[0].values).toEqual([
      { name: 'Fillage', value: 40 },
    ]);
    expect(renameInScenarios(scenarios, 'input', 'Mode', 'State')[0].textValues).toEqual([
      { name: 'State', value: 'Auto' },
    ]);
    expect(renameInScenarios(scenarios, 'setting', 'Limit', 'Cap')[0].settings).toEqual([{ name: 'Cap', value: 70 }]);
    expect(renameInScenarios(scenarios, 'setting', 'Band', 'Range')[0].textSettings).toEqual([
      { name: 'Range', value: 'High' },
    ]);
    expect(renameInScenarios(scenarios, 'calculation', 'Gap', 'Room')[0].expectedCalculations).toEqual({ Room: 10 });
    const state = renameInScenarios(scenarios, 'state', 'Count', 'Runs')[0];
    expect(state.previousState).toEqual({ Runs: '2', 'oncePer:Low': '2026-12-17' });
    expect(state.expectedState).toEqual({ Runs: '3' });
    expect(renameInScenarios(scenarios, 'rule', 'Low', 'Under')[0].previousState).toEqual({
      Count: '2',
      'oncePer:Under': '2026-12-17',
    });
  });

  it('drops the values recorded for a removed item and keeps the rest', () => {
    expect(forgetInScenarios(scenarios, 'input', 'Fill')[0].values).toEqual([]);
    expect(forgetInScenarios(scenarios, 'setting', 'Band')[0].textSettings).toEqual([]);
    expect(forgetInScenarios(scenarios, 'state', 'Count')[0].previousState).toEqual({ 'oncePer:Low': '2026-12-17' });
    const first = forgetInScenarios(forgetInScenarios(scenarios, 'state', 'Count'), 'rule', 'Low')[0];
    expect('previousState' in first).toBe(false);
    expect(forgetInScenarios(scenarios, 'calculation', 'Gap')).toEqual(scenarios);
  });

  it('points an input window at a renamed setting and leaves the text alone otherwise', () => {
    const manifest = JSON.stringify({
      dataRequirements: [{ id: 'input-1', quantity: 'Fillage', windowMinutesFrom: 'Window' }],
    });
    expect(
      JSON.parse(renameInManifest(manifest, 'setting', 'Window', 'Span')).dataRequirements[0].windowMinutesFrom,
    ).toBe('Span');
    expect(renameInManifest(manifest, 'setting', 'Other', 'Span')).toBe(manifest);
    expect(renameInManifest(manifest, 'calculation', 'Window', 'Span')).toBe(manifest);
  });
});
