import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { UnsavedChangesPrompt } from '../../src/components/UnsavedChangesPrompt';
import { ModuleAuthoringWorkspace } from '../../src/views/GuidedAuthoringPage';
import { addCurrentInput, blankContractManifest } from '../../src/views/contractManifest';
import { emptyRules, serializeRules } from '../../src/views/rulesModel';
import {
  getGuidedModuleAuthoringGuidance,
  getGuidedModuleDraft,
  listAdapterOperations,
  listConnectionAdapters,
  listGuidedModuleQuantitySources,
  listGuidedModuleSamples,
  listPendingGuidedModuleSubmissions,
  listGuidedModuleDrafts,
  listGuidedModuleProviders,
  listLogicModules,
} from '../../src/api/generated/v1/sdk.gen';

vi.mock('../../src/api/generated/v1/sdk.gen', () => ({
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

// P221: every in-app move away from an authoring page with unsaved edits must ask Stay or Leave first.

const manifest = addCurrentInput(blankContractManifest('Guarded', 'foresite'), {
  quantity: 'casing_pressure',
  capabilityId: 'engineering.current',
  unit: 'psi',
  adapters: ['foresite'],
});
const inputId = String((JSON.parse(manifest) as { inputs?: { id: string }[] }).inputs?.[0]?.id ?? 'input-1');
const savedDraft = {
  id: 'dg',
  revision: 3,
  manifestJson: manifest,
  sourceHints: [{ inputId, externalSource: 'scada' }],
  rulesJson: serializeRules({
    ...emptyRules,
    parameters: [{ name: 'limit', defaultValue: 100 }],
    calculations: [{ name: 'doubled', expression: 'casing_pressure * 2' }],
    rules: [{ id: 'r1', when: 'casing_pressure > limit', reason: 'High', outcomeCode: 'HIGH' }],
  } as never),
  scenariosJson: JSON.stringify([
    { name: 'High casing', values: [{ name: 'casing_pressure', value: 200 }], settings: [], expectedOutcome: 'HIGH' },
  ]),
};

const settle = () =>
  act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 20));
  });
const asked = () => screen.queryByRole('heading', { name: 'Leave without saving?' });
const tab = (name: RegExp) => fireEvent.click(screen.getByRole('button', { name }));
/** The add forms keep the typed name to themselves until Add is pressed, so type one and press it. */
function addNamed(action: string, name: string) {
  const form = screen.getByRole('button', { name: action }).closest('form') ?? document.body;
  const field = [...form.querySelectorAll('input')].find((input) => input.type === 'text') as HTMLInputElement;
  fireEvent.change(field, { target: { value: name } });
  fireEvent.click(screen.getByRole('button', { name: action }));
}

function renderPage() {
  render(
    <>
      <a href="#overview">Overview</a>
      <UnsavedChangesPrompt />
      <ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />
    </>,
  );
}

/** Opens `hash` from the module list, as a person does, so Back has somewhere to go. */
async function openAt(hash: string) {
  window.history.replaceState(null, '', '/#authoring');
  renderPage();
  await settle();
  window.location.hash = hash;
  await settle();
}

const moves: [string, () => void][] = [
  ['the All modules link', () => fireEvent.click(screen.getByRole('link', { name: 'All modules' }))],
  ['a sidebar link', () => fireEvent.click(screen.getByRole('link', { name: 'Overview' }))],
  ['Back', () => act(() => window.history.back())],
  [
    'an edited address',
    () =>
      act(() => {
        window.location.hash = '#logic';
      }),
  ],
];

/** The move must ask, keep the address and the edit, and Stay must leave the page as it was. */
async function expectMoveAsks(move: () => void) {
  const here = window.location.hash;
  move();
  await settle();
  expect(asked()).toBeTruthy();
  expect(window.location.hash).toBe(here);
  fireEvent.click(screen.getByRole('button', { name: 'Stay and keep editing' }));
  await settle();
  expect(asked()).toBeNull();
  expect(window.location.hash).toBe(here);
}

beforeEach(() => {
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({
    data: [
      { adapterKey: 'foresite', displayName: 'ForeSite', externalSources: [{ key: 'scada', displayName: 'SCADA' }] },
    ],
  } as never);
  vi.mocked(listLogicModules).mockResolvedValue({ data: [] } as never);
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({ data: [] } as never);
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({ data: savedDraft } as never);
  for (const empty of [
    listAdapterOperations,
    listConnectionAdapters,
    listGuidedModuleSamples,
    listPendingGuidedModuleSubmissions,
  ])
    vi.mocked(empty).mockResolvedValue({ data: [] } as never);
  vi.mocked(getGuidedModuleAuthoringGuidance).mockResolvedValue({ data: { readings: [] } } as never);
  vi.mocked(listGuidedModuleQuantitySources).mockResolvedValue({ data: { sources: [] } } as never);
});
afterEach(() => {
  cleanup();
  window.history.replaceState(null, '', '/');
});

async function openNewModule() {
  await openAt('#authoring/new:foresite');
  fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Brand new' } });
  fireEvent.click(screen.getByRole('button', { name: 'Create' }));
  await settle();
}

const edits: [string, () => Promise<void>][] = [
  [
    'a new module with a blank rule',
    async () => {
      await openNewModule();
      tab(/^Rules/);
      addNamed('Add rule', 'blank_rule');
    },
  ],
  [
    'a changed name',
    async () => {
      await openAt('#authoring/draft:dg');
      fireEvent.change(screen.getByLabelText('Module name'), { target: { value: 'Renamed' } });
    },
  ],
  [
    'an added rule',
    async () => {
      await openAt('#authoring/draft:dg');
      tab(/^Rules/);
      addNamed('Add rule', 'blank_rule');
    },
  ],
  [
    'an added setting',
    async () => {
      await openAt('#authoring/draft:dg');
      tab(/^Settings/);
      addNamed('Add setting', 'threshold');
    },
  ],
  [
    'an input made optional',
    async () => {
      await openAt('#authoring/draft:dg');
      fireEvent.click(screen.getByRole('radio', { name: 'Optional' }));
    },
  ],
  [
    'an added calculation',
    async () => {
      await openAt('#authoring/draft:dg');
      tab(/^Calculations/);
      addNamed('Add calculation', 'tripled');
    },
  ],
  [
    'a changed source',
    async () => {
      await openAt('#authoring/draft:dg');
      fireEvent.change(screen.getByLabelText('Read from'), { target: { value: '' } });
    },
  ],
  [
    'a removed test scenario',
    async () => {
      await openAt('#authoring/draft:dg');
      tab(/^Tests/);
      fireEvent.click(screen.getByRole('button', { name: 'Remove scenario' }));
    },
  ],
];

describe.each(moves)('leaving by %s', (_, move) => {
  it.each(edits)('asks after %s', async (_, edit) => {
    await edit();
    await settle();
    await expectMoveAsks(move);
  });
});

it('keeps asking when the person stays and then tries another way out', async () => {
  await edits[1][1]();
  // Back is left out: Stay puts the address back on the entry the link added, so the next Back only returns to the
  // same address and nothing happens (known, separate from P221; each move above is checked from a fresh page).
  for (const [how, move] of moves) if (how !== 'Back') await expectMoveAsks(move);
});

describe('an existing draft', () => {
  it('does not ask while nothing has changed', async () => {
    await openAt('#authoring/draft:dg');
    fireEvent.click(screen.getByRole('link', { name: 'All modules' }));
    await settle();
    expect(asked()).toBeNull();
    expect(window.location.hash).toBe('#authoring');
  });

  it('leaves when the person chooses Leave, and does not ask again', async () => {
    await openAt('#authoring/draft:dg');
    fireEvent.change(screen.getByLabelText('Module name'), { target: { value: 'Renamed' } });
    fireEvent.click(screen.getByRole('link', { name: 'All modules' }));
    await settle();
    fireEvent.click(screen.getByRole('button', { name: 'Leave without saving' }));
    await settle();
    expect(window.location.hash).toBe('#authoring');
    expect(screen.queryByLabelText('Module name')).toBeNull();
    window.location.hash = '#logic';
    await settle();
    expect(asked()).toBeNull();
  });
});

it('asks when the only edit is Editor text the rules cannot read yet', async () => {
  await openAt('#authoring/draft:dg');
  fireEvent.click(screen.getByRole('tab', { name: 'Editor' }));
  // The code editor loads on first use.
  const content = await waitFor(() => {
    const found = document.querySelector<HTMLElement>('.cm-content');
    expect(found).toBeTruthy();
    return found!;
  });
  const { EditorView } = await import('@codemirror/view');
  act(() => EditorView.findFromDOM(content)!.dispatch({ changes: { from: 0, insert: '{ broken' } }));
  await settle();
  fireEvent.click(screen.getByRole('link', { name: 'Overview' }));
  await settle();
  expect(asked()).toBeTruthy();
  expect(window.location.hash).toBe('#authoring/draft:dg');
});
