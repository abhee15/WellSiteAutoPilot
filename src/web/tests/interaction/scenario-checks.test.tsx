import { useEffect, useState } from 'react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { cleanup, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { TestsEditor, type Scenario } from '../../src/views/AuthoringTests';
import { RulesReview } from '../../src/views/AuthoringReview';
import { emptyRules, type RulesModel } from '../../src/views/rulesModel';

vi.mock('../../src/api/generated/v1/sdk.gen', () => ({
  previewGuidedModuleRules: vi.fn(),
  checkGuidedModuleRulesCases: vi.fn(),
}));

import { checkGuidedModuleRulesCases, previewGuidedModuleRules } from '../../src/api/generated/v1/sdk.gen';

afterEach(cleanup);
beforeEach(() => vi.clearAllMocks());

const rules: RulesModel = {
  ...emptyRules,
  calculations: [{ id: 'Shortfall', expression: '60 - PumpFillage', unit: '%' }],
  rules: [
    {
      id: 'Short',
      when: 'Shortfall > 0',
      reason: 'Short',
      reasonCode: 'SHORT',
      outcomeCode: 'LOW',
      title: null,
      recommend: null,
      alarm: { id: 'FILL_LOW', action: 'set' },
    },
    { id: 'Fine', when: 'true', reason: 'Fine', outcomeCode: 'OK', title: null, recommend: null },
  ],
  clearAlarms: ['STALE'],
};

let latest: Scenario[] = [];

/** Keeps scenarios the way the authoring panel does, so what is kept and edited is what would be saved. */
function Harness({ initial = [], revision = 3 }: { initial?: Scenario[]; revision?: number }) {
  const [scenarios, setScenarios] = useState<Scenario[]>(initial);
  useEffect(() => {
    latest = scenarios;
  }, [scenarios]);
  return (
    <TestsEditor
      draftId="draft-1"
      revision={revision}
      saved
      inputs={[{ name: 'PumpFillage', unit: '%' }]}
      rules={rules}
      scenarios={scenarios}
      onAddScenario={(scenario) => setScenarios((previous) => [...previous, scenario])}
      onRemoveScenario={() => {}}
      onChangeExpected={(index, expectedOutcome) =>
        setScenarios((previous) => previous.map((item, at) => (at === index ? { ...item, expectedOutcome } : item)))
      }
      onChangeChecks={(index, checks) =>
        setScenarios((previous) => previous.map((item, at) => (at === index ? { ...item, ...checks } : item)))
      }
    />
  );
}

const low: Scenario = {
  name: 'Low',
  values: [{ name: 'PumpFillage', value: 50 }],
  settings: [],
  expectedOutcome: 'LOW',
  expectedCalculations: { Shortfall: 10 },
  expectedReasonCode: 'SHORT',
  expectedAlarms: { FILL_LOW: 'set', STALE: 'clear' },
};
const fine: Scenario = {
  name: 'Fine',
  values: [{ name: 'PumpFillage', value: 70 }],
  settings: [],
  expectedOutcome: 'OK',
};

it('keeps a run with the values it calculated, its reason code and what it asked of every alarm', async () => {
  vi.mocked(previewGuidedModuleRules).mockResolvedValue({
    data: {
      outcomeCode: 'LOW',
      ruleId: 'Short',
      reason: 'Short',
      reasonCode: 'SHORT',
      calculations: [{ name: 'Shortfall', value: 2 / 3 }],
      trace: [],
      alarms: [{ id: 'FILL_LOW', action: 'set' }],
    },
  } as never);
  render(<Harness />);
  await userEvent.type(screen.getByLabelText('PumpFillage (%)'), '50');
  await userEvent.click(screen.getByRole('button', { name: 'Run' }));
  expect((await screen.findByText('Alarms')).closest('p')!.textContent).toBe('Alarms FILL_LOW set');
  await userEvent.click(screen.getByRole('button', { name: 'Keep as scenario' }));

  expect(latest[0]).toMatchObject({
    expectedOutcome: 'LOW',
    expectedCalculations: { Shortfall: 2 / 3 },
    expectedReasonCode: 'SHORT',
    // An alarm the run asked nothing of is kept as none, so a later change that raises it is caught.
    expectedAlarms: { FILL_LOW: 'set', STALE: 'none' },
  });
});

it('keeps NONE as the reason code of a run that gave none, and no calculations when there were none', async () => {
  vi.mocked(previewGuidedModuleRules).mockResolvedValue({
    data: { outcomeCode: 'OK', ruleId: 'Fine', calculations: [], trace: [] },
  } as never);
  render(<Harness />);
  await userEvent.type(screen.getByLabelText('PumpFillage (%)'), '70');
  await userEvent.click(screen.getByRole('button', { name: 'Run' }));
  await userEvent.click(await screen.findByRole('button', { name: 'Keep as scenario' }));
  expect(latest[0].expectedReasonCode).toBe('NONE');
  expect(latest[0]).not.toHaveProperty('expectedCalculations');
  expect(latest[0].expectedAlarms).toEqual({ FILL_LOW: 'none', STALE: 'none' });
});

it('lets the author change, skip and clear each check, storing nothing for what is not checked', async () => {
  render(<Harness initial={[low]} />);
  const card = screen.getByText('Low').closest('li')!;
  expect(within(card).getByText('4 checked')).toBeTruthy();

  await userEvent.selectOptions(within(card).getByLabelText('Expected reason code'), 'NONE');
  expect(latest[0].expectedReasonCode).toBe('NONE');
  await userEvent.selectOptions(within(card).getByLabelText('Expected reason code'), '');
  expect(latest[0].expectedReasonCode).toBeUndefined();

  const shortfall = within(card).getByLabelText('Expected Shortfall') as HTMLInputElement;
  expect(shortfall.value).toBe('10');
  await userEvent.clear(shortfall);
  expect(latest[0].expectedCalculations).toBeUndefined();
  await userEvent.type(shortfall, '12.5');
  expect(latest[0].expectedCalculations).toEqual({ Shortfall: 12.5 });

  await userEvent.selectOptions(within(card).getByLabelText('Alarm STALE'), '');
  expect(latest[0].expectedAlarms).toEqual({ FILL_LOW: 'set' });
  await userEvent.selectOptions(within(card).getByLabelText('Alarm FILL_LOW'), 'clear');
  expect(latest[0].expectedAlarms).toEqual({ FILL_LOW: 'clear' });
  expect(within(card).getByText('2 checked')).toBeTruthy();
});

it('shows a check that names something the module no longer has, so it can be cleared', async () => {
  render(
    <Harness
      initial={[
        { ...fine, expectedCalculations: { Gone: 1 }, expectedAlarms: { OLD_ALARM: 'set' }, expectedReasonCode: 'OLD' },
      ]}
    />,
  );
  const gone = screen.getByLabelText('Expected Gone · no longer in the module') as HTMLInputElement;
  expect(gone.value).toBe('1');
  expect(screen.getByRole('option', { name: 'OLD · no longer in the module' })).toBeTruthy();
  await userEvent.selectOptions(screen.getByLabelText('Alarm OLD_ALARM · no longer in the module'), '');
  await userEvent.clear(gone);
  expect(latest[0].expectedAlarms).toBeUndefined();
  expect(latest[0].expectedCalculations).toBeUndefined();
});

it('runs every scenario as it stands, reports each one, and drops a report once its scenario changes', async () => {
  vi.mocked(checkGuidedModuleRulesCases).mockResolvedValue({
    data: {
      revision: 3,
      cases: [
        { name: 'Low', passed: true, failureCode: null, failure: null, result: null },
        {
          name: 'Fine',
          passed: false,
          failureCode: 'GUIDED_RULES_EXPECTATION_FAILED',
          failure: "Scenario 'Fine' expected LOW but produced OK.",
          result: null,
        },
      ],
    },
  } as never);
  render(<Harness initial={[low, { ...fine, expectedOutcome: 'LOW' }]} />);
  await userEvent.click(screen.getByRole('button', { name: 'Run all scenarios' }));

  expect(await screen.findByText('1 of 2 scenarios failed.')).toBeTruthy();
  expect(vi.mocked(checkGuidedModuleRulesCases).mock.calls[0][0]).toMatchObject({
    path: { id: 'draft-1' },
    body: { expectedRevision: 3, cases: [low, { ...fine, expectedOutcome: 'LOW' }] },
  });
  const lowCard = screen.getByText('Low').closest('li')!;
  const fineCard = screen.getByText('Fine').closest('li')!;
  expect(within(lowCard).getByText('Passed')).toBeTruthy();
  expect(within(fineCard).getByText('Failed').closest('p')!.textContent).toBe(
    "Failed Scenario 'Fine' expected LOW but produced OK.",
  );

  // Fixing the scenario makes its old report stale, and the summary waits for the next Run all.
  await userEvent.selectOptions(within(fineCard).getByLabelText('Expected outcome'), 'OK');
  expect(within(fineCard).queryByText('Failed')).toBeNull();
  expect(within(lowCard).getByText('Passed')).toBeTruthy();
  expect(screen.queryByText('1 of 2 scenarios failed.')).toBeNull();
});

it('shows why Run all could not run', async () => {
  vi.mocked(checkGuidedModuleRulesCases).mockResolvedValue({
    error: { detail: 'The draft changed since you opened it.' },
  } as never);
  render(<Harness initial={[low]} />);
  await userEvent.click(screen.getByRole('button', { name: 'Run all scenarios' }));
  expect(await screen.findByText('The draft changed since you opened it.')).toBeTruthy();
  expect(screen.queryByText('Passed')).toBeNull();
});

it('shows a reviewer what else each scenario checked', () => {
  const evidenceJson = JSON.stringify([
    {
      name: 'Low',
      values: { PumpFillage: 50 },
      outcomeCode: 'LOW',
      ruleId: 'Short',
      proposal: null,
      expectedCalculations: { Shortfall: 10 },
      expectedReasonCode: 'SHORT',
      expectedAlarms: { FILL_LOW: 'set' },
    },
    { name: 'Fine', values: { PumpFillage: 70 }, outcomeCode: 'OK', ruleId: 'Fine', proposal: null },
  ]);
  render(<RulesReview rulesJson={JSON.stringify(rules)} evidenceJson={evidenceJson} />);
  const table = screen.getByRole('table', { name: 'Scenarios the author ran' });
  expect(within(table).getByRole('columnheader', { name: 'Also checked' })).toBeTruthy();
  expect(within(table).getByText('Shortfall = 10, reason SHORT, FILL_LOW set')).toBeTruthy();
});
