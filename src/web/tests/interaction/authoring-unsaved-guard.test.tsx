import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { UnsavedChangesPrompt } from '../../src/components/UnsavedChangesPrompt';
import { ModuleAuthoringWorkspace } from '../../src/views/GuidedAuthoringPage';
import { addCurrentInput, blankContractManifest } from '../../src/views/contractManifest';
import { emptyRules, serializeRules } from '../../src/views/rulesModel';
import {
  editGuidedModuleDraft,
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
    // A draft that can be saved as it is: every part complete.
    parameters: [{ id: 'limit', unit: null, default: 100, minimum: null, maximum: null, assignable: false }],
    calculations: [{ id: 'doubled', expression: 'casing_pressure * 2', unit: null }],
    rules: [
      { id: 'r1', when: 'casing_pressure > limit', reason: 'High', outcomeCode: 'HIGH', title: null, recommend: null },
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
  // Moved to by a hash change, as a link or a typed address does, so the entry is one the app has seen.
  window.location.hash = '#authoring';
  await settle();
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
  // The move is undone in the history list, which takes a turn of the event loop.
  await waitFor(() => expect(asked()).toBeTruthy());
  await waitFor(() => expect(window.location.hash).toBe(here));
  fireEvent.click(screen.getByRole('button', { name: 'Stay and keep editing' }));
  await settle();
  expect(asked()).toBeNull();
  await waitFor(() => expect(window.location.hash).toBe(here));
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
  // The Workflow or Editor choice is remembered in the browser; each test starts from the default.
  localStorage.clear();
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
  for (const [, move] of moves) await expectMoveAsks(move);
  // And once more, so a move after a Stay on Back is checked too.
  for (const [, move] of moves) await expectMoveAsks(move);
});

describe('an existing draft', () => {
  it('does not ask while nothing has changed', async () => {
    await openAt('#authoring/draft:dg');
    fireEvent.click(screen.getByRole('link', { name: 'All modules' }));
    await settle();
    expect(asked()).toBeNull();
    await waitFor(() => expect(window.location.hash).toBe('#authoring'));
  });

  it('leaves when the person chooses Leave, and does not ask again', async () => {
    await openAt('#authoring/draft:dg');
    fireEvent.change(screen.getByLabelText('Module name'), { target: { value: 'Renamed' } });
    fireEvent.click(screen.getByRole('link', { name: 'All modules' }));
    await settle();
    fireEvent.click(screen.getByRole('button', { name: 'Leave without saving' }));
    await waitFor(() => expect(window.location.hash).toBe('#authoring'));
    // The page follows the address on the next render, so wait for it rather than reading it straight away.
    await waitFor(() => expect(screen.queryByLabelText('Module name')).toBeNull());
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
  await waitFor(() => expect(asked()).toBeTruthy());
  await waitFor(() => expect(window.location.hash).toBe('#authoring/draft:dg'));
});

describe('Revert to saved', () => {
  const revertButton = () => screen.queryByRole('button', { name: 'Revert to saved' });
  async function revert() {
    fireEvent.click(revertButton()!);
    await settle();
    fireEvent.click(screen.getByRole('button', { name: 'Revert' }));
    await settle();
  }
  async function expectLeavesWithoutAsking() {
    fireEvent.click(screen.getByRole('link', { name: 'All modules' }));
    await settle();
    expect(asked()).toBeNull();
    await waitFor(() => expect(window.location.hash).toBe('#authoring'));
  }

  it.each(edits.slice(1))('puts back %s, and the page is clean again', async (_, edit) => {
    await edit();
    await settle();
    await revert();
    expect(revertButton()).toBeNull();
    await expectLeavesWithoutAsking();
  });

  it('shows the saved values again on every part of the module', async () => {
    await openAt('#authoring/draft:dg');
    tab(/^Tests/);
    fireEvent.click(screen.getByRole('button', { name: 'Remove scenario' }));
    tab(/^Inputs/);
    fireEvent.click(screen.getByRole('radio', { name: 'Optional' }));
    fireEvent.change(screen.getByLabelText('Module name'), { target: { value: 'Renamed' } });
    await settle();
    await revert();
    expect((screen.getByLabelText('Module name') as HTMLInputElement).value).toBe('Guarded');
    expect((screen.getByRole('radio', { name: 'Required' }) as HTMLInputElement).checked).toBe(true);
    tab(/^Tests/);
    expect(screen.getByRole('button', { name: 'Remove scenario' })).toBeTruthy();
  });

  it('is offered only while something differs from the saved draft', async () => {
    await openAt('#authoring/draft:dg');
    expect(revertButton()).toBeNull();
    fireEvent.change(screen.getByLabelText('Module name'), { target: { value: 'Renamed' } });
    expect(revertButton()).toBeTruthy();
    // Typing the saved name back makes the draft the same as the saved one, so nothing is left to revert or lose.
    fireEvent.change(screen.getByLabelText('Module name'), { target: { value: 'Guarded' } });
    expect(revertButton()).toBeNull();
    await expectLeavesWithoutAsking();
  });

  it('is not offered for a module that was never saved', async () => {
    await openNewModule();
    tab(/^Rules/);
    addNamed('Add rule', 'blank_rule');
    await settle();
    expect(revertButton()).toBeNull();
  });

  it('keeps the edits when the person chooses Keep editing', async () => {
    await openAt('#authoring/draft:dg');
    fireEvent.change(screen.getByLabelText('Module name'), { target: { value: 'Renamed' } });
    fireEvent.click(revertButton()!);
    await settle();
    fireEvent.click(screen.getByRole('button', { name: 'Keep editing' }));
    await settle();
    expect((screen.getByLabelText('Module name') as HTMLInputElement).value).toBe('Renamed');
    await expectMoveAsks(moves[0][1]);
  });

  it('puts back Editor text the rules cannot read yet', async () => {
    await openAt('#authoring/draft:dg');
    fireEvent.click(screen.getByRole('tab', { name: 'Editor' }));
    const content = await waitFor(() => {
      const found = document.querySelector<HTMLElement>('.cm-content');
      expect(found).toBeTruthy();
      return found!;
    });
    const { EditorView } = await import('@codemirror/view');
    act(() => EditorView.findFromDOM(content)!.dispatch({ changes: { from: 0, insert: '{ broken' } }));
    await settle();
    await revert();
    const reopened = document.querySelector<HTMLElement>('.cm-content')!;
    expect(reopened.textContent).not.toContain('{ broken');
    expect(reopened.textContent).toContain('r1');
    await expectLeavesWithoutAsking();
  });

  it('counts edits made while a save is under way as unsaved', async () => {
    let finish: (value: unknown) => void = () => undefined;
    vi.mocked(editGuidedModuleDraft).mockReturnValue(new Promise((resolve) => (finish = resolve)) as never);
    await openAt('#authoring/draft:dg');
    fireEvent.change(screen.getByLabelText('Module name'), { target: { value: 'Renamed' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    fireEvent.change(screen.getByLabelText('Module name'), { target: { value: 'Renamed again' } });
    await act(async () => finish({ data: { ...savedDraft, revision: 4 } }));
    await settle();
    expect(revertButton()).toBeTruthy();
    await revert();
    // The saved draft is now the one the save sent.
    expect((screen.getByLabelText('Module name') as HTMLInputElement).value).toBe('Renamed');
    await expectLeavesWithoutAsking();
  });
});
