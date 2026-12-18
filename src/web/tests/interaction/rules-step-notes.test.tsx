import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { DecisionHead } from '../../src/views/AuthoringDecisions';
import { RulesReview } from '../../src/views/AuthoringReview';
import { AuthoringStepEditor } from '../../src/views/AuthoringStepEditor';
import type { AuthoringInputContext, AuthoringStep } from '../../src/views/AuthoringStepEditor';
import { addCurrentInput, blankContractManifest, inputsOf } from '../../src/views/contractManifest';
import {
  addAudit,
  addCalculation,
  addDecision,
  addParameter,
  addRule,
  addState,
  emptyRules,
  parseRules,
  serializeRules,
  setAuditForm,
  setDecisionNote,
  setDecisionTitle,
  setInputNote,
  updateAudit,
} from '../../src/views/rulesModel';
import type { RulesModel } from '../../src/views/rulesModel';

afterEach(cleanup);

const manifest = addCurrentInput(blankContractManifest('Notes', 'any'), {
  quantity: 'Fill',
  capabilityId: 'engineering.current',
  unit: '%',
  adapters: ['any'],
});
const inputs: AuthoringInputContext = {
  manifest,
  externalSources: [],
  hints: [],
  onEdit: () => undefined,
  onHint: () => undefined,
};

// One of every step that carries a note.
const steps: RulesModel = addState(
  addRule(addCalculation(addAudit(addParameter(emptyRules, 'Limit'), 'Mode'), 'Gap'), 'Low'),
  'LastFill',
);

const noted: RulesModel = {
  ...steps,
  parameters: steps.parameters.map((item) => ({ ...item, note: 'The highest fill we accept.' })),
  audits: steps.audits?.map((item) => ({ ...item, note: 'Only automatic wells.' })),
  calculations: steps.calculations.map((item) => ({ ...item, note: 'How far under the limit.' })),
  rules: steps.rules.map((item) => ({ ...item, note: 'Slow down before the pump runs dry.' })),
  state: steps.state?.map((item) => ({ ...item, note: 'Fill at the last run.' })),
  inputNotes: { Fill: 'Pump fillage from the controller card.' },
};

const lastModel = (onChange: ReturnType<typeof vi.fn>) => onChange.mock.calls.at(-1)?.[0] as RulesModel;

describe('notes in the rules model', () => {
  it('reads and writes a note on every step and on inputs, and ignores a note that is not text', () => {
    const read = parseRules(serializeRules(noted));
    expect(read).toEqual(noted);
    const odd = parseRules(
      JSON.stringify({
        parameters: [{ id: 'Limit', default: 1, note: 3 }],
        calculations: [],
        rules: [],
        inputNotes: { Fill: 'Kept.', Speed: 4 },
      }),
    );
    expect(odd?.parameters[0]).not.toHaveProperty('note');
    expect(odd?.inputNotes).toEqual({ Fill: 'Kept.' });
  });

  it('sets and clears an input note, and leaves no empty list of notes behind', () => {
    const one = setInputNote(steps, 'Fill', 'From the card.');
    expect(one.inputNotes).toEqual({ Fill: 'From the card.' });
    expect(setInputNote(one, 'Fill', undefined)).not.toHaveProperty('inputNotes');
    expect(setInputNote(setInputNote(one, 'Speed', 'Average.'), 'Fill', undefined).inputNotes).toEqual({
      Speed: 'Average.',
    });
  });

  it('keeps a note when a check changes form and when a decision loses its title', () => {
    const check = updateAudit(steps, 0, { note: 'Only automatic wells.' });
    expect(setAuditForm(check, 0, 'formula').audits?.[0]?.note).toBe('Only automatic wells.');
    const titled = setDecisionTitle(setDecisionNote(addDecision(steps, 'Speed'), 0, 'Pump speed.'), 0, 'Speed change');
    expect(setDecisionTitle(titled, 0, '').decisions?.[0]).toEqual({ id: 'Speed', note: 'Pump speed.' });
    expect(setDecisionNote(titled, 0, undefined).decisions?.[0]).toEqual({ id: 'Speed', title: 'Speed change' });
  });
});

describe('the note box on each card', () => {
  const kinds: { step: AuthoringStep; read: (rules: RulesModel) => string | undefined }[] = [
    { step: { kind: 'input', id: String(inputsOf(manifest)[0]?.id) }, read: (rules) => rules.inputNotes?.Fill },
    { step: { kind: 'parameter', index: 0 }, read: (rules) => rules.parameters[0]?.note },
    { step: { kind: 'audit', index: 0 }, read: (rules) => rules.audits?.[0]?.note },
    { step: { kind: 'calculation', index: 0 }, read: (rules) => rules.calculations[0]?.note },
    { step: { kind: 'rule', index: 0 }, read: (rules) => rules.rules[0]?.note },
    { step: { kind: 'state', index: 0 }, read: (rules) => rules.state?.[0]?.note },
  ];

  it.each(kinds)('writes a $step.kind note as typed, and none when the box is left blank', ({ step, read }) => {
    const onChange = vi.fn();
    const { rerender } = render(
      <AuthoringStepEditor step={step} rules={steps} inputNames={['Fill']} inputs={inputs} onChange={onChange} />,
    );
    const box = screen.getByLabelText(/^Note/) as HTMLTextAreaElement;
    expect(box.value).toBe('');
    expect(box.maxLength).toBe(280);
    fireEvent.change(box, { target: { value: 'Why it is here.' } });
    expect(read(lastModel(onChange))).toBe('Why it is here.');

    rerender(
      <AuthoringStepEditor
        step={step}
        rules={lastModel(onChange)}
        inputNames={['Fill']}
        inputs={inputs}
        onChange={onChange}
      />,
    );
    expect((screen.getByLabelText(/^Note/) as HTMLTextAreaElement).value).toBe('Why it is here.');
    fireEvent.change(screen.getByLabelText(/^Note/), { target: { value: '  ' } });
    expect(read(lastModel(onChange))).toBeUndefined();
  });

  it('writes a decision note from the decision head', () => {
    const onChange = vi.fn();
    render(<DecisionHead rules={addDecision(steps, 'Speed')} index={0} inputNames={['Fill']} onChange={onChange} />);
    fireEvent.change(screen.getByLabelText(/^Note/), { target: { value: 'Pump speed only.' } });
    expect(lastModel(onChange).decisions?.[0]).toEqual({ id: 'Speed', note: 'Pump speed only.' });
  });
});

describe('notes in the review', () => {
  it('shows each step’s note under its name', () => {
    render(<RulesReview rulesJson={serializeRules(noted)!} manifestJson={manifest} />);
    const under = (name: string, note: string) =>
      expect(within(screen.getByRole('rowheader', { name: new RegExp('^' + name) })).getByText(note)).toBeTruthy();
    under('Fill', 'Pump fillage from the controller card.');
    under('Limit', 'The highest fill we accept.');
    under('Mode', 'Only automatic wells.');
    under('Gap', 'How far under the limit.');
    under('Low', 'Slow down before the pump runs dry.');
    under('LastFill', 'Fill at the last run.');
  });

  it('shows the rules of each decision in their own table, under the decision’s name, title and note', () => {
    const two = addRule(
      setDecisionNote(
        setDecisionTitle(addDecision(addDecision(steps, 'Speed'), 'Alarm'), 0, 'Speed change'),
        0,
        'Pump speed.',
      ),
      'Raise',
      undefined,
      'Alarm',
    );
    render(<RulesReview rulesJson={serializeRules(two)!} />);
    expect(
      screen.getByText('Each decision tries its own rules in order, and the first that matches makes it.'),
    ).toBeTruthy();
    const speed = screen.getByRole('heading', { name: /^Speed · Speed change/ });
    expect(within(speed).getByText('Pump speed.')).toBeTruthy();
    expect(screen.getByRole('heading', { name: 'Alarm' })).toBeTruthy();
    const tables = screen.getAllByRole('table').filter((table) => within(table).queryByText('Order'));
    expect(
      tables.map((table) =>
        within(table)
          .getAllByRole('rowheader')
          .map((cell) => cell.textContent),
      ),
    ).toEqual([['Low'], ['Raise']]);
    expect(tables.map((table) => within(table).getAllByRole('row')[1]?.firstChild?.textContent)).toEqual(['1', '1']);
  });
});
