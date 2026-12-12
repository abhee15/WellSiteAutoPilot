import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { RulesEditor } from '../../src/views/AuthoringLogic';
import { addRule, emptyRules, updateRule } from '../../src/views/rulesModel';
import type { RulesModel } from '../../src/views/rulesModel';

afterEach(cleanup);

describe('starter rules', () => {
  it('a blank rule has no starter shape', () => {
    const model = addRule(emptyRules, 'r1');
    expect(model.rules[0]).toMatchObject({ when: '', reason: '', outcomeCode: '', recommend: null });
  });

  it('the report starter pre-fills a reason and outcome code with no setpoint change', () => {
    const model = addRule(emptyRules, 'r1', 'report');
    expect(model.rules[0]).toMatchObject({ recommend: null, outcomeCode: 'REPORT_ONLY' });
    expect(model.rules[0]?.reason).not.toBe('');
  });

  it('the hold starter also leaves the setpoint unchanged, with its own wording', () => {
    const model = addRule(emptyRules, 'r1', 'hold');
    expect(model.rules[0]).toMatchObject({ recommend: null, outcomeCode: 'HOLD' });
    expect(model.rules[0]?.reason).not.toBe(addRule(emptyRules, 'r1', 'report').rules[0]?.reason);
  });

  it('the setpoint starter pre-fills a blank recommendation', () => {
    const model = addRule(emptyRules, 'r1', 'setpoint');
    expect(model.rules[0]?.recommend).not.toBeNull();
    expect(model.rules[0]?.recommend?.setpoint).toBe('');
  });

  it('the catch-all starter always matches', () => {
    const model = addRule(emptyRules, 'r1', 'catchAll');
    expect(model.rules[0]?.when).toBe('true');
  });

  it('offers the starters from the Add rule form', () => {
    const onChange = vi.fn();
    render(<RulesEditor rules={emptyRules} inputNames={['Now']} onChange={onChange} />);
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Warn' } });
    fireEvent.change(screen.getByLabelText('Start from'), { target: { value: 'hold' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add rule' }));
    const next = onChange.mock.calls[0]?.[0] as RulesModel;
    expect(next.rules[0]).toMatchObject({ id: 'Warn', outcomeCode: 'HOLD', recommend: null });
  });
});

describe('the outcome picker separates report from hold', () => {
  const rules = updateRule(addRule(emptyRules, 'r1'), 0, { when: 'true' });

  it('defaults a rule with no setpoint change to Report only', () => {
    render(<RulesEditor rules={rules} inputNames={['Now']} onChange={vi.fn()} />);
    expect((screen.getByLabelText('Outcome') as HTMLSelectElement).value).toBe('report');
  });

  it('switching to Stop here and hold keeps the setpoint unchanged, and remembers the choice', () => {
    const onChange = vi.fn();
    render(<RulesEditor rules={rules} inputNames={['Now']} onChange={onChange} />);
    fireEvent.change(screen.getByLabelText('Outcome'), { target: { value: 'hold' } });
    const next = onChange.mock.calls[0]?.[0] as RulesModel;
    expect(next.rules[0]?.recommend).toBeNull();
    expect(next.rules[0]?.group).toBeUndefined();
    // The model itself cannot tell report and hold apart; the choice shows back in the same session.
    expect((screen.getByLabelText('Outcome') as HTMLSelectElement).value).toBe('hold');
  });

  it('choosing a setpoint change leaves the picker on the setpoint option', () => {
    const onChange = vi.fn();
    render(<RulesEditor rules={rules} inputNames={['Now']} onChange={onChange} />);
    fireEvent.change(screen.getByLabelText('Outcome'), { target: { value: 'single' } });
    const next = onChange.mock.calls[0]?.[0] as RulesModel;
    expect(next.rules[0]?.recommend).not.toBeNull();
  });
});
