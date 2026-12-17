import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { RulesEditor } from '../../src/views/AuthoringLogic';
import { AuthoringOutline, outline } from '../../src/views/AuthoringOutline';
import type { AuthoringSection } from '../../src/views/AuthoringOutline';
import { AuthoringStepEditor } from '../../src/views/AuthoringStepEditor';
import type { AuthoringInputContext } from '../../src/views/AuthoringStepEditor';
import { addCurrentInput, blankContractManifest, inputsOf } from '../../src/views/contractManifest';
import {
  addAudit,
  addCalculation,
  addParameter,
  addRule,
  addState,
  emptyRules,
  moveRule,
  updateRule,
} from '../../src/views/rulesModel';
import type { RulesModel } from '../../src/views/rulesModel';

afterEach(cleanup);

const noInputs: AuthoringInputContext = {
  manifest: blankContractManifest('M1', 'any'),
  externalSources: [],
  hints: [],
  onEdit: () => undefined,
  onHint: () => undefined,
};

const lastModel = (onChange: ReturnType<typeof vi.fn>) => onChange.mock.calls.at(-1)?.[0] as RulesModel;

describe('the module outline', () => {
  const counts: Record<AuthoringSection, number> = {
    inputs: 2,
    parameters: 1,
    audits: 0,
    calculations: 3,
    rules: 4,
    state: 0,
    tests: 9,
  };

  it('lists every part in order, marks the selected one and shows counts except for tests', () => {
    render(<AuthoringOutline selected="rules" counts={counts} problems={{}} onSelect={vi.fn()} />);
    const nav = screen.getByRole('navigation', { name: 'Module outline' });
    const buttons = within(nav).getAllByRole('button');
    expect(buttons).toHaveLength(outline.length);
    expect(buttons.map((button) => button.getAttribute('aria-pressed'))).toEqual(
      outline.map((item) => String(item.id === 'rules')),
    );
    expect(within(buttons[0]!).getByText('2')).toBeTruthy();
    expect(within(buttons[buttons.length - 1]!).queryByText('9')).toBeNull();
  });

  it('says which parts need attention and reports a click without changing anything itself', () => {
    const onSelect = vi.fn();
    render(<AuthoringOutline selected="inputs" counts={counts} problems={{ rules: true }} onSelect={onSelect} />);
    const rules = screen.getByRole('button', { name: /Rules/ });
    expect(within(rules).getByText('Needs attention')).toBeTruthy();
    expect(screen.getAllByText('Needs attention')).toHaveLength(1);
    fireEvent.click(rules);
    expect(onSelect).toHaveBeenCalledWith('rules');
    expect(screen.getByRole('button', { name: /Inputs/ }).getAttribute('aria-pressed')).toBe('true');
  });
});

describe('one step at a time, with the same cards Workflow uses', () => {
  it('edits a value kept between runs', () => {
    const onChange = vi.fn();
    render(
      <AuthoringStepEditor
        step={{ kind: 'state', index: 0 }}
        rules={addState(emptyRules, 'LastFill')}
        inputNames={[]}
        inputs={noInputs}
        onChange={onChange}
      />,
    );
    fireEvent.change(screen.getByLabelText('Kind of value'), { target: { value: 'bool' } });
    expect(lastModel(onChange).state?.[0]).toEqual({ name: 'LastFill', kind: 'bool' });
  });

  it('edits a check', () => {
    const onChange = vi.fn();
    render(
      <AuthoringStepEditor
        step={{ kind: 'audit', index: 0 }}
        rules={addAudit(emptyRules, 'Running')}
        inputNames={['Status']}
        inputs={noInputs}
        onChange={onChange}
      />,
    );
    fireEvent.change(screen.getByLabelText('Expected value'), { target: { value: 'On' } });
    expect(lastModel(onChange).audits?.[0]?.expected).toBe('On');
  });

  it('removes a calculation', () => {
    const onChange = vi.fn();
    render(
      <AuthoringStepEditor
        step={{ kind: 'calculation', index: 0 }}
        rules={addCalculation(emptyRules, 'Ratio')}
        inputNames={['Now']}
        inputs={noInputs}
        onChange={onChange}
      />,
    );
    expect(screen.getByLabelText('Expression')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Remove calculation' }));
    expect(lastModel(onChange).calculations).toEqual([]);
  });

  it('removes a setting', () => {
    const onChange = vi.fn();
    render(
      <AuthoringStepEditor
        step={{ kind: 'parameter', index: 0 }}
        rules={addParameter(emptyRules, 'Target')}
        inputNames={['Now']}
        inputs={noInputs}
        onChange={onChange}
      />,
    );
    fireEvent.click(screen.getByRole('button', { name: 'Remove setting' }));
    expect(lastModel(onChange).parameters).toEqual([]);
  });

  it('keeps a rule meant as a hold on Hold while the editor is open', () => {
    const onChange = vi.fn();
    const rules = updateRule(addRule(emptyRules, 'r1'), 0, { when: 'true' });
    render(
      <AuthoringStepEditor
        step={{ kind: 'rule', index: 0 }}
        rules={rules}
        inputNames={['Now']}
        inputs={noInputs}
        onChange={onChange}
      />,
    );
    expect((screen.getByLabelText('Outcome') as HTMLSelectElement).value).toBe('report');
    fireEvent.change(screen.getByLabelText('Outcome'), { target: { value: 'hold' } });
    expect((screen.getByLabelText('Outcome') as HTMLSelectElement).value).toBe('hold');
  });

  it('shows an input card for an input on the draft and removes both the input and where it reads from', () => {
    const onEdit = vi.fn();
    const onHint = vi.fn();
    const manifest = addCurrentInput(blankContractManifest('M1', 'any'), {
      quantity: 'PumpFillage',
      capabilityId: 'engineering.current',
      unit: '%',
      adapters: ['any'],
    });
    const id = String(inputsOf(manifest)[0]?.id);
    render(
      <AuthoringStepEditor
        step={{ kind: 'input', id }}
        rules={emptyRules}
        inputNames={['PumpFillage']}
        inputs={{ ...noInputs, manifest, onEdit, onHint }}
        onChange={vi.fn()}
      />,
    );
    expect(screen.getByText('PumpFillage')).toBeTruthy();
    expect(screen.getByLabelText('Maximum age (seconds)')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Remove input' }));
    expect(inputsOf(onEdit.mock.calls[0]?.[0] as string)).toEqual([]);
    expect(onHint).toHaveBeenCalledWith(id, null);
  });

  it('renders nothing for a step that is no longer there', () => {
    const { container } = render(
      <>
        <AuthoringStepEditor
          step={{ kind: 'rule', index: 3 }}
          rules={emptyRules}
          inputNames={[]}
          inputs={noInputs}
          onChange={vi.fn()}
        />
        <AuthoringStepEditor
          step={{ kind: 'input', id: 'gone' }}
          rules={emptyRules}
          inputNames={[]}
          inputs={noInputs}
          onChange={vi.fn()}
        />
      </>,
    );
    expect(container.innerHTML).toBe('');
  });
});

describe('the Workflow rule list after the cards moved out', () => {
  it('keeps the report or hold choice with its rule when the rules are reordered', () => {
    const two = updateRule(updateRule(addRule(addRule(emptyRules, 'first'), 'second'), 0, { when: 'true' }), 1, {
      when: 'true',
    });
    const { rerender } = render(<RulesEditor rules={two} inputNames={['Now']} onChange={vi.fn()} />);
    const outcomes = () => screen.getAllByLabelText('Outcome') as HTMLSelectElement[];
    fireEvent.change(outcomes()[1]!, { target: { value: 'hold' } });
    expect(outcomes().map((select) => select.value)).toEqual(['report', 'hold']);
    rerender(<RulesEditor rules={moveRule(two, 1, -1)} inputNames={['Now']} onChange={vi.fn()} />);
    expect(outcomes().map((select) => select.value)).toEqual(['hold', 'report']);
  });
});
