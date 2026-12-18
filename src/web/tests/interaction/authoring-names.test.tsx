import { useState } from 'react';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { ModuleAuthoringWorkspace } from '../../src/views/GuidedAuthoringPage';
import { ParametersEditor } from '../../src/views/AuthoringParameters';
import { CalculationsEditor, RulesEditor } from '../../src/views/AuthoringLogic';
import { RunStateEditor } from '../../src/views/AuthoringRunState';
import { emptyRules, parseRules, serializeRules } from '../../src/views/rulesModel';
import type { RulesModel } from '../../src/views/rulesModel';
import {
  editGuidedModuleDraft,
  getGuidedModuleDraft,
  listGuidedModuleDrafts,
  listGuidedModuleProviders,
  listLogicModules,
} from '../../src/api/generated/v1/sdk.gen';

afterEach(cleanup);

vi.mock('../../src/api/generated/v1/sdk.gen', () => ({
  editGuidedModuleDraft: vi.fn(),
  getGuidedModuleDraft: vi.fn(),
  listConnectionAdapters: vi.fn().mockResolvedValue({ data: [] }),
  listGuidedModuleDrafts: vi.fn(),
  listGuidedModuleProviders: vi.fn(),
  listGuidedModuleQuantitySources: vi.fn().mockResolvedValue({ data: { sources: [] } }),
  listGuidedModuleSamples: vi.fn().mockResolvedValue({ data: [] }),
  listLogicModules: vi.fn(),
  listPendingGuidedModuleSubmissions: vi.fn().mockResolvedValue({ data: [] }),
}));

/** A module whose setting Limit is read by a calculation, a rule, a constraint and an input's history window. */
const module: RulesModel = {
  ...emptyRules,
  parameters: [
    { id: 'Limit', unit: null, default: 80, minimum: null, maximum: null, assignable: true },
    { id: 'Spare', unit: null, default: 1, minimum: null, maximum: null, assignable: false },
  ],
  calculations: [{ id: 'Gap', expression: 'Limit - Fill', unit: null }],
  rules: [
    {
      id: 'Low',
      when: 'Gap > 0 and hasPrevious(Count)',
      reason: 'Fill is {Gap} under {Limit}.',
      outcomeCode: 'LOW',
      title: null,
      recommend: null,
      set: { Count: 'previous(Count) + 1' },
    },
  ],
  constraints: ['Limit > 0'],
  state: [
    { name: 'Count', kind: 'number' },
    { name: 'Idle', kind: 'number' },
  ],
};

/** The editors keep no copy of the logic, so the tests hold it the way the page does. */
function Held({ children }: { children: (rules: RulesModel, onChange: (next: RulesModel) => void) => JSX.Element }) {
  const [rules, setRules] = useState(module);
  return (
    <>
      {children(rules, setRules)}
      <output data-testid="logic">{serializeRules(rules)}</output>
    </>
  );
}

const logic = () => parseRules(screen.getByTestId('logic').textContent ?? '');

/** What the refusal to remove lists as still reading the item. */
const listed = () => {
  const notice = screen.getByText(/is still read by the parts below/).closest('.ui-notice') as HTMLElement;
  return within(notice)
    .getAllByRole('listitem')
    .map((item) => item.textContent);
};

it('renames a setting everywhere the logic reads it, one valid name at a time', () => {
  render(
    <Held>{(rules, onChange) => <ParametersEditor rules={rules} takenNames={['Fill']} onChange={onChange} />}</Held>,
  );
  const [name] = screen.getAllByLabelText('Name') as HTMLInputElement[];
  fireEvent.change(name, { target: { value: 'Cap' } });
  const next = logic();
  expect(next?.parameters.map((item) => item.id)).toEqual(['Cap', 'Spare']);
  expect(next?.calculations[0].expression).toBe('Cap - Fill');
  expect(next?.rules[0].reason).toBe('Fill is {Gap} under {Cap}.');
  expect(next?.constraints).toEqual(['Cap > 0']);
});

it('keeps the old name while a typed one is taken or not a name, and puts it back on leaving the box', () => {
  render(
    <Held>{(rules, onChange) => <ParametersEditor rules={rules} takenNames={['Fill']} onChange={onChange} />}</Held>,
  );
  const [name] = screen.getAllByLabelText('Name') as HTMLInputElement[];
  for (const typed of ['Spare', 'Fill', 'Gap', '2fast', '']) {
    fireEvent.change(name, { target: { value: typed } });
    expect(name.value).toBe(typed);
    expect(screen.getByText(/It keeps the name Limit until the new one can be used./)).toBeTruthy();
    expect(logic()).toEqual(module);
  }
  fireEvent.blur(name);
  expect(name.value).toBe('Limit');
  expect(screen.queryByText(/It keeps the name/)).toBeNull();
});

it('refuses to remove a setting that is still read, and lists what reads it', () => {
  render(
    <Held>{(rules, onChange) => <ParametersEditor rules={rules} takenNames={['Fill']} onChange={onChange} />}</Held>,
  );
  fireEvent.click(screen.getAllByRole('button', { name: 'Remove setting' })[0]);
  expect(logic()).toEqual(module);
  expect(screen.getByText('Limit is still read by the parts below. Change or remove those first.')).toBeTruthy();
  expect(listed()).toEqual(['Calculation Gap', 'Rule Low', 'Constraint 1']);
  fireEvent.click(screen.getByRole('button', { name: 'Dismiss notice' }));
  expect(screen.queryByText(/is still read by/)).toBeNull();

  fireEvent.click(screen.getAllByRole('button', { name: 'Remove setting' })[1]);
  expect(logic()?.parameters.map((item) => item.id)).toEqual(['Limit']);
});

it('renames a calculation and the rule that reads it follows', () => {
  render(
    <Held>{(rules, onChange) => <CalculationsEditor rules={rules} inputNames={['Fill']} onChange={onChange} />}</Held>,
  );
  fireEvent.change(screen.getAllByLabelText('Name')[0], { target: { value: 'Shortfall' } });
  expect(logic()?.calculations[0].id).toBe('Shortfall');
  expect(logic()?.rules[0]).toMatchObject({
    when: 'Shortfall > 0 and hasPrevious(Count)',
    reason: 'Fill is {Shortfall} under {Limit}.',
  });
  fireEvent.click(screen.getByRole('button', { name: 'Remove calculation' }));
  expect(listed()).toEqual(['Rule Low']);
  expect(logic()?.calculations).toHaveLength(1);
});

it('renames run state in the rules that read and set it, and no longer drops what a rule sets when it is removed', () => {
  render(
    <Held>{(rules, onChange) => <RunStateEditor rules={rules} inputNames={['Fill']} onChange={onChange} />}</Held>,
  );
  const [count] = screen.getAllByLabelText('Name') as HTMLInputElement[];
  fireEvent.change(count, { target: { value: 'Limit' } });
  expect(logic()).toEqual(module);
  fireEvent.change(count, { target: { value: 'Runs' } });
  expect(logic()?.rules[0]).toMatchObject({
    when: 'Gap > 0 and hasPrevious(Runs)',
    set: { Runs: 'previous(Runs) + 1' },
  });

  fireEvent.click(screen.getAllByRole('button', { name: 'Remove state' })[0]);
  expect(listed()).toEqual(['Rule Low']);
  expect(logic()?.rules[0].set).toEqual({ Runs: 'previous(Runs) + 1' });
  fireEvent.click(screen.getAllByRole('button', { name: 'Remove state' })[1]);
  expect(logic()?.state?.map((item) => item.name)).toEqual(['Runs']);
});

it('renames a rule only where it is named, and removes it freely', () => {
  render(<Held>{(rules, onChange) => <RulesEditor rules={rules} inputNames={['Fill']} onChange={onChange} />}</Held>);
  fireEvent.change(screen.getAllByLabelText('Name')[0], { target: { value: 'Under' } });
  expect(logic()?.rules.map((item) => item.id)).toEqual(['Under']);
  fireEvent.click(screen.getByRole('button', { name: 'Remove rule' }));
  expect(logic()?.rules).toEqual([]);
});

function draftWith(rules: RulesModel) {
  return {
    id: 'names-draft',
    revision: 1,
    manifestJson: JSON.stringify({
      moduleId: 'authoring.names',
      version: '1.0.0',
      displayName: 'Names',
      dataRequirements: [
        {
          id: 'input-1',
          quantity: 'Fill',
          requiredCapability: 'engineering.history',
          windowMinutesFrom: 'Limit',
          aggregation: 'max',
        },
        {
          id: 'input-2',
          quantity: 'Speed',
          requiredCapability: 'engineering.history',
          aggregation: 'average',
          windowMinutes: 60,
        },
      ],
    }),
    rulesJson: serializeRules(rules),
    scenariosJson: JSON.stringify([
      {
        name: 'Low fill',
        values: [
          { name: 'Fill', value: 40 },
          { name: 'Speed', value: 5 },
        ],
        settings: [
          { name: 'Limit', value: 70 },
          { name: 'Spare', value: 2 },
        ],
        previousState: { Count: 1, Idle: 0 },
        expectedOutcome: 'LOW',
        expectedState: { Count: 2 },
      },
    ]),
  };
}

async function openDraft(rules: RulesModel) {
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({ data: [] } as never);
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({ data: [] } as never);
  vi.mocked(listLogicModules).mockResolvedValue({ data: [] } as never);
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({ data: draftWith(rules) } as never);
  vi.mocked(editGuidedModuleDraft).mockImplementation(
    async ({ body }) => ({ data: { ...draftWith(rules), ...body, revision: 2 } }) as never,
  );
  window.history.replaceState(null, '', '#authoring/draft:names-draft');
  render(<ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />);
  await screen.findByLabelText('Module name');
}

async function saved() {
  fireEvent.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => expect(editGuidedModuleDraft).toHaveBeenCalled());
  const body = vi.mocked(editGuidedModuleDraft).mock.calls.at(-1)?.[0].body as Record<string, string>;
  return {
    manifest: JSON.parse(body.manifestJson),
    rules: parseRules(body.rulesJson),
    scenarios: JSON.parse(body.scenariosJson),
  };
}

it('on the draft page a rename reaches the input windows and the scenarios too, and saves as one change', async () => {
  vi.mocked(editGuidedModuleDraft).mockClear();
  await openDraft(module);
  fireEvent.click(screen.getByRole('button', { name: /^Settings/ }));
  fireEvent.change(screen.getAllByLabelText('Name')[0], { target: { value: 'Cap' } });
  fireEvent.click(screen.getByRole('button', { name: /^Run state/ }));
  fireEvent.change(screen.getAllByLabelText('Name')[0], { target: { value: 'Runs' } });
  fireEvent.click(screen.getByRole('button', { name: /^Rules/ }));
  fireEvent.change(screen.getAllByLabelText('Name')[0], { target: { value: 'Under' } });
  const { manifest, rules, scenarios } = await saved();
  expect(manifest.dataRequirements[0].windowMinutesFrom).toBe('Cap');
  expect(rules?.calculations[0].expression).toBe('Cap - Fill');
  expect(rules?.rules[0]).toMatchObject({ id: 'Under', set: { Runs: 'previous(Runs) + 1' } });
  expect(scenarios[0]).toMatchObject({
    settings: [
      { name: 'Cap', value: 70 },
      { name: 'Spare', value: 2 },
    ],
    previousState: { Runs: 1, Idle: 0 },
    expectedState: { Runs: 2 },
  });
  window.history.replaceState(null, '', window.location.pathname);
});

it('on the draft page a removal drops the values scenarios recorded for it and its note, and a checked result blocks it', async () => {
  vi.mocked(editGuidedModuleDraft).mockClear();
  await openDraft({ ...module, constraints: [], inputNotes: { Fill: 'From the card.', Speed: 'An hour average.' } });
  fireEvent.click(screen.getByRole('button', { name: /^Settings/ }));
  fireEvent.click(screen.getAllByRole('button', { name: 'Remove setting' })[1]);
  fireEvent.click(screen.getByRole('button', { name: /^Run state/ }));
  fireEvent.click(screen.getAllByRole('button', { name: 'Remove state' })[1]);
  fireEvent.click(screen.getByRole('button', { name: /^Inputs/ }));
  fireEvent.click(screen.getAllByRole('button', { name: 'Remove input' })[1]);
  const { manifest, rules, scenarios } = await saved();
  expect(manifest.dataRequirements.map((item: { quantity: string }) => item.quantity)).toEqual(['Fill']);
  expect(rules?.parameters.map((item) => item.id)).toEqual(['Limit']);
  expect(rules?.state?.map((item) => item.name)).toEqual(['Count']);
  // A removed input's note goes with it; the kept input's stays.
  expect(rules?.inputNotes).toEqual({ Fill: 'From the card.' });
  expect(scenarios[0]).toMatchObject({
    values: [{ name: 'Fill', value: 40 }],
    settings: [{ name: 'Limit', value: 70 }],
    previousState: { Count: 1 },
  });

  fireEvent.click(screen.getAllByRole('button', { name: 'Remove input' })[0]);
  expect(listed()).toEqual(['Calculation Gap']);
  fireEvent.click(screen.getByRole('button', { name: /^Run state/ }));
  fireEvent.click(screen.getByRole('button', { name: 'Remove state' }));
  expect(listed()).toEqual(['Rule Low', 'Scenario Low fill, which checks its result']);
  window.history.replaceState(null, '', window.location.pathname);
});
