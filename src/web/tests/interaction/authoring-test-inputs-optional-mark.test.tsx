import { afterEach, expect, it, vi } from 'vitest';
import { cleanup, render, screen } from '@testing-library/react';
import { TestsEditor } from '../../src/views/AuthoringTests';
import { emptyRules, type RulesModel } from '../../src/views/rulesModel';

vi.mock('../../src/api/generated/v1/sdk.gen', () => ({ previewGuidedModuleRules: vi.fn() }));

afterEach(cleanup);

const rules: RulesModel = {
  ...emptyRules,
  rules: [
    { id: 'Low', when: 'PumpFillage < 40', reason: 'Fillage is low', outcomeCode: 'LOW', title: null, recommend: null },
  ],
};

// The sample values form marks an optional input with the shared muted "Optional", like every other form, rather than
// writing "· optional" into the label text.
it('marks an optional input the way every form does and leaves a required one plain', () => {
  render(
    <TestsEditor
      draftId="draft-1"
      revision={1}
      inputs={[
        { name: 'PumpFillage', unit: '%' },
        { name: 'CyclesYest', unit: 'count', required: false },
      ]}
      rules={rules}
      scenarios={[]}
      onAddScenario={() => {}}
      onRemoveScenario={() => {}}
      onChangeExpected={() => {}}
    />,
  );
  const optional = screen.getByRole('spinbutton', { name: 'CyclesYest (count) Optional' });
  expect(optional.closest('.ui-field')?.querySelector('.ui-field-mark-optional')).toBeTruthy();
  const plain = screen.getByRole('spinbutton', { name: 'PumpFillage (%)' });
  expect(plain.closest('.ui-field')?.querySelector('.ui-field-mark')).toBeNull();
  expect(document.body.textContent).not.toMatch(/·\s*optional/i);
});
