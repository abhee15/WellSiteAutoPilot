import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { ModuleAuthoringWorkspace } from '../../src/views/GuidedAuthoringPage';
import { addRule, emptyRules, serializeRules, updateRule } from '../../src/views/rulesModel';
import {
  getGuidedModuleDraft,
  listGuidedModuleDrafts,
  listGuidedModuleProviders,
  listLogicModules,
} from '../../src/api/generated/v1/sdk.gen';

vi.mock('../../src/api/generated/v1/sdk.gen', () => ({
  getGuidedModuleDraft: vi.fn(),
  listConnectionAdapters: vi.fn().mockResolvedValue({ data: [] }),
  listGuidedModuleDrafts: vi.fn(),
  listGuidedModuleProviders: vi.fn(),
  listGuidedModuleQuantitySources: vi.fn().mockResolvedValue({ data: { sources: [] } }),
  listGuidedModuleSamples: vi.fn().mockResolvedValue({ data: [] }),
  listLogicModules: vi.fn(),
  listPendingGuidedModuleSubmissions: vi.fn().mockResolvedValue({ data: [] }),
}));

// jsdom lays nothing out, so the workbench reports the width a test asks for, in pixels at 16 px to the em.
let reportedWidth = 0;
class FixedWidthObserver {
  constructor(private readonly callback: ResizeObserverCallback) {}
  observe() {
    this.callback(
      [{ contentRect: { width: reportedWidth } } as ResizeObserverEntry],
      this as unknown as ResizeObserver,
    );
  }
  unobserve() {}
  disconnect() {}
}

beforeEach(() => {
  vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new Error('offline')));
  vi.stubGlobal('ResizeObserver', FixedWidthObserver);
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({ data: [] } as never);
  vi.mocked(listLogicModules).mockResolvedValue({ data: [] } as never);
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({ data: [] } as never);
  window.localStorage.setItem('wsa.authoring.mode', 'flow');
});

afterEach(() => {
  cleanup();
  window.localStorage.clear();
  vi.unstubAllGlobals();
  window.history.replaceState(null, '', window.location.pathname);
});

function openDraft(id: string, rulesJson: string | null) {
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({
    data: { id, revision: 1, manifestJson: JSON.stringify({ displayName: 'Module ' + id, inputs: [] }), rulesJson },
  } as never);
  window.history.replaceState(null, '', '#authoring/draft:' + id);
  render(<ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />);
}

const oneRule = serializeRules(updateRule(addRule(emptyRules, 'r1'), 0, { when: 'a > 1' }));

it('puts the chosen step and the tests in one side panel on a laptop, and keeps the tests while it moves between them', async () => {
  // 1000 px is 62.5em: a 1366 px laptop with the menu open.
  reportedWidth = 1000;
  openDraft('d70', oneRule);
  const side = await screen.findByRole('region', { name: 'Step and tests' });
  const tabs = within(side).getAllByRole('tab');
  expect(tabs.map((tab) => tab.textContent)).toEqual(['Step', 'Tests']);
  // A module with rules opens on its tests; the step tab waits for a step to be chosen.
  expect(within(side).getByRole('tab', { name: 'Tests' }).getAttribute('aria-selected')).toBe('true');
  const tests = within(side).getByRole('complementary', { name: 'Test with sample values' });
  expect(tests.closest('[role="tabpanel"]')?.hasAttribute('hidden')).toBe(false);

  fireEvent.click(screen.getByRole('option', { name: 'Rule r1' }));
  expect(within(side).getByRole('tab', { name: 'Step' }).getAttribute('aria-selected')).toBe('true');
  expect(within(side).getByRole('region', { name: 'r1' })).toBeTruthy();
  // The tests stay in the page, hidden, so a run's results and a chosen well survive the move.
  expect(tests.isConnected).toBe(true);
  expect(tests.closest('[role="tabpanel"]')?.hasAttribute('hidden')).toBe(true);

  fireEvent.click(within(side).getByRole('tab', { name: 'Tests' }));
  expect(within(side).getByRole('complementary', { name: 'Test with sample values' })).toBe(tests);
});

it('stacks the chart, the step and the tests on a narrow screen', async () => {
  // 600 px is 37.5em: a tablet held upright.
  reportedWidth = 600;
  openDraft('d71', oneRule);
  fireEvent.click(await screen.findByRole('option', { name: 'Rule r1' }));
  expect(screen.queryByRole('region', { name: 'Step and tests' })).toBeNull();
  expect(screen.queryByRole('tab', { name: 'Step' })).toBeNull();
  const step = screen.getByRole('region', { name: 'r1' });
  const tests = screen.getByRole('complementary', { name: 'Test with sample values' });
  expect(step.compareDocumentPosition(tests) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
});

it('opens a new module on adding an input, with the first steps to follow and slots where they go', async () => {
  reportedWidth = 1000;
  openDraft('d72', null);
  const start = await screen.findByRole('group', { name: 'Where the first steps go' });
  expect(
    within(start)
      .getAllByRole('button')
      .map((button) => button.textContent),
  ).toEqual([
    'Add an inputWhat the module reads',
    'Add a settingA value set for each asset',
    'Add a ruleWhen this is true, recommend that',
  ]);
  expect(screen.queryByRole('listbox', { name: 'Steps of the module' })).toBeNull();
  const side = screen.getByRole('region', { name: 'Step and tests' });
  expect(within(side).getByRole('tab', { name: 'Step' }).getAttribute('aria-selected')).toBe('true');
  const adding = within(side).getByRole('group', { name: 'Add an input' });
  expect(within(adding).getByRole('heading', { name: 'Build this module' })).toBeTruthy();
  expect(within(adding).getByRole('heading', { name: 'Add an input' })).toBeTruthy();
  expect(
    within(adding)
      .getAllByRole('listitem')
      .map((item) => item.textContent),
  ).toEqual([
    'Add what the module reads, such as a reading from the asset.',
    'Add a rule that decides what to recommend.',
    'Try it with sample values in the tests.',
  ]);

  // A slot opens its kind's form and takes focus there.
  fireEvent.click(within(start).getByRole('button', { name: /^Add a rule/ }));
  const rule = within(side).getByRole('group', { name: 'Add a rule' });
  await waitFor(() => expect(document.activeElement).toBe(rule));

  // Closing the form gives focus back to its button above the chart.
  fireEvent.click(within(rule).getByRole('button', { name: 'Close' }));
  const bar = screen.getByRole('group', { name: 'Add a step' });
  await waitFor(() => expect(document.activeElement).toBe(within(bar).getByRole('button', { name: 'Add a rule' })));
  // With nothing open the first steps stay in view, with the next one offered.
  expect(within(side).getByRole('group', { name: 'Build this module' })).toBeTruthy();
  expect(within(side).getByRole('button', { name: 'Add an input' })).toBeTruthy();
});

it('moves focus from the chosen step in the chart to its editor with Enter', async () => {
  reportedWidth = 1000;
  openDraft('d73', oneRule);
  const chart = await screen.findByRole('listbox', { name: 'Steps of the module' });
  fireEvent.click(screen.getByRole('option', { name: 'Rule r1' }));
  fireEvent.keyDown(chart, { key: 'Enter' });
  await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('region', { name: 'r1' })));
});
