import { useState } from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { AuthoringAddBar, AuthoringAddStep } from '../../src/views/AuthoringAddStep';
import type { AddKind, AddStepInputs } from '../../src/views/AuthoringAddStep';
import { loadAdapterOperations } from '../../src/views/adapterOperations';
import { inputName, inputsOf } from '../../src/views/contractManifest';
import { addRule, emptyRules } from '../../src/views/rulesModel';
import type { RulesModel } from '../../src/views/rulesModel';
import { ruleLimits } from '../../src/views/rulesContract.generated';

vi.mock('../../src/views/adapterOperations', () => ({ loadAdapterOperations: vi.fn() }));
afterEach(cleanup);

const manifest = JSON.stringify({ moduleId: 'authoring.d1', version: '1.0.0', displayName: 'D1' });

function inputsWith(onEdit = vi.fn()): AddStepInputs {
  return {
    providerKey: 'foresite',
    externalSources: [{ key: 'wami', displayName: 'WAMI' }],
    manifest,
    onEdit,
    onHint: vi.fn(),
  };
}

// The bar above the chart opens one kind's form at a time, as the Flow tab does.
function Adding({
  rules,
  inputs,
  preferredDecision,
  onChange,
  onAdded,
}: {
  rules: RulesModel;
  inputs: AddStepInputs;
  preferredDecision?: string;
  onChange: (next: RulesModel) => void;
  onAdded: (key: string) => void;
}) {
  const [kind, setKind] = useState<AddKind | null>('input');
  return (
    <>
      <AuthoringAddBar idPrefix="t" open={kind} onOpen={setKind} />
      {kind && (
        <AuthoringAddStep
          kind={kind}
          rules={rules}
          inputNames={[]}
          inputs={inputs}
          preferredDecision={preferredDecision}
          onChange={onChange}
          onAdded={onAdded}
          onCancel={() => setKind(null)}
        />
      )}
    </>
  );
}

const barNames: Record<AddKind, string> = {
  input: 'Add an input',
  setting: 'Add a setting',
  table: 'Add a table',
  state: 'Add a run state',
  audit: 'Add an audit',
  calculation: 'Add a calculation',
  rule: 'Add a rule',
  decision: 'Add a decision',
};

function renderAdd(rules: RulesModel, extra: { preferredDecision?: string; onEdit?: ReturnType<typeof vi.fn> } = {}) {
  const onChange = vi.fn();
  const onAdded = vi.fn();
  render(
    <Adding
      rules={rules}
      inputs={inputsWith(extra.onEdit)}
      preferredDecision={extra.preferredDecision}
      onChange={onChange}
      onAdded={onAdded}
    />,
  );
  const bar = screen.getByRole('group', { name: 'Add a step' });
  const choose = (kind: AddKind) => fireEvent.click(within(bar).getByRole('button', { name: barNames[kind] }));
  return { onChange, onAdded, bar, choose };
}

const twoDecisions: RulesModel = {
  ...addRule(emptyRules, 'r1', undefined, 'pump'),
  decisions: [{ id: 'pump' }, { id: 'choke', title: 'Choke' }],
};

describe('adding a step from the Flow tab', () => {
  it('offers every kind of step in the order the chart reads, and shows which form is open', () => {
    vi.mocked(loadAdapterOperations).mockResolvedValue([] as never);
    const { bar, choose } = renderAdd(emptyRules);
    const buttons = within(bar).getAllByRole('button');
    expect(buttons.map((button) => button.textContent)).toEqual([
      'Input',
      'Setting',
      'Table',
      'State',
      'Audit',
      'Calculation',
      'Rule',
      'Decision',
    ]);
    expect(buttons.map((button) => button.getAttribute('aria-pressed'))).toEqual([
      'true',
      'false',
      'false',
      'false',
      'false',
      'false',
      'false',
      'false',
    ]);
    expect(screen.getByRole('heading', { name: 'Add an input' })).toBeTruthy();

    choose('table');
    expect(screen.getByRole('heading', { name: 'Add a table' })).toBeTruthy();

    choose('calculation');
    expect(screen.getByRole('heading', { name: 'Add a calculation' })).toBeTruthy();
    expect(within(bar).getByRole('button', { name: 'Add a calculation' }).getAttribute('aria-pressed')).toBe('true');

    fireEvent.click(screen.getByRole('button', { name: 'Close' }));
    expect(screen.queryByRole('heading', { name: 'Add a calculation' })).toBeNull();
    expect(
      within(bar)
        .getAllByRole('button')
        .every((button) => button.getAttribute('aria-pressed') === 'false'),
    ).toBe(true);
  });

  it('adds an input with the Workflow picker and passes on its chart key', async () => {
    vi.mocked(loadAdapterOperations).mockResolvedValue([
      {
        adapterKey: 'foresite',
        displayName: 'ForeSite',
        description: 'ForeSite',
        capabilities: [],
        operations: [
          {
            key: 'pump',
            displayName: 'PumpFillage',
            capability: 'CurrentData',
            capabilityId: 'engineering.current',
            quantity: 'PumpFillage',
          },
        ],
      },
    ] as never);
    const onEdit = vi.fn();
    const { onAdded } = renderAdd(emptyRules, { onEdit });
    await screen.findByRole('option', { name: 'External source' });
    fireEvent.change(await screen.findByLabelText('Source'), { target: { value: 'external' } });
    fireEvent.change(await screen.findByLabelText('External source'), { target: { value: 'wami' } });
    fireEvent.change(await screen.findByLabelText(/Point name/), { target: { value: 'RemoteFillage' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add' }));
    const added = inputsOf(onEdit.mock.calls[0][0] as string);
    expect(added).toHaveLength(1);
    expect(onAdded).toHaveBeenCalledWith('input:' + inputName(added[0]));
  });

  it('adds a named step with the same name checks as the Workflow lists', () => {
    vi.mocked(loadAdapterOperations).mockResolvedValue([] as never);
    const { onChange, onAdded, choose } = renderAdd(emptyRules);
    choose('audit');
    const name = screen.getByLabelText('Name');
    fireEvent.change(name, { target: { value: '1bad' } });
    expect(screen.getByRole<HTMLButtonElement>('button', { name: 'Add audit' }).disabled).toBe(true);
    fireEvent.change(name, { target: { value: 'pumpOff' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add audit' }));
    expect((onChange.mock.calls[0][0] as RulesModel).audits?.map((item) => item.id)).toEqual(['pumpOff']);
    expect(onAdded).toHaveBeenCalledWith('check:pumpOff');

    choose('setting');
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'limit' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add setting' }));
    expect(onAdded).toHaveBeenLastCalledWith('setting:limit');
  });

  it('adds a rule to the decision chosen in the chart unless another is picked', () => {
    vi.mocked(loadAdapterOperations).mockResolvedValue([] as never);
    const { onChange, onAdded, choose } = renderAdd(twoDecisions, { preferredDecision: 'choke' });
    choose('rule');
    const decision = screen.getByLabelText<HTMLSelectElement>('Decision');
    expect(decision.value).toBe('choke');
    expect(
      within(decision)
        .getAllByRole('option')
        .map((option) => option.textContent),
    ).toEqual(['pump', 'Choke']);
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'r2' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add rule' }));
    expect((onChange.mock.calls[0][0] as RulesModel).rules.find((rule) => rule.id === 'r2')?.decision).toBe('choke');
    expect(onAdded).toHaveBeenCalledWith('rule:r2');

    fireEvent.change(decision, { target: { value: 'pump' } });
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'r3' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add rule' }));
    expect((onChange.mock.calls[1][0] as RulesModel).rules.find((rule) => rule.id === 'r3')?.decision).toBe('pump');
  });

  it('asks for no decision when the module makes one, and says when no more decisions fit', () => {
    vi.mocked(loadAdapterOperations).mockResolvedValue([] as never);
    const { choose } = renderAdd(addRule(emptyRules, 'r1'));
    choose('rule');
    expect(screen.queryByLabelText('Decision')).toBeNull();
    cleanup();

    const full: RulesModel = {
      ...emptyRules,
      decisions: Array.from({ length: ruleLimits.maximumDecisions }, (_, index) => ({ id: 'd' + index })),
    };
    renderAdd(full).choose('decision');
    expect(screen.getByText(/A module makes at most/)).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Add decision' })).toBeNull();
  });
});
