import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import {
  deleteGuidedModuleDraft,
  listGuidedModuleDrafts,
  listGuidedModuleProviders,
  listGuidedModuleSamples,
  listLogicModules,
  listPendingGuidedModuleSubmissions,
  startGuidedModuleSample,
} from '../../src/api/generated/v1/sdk.gen';
import { AuthoringModules } from '../../src/views/AuthoringModules';
import { AuthoringStarterKits } from '../../src/views/AuthoringSamples';
import { moduleStage } from '../../src/views/moduleStage';

vi.mock('../../src/api/generated/v1/sdk.gen', () => ({
  deleteGuidedModuleDraft: vi.fn(),
  listGuidedModuleDrafts: vi.fn(),
  listGuidedModuleProviders: vi.fn(),
  listGuidedModuleSamples: vi.fn(),
  listLogicModules: vi.fn(),
  listPendingGuidedModuleSubmissions: vi.fn(),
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
  vi.mocked(listPendingGuidedModuleSubmissions).mockResolvedValue({ data: [{ draftId: 'd2' }] } as never);
});

test('shows each module at its stage and keeps empty modules out of the default view', async () => {
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({
    data: [
      draft('d1', 'SPM optimizer', 'foresite'),
      draft('d2', 'Choke step-down', 'simulator', { submitted: true }),
      draft('d3', 'Max-rate cap', 'foresite', { submitted: true }),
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

test('asks for pending reviews in pages the server accepts, so a module in review is never missed', async () => {
  vi.mocked(listPendingGuidedModuleSubmissions).mockImplementation((async ({ query }: { query: { limit: number } }) => {
    if (query.limit > 100) throw new Error('GUIDED_REVIEW_PAGE_INVALID');
    return { data: [{ draftId: 'd2' }] };
  }) as never);
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({
    data: [draft('d2', 'Choke step-down', 'simulator', { submitted: true })],
  } as never);
  render(<AuthoringModules />);
  expect(await screen.findByRole('tab', { name: 'In review (1)' })).toBeTruthy();
});

test('an unfinished draft can be discarded after confirming, and a module in review cannot', async () => {
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({
    data: [draft('d1', 'SPM optimizer', 'foresite'), draft('d2', 'Choke step-down', 'simulator', { submitted: true })],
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
  expect(moduleStage(draft('d3', 'x', 'foresite'), { moduleId: 'authoring.d3', version: '1.0.0' }, null, null)).toBe(
    'inProgress',
  );
  expect(moduleStage(draft('d6', 'x', 'foresite', { rulesJson: null }), {}, null, null)).toBe('notStarted');
  const installed = new Set(['authoring.d3@1.0.0']);
  expect(
    moduleStage(draft('d3', 'x', 'foresite'), { moduleId: 'authoring.d3', version: '1.0.0' }, installed, null),
  ).toBe('approved');
  // A newer version of an approved module is its own piece of work.
  expect(
    moduleStage(draft('d3', 'x', 'foresite'), { moduleId: 'authoring.d3', version: '1.0.1' }, installed, null),
  ).toBe('inProgress');
});

const page = (index: number) => draft('p' + index, 'Module ' + index, 'foresite');

test('reads every page so the counts cover all modules, and retries a failed load in place', async () => {
  vi.mocked(listLogicModules).mockResolvedValue({ data: [] } as never);
  vi.mocked(listPendingGuidedModuleSubmissions).mockResolvedValue({ data: [] } as never);
  vi.mocked(listGuidedModuleDrafts)
    .mockResolvedValueOnce({ data: Array.from({ length: 25 }, (_, i) => page(i)) } as never)
    .mockResolvedValueOnce({ data: undefined } as never)
    .mockResolvedValueOnce({ data: [page(25)] } as never);
  render(<AuthoringModules />);
  fireEvent.click(await screen.findByRole('button', { name: 'Try again' }));
  expect(await screen.findByRole('tab', { name: 'All (26)' })).toBeTruthy();
  expect(screen.getByRole('link', { name: 'Module 25' })).toBeTruthy();
});
