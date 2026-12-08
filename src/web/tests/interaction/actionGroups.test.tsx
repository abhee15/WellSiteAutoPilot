import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { RulesEditor } from '../../src/views/AuthoringLogic';
import { readEditorText, editorText } from '../../src/views/rulesEditorText';
import { addInvariant, addRule, emptyRules, groupNames, logicIncomplete, updateRule } from '../../src/views/rulesModel';
import type { RuleRecommendation, RulesModel } from '../../src/views/rulesModel';

afterEach(cleanup);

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

const group = {
  members: [member('MinSpm'), member('MaxSpm')],
  invariants: [{ id: 'Window', expression: 'MaxSpm - MinSpm >= 2', reason: 'Too close', outcomeCode: 'HOLD' }],
};
const grouped: RulesModel = updateRule(addRule(emptyRules, 'Retune'), 0, {
  when: 'true',
  reason: 'x',
  outcomeCode: 'X',
  group,
});

describe('action groups in the rules model', () => {
  it('round-trips through the code editor text', () => {
    const read = readEditorText(editorText(grouped));
    expect(read.problem).toBeNull();
    expect(read.model).toEqual(grouped);
  });

  it('is complete only with two distinct setpoints that each know their current value', () => {
    expect(logicIncomplete(grouped, ['Now'])).toBe(false);
    const one = { ...grouped, rules: [{ ...grouped.rules[0], group: { members: [member('MinSpm')] } }] };
    expect(logicIncomplete(one, ['Now'])).toBe(true);
    const twin = {
      ...grouped,
      rules: [{ ...grouped.rules[0], group: { members: [member('MinSpm'), member('MinSpm')] } }],
    };
    expect(logicIncomplete(twin, ['Now'])).toBe(true);
    const blind = {
      ...grouped,
      rules: [
        { ...grouped.rules[0], group: { members: [member('MinSpm'), { ...member('MaxSpm'), currentValue: null }] } },
      ],
    };
    expect(logicIncomplete(blind, ['Now'])).toBe(true);
    expect(
      logicIncomplete({ ...grouped, rules: [{ ...grouped.rules[0], group: addInvariant(group, 'Empty') }] }, ['Now']),
    ).toBe(true);
  });

  it('lets an invariant read the proposed setpoint values', () => {
    expect(groupNames(['Now'], group)).toEqual(['Now', 'MinSpm', 'MaxSpm']);
  });
});

describe('action group editor', () => {
  it('turns a rule into a group and back to a single setpoint', () => {
    const onChange = vi.fn();
    render(
      <RulesEditor rules={updateRule(grouped, 0, { group: undefined })} inputNames={['Now']} onChange={onChange} />,
    );
    fireEvent.change(screen.getByLabelText('When this rule fires'), { target: { value: 'group' } });
    const next = onChange.mock.calls[0]?.[0] as RulesModel;
    expect(next.rules[0]?.group?.members).toHaveLength(2);
    expect(next.rules[0]?.recommend).toBeNull();
  });

  it('marks a rule that still needs detail in its card head', () => {
    render(<RulesEditor rules={addRule(emptyRules, 'Fresh')} inputNames={['Now']} onChange={vi.fn()} />);
    expect(screen.getByText('Needs more detail')).toBeTruthy();
  });

  it('adds an invariant and states that nothing is written', () => {
    const onChange = vi.fn();
    render(<RulesEditor rules={grouped} inputNames={['Now']} onChange={onChange} />);
    expect(screen.getByText(/nothing is written/)).toBeTruthy();
    const add = screen.getByRole('button', { name: 'Add invariant' });
    fireEvent.change(within(add.closest('form') as HTMLElement).getByLabelText('Name'), { target: { value: 'Order' } });
    fireEvent.click(add);
    const next = onChange.mock.calls[0]?.[0] as RulesModel;
    expect(next.rules[0]?.group?.invariants?.map((item) => item.id)).toEqual(['Window', 'Order']);
  });
});
