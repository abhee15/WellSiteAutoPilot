import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { CalculationsEditor, RulesEditor } from '../../src/views/AuthoringLogic';
import { ParametersEditor } from '../../src/views/AuthoringParameters';
import { AuditsEditor, RunStateEditor } from '../../src/views/AuthoringRunState';
import {
  addAudit,
  addCalculation,
  addParameter,
  addRule,
  addState,
  emptyRules,
  nameProblem,
  newInvariantNameProblem,
  newNameProblem,
  updateRule,
} from '../../src/views/rulesModel';
import type { RuleGroup, RulesModel } from '../../src/views/rulesModel';

afterEach(cleanup);

// The same cases run through the server's validation (RulesNameFixtureChecks), so entry and save judge names alike.
const fixture = JSON.parse(readFileSync(resolve(__dirname, '../../../../tests/fixtures/logic-names.json'), 'utf8')) as {
  valid: string[];
  invalid: string[];
  reservedForExpressions: string[];
};

const none = new Set<string>();
const nameMessage = 'Use letters, digits and underscores, starting with a letter.';
const duplicateMessage = 'This name is already used.';

describe('the shared name check agrees with the server', () => {
  it.each(fixture.valid)('accepts %j for every kind', (name) => {
    expect(nameProblem(name, none, true)).toBeUndefined();
    expect(nameProblem(name, none, false)).toBeUndefined();
  });

  it.each(fixture.invalid)('rejects %j for every kind', (name) => {
    expect(nameProblem(name, none, true)).toBe('name');
    expect(nameProblem(name, none, false)).toBe('name');
  });

  it.each(fixture.reservedForExpressions)('rejects %j only where expressions read the name', (name) => {
    expect(nameProblem(name, none, true)).toBe('name');
    expect(nameProblem(name, none, false)).toBeUndefined();
  });
});

describe('names already used, by kind', () => {
  const model: RulesModel = addAudit(
    addState(addRule(addCalculation(addParameter(emptyRules, 'Limit'), 'Ratio'), 'SlowDown'), 'LastMean'),
    'Mode',
  );
  const inputs = ['Fill'];

  it('keeps settings and calculations apart from inputs, settings and calculations', () => {
    for (const kind of ['setting', 'calculation'] as const) {
      for (const taken of ['Fill', 'Limit', 'Ratio'])
        expect(newNameProblem(model, kind, inputs, taken)).toBe('duplicate');
      expect(newNameProblem(model, kind, inputs, 'SlowDown')).toBeUndefined();
      expect(newNameProblem(model, kind, inputs, 'max')).toBe('name');
    }
  });

  it('keeps run state apart from inputs, settings, calculations and other state', () => {
    for (const taken of ['Fill', 'Limit', 'Ratio', 'LastMean'])
      expect(newNameProblem(model, 'state', inputs, taken)).toBe('duplicate');
    expect(newNameProblem(model, 'state', inputs, 'NOT')).toBe('name');
  });

  it('keeps rules and audits unique among their own kind only', () => {
    expect(newNameProblem(model, 'rule', inputs, 'SlowDown')).toBe('duplicate');
    expect(newNameProblem(model, 'rule', inputs, 'Fill')).toBeUndefined();
    expect(newNameProblem(model, 'rule', inputs, 'if')).toBeUndefined();
    expect(newNameProblem(model, 'audit', inputs, 'Mode')).toBe('duplicate');
    expect(newNameProblem(model, 'audit', inputs, 'SlowDown')).toBeUndefined();
  });

  it('keeps invariants unique within their group', () => {
    const group: RuleGroup = {
      members: [],
      invariants: [{ id: 'Window', expression: '', reason: '', outcomeCode: '' }],
    };
    expect(newInvariantNameProblem(group, 'Window')).toBe('duplicate');
    expect(newInvariantNameProblem(group, 'Order')).toBeUndefined();
    expect(newInvariantNameProblem(group, 'Order-2')).toBe('name');
  });
});

/** Types into the Name box beside an Add button, and returns that box and the button. */
function typeName(action: string, value: string) {
  const add = screen.getByRole('button', { name: action });
  const field = within(add.closest('form') as HTMLElement).getByLabelText('Name') as HTMLInputElement;
  fireEvent.change(field, { target: { value } });
  return { add: add as HTMLButtonElement, field };
}

describe('the Add rule box checks the name as it is typed', () => {
  it.each(['Low Fillage', 'Low-Fillage', '2LowFillage'])(
    'says why %j is not a name and keeps Add disabled',
    (value) => {
      const onChange = vi.fn();
      render(<RulesEditor rules={emptyRules} inputNames={['Fill']} onChange={onChange} />);
      const { add, field } = typeName('Add rule', value);
      expect(field.value).toBe(value);
      expect(screen.getByText(nameMessage)).toBeTruthy();
      expect(field.getAttribute('aria-invalid')).toBe('true');
      expect(add.disabled).toBe(true);
      fireEvent.submit(add.closest('form') as HTMLElement);
      expect(onChange).not.toHaveBeenCalled();
    },
  );

  it('adds a valid name with its starter', () => {
    const onChange = vi.fn();
    render(<RulesEditor rules={emptyRules} inputNames={['Fill']} onChange={onChange} />);
    const { add } = typeName('Add rule', ' LowFillage ');
    expect(screen.queryByText(nameMessage)).toBeNull();
    expect(add.disabled).toBe(false);
    fireEvent.click(add);
    expect((onChange.mock.calls[0]?.[0] as RulesModel).rules.map((rule) => rule.id)).toEqual(['LowFillage']);
  });

  it('says a name is already used and keeps Add disabled', () => {
    render(<RulesEditor rules={addRule(emptyRules, 'SlowDown')} inputNames={['Fill']} onChange={vi.fn()} />);
    const { add } = typeName('Add rule', 'SlowDown');
    expect(screen.getAllByText(duplicateMessage)).toHaveLength(1);
    expect(add.disabled).toBe(true);
  });

  it('still opens a saved rule with an old invalid name and shows its problem in Edit rule', () => {
    const saved = updateRule(addRule(emptyRules, 'Slow down'), 0, { when: 'Fill > 1' });
    render(<RulesEditor rules={saved} inputNames={['Fill']} onChange={vi.fn()} />);
    const edit = screen.getByDisplayValue('Slow down') as HTMLInputElement;
    expect(edit.getAttribute('aria-invalid')).toBe('true');
    expect(screen.getByText(nameMessage)).toBeTruthy();
  });
});

describe('every other Add box checks the name the same way', () => {
  const taken: RulesModel = addAudit(addState(addParameter(emptyRules, 'Limit'), 'LastMean'), 'Mode');
  const cases = [
    {
      action: 'Add setting',
      ui: () => <ParametersEditor rules={taken} takenNames={['Fill']} onChange={vi.fn()} />,
      used: 'Fill',
      reserved: 'min',
    },
    {
      action: 'Add calculation',
      ui: () => <CalculationsEditor rules={taken} inputNames={['Fill']} onChange={vi.fn()} />,
      used: 'Limit',
      reserved: 'true',
    },
    {
      action: 'Add state',
      ui: () => <RunStateEditor rules={taken} inputNames={['Fill']} onChange={vi.fn()} />,
      used: 'LastMean',
      reserved: 'previous',
    },
    {
      action: 'Add audit',
      ui: () => <AuditsEditor rules={taken} inputNames={['Fill']} onChange={vi.fn()} />,
      used: 'Mode',
      reserved: null,
    },
  ];

  it.each(cases)(
    '$action rejects a bad name, a reused name, and accepts a good one',
    ({ action, ui, used, reserved }) => {
      render(ui());
      expect(typeName(action, 'Low Fillage').add.disabled).toBe(true);
      expect(screen.getByText(nameMessage)).toBeTruthy();
      expect(typeName(action, used).add.disabled).toBe(true);
      expect(screen.getByText(duplicateMessage)).toBeTruthy();
      if (reserved) expect(typeName(action, reserved).add.disabled).toBe(true);
      expect(typeName(action, 'Fresh_1').add.disabled).toBe(false);
      expect(screen.queryByText(nameMessage)).toBeNull();
      expect(screen.queryByText(duplicateMessage)).toBeNull();
    },
  );

  it('Add invariant rejects a name the group already has', () => {
    const grouped = updateRule(addRule(emptyRules, 'Retune'), 0, {
      when: 'true',
      reason: 'x',
      outcomeCode: 'X',
      group: { members: [], invariants: [{ id: 'Window', expression: '', reason: '', outcomeCode: '' }] },
    });
    render(<RulesEditor rules={grouped} inputNames={['Fill']} onChange={vi.fn()} />);
    expect(typeName('Add invariant', 'Window').add.disabled).toBe(true);
    expect(typeName('Add invariant', 'Order').add.disabled).toBe(false);
  });
});
