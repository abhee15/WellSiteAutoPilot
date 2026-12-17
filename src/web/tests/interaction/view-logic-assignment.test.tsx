import { afterEach, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { ConfiguredLogicSetupPanel } from '../../src/views/ConfiguredLogicSetupPanel';

const id = (value: number) => `00000000-0000-4000-8000-${String(value).padStart(12, '0')}`;
const connectionId = id(1), viewId = id(2), wellId = id(3), secondId = id(4), typeId = id(5), configId = id(6), revisionId = id(7);
const manifest = { moduleId: 'view-module', version: '1.0.0', executionProfile: 'ScheduledOneShot', requiredAdapterKey: 'foresite',
  assetRequirements: [{ role: 'well', minimumCount: 1, maximumCount: 2, requiredAssetTypeKey: 'well' }], dataRequirements: [] };
const module = { id: id(8), moduleId: manifest.moduleId, version: manifest.version, displayName: 'ForeSite group module', isEnabled: true, manifestJson: JSON.stringify(manifest) };
const first = { id: wellId, name: 'Loaded well', assetTypeId: typeId, ownerConnectionId: connectionId, isActive: true };
const second = { ...first, id: secondId, name: 'Well beyond workspace snapshot' };
const view = { id: viewId, connectionId, name: 'ESP group', revision: 2, memberCount: 2, hasUnavailableMembers: false,
  createdAtUtc: '2026-10-21T10:00:00Z', updatedAtUtc: '2026-10-21T10:00:00Z', canEdit: false, canDelete: false };
const connection = { id: connectionId, name: 'ForeSite Production', adapterKey: 'foresite', settingsVersion: 1, settings: {},
  isEnabled: true, revision: 1, createdAtUtc: view.createdAtUtc, updatedAtUtc: view.updatedAtUtc, lastTest: null, lastTestIsCurrent: false, hasImports: false };
const response = (value: unknown, status = 200) => new Response(JSON.stringify(value), { status });
afterEach(() => { cleanup(); vi.unstubAllGlobals(); });
type Request = { url: string; init?: RequestInit };
function host(requests: Request[], selectionRevision = 2, receiptRevision = 2) {
  let saved: unknown;
  vi.stubGlobal('fetch', vi.fn(async (url: string, init?: RequestInit) => {
    requests.push({ url, init });
    if (url === '/api/v1/asset-views') return response([view, { ...view, id: id(20), name: 'Too many wells', memberCount: 100 },
      { ...view, id: id(21), name: 'Wrong adapter', connectionId: id(22) }]);
    if (url === '/api/v1/connections') return response([connection, { ...connection, id: id(22), adapterKey: 'petrovisor' }]);
    if (url.endsWith('/selection')) return response({ revision: selectionRevision, assetIds: [wellId, secondId] });
    if (url.includes('/members?')) return response([first, second]);
    if (url === '/api/v1/configured-logic/resolve-inputs') {
      const body = JSON.parse(String(init?.body));
      const assets: string[] = body.assetBindings.map((binding: { assetId: string }) => binding.assetId);
      return response({
        dataBindings: assets.map(assetId => ({
          requirementId: 'fillage', assetId, providerId: 'foresite',
          providerAssetExternalId: assetId === wellId ? '101' : '102', providerMappingJson: '{}',
        })),
        inputs: assets.map(assetId => ({ requirementId: 'fillage', assetId, readiness: 'Ready', reasonCode: null })),
      });
    }
    if (url === '/api/v1/configured-logic' && init?.method === 'POST') {
      const body = JSON.parse(String(init.body));
      saved = { id: configId, name: body.name, activeRevisionId: null, revisions: [{ id: revisionId, revisionNumber: 1,
        moduleId: module.moduleId, moduleVersion: module.version, moduleManifestJson: body.moduleManifestJson,
        parametersJson: body.parametersJson, mode: 'Shadow', status: 'Draft', assetBindings: body.assetBindings,
        dataBindings: body.dataBindings, view: body.view ? { viewId, revision: receiptRevision, connectionId, role: 'well' } : undefined }] };
      return response(saved, 201);
    }
    if (url === '/api/v1/configured-logic/' + configId) return response(saved);
    throw new Error('Unexpected request ' + url);
  }));
}
function editor(onSaved = vi.fn(), canReadViews = true) {
  render(<ConfiguredLogicSetupPanel modules={[module]} assets={[first]} assetTypes={[{ id: typeId, key: 'well', isActive: true }]}
    onSaved={onSaved} onCancel={vi.fn()} canReadViews={canReadViews} />);
}
async function chooseModule() {
  const user = userEvent.setup();
  await user.selectOptions(screen.getByRole('combobox', { name: 'Approved module version' }), JSON.stringify([module.moduleId, module.version]));
  fireEvent.change(screen.getByRole('textbox', { name: 'Configuration name' }), { target: { value: 'Group assignment' } });
  return user;
}
it('assigns the complete saved selection beyond the workspace snapshot and verifies its pinned revision', async () => {
  const requests: Request[] = []; host(requests); const onSaved = vi.fn(); editor(onSaved);
  const user = await chooseModule(); const selector = await screen.findByLabelText('Target view');
  await waitFor(() => expect(within(selector).queryByText(/ESP group/)).toBeTruthy());
  await user.selectOptions(selector, viewId);
  await screen.findByText(/View revision 2 · 2 selected wells/);
  await user.click(screen.getByRole('button', { name: 'Save draft' }));
  await waitFor(() => expect(onSaved).toHaveBeenCalledOnce());
  const body = JSON.parse(String(requests.find(request => request.init?.method === 'POST')!.init?.body));
  expect(body.view).toEqual({ viewId, expectedRevision: 2, role: 'well' });
  expect(body.assetBindings.map((binding: { assetId: string }) => binding.assetId)).toEqual([wellId, secondId]);
});
it('disables incompatible adapter and cardinality choices instead of changing the module requirements', async () => {
  const requests: Request[] = []; host(requests); editor(); await chooseModule();
  const selector = await screen.findByLabelText('Target view');
  await waitFor(() => expect(within(selector).queryByText(/Too many wells/)).toBeTruthy());
  expect((within(selector).getByRole('option', { name: /Too many wells/ }) as HTMLOptionElement).disabled).toBe(true);
  expect((within(selector).getByRole('option', { name: /Wrong adapter/ }) as HTMLOptionElement).disabled).toBe(true);
});
it('rejects a stale selection before assigning any subset', async () => {
  const requests: Request[] = []; host(requests, 3); editor(); const user = await chooseModule();
  const selector = await screen.findByLabelText('Target view'); await waitFor(() => expect(within(selector).queryByText(/ESP group/)).toBeTruthy());
  await user.selectOptions(selector, viewId);
  expect((await screen.findByRole('alert')).textContent).toContain('complete view selection could not be loaded');
  expect(requests.some(request => request.init?.method === 'POST')).toBe(false);
});
it('does not enable validation when the persisted View revision differs from the request', async () => {
  const requests: Request[] = []; host(requests, 2, 3); const onSaved = vi.fn(); editor(onSaved); const user = await chooseModule();
  const selector = await screen.findByLabelText('Target view'); await waitFor(() => expect(within(selector).queryByText(/ESP group/)).toBeTruthy());
  await user.selectOptions(selector, viewId); await screen.findByText(/View revision 2 · 2 selected wells/);
  await user.click(screen.getByRole('button', { name: 'Save draft' }));
  await screen.findByRole('alert'); expect(onSaved).not.toHaveBeenCalled();
  expect(screen.getByRole('button', { name: 'Save draft' }).matches(':disabled')).toBe(true);
});
it('calls out the On demand / scheduled choice as a notice in the final review, not a plain line', async () => {
  const requests: Request[] = []; host(requests); editor(); await chooseModule();
  const note = await screen.findByRole('note');
  expect(note.textContent).toBe('On demand');
});
it('does not fetch or offer Views without Connection read access', async () => {
  const requests: Request[] = []; host(requests); editor(vi.fn(), false); await chooseModule();
  expect(screen.queryByLabelText('Target view')).toBeNull(); expect(requests).toHaveLength(0);
});

it('saves a direct imported well through the same editor without View browsing permission', async () => {
  const requests: Request[] = []; host(requests); const onSaved = vi.fn(); editor(onSaved, false);
  const user = await chooseModule();
  await user.selectOptions(screen.getByRole('listbox', { name: 'Assets for well' }), wellId);
  expect(screen.getByText('Selected connection: ' + connectionId)).toBeTruthy();
  expect(screen.queryByLabelText('Target view')).toBeNull();
  await user.click(screen.getByRole('button', { name: 'Save draft' }));
  await waitFor(() => expect(onSaved).toHaveBeenCalledOnce());
  const body = JSON.parse(String(requests.find(request => request.init?.method === 'POST')!.init?.body));
  expect(body.view).toBeUndefined();
  expect(body.assetBindings.map((binding: { assetId: string }) => binding.assetId)).toEqual([wellId]);
});

it('starts from a view and resolves every input as one batch without editable binding fields', async () => {
  const requests: Request[] = [];
  host(requests);
  const inputsManifest = { ...manifest, dataRequirements: [{ id: 'fillage', assetRole: 'well', quantity: 'PumpFillage' }] };
  const inputsModule = { ...module, manifestJson: JSON.stringify(inputsManifest) };
  const onSaved = vi.fn();
  render(<ConfiguredLogicSetupPanel modules={[inputsModule]} assets={[first]} assetTypes={[{ id: typeId, key: 'well', isActive: true }]}
    onSaved={onSaved} onCancel={vi.fn()} canReadViews initialViewId={viewId} />);
  const user = await chooseModule();
  await waitFor(() => expect(screen.getByRole('combobox', { name: 'Target view' })).toHaveProperty('value', viewId));
  await waitFor(() => expect(screen.getByRole('button', { name: 'Save draft' }).matches(':disabled')).toBe(false));
  expect(screen.queryByRole('textbox', { name: 'Provider ID' })).toBeNull();
  expect(screen.queryByRole('textbox', { name: 'Provider asset external ID' })).toBeNull();
  await user.click(screen.getByRole('button', { name: 'Save draft' }));
  await waitFor(() => expect(onSaved).toHaveBeenCalled());
  const write = requests.find(item => item.url === '/api/v1/configured-logic' && item.init?.method === 'POST');
  const body = JSON.parse(String(write?.init?.body));
  expect(body.assetBindings.map((binding: { assetId: string }) => binding.assetId)).toEqual([wellId, secondId]);
  expect(body.dataBindings).toHaveLength(2);
  expect(body.dataBindings.map((binding: { providerAssetExternalId: string }) => binding.providerAssetExternalId)).toEqual(['101', '102']);
  // The input check carries the View too, so the server checks a one-well module per well, not per View.
  const resolve = requests.find(item => item.url === '/api/v1/configured-logic/resolve-inputs');
  expect(JSON.parse(String(resolve?.init?.body)).view).toEqual({ viewId, expectedRevision: 2, role: 'well' });
});
