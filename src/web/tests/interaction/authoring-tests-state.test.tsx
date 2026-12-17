import { useState } from 'react';
import { afterEach, expect, it, vi } from 'vitest';
import { cleanup, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { TestsEditor, type Scenario } from '../../src/views/AuthoringTests';
import { emptyRules } from '../../src/views/rulesModel';
import type { RulesModel } from '../../src/views/rulesModel';

vi.mock('../../src/api/generated/v1/sdk.gen', () => ({
  previewGuidedModuleRules: vi.fn(),
}));

import { previewGuidedModuleRules } from '../../src/api/generated/v1/sdk.gen';

afterEach(cleanup);

// P244: a module that remembers values between runs can be tried with what the previous run left.
const stateful: RulesModel = {
  ...emptyRules,
  state: [
    { name: 'Streak', kind: 'number' },
    { name: 'Alerted', kind: 'bool' },
    { name: 'LastCode', kind: 'text' },
  ],
  rules: [
    {
      id: 'Repeat',
      when: 'hasPrevious(Streak)',
      reason: 'The previous run left a streak',
      outcomeCode: 'REPEAT',
      title: null,
      recommend: null,
      set: { Streak: 'previous(Streak) + 1' },
    },
  ],
};

const stateless: RulesModel = {
  ...emptyRules,
  rules: [{ id: 'Low', when: 'PumpFillage < 40', reason: 'Fillage is low', outcomeCode: 'LOW', title: null, recommend: null }],
};

/** Keeps scenarios the way the authoring flow does, so what is added and edited is what gets saved. */
function Harness({ rules, initial = [] }: { rules: RulesModel; initial?: Scenario[] }) {
  const [scenarios, setScenarios] = useState<Scenario[]>(initial);
  return (
    <TestsEditor
      draftId="draft-1"
      revision={3}
      saved
      inputs={[{ name: 'PumpFillage', unit: '%' }]}
      rules={rules}
      scenarios={scenarios}
      onAddScenario={(scenario) => setScenarios((previous) => [...previous, scenario])}
      onRemoveScenario={() => {}}
      onChangeExpected={() => {}}
      onChangeExpectedState={(index, expectedState) =>
        setScenarios((previous) => previous.map((item, at) => (at === index ? { ...item, expectedState } : item)))
      }
    />
  );
}

const preview = (outcomeCode: string, state: Record<string, string>) =>
  vi.mocked(previewGuidedModuleRules).mockResolvedValue({
    data: { outcomeCode, ruleId: outcomeCode === 'REPEAT' ? 'Repeat' : null, calculations: [], trace: [], state },
  } as never);

const sentBody = () => vi.mocked(previewGuidedModuleRules).mock.calls.at(-1)![0].body as Record<string, unknown>;

it('offers a previous-run field for each declared state, in the form its kind takes', () => {
  render(<Harness rules={stateful} />);
  expect((screen.getByLabelText('Previous run left: Streak') as HTMLInputElement).type).toBe('number');
  const alerted = screen.getByLabelText('Previous run left: Alerted') as HTMLSelectElement;
  expect([...alerted.options].map((option) => option.value)).toEqual(['', 'true', 'false']);
  expect((screen.getByLabelText('Previous run left: LastCode') as HTMLInputElement).type).toBe('text');
});

it('sends the previous state only when the sample gives one, so a rule that reads it runs only then', async () => {
  preview('NONE', {});
  render(<Harness rules={stateful} />);
  await userEvent.type(screen.getByLabelText('PumpFillage (%)'), '80');
  await userEvent.click(screen.getByRole('button', { name: 'Run' }));
  await screen.findByText('State left');
  expect(sentBody()).not.toHaveProperty('previousState');

  preview('REPEAT', { Streak: '3' });
  await userEvent.type(screen.getByLabelText('Previous run left: Streak'), '2');
  await userEvent.selectOptions(screen.getByLabelText('Previous run left: Alerted'), 'false');
  await userEvent.click(screen.getByRole('button', { name: 'Run' }));
  await screen.findByText('Streak = 3', { exact: false });
  expect(sentBody()).toMatchObject({ expectedRevision: 3, previousState: { Streak: '2', Alerted: 'false' } });
});

it('shows the state each run leaves, leaving out once-a-day bookkeeping', async () => {
  preview('REPEAT', { Streak: '3', 'oncePer:Repeat': '2000-01-01' });
  render(<Harness rules={stateful} />);
  await userEvent.type(screen.getByLabelText('PumpFillage (%)'), '80');
  await userEvent.click(screen.getByRole('button', { name: 'Run' }));
  const line = (await screen.findByText('State left')).closest('p')!;
  expect(line.textContent).toBe('State left Streak = 3');
});

it('keeps both states on a saved scenario, with the expected state starting as the run left it and open to edits', async () => {
  preview('REPEAT', { Streak: '3', 'oncePer:Repeat': '2000-01-01' });
  render(<Harness rules={stateful} />);
  await userEvent.type(screen.getByLabelText('PumpFillage (%)'), '80');
  await userEvent.type(screen.getByLabelText('Previous run left: Streak'), '2');
  await userEvent.click(screen.getByRole('button', { name: 'Run' }));
  await userEvent.click(await screen.findByRole('button', { name: 'Keep as scenario' }));

  const card = screen.getByText('Previous state').closest('li')!;
  expect(within(card).getByText('Previous state').closest('p')!.textContent).toBe('Previous state Streak = 2');
  const expectedStreak = within(card).getByLabelText('Expected state after run: Streak') as HTMLInputElement;
  expect(expectedStreak.value).toBe('3');
  expect((within(card).getByLabelText('Expected state after run: Alerted') as HTMLSelectElement).value).toBe('');

  await userEvent.clear(expectedStreak);
  await userEvent.type(expectedStreak, '4');
  await userEvent.selectOptions(within(card).getByLabelText('Expected state after run: Alerted'), 'true');
  expect((within(card).getByLabelText('Expected state after run: Streak') as HTMLInputElement).value).toBe('4');
  expect((within(card).getByLabelText('Expected state after run: Alerted') as HTMLSelectElement).value).toBe('true');
});

it('shows a stored scenario\'s previous and expected state', () => {
  render(
    <Harness
      rules={stateful}
      initial={[
        {
          name: 'Second run',
          values: [{ name: 'PumpFillage', value: 80 }],
          settings: [],
          expectedOutcome: 'REPEAT',
          previousState: { Streak: '2' },
          expectedState: { Streak: '3', LastCode: 'REPEAT' },
        },
      ]}
    />,
  );
  expect(screen.getByText('Previous state').closest('p')!.textContent).toBe('Previous state Streak = 2');
  expect((screen.getByLabelText('Expected state after run: Streak') as HTMLInputElement).value).toBe('3');
  expect((screen.getByLabelText('Expected state after run: LastCode') as HTMLInputElement).value).toBe('REPEAT');
});

it('adds no state controls to a module that declares no state', async () => {
  preview('LOW', {});
  render(
    <Harness
      rules={stateless}
      initial={[{ name: 'Low case', values: [{ name: 'PumpFillage', value: 20 }], settings: [], expectedOutcome: 'LOW' }]}
    />,
  );
  await userEvent.type(screen.getByLabelText('PumpFillage (%)'), '20');
  await userEvent.click(screen.getByRole('button', { name: 'Run' }));
  await screen.findByText('Result');
  expect(screen.queryByLabelText(/Previous run left/)).toBeNull();
  expect(screen.queryByLabelText(/Expected state after run/)).toBeNull();
  expect(screen.queryByText('State left')).toBeNull();
  expect(sentBody()).not.toHaveProperty('previousState');
});
