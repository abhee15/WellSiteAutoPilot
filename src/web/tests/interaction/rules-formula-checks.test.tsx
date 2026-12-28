import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { RulesReview } from '../../src/views/AuthoringReview';
import { AuditsEditor } from '../../src/views/AuthoringRunState';
import {
  addAudit,
  addParameter,
  addState,
  auditFormOf,
  emptyRules,
  logicIncomplete,
  parseRules,
  serializeRules,
  setAuditForm,
  updateAudit,
} from '../../src/views/rulesModel';
import type { RulesModel } from '../../src/views/rulesModel';
import { renameEverywhere, renameReads, usesOf } from '../../src/views/rulesReferences';

afterEach(cleanup);

const inputs = ['Fill', 'MinSpeed', 'MaxSpeed'];

// A check written as a formula over two inputs, a setting and the previous run's state.
const formula: RulesModel = updateAudit(
  setAuditForm(addAudit(addState(addParameter(emptyRules, 'MaxFill'), 'LastFill'), 'Limits'), 0, 'formula'),
  0,
  {
    check: 'MinSpeed < MaxSpeed and Fill <= MaxFill and (not hasPrevious(LastFill) or Fill - previous(LastFill) < 50)',
    onFail: { outcomeCode: 'HOLD', reason: '{Audit}: {Check}' },
  },
);

describe('checks written as formulas in the rules model', () => {
  it('reads and writes a formula check without the listed fields, and a listed check as before', () => {
    const read = parseRules(serializeRules(formula));
    expect(read?.audits).toEqual(formula.audits);
    expect(read?.audits?.[0]).not.toHaveProperty('elements');
    expect(auditFormOf(read!.audits![0]!)).toBe('formula');

    const listed = parseRules(
      JSON.stringify({
        parameters: [],
        calculations: [],
        rules: [],
        audits: [{ id: 'Mode', elements: ['Mode'], expected: 'Auto', onFail: { outcomeCode: 'HOLD' } }],
      }),
    );
    expect(listed?.audits?.[0]).toEqual({
      id: 'Mode',
      elements: ['Mode'],
      expected: 'Auto',
      onFail: { outcomeCode: 'HOLD' },
    });
    expect(auditFormOf(listed!.audits![0]!)).toBe('listed');
  });

  it('switches a check between the two forms, keeping its name and what happens when it fails', () => {
    const listed = setAuditForm(formula, 0, 'listed');
    expect(listed.audits?.[0]).toEqual({
      id: 'Limits',
      elements: [],
      expected: '',
      onFail: { outcomeCode: 'HOLD', reason: '{Audit}: {Check}' },
    });
    expect(setAuditForm(listed, 0, 'formula').audits?.[0]).toEqual({
      id: 'Limits',
      check: '',
      onFail: { outcomeCode: 'HOLD', reason: '{Audit}: {Check}' },
    });
    expect(setAuditForm(formula, 0, 'formula')).toBe(formula);
  });

  it('is incomplete until a formula check has its formula', () => {
    expect(logicIncomplete(formula, inputs)).toBe(false);
    expect(logicIncomplete(updateAudit(formula, 0, { check: ' ' }), inputs)).toBe(true);
    expect(logicIncomplete(setAuditForm(formula, 0, 'listed'), inputs)).toBe(true);
  });

  it('follows renames of inputs, settings and state into a formula check, and counts it as a use', () => {
    expect(usesOf({ rules: formula }, 'input', 'MinSpeed')).toEqual([{ kind: 'audit', name: 'Limits' }]);
    expect(usesOf({ rules: formula }, 'setting', 'MaxFill')).toEqual([{ kind: 'audit', name: 'Limits' }]);
    expect(usesOf({ rules: formula }, 'state', 'LastFill')).toEqual([{ kind: 'audit', name: 'Limits' }]);

    const input = renameReads(formula, 'input', 'Fill', 'Fillage');
    expect(input.audits?.[0]?.check).toBe(
      'MinSpeed < MaxSpeed and Fillage <= MaxFill and (not hasPrevious(LastFill) or Fillage - previous(LastFill) < 50)',
    );
    const setting = renameEverywhere({ rules: formula }, inputs, 'setting', 0, 'Limit').rules;
    expect(setting.audits?.[0]?.check).toContain('Fill <= Limit');
    const state = renameEverywhere({ rules: formula }, inputs, 'state', 0, 'Before').rules;
    expect(state.audits?.[0]?.check).toContain('not hasPrevious(Before) or Fill - previous(Before) < 50');
    expect(state.audits?.[0]).not.toHaveProperty('elements');
  });
});

describe('the check editor', () => {
  it('writes a check as a formula and checks it as it is typed', () => {
    const onChange = vi.fn();
    const listed = updateAudit(addAudit(emptyRules, 'Mode'), 0, {
      elements: ['Fill'],
      expected: '1',
      onFail: { outcomeCode: 'HOLD' },
    });
    const { rerender } = render(<AuditsEditor rules={listed} inputNames={inputs} onChange={onChange} />);
    expect(screen.getByLabelText('Expected value')).toBeTruthy();
    fireEvent.change(screen.getByLabelText('Passes when'), { target: { value: 'formula' } });
    const switched = onChange.mock.calls[0]?.[0] as RulesModel;
    expect(switched.audits?.[0]).toEqual({ id: 'Mode', check: '', onFail: { outcomeCode: 'HOLD' } });

    rerender(<AuditsEditor rules={switched} inputNames={inputs} onChange={onChange} />);
    expect(screen.queryByLabelText('Expected value')).toBeNull();
    expect(screen.getByText(/so a formula can’t read them/)).toBeTruthy();
    fireEvent.change(screen.getByLabelText(/Formula that must be true/), { target: { value: 'Fill <= 100' } });
    expect((onChange.mock.calls[1]?.[0] as RulesModel).audits?.[0]?.check).toBe('Fill <= 100');

    rerender(
      <AuditsEditor rules={updateAudit(switched, 0, { check: 'Fill + 1' })} inputNames={inputs} onChange={onChange} />,
    );
    expect(screen.getByText(/A condition must be true or false/)).toBeTruthy();
  });

  it('folds the values and functions away, narrows them to what is typed and puts a pick at the end of the formula', () => {
    const onChange = vi.fn();
    render(<AuditsEditor rules={formula} inputNames={inputs} onChange={onChange} />);
    // Folded at first, with how many there are, so a large module's list doesn't push the step's other fields down.
    const fold = screen.getByText('Values and functions').closest('details');
    expect(fold?.open).toBe(false);
    // Three inputs, a setting and fourteen functions, lookup and inTable among them.
    const count = 3 + 1 + 14;
    expect(within(fold!).getByText(String(count))).toBeTruthy();
    fireEvent.click(screen.getByText('Values and functions'));
    fold!.open = true;
    fireEvent(fold!, new Event('toggle'));

    const find = screen.getByRole('searchbox', { name: 'Find a value or function' });
    fireEvent.change(find, { target: { value: 'speed' } });
    const palette = within(screen.getByRole('group', { name: 'Values and functions' }));
    expect(palette.getAllByRole('button').map((button) => button.textContent)).toEqual(['MinSpeed', 'MaxSpeed']);
    fireEvent.click(palette.getByRole('button', { name: 'MaxSpeed' }));
    expect((onChange.mock.calls[0]?.[0] as RulesModel).audits?.[0]?.check).toMatch(/ MaxSpeed$/);

    fireEvent.change(find, { target: { value: 'pre' } });
    expect(palette.getAllByRole('button').map((button) => button.textContent)).toEqual(['previous()', 'hasPrevious()']);
    fireEvent.change(find, { target: { value: 'zzz' } });
    expect(screen.getByText('No value or function has "zzz" in its name.')).toBeTruthy();
    expect(screen.queryByRole('group', { name: 'Values and functions' })).toBeNull();
  });

  it('offers inputs and settings but no calculation, which runs after the checks', () => {
    const rules: RulesModel = {
      ...formula,
      calculations: [{ id: 'Room', expression: 'MaxFill - Fill', unit: '%' }],
    };
    render(<AuditsEditor rules={rules} inputNames={inputs} onChange={vi.fn()} />);
    const palette = within(screen.getByRole('group', { name: 'Values and functions' }));
    expect(palette.getByText('MaxFill')).toBeTruthy();
    expect(palette.getByText('Fill')).toBeTruthy();
    expect(palette.queryByText('Room')).toBeNull();
    cleanup();
    render(
      <AuditsEditor rules={updateAudit(rules, 0, { check: 'Room > 0' })} inputNames={inputs} onChange={vi.fn()} />,
    );
    expect(screen.getByText(/"Room" is not a value in this module/)).toBeTruthy();
  });
});

describe('the review', () => {
  it('shows a formula check by its formula and a listed check by its inputs and value', () => {
    const both = updateAudit(addAudit(formula, 'Mode'), 1, {
      elements: ['Fill', 'MinSpeed'],
      expected: '1',
      onFail: { outcomeCode: 'HOLD' },
    });
    render(<RulesReview rulesJson={serializeRules(both)!} />);
    expect(screen.getByRole('columnheader', { name: 'Passes when' })).toBeTruthy();
    expect(screen.getByText(formula.audits![0]!.check!)).toBeTruthy();
    expect(screen.getByText('Fill, MinSpeed = 1')).toBeTruthy();
  });
});
