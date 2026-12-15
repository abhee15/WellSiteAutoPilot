import { afterEach, expect, it, vi } from 'vitest';
import { cleanup, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { TestsEditor } from '../../src/views/AuthoringTests';
import { emptyRules } from '../../src/views/rulesModel';
import type { RulesModel } from '../../src/views/rulesModel';

vi.mock('../../src/api/generated/v1/sdk.gen', () => ({
  previewGuidedModuleRules: vi.fn(),
}));

import { previewGuidedModuleRules } from '../../src/api/generated/v1/sdk.gen';

afterEach(cleanup);

const rules: RulesModel = {
  ...emptyRules,
  rules: [{ id: 'LowFillage', when: 'PumpFillage < MinFillage', reason: 'Fillage is low', outcomeCode: 'LOW_FILLAGE', title: null, recommend: null }],
  audits: [
    {
      id: 'MissingElements',
      elements: ['PumpFillage'],
      expected: 'PumpFillage has a value',
      onFail: { outcomeCode: 'MISSING_INPUT', reason: 'A reading is missing' },
    },
  ],
};

function renderEditor(scenarios: Parameters<typeof TestsEditor>[0]['scenarios'] = []) {
  return render(
    <TestsEditor
      draftId="draft-1"
      revision={1}
      saved
      inputs={[{ name: 'PumpFillage', unit: '%' }]}
      rules={rules}
      scenarios={scenarios}
      onAddScenario={() => {}}
      onRemoveScenario={() => {}}
      onChangeExpected={() => {}}
    />,
  );
}

it('offers the audit outcome code, not just rule codes, as a scenario\'s expected outcome (gap 3)', () => {
  renderEditor([{ name: 'Case 1', values: [], settings: [], expectedOutcome: 'MISSING_INPUT' }]);
  const select = screen.getByLabelText('Expected outcome') as HTMLSelectElement;
  const codes = [...select.options].map((option) => option.value);
  expect(codes).toEqual(['NONE', 'LOW_FILLAGE', 'MISSING_INPUT']);
});

it('shows the rendered reason for every outcome, not only inside a setpoint proposal (gap 2)', async () => {
  vi.mocked(previewGuidedModuleRules).mockResolvedValue({
    data: {
      outcomeCode: 'MISSING_INPUT',
      ruleId: null,
      proposal: null,
      reason: 'PumpFillage was missing',
      reasonCode: 'MISSING_INPUT_REASON',
      calculations: [],
    },
  } as never);
  renderEditor();
  await userEvent.type(screen.getByLabelText('PumpFillage (%)'), '12');
  await userEvent.click(screen.getByRole('button', { name: 'Run' }));
  const reasonLine = await screen.findByText('Reason');
  expect(within(reasonLine.closest('p')!).getByText(/PumpFillage was missing \(MISSING_INPUT_REASON\)/)).toBeTruthy();
});
