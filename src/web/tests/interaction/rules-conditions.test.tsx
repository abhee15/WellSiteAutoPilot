import { useState } from 'react';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, describe, expect, it } from 'vitest';
import { CalculationsEditor, RulesEditor } from '../../src/views/AuthoringLogic';
import { RulesReview } from '../../src/views/AuthoringReview';
import type { Scenario } from '../../src/views/AuthoringTests';
import { checkExpression } from '../../src/views/expressionCheck';
import { checksOf, ScenarioChecksEditor, type ScenarioChecks } from '../../src/views/ScenarioChecks';
import { editorText, readEditorText } from '../../src/views/rulesEditorText';
import {
  addRule,
  emptyRules,
  logicProblems,
  nameKinds,
  parseRules,
  serializeRules,
  setCalculationKind,
  updateRule,
} from '../../src/views/rulesModel';
import type { RuleRecommendation, RulesModel } from '../../src/views/rulesModel';
import {
  renameEverywhere,
  setCalculationKindEverywhere,
  updateGroupMember,
  usesOf,
} from '../../src/views/rulesReferences';

afterEach(cleanup);

const rules: RulesModel = {
  ...emptyRules,
  parameters: [
    { id: 'Low', default: 40, minimum: null, maximum: null, unit: '%' },
    { id: 'Enabled', default: null, minimum: null, maximum: null, unit: null, kind: 'bool', defaultValue: 'true' },
  ],
  calculations: [
    { id: 'Shortfall', expression: 'Low - Fill', unit: '%' },
    { id: 'PumpedOff', expression: 'Fill < Low', unit: null, kind: 'bool' },
  ],
};

const scenario = (patch: Partial<Scenario>): Scenario => ({
  name: 'Pumped off',
  values: [{ name: 'Fill', value: 20 }],
  settings: [],
  expectedOutcome: 'NONE',
  ...patch,
});

describe('yes or no calculations in the rules model', () => {
  it('keeps the kind only for a yes or no, and reads back what it writes', () => {
    const model = parseRules(serializeRules(rules));
    expect(model?.calculations).toEqual(rules.calculations);
    expect(JSON.parse(serializeRules(rules)!).calculations[0]).not.toHaveProperty('kind');
    const read = readEditorText(editorText(rules));
    expect(read.problem).toBeNull();
    expect(read.model?.calculations).toEqual(rules.calculations);
  });

  it('drops the unit when a calculation becomes a yes or no, and writes no kind for a number', () => {
    const condition = setCalculationKind(rules, 0, 'bool');
    expect(condition.calculations[0]).toEqual({ id: 'Shortfall', expression: 'Low - Fill', unit: null, kind: 'bool' });
    expect(setCalculationKind(condition, 0, 'number').calculations[0]).not.toHaveProperty('kind');
  });

  it('flags a yes or no calculation that still has a unit, as the server would', () => {
    expect(logicProblems(rules, ['Fill']).calculations).toBe(false);
    const withUnit = { ...rules, calculations: [rules.calculations[0], { ...rules.calculations[1], unit: '%' }] };
    expect(logicProblems(withUnit, ['Fill']).calculations).toBe(true);
  });

  it('knows which names are not numbers, so formulas are checked as the server checks them', () => {
    const choice = {
      ...rules,
      parameters: [
        ...rules.parameters,
        { id: 'Mode', default: null, minimum: null, maximum: null, unit: null, kind: 'enum' as const, values: ['A'] },
      ],
    };
    const kinds = nameKinds(choice, ['Status']);
    expect(Object.fromEntries(kinds)).toEqual({
      Status: 'text',
      Enabled: 'boolean',
      Mode: 'text',
      PumpedOff: 'boolean',
    });
    const names = ['Fill', 'Status', 'Low', 'Enabled', 'Mode', 'Shortfall', 'PumpedOff'];
    const kind = (text: string) => {
      const result = checkExpression(text, names, new Map(), kinds);
      return result && ('issue' in result ? result.issue.code : result.kind);
    };
    expect(kind('PumpedOff and Enabled')).toBe('boolean');
    expect(kind('not PumpedOff')).toBe('boolean');
    expect(kind('Status == "Running" and Mode != "A"')).toBe('boolean');
    expect(kind('Shortfall * 2')).toBe('number');
    expect(kind('PumpedOff + 1')).not.toBe('number');
    // Without kinds every name is a number, which is how a formula was checked before.
    expect(checkExpression('PumpedOff and Enabled', names)).toHaveProperty('issue');
  });
});

/** Holds the logic and scenarios the way the authoring page does, through the calculation cards. */
function CalculationsHarness({ initial }: { initial: RulesModel }) {
  const [model, setModel] = useState(initial);
  return (
    <>
      <CalculationsEditor rules={model} inputNames={['Fill']} onChange={setModel} />
      <output data-testid="model">{JSON.stringify(model.calculations)}</output>
    </>
  );
}

const savedCalculations = () => JSON.parse(screen.getByTestId('model').textContent ?? '[]');

describe('the calculation card', () => {
  it('makes a calculation a yes or no: the unit goes and its formula must be true or false', () => {
    render(<CalculationsHarness initial={{ ...rules, calculations: [rules.calculations[0]] }} />);
    expect(screen.getByLabelText('Unit')).toBeTruthy();
    fireEvent.change(screen.getByLabelText('Works out'), { target: { value: 'bool' } });
    expect(savedCalculations()[0]).toEqual({ id: 'Shortfall', expression: 'Low - Fill', unit: null, kind: 'bool' });
    expect(screen.queryByLabelText('Unit')).toBeNull();
    expect(screen.getByText(/A condition must be true or false/)).toBeTruthy();
    fireEvent.change(screen.getByLabelText('Expression'), { target: { value: 'Fill < Low' } });
    expect(screen.queryByText(/A condition must be true or false/)).toBeNull();
  });

  it('lets a later calculation read a yes or no by name', () => {
    render(
      <CalculationsHarness
        initial={{ ...rules, calculations: [...rules.calculations, { id: 'Slow', expression: '', unit: null }] }}
      />,
    );
    const slow = screen.getAllByLabelText('Expression')[2];
    fireEvent.change(slow, { target: { value: 'if(PumpedOff, 1, 0)' } });
    expect(screen.queryByText(/must give a number/)).toBeNull();
    fireEvent.change(slow, { target: { value: 'PumpedOff' } });
    expect(screen.getByText(/must give a number/)).toBeTruthy();
  });
});

describe('scenarios and yes or no calculations', () => {
  it('records what each yes or no came to as the checks a kept run starts with', () => {
    const checks = checksOf(
      {
        outcomeCode: 'NO_RULE_MATCHED',
        calculations: [{ name: 'Shortfall', value: 20 }],
        conditions: [{ name: 'PumpedOff', value: true }],
      },
      rules,
    );
    expect(checks.expectedCalculations).toEqual({ Shortfall: 20 });
    expect(checks.expectedConditions).toEqual({ PumpedOff: true });
  });

  it('checks a yes or no as yes, no or not checked, apart from the number checks', () => {
    let latest: ScenarioChecks = {};
    function Harness() {
      const [checks, setChecks] = useState<ScenarioChecks>({ expectedConditions: { PumpedOff: true } });
      return (
        <ScenarioChecksEditor
          checks={checks}
          rules={rules}
          onChange={(next) => {
            latest = next;
            setChecks(next);
          }}
        />
      );
    }
    render(<Harness />);
    const field = screen.getByLabelText('Expected PumpedOff') as HTMLSelectElement;
    expect(field.tagName).toBe('SELECT');
    expect(field.value).toBe('true');
    expect(
      within(field)
        .getAllByRole('option')
        .map((option) => option.textContent),
    ).toEqual(['Not checked', 'Yes', 'No']);
    expect((screen.getByLabelText('Expected Shortfall') as HTMLInputElement).type).toBe('number');
    fireEvent.change(field, { target: { value: 'false' } });
    expect(latest.expectedConditions).toEqual({ PumpedOff: false });
    fireEvent.change(field, { target: { value: '' } });
    expect(latest.expectedConditions).toBeUndefined();
  });

  it('drops what scenarios expected of a calculation whose kind changes, since the old value can no longer match', () => {
    const scenarios = [
      scenario({ expectedCalculations: { Shortfall: 20, Other: 1 }, expectedConditions: { PumpedOff: true } }),
    ];
    const next = setCalculationKindEverywhere({ rules, scenarios }, 1, 'number');
    expect(next.rules.calculations[1]).not.toHaveProperty('kind');
    expect(next.scenarios?.[0].expectedConditions).toBeUndefined();
    expect(next.scenarios?.[0].expectedCalculations).toEqual({ Shortfall: 20, Other: 1 });
    const back = setCalculationKindEverywhere({ rules, scenarios }, 0, 'bool');
    expect(back.scenarios?.[0].expectedCalculations).toEqual({ Other: 1 });
  });

  it('counts a yes or no check as a read, and follows a rename into it', () => {
    const scenarios = [scenario({ expectedConditions: { PumpedOff: true } })];
    expect(usesOf({ rules, scenarios }, 'calculation', 'PumpedOff')).toEqual([
      { kind: 'scenario', name: 'Pumped off' },
    ]);
    const renamed = renameEverywhere({ rules, scenarios }, ['Fill'], 'calculation', 1, 'Starved');
    expect(renamed.scenarios?.[0].expectedConditions).toEqual({ Starved: true });
    expect(renamed.rules.calculations[1].id).toBe('Starved');
  });

  it('shows the reviewer which calculations are yes or no and what each scenario held them to', () => {
    render(
      <RulesReview
        rulesJson={serializeRules(rules)!}
        evidenceJson={JSON.stringify([
          {
            name: 'Pumped off',
            values: { Fill: 20 },
            outcomeCode: 'NO_RULE_MATCHED',
            ruleId: null,
            proposal: null,
            expectedConditions: { PumpedOff: true },
          },
        ])}
      />,
    );
    expect(screen.getByText(/PumpedOff yes/)).toBeTruthy();
    expect(screen.getByText(/Fill < Low/).closest('td')?.textContent).toContain('Yes or no');
  });
});

const member = (setpoint: string): RuleRecommendation => ({
  setpoint,
  valueExpression: '5',
  unit: 'spm',
  currentValue: 'Now',
  minimum: null,
  maximum: null,
  maximumChange: null,
  minimumFrom: null,
  maximumFrom: null,
  maximumChangeFrom: null,
  command: null,
  deadband: null,
  increment: null,
});

const grouped: RulesModel = updateRule(addRule({ ...emptyRules, calculations: rules.calculations }, 'Retune'), 0, {
  when: 'true',
  reason: 'x',
  outcomeCode: 'X',
  group: {
    members: [member('MinSpm'), member('MaxSpm')],
    invariants: [
      {
        id: 'Window',
        expression: 'MaxSpm - MinSpm >= 2',
        reason: 'Max {MaxSpm} is too close to min {MinSpm}.',
        outcomeCode: 'HOLD',
      },
    ],
  },
});

describe('renaming a setpoint in a group', () => {
  const names = ['Now', 'Shortfall', 'PumpedOff'];

  it('follows into the invariants and what scenarios expect of the group', () => {
    const scenarios = [scenario({ expectedGroup: { MinSpm: 4, MaxSpm: 8 } })];
    const next = updateGroupMember({ rules: grouped, scenarios }, 0, 0, member('LowSpm'), names);
    const group = next.rules.rules[0].group!;
    expect(group.members.map((item) => item.setpoint)).toEqual(['LowSpm', 'MaxSpm']);
    expect(group.invariants?.[0].expression).toBe('MaxSpm - LowSpm >= 2');
    expect(group.invariants?.[0].reason).toBe('Max {MaxSpm} is too close to min {LowSpm}.');
    expect(next.scenarios?.[0].expectedGroup).toEqual({ LowSpm: 4, MaxSpm: 8 });
  });

  it('leaves the reads alone when the new name is one an invariant would read as something else', () => {
    const next = updateGroupMember({ rules: grouped }, 0, 0, member('Shortfall'), names);
    expect(next.rules.rules[0].group!.members[0].setpoint).toBe('Shortfall');
    expect(next.rules.rules[0].group!.invariants?.[0].expression).toBe('MaxSpm - MinSpm >= 2');
  });

  it('keeps what scenarios expect while another rule still proposes the old setpoint', () => {
    const both = updateRule(addRule(grouped, 'Single'), 1, {
      when: 'true',
      reason: 'y',
      outcomeCode: 'Y',
      recommend: member('MinSpm'),
    });
    const scenarios = [scenario({ expectedGroup: { MinSpm: 4 } })];
    const next = updateGroupMember({ rules: both, scenarios }, 0, 0, member('LowSpm'), names);
    expect(next.rules.rules[0].group!.invariants?.[0].expression).toBe('MaxSpm - LowSpm >= 2');
    expect(next.scenarios?.[0].expectedGroup).toEqual({ MinSpm: 4 });
  });

  it('renames from the editor, and refuses a name another member or value has', () => {
    function Harness() {
      const [model, setModel] = useState(grouped);
      return (
        <>
          <RulesEditor rules={model} inputNames={['Now']} onChange={setModel} />
          <output data-testid="invariant">{model.rules[0].group?.invariants?.[0].expression}</output>
        </>
      );
    }
    render(<Harness />);
    fireEvent.click(screen.getByText('Edit rule'));
    const setpoints = screen.getAllByLabelText('Setpoint') as HTMLInputElement[];
    fireEvent.change(setpoints[0], { target: { value: 'LowSpm' } });
    expect(screen.getByTestId('invariant').textContent).toBe('MaxSpm - LowSpm >= 2');
    fireEvent.change(setpoints[0], { target: { value: 'MaxSpm' } });
    expect(screen.getByTestId('invariant').textContent).toBe('MaxSpm - LowSpm >= 2');
    expect(setpoints[0].getAttribute('aria-invalid')).toBe('true');
  });

  it('offers only numbers as a current value or limit', () => {
    const single = updateRule(addRule(rules, 'Speed'), 0, {
      when: 'PumpedOff',
      reason: 'x',
      outcomeCode: 'X',
      recommend: member('Spm'),
    });
    render(<RulesEditor rules={single} inputNames={['Fill']} onChange={() => {}} />);
    fireEvent.click(screen.getByText('Edit rule'));
    const options = within(screen.getByLabelText('Current value'))
      .getAllByRole('option')
      .map((option) => option.textContent);
    expect(options).toEqual(['None', 'Fill', 'Low', 'Shortfall']);
  });
});
