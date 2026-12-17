import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { RulesEditor } from '../../src/views/AuthoringLogic';
import { AuditsEditor, RunStateEditor } from '../../src/views/AuthoringRunState';
import { checkExpression } from '../../src/views/expressionCheck';
import { readEditorText, editorText } from '../../src/views/rulesEditorText';
import {
  addAudit,
  addRule,
  addState,
  emptyRules,
  logicIncomplete,
  removeState,
  setRuleState,
  stateKindsOf,
  updateAudit,
  updateRule,
} from '../../src/views/rulesModel';
import type { RulesModel } from '../../src/views/rulesModel';

afterEach(cleanup);

const full: RulesModel = updateRule(
  setRuleState(
    addRule(
      addState(
        updateAudit(addAudit(emptyRules, 'Pump'), 0, {
          elements: ['Mode'],
          expected: 'Auto',
          onFail: { outcomeCode: 'HOLD', alarm: { id: 'PUMP-MODE', action: 'set' } },
        }),
        'LastMean',
      ),
      'r',
    ),
    0,
    'LastMean',
    'previous(LastMean)',
  ),
  0,
  { when: 'true', reason: 'x', outcomeCode: 'X', oncePer: 'day', alarm: { id: 'SLOW', action: 'clear' } },
);
const withClear: RulesModel = { ...full, auditMode: 'all', clearAlarms: ['OLD'] };

describe('run state in the rules model', () => {
  it('round-trips audits, state, alarms and the day guard through the code editor text', () => {
    const read = readEditorText(editorText(withClear));
    expect(read.problem).toBeNull();
    expect(read.model).toEqual(withClear);
  });

  it('drops a rule assignment when its state is removed', () => {
    const next = removeState(withClear, 0);
    expect(next.state).toBeUndefined();
    expect(next.rules[0]?.set).toBeUndefined();
  });

  it('is incomplete until an audit names inputs, a value and an outcome', () => {
    expect(logicIncomplete(addAudit(emptyRules, 'A'), ['Mode'])).toBe(true);
    expect(logicIncomplete(withClear, ['Mode'])).toBe(false);
    expect(logicIncomplete({ ...withClear, clearAlarms: ['bad id'] }, ['Mode'])).toBe(true);
  });

  it('checks previous() against declared state', () => {
    const state = stateKindsOf(withClear);
    const kind = (text: string) => {
      const result = checkExpression(text, [], state);
      return 'issue' in result ? result.issue.code : result.kind;
    };
    expect(kind('previous(LastMean)')).toBe('number');
    expect(kind('hasPrevious(LastMean)')).toBe('boolean');
    expect(kind('previous(Other)')).toBe('unknownState');
  });
});

describe('audit and state editors', () => {
  it('edits what an audit expects and lists its inputs', () => {
    const onChange = vi.fn();
    render(<AuditsEditor rules={withClear} inputNames={['Mode']} onChange={onChange} />);
    fireEvent.change(screen.getByLabelText('Expected value'), { target: { value: 'Manual' } });
    const next = onChange.mock.calls[0]?.[0] as RulesModel;
    expect(next.audits?.[0]?.expected).toBe('Manual');
    expect(screen.getByLabelText('When audits fail')).toBeTruthy();
  });

  it('adds state and says alarm writes are not enabled', () => {
    const onChange = vi.fn();
    render(<RunStateEditor rules={emptyRules} inputNames={[]} onChange={onChange} />);
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Last' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add state' }));
    expect((onChange.mock.calls[0]?.[0] as RulesModel).state).toEqual([{ name: 'Last', kind: 'number' }]);
    expect(screen.getByText(/alarm writes are not enabled/)).toBeTruthy();
  });

  it('offers a rule the day guard, an alarm and an assignment per declared state', () => {
    const onChange = vi.fn();
    render(<RulesEditor rules={withClear} inputNames={['Mode']} onChange={onChange} />);
    fireEvent.click(screen.getByLabelText('Decide at most once per day (UTC)'));
    expect((onChange.mock.calls[0]?.[0] as RulesModel).rules[0]?.oncePer).toBeUndefined();
    expect(screen.getByLabelText('Set LastMean when this rule decides')).toBeTruthy();
  });
});
