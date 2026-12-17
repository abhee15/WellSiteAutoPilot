import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { ModuleAuthoringWorkspace } from '../../src/views/GuidedAuthoringPage';
import { addCurrentInput, blankContractManifest } from '../../src/views/contractManifest';
import { emptyRules, serializeRules } from '../../src/views/rulesModel';
import {
  getGuidedModuleAuthoringGuidance,
  getGuidedModuleDraft,
  listAdapterOperations,
  listConnectionAdapters,
  listGuidedModuleDrafts,
  listGuidedModuleProviders,
  listGuidedModuleQuantitySources,
  listGuidedModuleSamples,
  listLogicModules,
  listPendingGuidedModuleSubmissions,
} from '../../src/api/generated/v1/sdk.gen';

vi.mock('../../src/api/generated/v1/sdk.gen', () => ({
  editGuidedModuleDraft: vi.fn(),
  getGuidedModuleAuthoringGuidance: vi.fn(),
  getGuidedModuleDraft: vi.fn(),
  listAdapterOperations: vi.fn(),
  listConnectionAdapters: vi.fn(),
  listGuidedModuleDrafts: vi.fn(),
  listGuidedModuleProviders: vi.fn(),
  listGuidedModuleQuantitySources: vi.fn(),
  listGuidedModuleSamples: vi.fn(),
  listLogicModules: vi.fn(),
  listPendingGuidedModuleSubmissions: vi.fn(),
}));

vi.mock('../../src/views/rulesDiagnosticsApi', () => ({ loadRulesDiagnostics: vi.fn(() => new Promise(() => {})) }));
// The text editor is a separate view of the same rules; this test only needs to know it is the one showing.
vi.mock('../../src/views/RulesCodeEditor', () => ({ default: () => <p>Rules text editor</p> }));

// The test panel is shared by every view of a module, so testing never depends on which part or tab is open.

const manifest = addCurrentInput(blankContractManifest('Panelled', 'foresite'), {
  quantity: 'casing_pressure',
  capabilityId: 'engineering.current',
  unit: 'psi',
  adapters: ['foresite'],
});
const draft = {
  id: 'dp',
  revision: 2,
  manifestJson: manifest,
  sourceHints: [],
  rulesJson: serializeRules({
    ...emptyRules,
    rules: [
      { id: 'r1', when: 'casing_pressure > 100', reason: 'High', outcomeCode: 'HIGH', title: null, recommend: null },
    ],
  }),
  scenariosJson: JSON.stringify([
    { name: 'High casing', values: [{ name: 'casing_pressure', value: 200 }], settings: [], expectedOutcome: 'HIGH' },
  ]),
};

const settle = () =>
  act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 20));
  });
const panel = () => screen.getByRole('complementary', { name: 'Test with sample values' });
const outline = () => screen.getByRole('navigation', { name: 'Module outline' });

async function openDraft() {
  window.location.hash = '#authoring/draft:dp';
  render(<ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />);
  await settle();
  await settle();
}

beforeEach(() => {
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({
    data: [{ adapterKey: 'foresite', displayName: 'ForeSite', externalSources: [] }],
  } as never);
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({ data: draft } as never);
  vi.mocked(getGuidedModuleAuthoringGuidance).mockResolvedValue({ data: { readings: [] } } as never);
  vi.mocked(listGuidedModuleQuantitySources).mockResolvedValue({ data: [] } as never);
  for (const empty of [
    listAdapterOperations,
    listConnectionAdapters,
    listGuidedModuleDrafts,
    listGuidedModuleSamples,
    listLogicModules,
    listPendingGuidedModuleSubmissions,
  ])
    vi.mocked(empty).mockResolvedValue({ data: [] } as never);
});

afterEach(() => {
  cleanup();
  window.location.hash = '';
  vi.clearAllMocks();
});

it('keeps the saved test cases in view whichever part of the module is open, and lists only module parts', async () => {
  await openDraft();
  const parts = within(outline()).getAllByRole('button');
  expect(parts.map((part) => part.textContent)).toEqual([
    expect.stringMatching(/^Inputs/),
    expect.stringMatching(/^Settings/),
    expect.stringMatching(/^Audits/),
    expect.stringMatching(/^Calculations/),
    expect.stringMatching(/^Rules/),
    expect.stringMatching(/^Run state and alarms/),
  ]);
  for (const part of parts) {
    fireEvent.click(part);
    expect(part.getAttribute('aria-pressed')).toBe('true');
    expect(within(panel()).getByText('High casing')).toBeTruthy();
  }
});

it('keeps the same test panel beside the text editor', async () => {
  await openDraft();
  fireEvent.click(screen.getByRole('tab', { name: 'Editor' }));
  await settle();
  expect(screen.getByText('Rules text editor')).toBeTruthy();
  expect(within(panel()).getByText('High casing')).toBeTruthy();
});

it('changes the test cases from the panel as an unsaved edit of the draft', async () => {
  await openDraft();
  fireEvent.click(within(panel()).getByRole('button', { name: 'Remove scenario' }));
  expect(within(panel()).queryByText('High casing')).toBeNull();
  // The live try records into the test cases, so it waits until they are saved again.
  expect(within(panel()).getByText(/save/i)).toBeTruthy();
});
