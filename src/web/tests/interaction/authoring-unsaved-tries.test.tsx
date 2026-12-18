import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { cleanup, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { TestsEditor, type Scenario } from '../../src/views/AuthoringTests';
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
  rules: [{ id: 'Low', when: 'PumpFillage < 70', reason: 'Low', outcomeCode: 'LOW', title: null, recommend: null }],
};
const scenario: Scenario = {
  name: 'Low',
  values: [{ name: 'PumpFillage', value: 60 }],
  settings: [],
  expectedOutcome: 'LOW',
};
const edited = { manifestJson: '{"displayName":"Fill"}', sourceHints: [], rulesJson: '{"rules":[]}' };

function Editor({
  unsaved = null,
  blocked = null,
  draftId = 'draft-1',
  revision = 4,
}: {
  unsaved?: typeof edited | null;
  blocked?: string | null;
  draftId?: string | null;
  revision?: number;
}) {
  return (
    <TestsEditor
      draftId={draftId}
      revision={revision}
      unsaved={unsaved}
      blocked={blocked}
      inputs={[{ name: 'PumpFillage', unit: '%' }]}
      rules={rules}
      scenarios={[scenario]}
      onAddScenario={() => {}}
      onRemoveScenario={() => {}}
      onChangeExpected={() => {}}
    />
  );
}

function previewReturns(outcomeCode: string) {
  vi.mocked(previewGuidedModuleRules).mockResolvedValue({
    data: { outcomeCode, ruleId: 'Low', calculations: [], trace: [] },
  } as never);
}

it('runs the unsaved definition, saying so, and sends nothing extra once it is saved', async () => {
  previewReturns('LOW');
  vi.mocked(checkGuidedModuleRulesCases).mockResolvedValue({
    data: { revision: 4, cases: [{ name: 'Low', passed: true, failureCode: null, failure: null, result: null }] },
  } as never);
  const { rerender } = render(<Editor unsaved={edited} />);
  expect(screen.getByText(/Tries use your unsaved changes/)).toBeTruthy();

  await userEvent.type(screen.getByLabelText('PumpFillage (%)'), '60');
  await userEvent.click(screen.getByRole('button', { name: 'Run' }));
  await screen.findByRole('button', { name: 'Keep as scenario' });
  expect(vi.mocked(previewGuidedModuleRules).mock.calls[0][0]).toMatchObject({
    path: { id: 'draft-1' },
    body: { expectedRevision: 4, unsaved: edited },
  });
  await userEvent.click(screen.getByRole('button', { name: 'Run all scenarios' }));
  await screen.findByText('1 scenario passed.');
  expect(vi.mocked(checkGuidedModuleRulesCases).mock.calls[0][0]).toMatchObject({
    body: { expectedRevision: 4, cases: [scenario], unsaved: edited },
  });

  // Saved: the same tries now run the saved revision, so no unsaved definition goes with them.
  rerender(<Editor revision={5} />);
  expect(screen.queryByText(/Tries use your unsaved changes/)).toBeNull();
  await userEvent.click(screen.getByRole('button', { name: 'Run' }));
  await vi.waitFor(() => expect(vi.mocked(previewGuidedModuleRules)).toHaveBeenCalledTimes(2));
  expect(vi.mocked(previewGuidedModuleRules).mock.calls[1][0].body).not.toHaveProperty('unsaved');
});

it('marks a result stale once the definition changes, and stops offering to keep it as a scenario', async () => {
  previewReturns('LOW');
  vi.mocked(checkGuidedModuleRulesCases).mockResolvedValue({
    data: { revision: 4, cases: [{ name: 'Low', passed: true, failureCode: null, failure: null, result: null }] },
  } as never);
  const { rerender } = render(<Editor unsaved={edited} />);
  await userEvent.type(screen.getByLabelText('PumpFillage (%)'), '60');
  await userEvent.click(screen.getByRole('button', { name: 'Run' }));
  await screen.findByRole('button', { name: 'Keep as scenario' });
  await userEvent.click(screen.getByRole('button', { name: 'Run all scenarios' }));
  await screen.findByText('1 scenario passed.');
  expect(screen.queryByText(/This result is from before your latest changes/)).toBeNull();

  rerender(<Editor unsaved={{ ...edited, rulesJson: '{"rules":[1]}' }} />);
  expect(screen.getByText(/This result is from before your latest changes/)).toBeTruthy();
  expect(screen.queryByRole('button', { name: 'Keep as scenario' })).toBeNull();
  expect(screen.queryByText('1 scenario passed.')).toBeNull();

  // Undoing the change by hand makes the same definition, so the results hold again.
  rerender(<Editor unsaved={{ ...edited }} />);
  expect(screen.queryByText(/This result is from before your latest changes/)).toBeNull();
  expect(screen.getByText('1 scenario passed.')).toBeTruthy();
});

it('says why changes cannot be tried instead of running something else', () => {
  render(<Editor unsaved={edited} blocked="To try your changes, fix the editor text first." />);
  expect(screen.getByText('To try your changes, fix the editor text first.')).toBeTruthy();
  expect(screen.queryByRole('button', { name: 'Run' })).toBeNull();
  cleanup();
  render(<Editor draftId={null} unsaved={edited} />);
  expect(screen.getByText('Save the module to try it.')).toBeTruthy();
});
