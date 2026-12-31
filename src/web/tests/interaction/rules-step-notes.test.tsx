import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { useState } from 'react';
import { afterEach, describe, expect, it } from 'vitest';
import { InputCard } from '../../src/views/AuthoringInputCard';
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
  addTable,
  emptyRules,
  parseRules,
  serializeRules,
  setAuditForm,
  setDecisionNote,
  setDecisionTitle,
  setInputNote,
  updateAudit,
  updateParameter,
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

// One of every step that carries a note, as the editor shows it, with the name its card goes by.
const tabled = addDecision(addTable(steps, 'Limits'), 'Speed');
const kinds: { step: AuthoringStep; name: string; read: (rules: RulesModel) => string | undefined }[] = [
  {
    step: { kind: 'input', id: String(inputsOf(manifest)[0]?.id) },
    name: 'Fill',
    read: (rules) => rules.inputNotes?.Fill,
  },
  { step: { kind: 'parameter', index: 0 }, name: 'Limit', read: (rules) => rules.parameters[0]?.note },
  { step: { kind: 'table', index: 0 }, name: 'Limits', read: (rules) => rules.tables?.[0]?.note },
  { step: { kind: 'audit', index: 0 }, name: 'Mode', read: (rules) => rules.audits?.[0]?.note },
  { step: { kind: 'calculation', index: 0 }, name: 'Gap', read: (rules) => rules.calculations[0]?.note },
  { step: { kind: 'rule', index: 0 }, name: 'Low', read: (rules) => rules.rules[0]?.note },
  { step: { kind: 'state', index: 0 }, name: 'LastFill', read: (rules) => rules.state?.[0]?.note },
  { step: { kind: 'decision', index: 0 }, name: 'Speed', read: (rules) => rules.decisions?.[0]?.note },
];

/** The editor for one step, kept in step with what it writes, so a test reads the card as the author would. */
function Editor({ step, start }: { step: AuthoringStep; start: RulesModel }) {
  const [rules, setRules] = useState(start);
  const write = (next: RulesModel) => {
    latest = next;
    setRules(next);
  };
  return <AuthoringStepEditor step={step} rules={rules} inputNames={['Fill']} inputs={inputs} onChange={write} />;
}
let latest: RulesModel = tabled;
const noteBox = () => screen.queryByRole('textbox', { name: /^Note/ }) as HTMLTextAreaElement | null;

describe('the note box on each card', () => {
  it.each(kinds)('writes a $step.kind note as typed, and none when the box is left blank', ({ step, name, read }) => {
    render(<Editor step={step} start={tabled} />);
    fireEvent.click(screen.getByRole('button', { name: 'Add note to ' + name }));
    const box = noteBox()!;
    expect(box.value).toBe('');
    expect(box.maxLength).toBe(280);
    fireEvent.change(box, { target: { value: 'Why it is here.' } });
    expect(read(latest)).toBe('Why it is here.');
    fireEvent.change(box, { target: { value: '  ' } });
    expect(read(latest)).toBeUndefined();
  });
});

describe('a note takes no room until it is wanted', () => {
  it.each(kinds)(
    'a $step.kind card offers Add note in its head while the note is empty, and no box',
    ({ step, name }) => {
      const { container } = render(<Editor step={step} start={tabled} />);
      expect(noteBox()).toBeNull();
      const add = screen.getByRole('button', { name: 'Add note to ' + name });
      expect(add.textContent).toBe('Add note');
      // It sits with the card's other actions, first, so remove and the switches keep their places at the end.
      expect(add.closest('.authoring-card-actions')?.firstElementChild).toBe(add);
      expect(container.querySelectorAll('.authoring-card-head').length).toBeGreaterThan(0);
    },
  );

  it.each(kinds)('Add note opens the $step.kind box with the focus in it, and the button goes', ({ step, name }) => {
    render(<Editor step={step} start={tabled} />);
    fireEvent.click(screen.getByRole('button', { name: 'Add note to ' + name }));
    expect(document.activeElement).toBe(noteBox());
    expect(screen.queryByRole('button', { name: 'Add note to ' + name })).toBeNull();
  });

  it.each(kinds)('a written $step.kind note always shows, with no Add note', ({ step, name, read }) => {
    render(<Editor step={step} start={tabled} />);
    fireEvent.click(screen.getByRole('button', { name: 'Add note to ' + name }));
    fireEvent.change(noteBox()!, { target: { value: 'Kept in view.' } });
    fireEvent.blur(noteBox()!);
    expect(read(latest)).toBe('Kept in view.');
    expect(noteBox()?.value).toBe('Kept in view.');
    expect(screen.queryByRole('button', { name: 'Add note to ' + name })).toBeNull();
    cleanup();
    // A module opened with a note shows it straight away.
    render(<Editor step={step} start={latest} />);
    expect(noteBox()?.value).toBe('Kept in view.');
  });

  it('a box left empty folds again when the focus leaves it', () => {
    render(<Editor step={{ kind: 'parameter', index: 0 }} start={tabled} />);
    fireEvent.click(screen.getByRole('button', { name: 'Add note to Limit' }));
    fireEvent.blur(noteBox()!);
    expect(noteBox()).toBeNull();
    expect(screen.getByRole('button', { name: 'Add note to Limit' })).toBeTruthy();
  });

  it('clearing a written note keeps the box open while it has the focus, and folds it once the focus leaves', () => {
    render(<Editor step={{ kind: 'parameter', index: 0 }} start={updateParameter(tabled, 0, { note: 'Old.' })} />);
    const box = noteBox()!;
    fireEvent.focus(box);
    fireEvent.change(box, { target: { value: '' } });
    expect(latest.parameters[0]?.note).toBeUndefined();
    expect(noteBox()).toBe(box);
    fireEvent.blur(box);
    expect(noteBox()).toBeNull();
  });

  it('Escape in an empty box folds it and gives the focus back to Add note; with text it does nothing', () => {
    render(<Editor step={{ kind: 'calculation', index: 0 }} start={tabled} />);
    fireEvent.click(screen.getByRole('button', { name: 'Add note to Gap' }));
    fireEvent.change(noteBox()!, { target: { value: 'Stays.' } });
    fireEvent.keyDown(noteBox()!, { key: 'Escape' });
    expect(noteBox()?.value).toBe('Stays.');
    fireEvent.change(noteBox()!, { target: { value: '' } });
    fireEvent.keyDown(noteBox()!, { key: 'Escape' });
    expect(noteBox()).toBeNull();
    expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Add note to Gap' }));
  });

  it('an input shown without a place for notes offers no Add note', () => {
    render(
      <InputCard
        input={inputsOf(manifest)[0]!}
        manifest={manifest}
        externalSources={[]}
        hints={[]}
        onEdit={() => undefined}
        onHint={() => undefined}
      />,
    );
    expect(screen.queryByRole('button', { name: /^Add note/ })).toBeNull();
    expect(noteBox()).toBeNull();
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
