import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import {
  deleteGuidedModuleDraft,
  downloadGuidedModuleProject,
  importGuidedModuleProject,
  listGuidedModuleDrafts,
  listGuidedModuleProviders,
  listGuidedModuleSamples,
  listLogicModules,
  startGuidedModuleSample,
} from '../../src/api/generated/v1/sdk.gen';
import { AuthoringModules } from '../../src/views/AuthoringModules';
import { AuthoringStarterKits } from '../../src/views/AuthoringSamples';
import { projectFileName } from '../../src/views/moduleProjectTransfer';
import { moduleStage } from '../../src/views/moduleStage';

vi.mock('../../src/api/generated/v1/sdk.gen', () => ({
  deleteGuidedModuleDraft: vi.fn(),
  downloadGuidedModuleProject: vi.fn(),
  importGuidedModuleProject: vi.fn(),
  listGuidedModuleDrafts: vi.fn(),
  listGuidedModuleProviders: vi.fn(),
  listGuidedModuleSamples: vi.fn(),
  listLogicModules: vi.fn(),
  startGuidedModuleSample: vi.fn(),
}));

const draft = (id: string, name: string, provider: string, extra: object = {}) => ({
  id,
  revision: 1,
  manifestJson: JSON.stringify({
    moduleId: 'authoring.' + id,
    version: '1.0.0',
    displayName: name,
    requiredAdapterKey: provider,
  }),
  rulesJson: '{}',
  submitted: false,
  updatedAtUtc: '2026-11-26T12:00:00Z',
  ...extra,
});

afterEach(cleanup);

beforeEach(() => {
  vi.clearAllMocks();
  vi.mocked(listGuidedModuleSamples).mockResolvedValue({ data: [] } as never);
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({
    data: [
      { adapterKey: 'foresite', displayName: 'ForeSite' },
      { adapterKey: 'simulator', displayName: 'Simulator' },
    ],
  } as never);
  vi.mocked(listLogicModules).mockResolvedValue({
    data: [{ moduleId: 'authoring.d3', version: '1.0.0' }],
  } as never);
});

test('shows each module at its stage and keeps empty modules out of the default view', async () => {
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({
    data: [
      draft('d1', 'SPM optimizer', 'foresite'),
      draft('d2', 'Choke step-down', 'simulator', {
        submitted: true,
        latestReview: { revision: 1, status: 'InReview', submittedAtUtc: '2026-11-26T12:00:00Z' },
      }),
      draft('d3', 'Max-rate cap', 'foresite', {
        submitted: true,
        latestReview: { revision: 1, status: 'Approved', submittedAtUtc: '2026-11-26T12:00:00Z' },
      }),
      draft('d4', 'Empty shell', 'simulator', { rulesJson: null }),
    ],
  } as never);
  render(<AuthoringModules />);
  const link = await screen.findByRole('link', { name: 'SPM optimizer' });
  expect(link.getAttribute('href')).toBe('#authoring/draft%3Ad1');
  expect(screen.queryByRole('link', { name: 'Empty shell' })).toBeNull();
  expect(await screen.findByRole('tab', { name: 'In review (1)' })).toBeTruthy();
  expect(screen.getByRole('tab', { name: 'Approved (1)' })).toBeTruthy();

  fireEvent.click(screen.getByRole('tab', { name: 'Approved (1)' }));
  expect(screen.getByRole('link', { name: 'Max-rate cap' })).toBeTruthy();
  expect(screen.queryByRole('link', { name: 'SPM optimizer' })).toBeNull();

  fireEvent.click(screen.getByRole('tab', { name: 'Not started (1)' }));
  expect(screen.getByRole('link', { name: 'Empty shell' })).toBeTruthy();
});

test('uses the owner-visible review state without requiring reviewer queue access', async () => {
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({
    data: [
      draft('d2', 'Choke step-down', 'simulator', {
        submitted: true,
        latestReview: { revision: 1, status: 'InReview', submittedAtUtc: '2026-11-26T12:00:00Z' },
      }),
    ],
  } as never);
  render(<AuthoringModules />);
  expect(await screen.findByRole('tab', { name: 'In review (1)' })).toBeTruthy();
});

test('an unfinished draft can be discarded after confirming, and a module in review cannot', async () => {
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({
    data: [
      draft('d1', 'SPM optimizer', 'foresite'),
      draft('d2', 'Choke step-down', 'simulator', {
        submitted: true,
        latestReview: { revision: 1, status: 'InReview', submittedAtUtc: '2026-11-26T12:00:00Z' },
      }),
    ],
  } as never);
  vi.mocked(deleteGuidedModuleDraft)
    .mockResolvedValueOnce({ error: { status: 409 } } as never)
    .mockResolvedValue({} as never);
  render(<AuthoringModules />);
  await screen.findByRole('link', { name: 'SPM optimizer' });
  expect(screen.queryByRole('button', { name: 'Discard Choke step-down' })).toBeNull();

  fireEvent.click(screen.getByRole('button', { name: 'Discard SPM optimizer' }));
  fireEvent.click(screen.getByRole('button', { name: 'Keep draft' }));
  expect(deleteGuidedModuleDraft).not.toHaveBeenCalled();

  fireEvent.click(screen.getByRole('button', { name: 'Discard SPM optimizer' }));
  fireEvent.click(screen.getByRole('button', { name: 'Discard draft' }));
  expect(await screen.findByText(/could not be discarded/)).toBeTruthy();
  expect(screen.getByRole('link', { name: 'SPM optimizer' })).toBeTruthy();

  fireEvent.click(screen.getByRole('button', { name: 'Discard draft' }));
  await waitFor(() => expect(screen.queryByRole('link', { name: 'SPM optimizer' })).toBeNull());
  expect(deleteGuidedModuleDraft).toHaveBeenLastCalledWith({ path: { id: 'd1' }, query: { expectedRevision: 1 } });
});

test('the provider filter and search narrow the list, and one provider preselects the new module', async () => {
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({
    data: [draft('d1', 'SPM optimizer', 'foresite'), draft('d5', 'Pump trim', 'simulator')],
  } as never);
  render(<AuthoringModules />);
  fireEvent.click(await screen.findByRole('button', { name: /Filters/ }));
  fireEvent.click(screen.getByRole('checkbox', { name: 'ForeSite (1)' }));
  expect(screen.getByRole('link', { name: 'SPM optimizer' })).toBeTruthy();
  expect(screen.queryByRole('link', { name: 'Pump trim' })).toBeNull();
  expect(screen.getByRole('link', { name: 'New ForeSite module' }).getAttribute('href')).toBe(
    '#authoring/new%3Aforesite',
  );
  fireEvent.change(screen.getByRole('searchbox', { name: 'Search modules' }), { target: { value: 'nothing' } });
  expect(screen.queryByRole('link', { name: 'SPM optimizer' })).toBeNull();
});

test('explains how to start when there are no modules', async () => {
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({ data: [] } as never);
  render(<AuthoringModules />);
  expect(await screen.findByText(/Create your first module/)).toBeTruthy();
  expect(screen.getByRole('link', { name: 'New module' })).toBeTruthy();
});

test('offers each sample with what it shows and cannot do, and starting one opens the new draft', async () => {
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({ data: [] } as never);
  vi.mocked(listGuidedModuleSamples).mockResolvedValue({
    data: [
      {
        id: 'vsd-target-fillage',
        title: 'Target fillage - speed window (VFD)',
        summary: 'Keeps fillage near target.',
        adapterKey: 'foresite',
        category: 'Rod pump optimisation',
        tags: [],
        showcases: ['Ordered rules where the first match wins'],
        limitations: ['It cannot write the new speeds to ForeSite yet.'],
      },
    ],
  } as never);
  vi.mocked(startGuidedModuleSample).mockResolvedValue({ data: { id: 'new-draft' } } as never);
  render(<AuthoringStarterKits />);
  const list = await screen.findByRole('list', { name: 'Start from a sample' });
  expect(list.textContent).toContain('Keeps fillage near target.');
  expect(list.textContent).toContain('ForeSite');
  expect(screen.getByText('Ordered rules where the first match wins')).toBeTruthy();
  expect(screen.getByText('It cannot write the new speeds to ForeSite yet.')).toBeTruthy();

  fireEvent.click(screen.getByRole('button', { name: 'Use the sample Target fillage - speed window (VFD)' }));
  await waitFor(() => expect(window.location.hash).toBe('#authoring/draft%3Anew-draft'));
  expect(startGuidedModuleSample).toHaveBeenCalledWith({ path: { sampleId: 'vsd-target-fillage' } });
});

test('a sample that reads setpoints first asks where the controller keeps them, prefilled with its suggestion', async () => {
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({ data: [] } as never);
  vi.mocked(listGuidedModuleSamples).mockResolvedValue({
    data: [
      {
        id: 'vsd-target-fillage',
        title: 'Speed window',
        summary: 'Keeps fillage near target.',
        adapterKey: 'foresite',
        showcases: [],
        limitations: [],
        setpoints: [
          {
            inputId: 'in-min-spm',
            name: 'MinSpm',
            group: 'SetPoints',
            ordinal: null,
            elementId: 'VFDMinSPM',
            unit: 'SPM',
          },
          {
            inputId: 'in-target',
            name: 'TargetFillage',
            group: 'SetPoints',
            ordinal: 2,
            elementId: 'IdealPF',
            unit: '%',
          },
        ],
      },
    ],
  } as never);
  vi.mocked(startGuidedModuleSample).mockResolvedValue({ data: { id: 'new-draft' } } as never);
  window.location.hash = '#authoring/starter-kits';
  render(<AuthoringStarterKits />);
  fireEvent.click(await screen.findByRole('button', { name: 'Use the sample Speed window' }));

  // Nothing starts until the author has looked at each setpoint.
  const step = screen.getByRole('form', { name: 'Where does your controller keep these setpoints?' });
  expect(startGuidedModuleSample).not.toHaveBeenCalled();
  const minSpm = within(within(step).getByRole('group', { name: 'MinSpm' }));
  const target = within(within(step).getByRole('group', { name: 'TargetFillage' }));
  expect((minSpm.getByRole('textbox', { name: /Group/ }) as HTMLInputElement).value).toBe('SetPoints');
  expect(document.activeElement).toBe(minSpm.getByRole('textbox', { name: /Group/ }));
  expect((target.getByRole('spinbutton', { name: /Ordinal/ }) as HTMLInputElement).value).toBe('2');
  expect((screen.getByRole('button', { name: 'Use the sample Speed window' }) as HTMLButtonElement).disabled).toBe(
    true,
  );

  // A half-typed setpoint cannot start, and says why.
  fireEvent.change(minSpm.getByRole('textbox', { name: /Element/ }), { target: { value: '' } });
  const startButton = within(step).getByRole('button', { name: 'Start with these setpoints' }) as HTMLButtonElement;
  expect(startButton.disabled).toBe(true);
  expect(startButton.getAttribute('aria-describedby')).toBe('authoring-sample-setpoints-blocker');
  expect(within(step).getByText('Each setpoint needs a group, an element and a unit.')).toBeTruthy();

  fireEvent.change(minSpm.getByRole('textbox', { name: /Group/ }), { target: { value: 'GLCtlParms' } });
  fireEvent.change(minSpm.getByRole('textbox', { name: /Element/ }), { target: { value: 'SloSpeed' } });
  fireEvent.change(target.getByRole('spinbutton', { name: /Ordinal/ }), { target: { value: '' } });
  expect(startButton.disabled).toBe(false);
  fireEvent.click(startButton);
  await waitFor(() => expect(window.location.hash).toBe('#authoring/draft%3Anew-draft'));
  expect(startGuidedModuleSample).toHaveBeenCalledWith({
    path: { sampleId: 'vsd-target-fillage' },
    body: {
      setpoints: [
        { inputId: 'in-min-spm', group: 'GLCtlParms', ordinal: null, elementId: 'SloSpeed', unit: 'SPM' },
        { inputId: 'in-target', group: 'SetPoints', ordinal: null, elementId: 'IdealPF', unit: '%' },
      ],
    },
  });
});

test('the setpoint step can be left without starting the sample', async () => {
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({ data: [] } as never);
  vi.mocked(listGuidedModuleSamples).mockResolvedValue({
    data: [
      {
        id: 's1',
        title: 'Sample one',
        summary: 'One.',
        adapterKey: 'foresite',
        showcases: [],
        limitations: [],
        setpoints: [
          { inputId: 'in-1', name: 'HiLim', group: 'SetPoints', ordinal: null, elementId: 'HiLim', unit: 'lb' },
        ],
      },
    ],
  } as never);
  render(<AuthoringStarterKits />);
  fireEvent.click(await screen.findByRole('button', { name: 'Use the sample Sample one' }));
  fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
  expect(screen.queryByRole('form', { name: 'Where does your controller keep these setpoints?' })).toBeNull();
  expect(startGuidedModuleSample).not.toHaveBeenCalled();
  expect((screen.getByRole('button', { name: 'Use the sample Sample one' }) as HTMLButtonElement).disabled).toBe(false);
});

test('says so and stays on the list when a sample cannot be started', async () => {
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({ data: [] } as never);
  vi.mocked(listGuidedModuleSamples).mockResolvedValue({
    data: [{ id: 's1', title: 'Sample one', summary: 'One.', adapterKey: 'foresite', showcases: [], limitations: [] }],
  } as never);
  vi.mocked(startGuidedModuleSample).mockResolvedValue({ error: { status: 400 } } as never);
  window.location.hash = '#authoring/starter-kits';
  render(<AuthoringStarterKits />);
  fireEvent.click(await screen.findByRole('button', { name: 'Use the sample Sample one' }));
  expect(await screen.findByText('The sample could not be started. Try again.')).toBeTruthy();
  expect(window.location.hash).toBe('#authoring/starter-kits');
  expect((screen.getByRole('button', { name: 'Use the sample Sample one' }) as HTMLButtonElement).disabled).toBe(false);
});

test('a stage is never guessed when the other lists could not be read', () => {
  expect(moduleStage(draft('d3', 'x', 'foresite'), { moduleId: 'authoring.d3', version: '1.0.0' }, null)).toBe(
    'inProgress',
  );
  expect(moduleStage(draft('d6', 'x', 'foresite', { rulesJson: null }), {}, null)).toBe('notStarted');
  // A code module has no rules to start from, yet it is work under way.
  expect(moduleStage(draft('d7', 'x', 'foresite', { rulesJson: null, codeRuntime: 'DotNet' }), {}, null)).toBe(
    'inProgress',
  );
  const installed = new Set(['authoring.d3@1.0.0']);
  expect(moduleStage(draft('d3', 'x', 'foresite'), { moduleId: 'authoring.d3', version: '1.0.0' }, installed)).toBe(
    'approved',
  );
  // A newer version of an approved module is its own piece of work.
  expect(moduleStage(draft('d3', 'x', 'foresite'), { moduleId: 'authoring.d3', version: '1.0.1' }, installed)).toBe(
    'inProgress',
  );
});

const page = (index: number) => draft('p' + index, 'Module ' + index, 'foresite');

test('reads every page so the counts cover all modules, and retries a failed load in place', async () => {
  vi.mocked(listLogicModules).mockResolvedValue({ data: [] } as never);
  vi.mocked(listGuidedModuleDrafts)
    .mockResolvedValueOnce({ data: Array.from({ length: 25 }, (_, i) => page(i)) } as never)
    .mockResolvedValueOnce({ data: undefined } as never)
    .mockResolvedValueOnce({ data: [page(25)] } as never);
  render(<AuthoringModules />);
  fireEvent.click(await screen.findByRole('button', { name: 'Try again' }));
  expect(await screen.findByRole('tab', { name: 'All (26)' })).toBeTruthy();
  expect(screen.getByRole('link', { name: 'Module 25' })).toBeTruthy();
});

const inReview = draft('d2', 'Choke step-down', 'simulator', {
  submitted: true,
  latestReview: { revision: 1, status: 'InReview', submittedAtUtc: '2026-11-26T12:00:00Z' },
});
const approved = draft('d3', 'Max-rate cap', 'foresite', {
  submitted: true,
  latestReview: { revision: 1, status: 'Approved', submittedAtUtc: '2026-11-26T12:00:00Z' },
});

test('a draft in progress or in review downloads as a project file, and an approved module does not', async () => {
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({
    data: [draft('d1', 'SPM optimizer', 'foresite'), inReview, approved],
  } as never);
  const created = vi.fn(() => 'blob:project');
  const revoked = vi.fn();
  vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: created, revokeObjectURL: revoked }));
  const clicked = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
  const archive = new Blob(['PK'], { type: 'application/zip' });
  vi.mocked(downloadGuidedModuleProject)
    .mockResolvedValueOnce({
      data: archive,
      response: new Response(null, {
        status: 200,
        headers: {
          'content-disposition': "attachment; filename=authoring.d1-1.0.0.zip; filename*=UTF-8''authoring.d1-1.0.0.zip",
        },
      }),
    } as never)
    .mockResolvedValueOnce({ error: { status: 404 }, response: new Response(null, { status: 404 }) } as never);
  render(<AuthoringModules />);
  await screen.findByRole('link', { name: 'SPM optimizer' });

  fireEvent.click(screen.getByRole('button', { name: 'Download SPM optimizer as a project' }));
  expect(screen.getByRole('heading', { name: 'Download SPM optimizer' })).toBeTruthy();
  fireEvent.click(screen.getByRole('button', { name: 'Rules project' }));
  await waitFor(() => expect(clicked).toHaveBeenCalledTimes(1));
  expect(downloadGuidedModuleProject).toHaveBeenCalledWith(
    expect.objectContaining({ path: { id: 'd1' }, query: undefined, credentials: 'same-origin', parseAs: 'blob' }),
  );
  expect(screen.queryByRole('heading', { name: 'Download SPM optimizer' })).toBeNull();
  expect(created).toHaveBeenCalledWith(archive);
  expect((clicked.mock.contexts[0] as HTMLAnchorElement).download).toBe('authoring.d1-1.0.0.zip');
  expect(screen.queryByRole('alert')).toBeNull();

  fireEvent.click(screen.getByRole('button', { name: 'Download Choke step-down as a project' }));
  fireEvent.click(screen.getByRole('button', { name: 'Rules project' }));
  expect(
    await screen.findByText('Choke step-down could not be downloaded. Reload the list and try again.'),
  ).toBeTruthy();
  expect(clicked).toHaveBeenCalledTimes(1);

  fireEvent.click(screen.getByRole('tab', { name: 'Approved (1)' }));
  expect(screen.getByRole('link', { name: 'Max-rate cap' })).toBeTruthy();
  expect(screen.queryByRole('button', { name: 'Download Max-rate cap as a project' })).toBeNull();
  clicked.mockRestore();
  vi.unstubAllGlobals();
});

test('a draft downloads as .NET code when its rules pass the checks, and shows why when they do not', async () => {
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({ data: [draft('d1', 'SPM optimizer', 'foresite')] } as never);
  vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: vi.fn(() => 'blob:project'), revokeObjectURL: vi.fn() }));
  const clicked = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
  vi.mocked(downloadGuidedModuleProject)
    .mockResolvedValueOnce({
      data: new Blob(['PK'], { type: 'application/zip' }),
      response: new Response(null, {
        status: 200,
        headers: { 'content-disposition': 'attachment; filename=authoring.d1-1.0.0-dotnet.zip' },
      }),
    } as never)
    .mockResolvedValueOnce({
      error: { status: 400, code: 'RULES_INVALID', detail: 'Rule Slow has no reason.' },
      response: new Response(null, { status: 400 }),
    } as never);
  render(<AuthoringModules />);
  await screen.findByRole('link', { name: 'SPM optimizer' });

  const open = screen.getByRole('button', { name: 'Download SPM optimizer as a project' });
  fireEvent.click(open);
  expect(open.getAttribute('aria-expanded')).toBe('true');
  fireEvent.click(screen.getByRole('button', { name: '.NET project' }));
  await waitFor(() => expect(clicked).toHaveBeenCalledTimes(1));
  expect(downloadGuidedModuleProject).toHaveBeenCalledWith(
    expect.objectContaining({ path: { id: 'd1' }, query: { format: 'dotnet' } }),
  );
  expect((clicked.mock.contexts[0] as HTMLAnchorElement).download).toBe('authoring.d1-1.0.0-dotnet.zip');

  fireEvent.click(open);
  fireEvent.click(screen.getByRole('button', { name: '.NET project' }));
  expect(await screen.findByText('SPM optimizer could not be downloaded: Rule Slow has no reason.')).toBeTruthy();
  expect(clicked).toHaveBeenCalledTimes(1);

  fireEvent.click(open);
  fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
  expect(screen.queryByRole('heading', { name: 'Download SPM optimizer' })).toBeNull();
  clicked.mockRestore();
  vi.unstubAllGlobals();
});

test('a draft downloads as Python code written from its rules, named apart from the other projects', async () => {
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({ data: [draft('d1', 'SPM optimizer', 'foresite')] } as never);
  vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: vi.fn(() => 'blob:project'), revokeObjectURL: vi.fn() }));
  const clicked = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
  vi.mocked(downloadGuidedModuleProject).mockResolvedValueOnce({
    data: new Blob(['PK'], { type: 'application/zip' }),
    response: new Response(null, {
      status: 200,
      headers: { 'content-disposition': 'attachment; filename=authoring.d1-1.0.0-python.zip' },
    }),
  } as never);
  render(<AuthoringModules />);
  await screen.findByRole('link', { name: 'SPM optimizer' });

  fireEvent.click(screen.getByRole('button', { name: 'Download SPM optimizer as a project' }));
  expect(
    screen.getByText('A rules project imports back here; a .NET or Python project is code written from the rules.'),
  ).toBeTruthy();
  fireEvent.click(screen.getByRole('button', { name: 'Python project' }));
  await waitFor(() => expect(clicked).toHaveBeenCalledTimes(1));
  expect(downloadGuidedModuleProject).toHaveBeenCalledWith(
    expect.objectContaining({ path: { id: 'd1' }, query: { format: 'python' } }),
  );
  expect((clicked.mock.contexts[0] as HTMLAnchorElement).download).toBe('authoring.d1-1.0.0-python.zip');
  expect(screen.queryByRole('heading', { name: 'Download SPM optimizer' })).toBeNull();
  clicked.mockRestore();
  vi.unstubAllGlobals();
});

test('an imported project becomes a new draft, with what the provider cannot read and the files left out', async () => {
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({ data: [draft('d1', 'SPM optimizer', 'foresite')] } as never);
  vi.mocked(importGuidedModuleProject).mockResolvedValue({
    data: {
      draftId: '00000000-0000-4000-8000-000000000009',
      revision: 1,
      displayName: 'Offline fillage',
      ignoredFiles: ['README.md'],
      unservedInputs: [
        {
          inputId: 'in-gas',
          quantity: 'GasRate',
          reason: 'GUIDED_LIVE_QUANTITY_UNREGISTERED',
          explanation: 'ForeSite has no reading for it.',
        },
      ],
    },
    response: new Response(null, { status: 201 }),
  } as never);
  render(<AuthoringModules />);
  await screen.findByRole('link', { name: 'SPM optimizer' });
  const loads = vi.mocked(listGuidedModuleDrafts).mock.calls.length;

  fireEvent.click(screen.getByRole('button', { name: 'Import project' }));
  const file = new File(['PK'], 'offline.zip', { type: 'application/zip' });
  fireEvent.change(screen.getByLabelText('Module project (.zip)'), { target: { files: [file] } });
  fireEvent.click(screen.getByRole('button', { name: 'Import' }));

  expect(await screen.findByText('Imported Offline fillage as a new draft.')).toBeTruthy();
  expect(importGuidedModuleProject).toHaveBeenCalledWith(
    expect.objectContaining({ body: file, credentials: 'same-origin' }),
  );
  expect(screen.getByRole('link', { name: 'Open Offline fillage' }).getAttribute('href')).toBe(
    '#authoring/draft%3A00000000-0000-4000-8000-000000000009',
  );
  expect(screen.getByText('in-gas: ForeSite has no reading for it.')).toBeTruthy();
  expect(screen.getByText('These files were not read: README.md.')).toBeTruthy();
  expect(screen.queryByLabelText('Module project (.zip)')).toBeNull();
  // The list is read again so the new draft shows at its stage with the others.
  await waitFor(() => expect(vi.mocked(listGuidedModuleDrafts).mock.calls.length).toBeGreaterThan(loads));
});

test('a refused import says why in the server words, and an oversized project is never sent', async () => {
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({ data: [draft('d1', 'SPM optimizer', 'foresite')] } as never);
  vi.mocked(importGuidedModuleProject).mockResolvedValue({
    error: { code: 'MODULE_CODE_BUILD_FAILED', detail: 'Module.cs(4,1): error CS1002: ; expected' },
    response: new Response(null, { status: 400 }),
  } as never);
  render(<AuthoringModules />);
  await screen.findByRole('link', { name: 'SPM optimizer' });
  fireEvent.click(screen.getByRole('button', { name: 'Import project' }));

  const large = new File(['PK'], 'large.zip');
  Object.defineProperty(large, 'size', { value: 16 * 1024 * 1024 + 1 });
  fireEvent.change(screen.getByLabelText('Module project (.zip)'), { target: { files: [large] } });
  expect(screen.getByRole('alert').textContent).toContain('16 MiB');
  expect((screen.getByRole('button', { name: 'Import' }) as HTMLButtonElement).disabled).toBe(true);

  fireEvent.change(screen.getByLabelText('Module project (.zip)'), {
    target: { files: [new File(['PK'], 'code.zip')] },
  });
  fireEvent.click(screen.getByRole('button', { name: 'Import' }));
  expect(await screen.findByText('Module.cs(4,1): error CS1002: ; expected')).toBeTruthy();
  expect(importGuidedModuleProject).toHaveBeenCalledTimes(1);

  fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
  expect(screen.queryByLabelText('Module project (.zip)')).toBeNull();
});

test('a code module shows what it is written in and downloads as the project it came from', async () => {
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({
    data: [
      draft('c1', 'Offline fillage', 'foresite', { rulesJson: null, codeRuntime: 'DotNet' }),
      draft('c2', 'Gas lift check', 'simulator', { rulesJson: null, codeRuntime: 'Python' }),
    ],
  } as never);
  vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: vi.fn(() => 'blob:project'), revokeObjectURL: vi.fn() }));
  const clicked = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
  vi.mocked(downloadGuidedModuleProject).mockResolvedValue({
    data: new Blob(['PK'], { type: 'application/zip' }),
    response: new Response(null, {
      status: 200,
      headers: { 'content-disposition': 'attachment; filename=authoring.c1-1.0.0.zip' },
    }),
  } as never);
  render(<AuthoringModules />);
  expect(await screen.findByRole('link', { name: 'Offline fillage' })).toBeTruthy();
  expect(screen.getByText('ForeSite · .NET code')).toBeTruthy();
  expect(screen.getByText('Simulator · Python code')).toBeTruthy();

  // There is only one project to give back, so no choice is offered.
  const button = screen.getByRole('button', { name: 'Download Offline fillage as a project' });
  expect(button.getAttribute('aria-expanded')).toBeNull();
  fireEvent.click(button);
  await waitFor(() => expect(clicked).toHaveBeenCalledTimes(1));
  expect(screen.queryByRole('button', { name: '.NET project' })).toBeNull();
  expect(screen.queryByRole('button', { name: 'Python project' })).toBeNull();
  expect(downloadGuidedModuleProject).toHaveBeenCalledWith(expect.objectContaining({ path: { id: 'c1' } }));
  expect((clicked.mock.contexts[0] as HTMLAnchorElement).download).toBe('authoring.c1-1.0.0.zip');
  clicked.mockRestore();
  vi.unstubAllGlobals();
});

test('a download keeps the server name only when it is a plain .zip name', () => {
  expect(projectFileName("attachment; filename=lm.check-1.0.0.zip; filename*=UTF-8''lm.check-1.0.0.zip", 'x.zip')).toBe(
    'lm.check-1.0.0.zip',
  );
  expect(projectFileName('attachment; filename="../../evil.zip"', 'x.zip')).toBe('evil.zip');
  expect(projectFileName(null, 'module-project.zip')).toBe('module-project.zip');
  expect(projectFileName('attachment; filename=notes.txt', 'module-project.zip')).toBe('module-project.zip');
});
