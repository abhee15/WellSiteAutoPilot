import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import {
  downloadGuidedModuleProject,
  getGuidedModuleDraft,
  listGuidedModuleProviders,
  listLogicModules,
  submitGuidedModuleCode,
  updateGuidedModuleCodeProject,
  withdrawGuidedModuleSubmission,
} from '../../src/api/generated/v1/sdk.gen';
import type { GuidedModuleDraftResponse } from '../../src/api/generated/v1';
import { AuthoringCodeDraft } from '../../src/views/AuthoringCodeDraft';

vi.mock('../../src/api/generated/v1/sdk.gen', () => ({
  downloadGuidedModuleProject: vi.fn(),
  getGuidedModuleDraft: vi.fn(),
  importGuidedModuleProject: vi.fn(),
  listGuidedModuleProviders: vi.fn(),
  listLogicModules: vi.fn(),
  submitGuidedModuleCode: vi.fn(),
  updateGuidedModuleCodeProject: vi.fn(),
  withdrawGuidedModuleSubmission: vi.fn(),
}));

const ID = '00000000-0000-4000-8000-0000000000c1';

const codeDraft = (extra: Partial<GuidedModuleDraftResponse> = {}): GuidedModuleDraftResponse => ({
  id: ID,
  revision: 1,
  manifestJson: JSON.stringify({
    moduleId: 'authoring.offline',
    version: '1.0.0',
    displayName: 'Offline fillage',
    requiredAdapterKey: 'foresite',
  }),
  rulesJson: null,
  codeRuntime: 'DotNet',
  codeFiles: [
    { path: 'Module.cs', text: 'public sealed class Module { }' },
    { path: 'Rules/Checks.cs', text: 'static class Checks { }' },
  ],
  submitted: false,
  updatedAtUtc: '2026-12-18T12:00:00Z',
  ...extra,
});

afterEach(cleanup);

beforeEach(() => {
  vi.clearAllMocks();
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({
    data: [{ adapterKey: 'foresite', displayName: 'ForeSite' }],
  } as never);
  vi.mocked(listLogicModules).mockResolvedValue({ data: [] } as never);
});

test('shows what the module is, its provider and every source file read only', async () => {
  render(<AuthoringCodeDraft draft={codeDraft()} />);
  expect(screen.getByRole('heading', { name: 'Offline fillage' })).toBeTruthy();
  expect(await screen.findByText('ForeSite')).toBeTruthy();
  expect(screen.getByText('.NET code')).toBeTruthy();
  expect(screen.getByRole('heading', { name: 'Source files (2)' })).toBeTruthy();
  const source = screen.getByRole('region', { name: 'Source of Rules/Checks.cs' });
  expect(source.textContent).toBe('static class Checks { }');
  expect(screen.queryByRole('textbox')).toBeNull();
  expect(listLogicModules).toHaveBeenCalledWith(
    expect.objectContaining({ query: { moduleId: 'authoring.offline', limit: 100 } }),
  );
});

test('submits the revision on screen, then shows it in review with the way to withdraw', async () => {
  vi.mocked(submitGuidedModuleCode).mockResolvedValue({ data: { revision: 1 } } as never);
  const reviewed = codeDraft({
    submitted: true,
    latestReview: { revision: 1, status: 'InReview', submittedAtUtc: '2026-12-18T12:05:00Z' },
  });
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({ data: reviewed } as never);
  vi.mocked(withdrawGuidedModuleSubmission).mockResolvedValue({ data: {} } as never);
  render(<AuthoringCodeDraft draft={codeDraft()} canReview />);

  fireEvent.click(screen.getByRole('button', { name: 'Submit for review' }));
  expect(await screen.findByText(/Submitted as revision 1/)).toBeTruthy();
  expect(submitGuidedModuleCode).toHaveBeenCalledWith({ path: { id: ID }, body: { expectedRevision: 1 } });
  expect(screen.queryByRole('button', { name: 'Submit for review' })).toBeNull();
  expect(screen.queryByRole('button', { name: 'Update from project' })).toBeNull();
  expect(screen.getByRole('link', { name: 'Open for review' }).getAttribute('href')).toBe(
    `#authoring/${encodeURIComponent(`${ID}/1`)}`,
  );

  // Withdrawing asks first, and Keep in review leaves it where it is.
  fireEvent.click(screen.getByRole('button', { name: 'Withdraw from review' }));
  const ask = screen.getByRole('region', { name: 'Withdraw revision 1 from review?' });
  fireEvent.click(within(ask).getByRole('button', { name: 'Keep in review' }));
  expect(withdrawGuidedModuleSubmission).not.toHaveBeenCalled();

  vi.mocked(getGuidedModuleDraft).mockResolvedValue({
    data: codeDraft({ latestReview: { revision: 1, status: 'Withdrawn', submittedAtUtc: '2026-12-18T12:05:00Z' } }),
  } as never);
  fireEvent.click(screen.getByRole('button', { name: 'Withdraw from review' }));
  fireEvent.click(screen.getByRole('button', { name: 'Withdraw' }));
  expect(await screen.findByText(/You withdrew revision 1\. Update it from your project/)).toBeTruthy();
  expect(withdrawGuidedModuleSubmission).toHaveBeenCalledWith({ path: { id: ID, revision: 1 } });
  // A withdrawn revision can go back as it is; the server saves it as the next revision.
  expect((screen.getByRole('button', { name: 'Submit for review' }) as HTMLButtonElement).disabled).toBe(false);
});

test('a refused submit shows the server reason and the draft the server holds', async () => {
  vi.mocked(submitGuidedModuleCode).mockResolvedValue({
    error: { code: 'MODULE_CODE_BUILD_FAILED', detail: 'Module.cs(4,1): error CS1002: ; expected' },
  } as never);
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({ data: codeDraft() } as never);
  render(<AuthoringCodeDraft draft={codeDraft()} />);
  fireEvent.click(screen.getByRole('button', { name: 'Submit for review' }));
  expect(await screen.findByText('Module.cs(4,1): error CS1002: ; expected')).toBeTruthy();
  expect(getGuidedModuleDraft).toHaveBeenCalledWith({ path: { id: ID } });
});

test('after changes are requested, the changed project is the next revision and the same one is not sent again', async () => {
  const returned = codeDraft({
    latestReview: {
      revision: 1,
      status: 'ChangesRequested',
      reason: 'Explain the fillage limit.',
      submittedAtUtc: '2026-12-18T12:05:00Z',
    },
  });
  vi.mocked(updateGuidedModuleCodeProject).mockResolvedValue({
    data: { draftId: ID, revision: 2, displayName: 'Offline fillage', ignoredFiles: ['README.md'], unservedInputs: [] },
    response: new Response(null, { status: 200 }),
  } as never);
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({
    data: codeDraft({ revision: 2, latestReview: returned.latestReview }),
  } as never);
  render(<AuthoringCodeDraft draft={returned} />);

  expect(screen.getByText(/Changes were requested for revision 1: Explain the fillage limit\./)).toBeTruthy();
  const submit = screen.getByRole('button', { name: 'Submit for review' }) as HTMLButtonElement;
  expect(submit.disabled).toBe(true);
  expect(submit.getAttribute('aria-describedby')).toBe('authoring-code-submit-blocker');

  const open = screen.getByRole('button', { name: 'Update from project' });
  fireEvent.click(open);
  expect(open.getAttribute('aria-expanded')).toBe('true');
  expect(screen.getByRole('heading', { name: 'Update Offline fillage from its project' })).toBeTruthy();
  const file = new File(['PK'], 'offline.zip', { type: 'application/zip' });
  fireEvent.change(screen.getByLabelText('Module project (.zip)'), { target: { files: [file] } });
  fireEvent.click(screen.getByRole('button', { name: 'Update' }));

  expect(await screen.findByText('Saved your changes as revision 2.')).toBeTruthy();
  expect(screen.getByText('These files were not read: README.md.')).toBeTruthy();
  expect(updateGuidedModuleCodeProject).toHaveBeenCalledWith(
    expect.objectContaining({ path: { id: ID }, query: { expectedRevision: 1 }, body: file }),
  );
  expect(screen.queryByLabelText('Module project (.zip)')).toBeNull();
  await waitFor(() =>
    expect((screen.getByRole('button', { name: 'Submit for review' }) as HTMLButtonElement).disabled).toBe(false),
  );
});

test('an update the server refuses says why and keeps the form open', async () => {
  vi.mocked(updateGuidedModuleCodeProject).mockResolvedValue({
    error: { code: 'GUIDED_DRAFT_IDENTITY_IMMUTABLE', detail: 'The project is another module.' },
    response: new Response(null, { status: 409 }),
  } as never);
  render(<AuthoringCodeDraft draft={codeDraft()} />);
  fireEvent.click(screen.getByRole('button', { name: 'Update from project' }));
  fireEvent.change(screen.getByLabelText('Module project (.zip)'), {
    target: { files: [new File(['PK'], 'other.zip')] },
  });
  fireEvent.click(screen.getByRole('button', { name: 'Update' }));
  expect(await screen.findByText('The project is another module.')).toBeTruthy();
  expect(screen.getByLabelText('Module project (.zip)')).toBeTruthy();
  expect(getGuidedModuleDraft).not.toHaveBeenCalled();
});

test('an approved version offers only its download, and the download is the code project', async () => {
  vi.mocked(listLogicModules).mockResolvedValue({
    data: [{ moduleId: 'authoring.offline', version: '1.0.0' }],
  } as never);
  vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: vi.fn(() => 'blob:project'), revokeObjectURL: vi.fn() }));
  const clicked = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
  vi.mocked(downloadGuidedModuleProject).mockResolvedValue({
    data: new Blob(['PK'], { type: 'application/zip' }),
    response: new Response(null, {
      status: 200,
      headers: { 'content-disposition': 'attachment; filename=authoring.offline-1.0.0.zip' },
    }),
  } as never);
  render(<AuthoringCodeDraft draft={codeDraft()} />);
  expect(await screen.findByText(/Approved and in use\. Raise the version offline/)).toBeTruthy();
  expect(screen.queryByRole('button', { name: 'Submit for review' })).toBeNull();
  expect(screen.queryByRole('button', { name: 'Update from project' })).toBeNull();

  fireEvent.click(screen.getByRole('button', { name: 'Download' }));
  await waitFor(() => expect(clicked).toHaveBeenCalledTimes(1));
  expect((clicked.mock.contexts[0] as HTMLAnchorElement).download).toBe('authoring.offline-1.0.0.zip');
  clicked.mockRestore();
  vi.unstubAllGlobals();
});
