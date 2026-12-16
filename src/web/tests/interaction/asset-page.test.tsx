import { afterEach, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { App } from '../../src/App';
import { AssetDetail } from '../../src/views/AssetDetail';

const userId = '66666666-6666-4666-8666-666666666666';
const parentId = '77777777-7777-4777-8777-777777777771';
const assetId = '77777777-7777-4777-8777-777777777772';
const typeId = '88888888-8888-4888-8888-888888888888';
const runId = '99999999-9999-4999-8999-999999999999';
const response = (value: unknown, status = 200) => new Response(JSON.stringify(value), { status });
afterEach(() => { cleanup(); vi.unstubAllGlobals(); window.location.hash = ''; localStorage.clear(); });

it('the asset page explains where the asset sits, what runs on it and what it has done', async () => {
  window.location.hash = '#assets/' + assetId;
  const calls: string[] = [];
  vi.stubGlobal('fetch', vi.fn(async (url: string) => {
    calls.push(url);
    if (url === '/api/v1/security/me') return response({ userId, identityName: 'FIELD\\link', isActive: true, roles: [], permissions: ['assets.read', 'executions.read', 'recommendations.read', 'configured-logic.read'], assetScopeIds: [] });
    if (url.includes('capabilities')) return response({ canCreateRoot: false, canCreateUnderAuthorizedParents: false });
    if (url.includes('/asset-types')) return response([{ id: typeId, key: 'well', displayName: 'Well', schemaVersion: 1, isActive: true }]);
    if (url.includes('/assets?')) return response([
      { id: parentId, assetTypeId: typeId, name: 'Pad 7', isActive: true },
      { id: assetId, assetTypeId: typeId, parentAssetId: parentId, name: 'North Well', isActive: true },
    ]);
    if (url.includes(`/assets/${assetId}/logic?`)) return response({ isGroupingNode: false, hasMore: false, items: [{ configuration: { id: 'c1', name: 'Pressure watch', revisions: [{ id: 'r1', revisionNumber: 1, assetBindings: [{ assetId }], dataBindings: [] }] } }] });
    if (url.includes('/configured-logic')) return response([{ id: 'c1', name: 'Pressure watch', moduleId: 'sample.module', revisions: [{ id: 'r1', revisionNumber: 1, assetBindings: [{ assetId }], dataBindings: [] }] }]);
    if (url.startsWith('/api/v1/executions?assetId=')) return response([{ executionId: runId, status: 'Succeeded', requestedAtUtc: '2026-10-01T00:00:00Z' }]);
    if (url.startsWith('/api/v1/recommendations?assetId=')) return response([]);
    return response([]);
  }));
  render(<App />);
  const page = (await screen.findByText('Selected asset')).closest('.asset-page') as HTMLElement;
  expect(within(page).getByText('Located under Pad 7')).toBeTruthy();
  expect(await within(page).findByRole('link', { name: 'Pressure watch' })).toBeTruthy();
  expect(await within(page).findByText('Succeeded')).toBeTruthy();
  expect(await within(page).findByText(/No recommendations/)).toBeTruthy();
  expect(calls.some(url => url.startsWith(`/api/v1/executions?assetId=${assetId}`))).toBe(true);
});

it('the hierarchy tree shows children under their parent and opens an asset on click', async () => {
  window.location.hash = '#assets';
  vi.stubGlobal('fetch', vi.fn(async (url: string) => {
    if (url === '/api/v1/security/me') return response({ userId, identityName: 'FIELD\\link', isActive: true, roles: [], permissions: ['assets.read'], assetScopeIds: [] });
    if (url.includes('capabilities')) return response({ canCreateRoot: false, canCreateUnderAuthorizedParents: false });
    if (url.includes('/asset-types')) return response([{ id: typeId, key: 'well', displayName: 'Well', schemaVersion: 1, isActive: true }]);
    if (url.includes('/assets?')) return response([
      { id: parentId, assetTypeId: typeId, name: 'Pad 7', isActive: true },
      { id: assetId, assetTypeId: typeId, parentAssetId: parentId, name: 'North Well', isActive: true },
    ]);
    return response([]);
  }));
  render(<App />);
  const tree = await screen.findByRole('navigation', { name: 'Asset hierarchy' });
  expect(within(tree).getByText('1 below')).toBeTruthy();
  within(tree).getByRole('button', { name: 'Open North Well from the hierarchy' }).click();
  expect(await screen.findByText('Selected asset')).toBeTruthy();
  expect(window.location.hash).toBe('#assets/' + assetId);
});

it('an empty asset list says what to do about it', async () => {
  window.location.hash = '#assets';
  vi.stubGlobal('fetch', vi.fn(async (url: string) => {
    if (url === '/api/v1/security/me') return response({ userId, identityName: 'FIELD\\link', isActive: true, roles: [], permissions: ['assets.read'], assetScopeIds: [] });
    if (url.includes('capabilities')) return response({ canCreateRoot: false, canCreateUnderAuthorizedParents: false });
    return response([]);
  }));
  render(<App />);
  expect(await screen.findByText('No assets are configured.')).toBeTruthy();
  expect(screen.getByText(/Assets are the wells and equipment logic runs on/)).toBeTruthy();
});

it('an empty asset list offers importing only to people who can manage connections', async () => {
  window.location.hash = '#assets';
  const as = (permissions: string[]) => vi.stubGlobal('fetch', vi.fn(async (url: string) => {
    if (url === '/api/v1/security/me') return response({ userId, identityName: 'FIELD\\link', isActive: true, roles: [], permissions, assetScopeIds: [] });
    if (url.includes('capabilities')) return response({ canCreateRoot: false, canCreateUnderAuthorizedParents: false });
    return response([]);
  }));
  as(['assets.read']);
  const first = render(<App />);
  await screen.findByText('No assets are configured.');
  expect(screen.queryByText('Import from a connection')).toBeNull();
  first.unmount();
  as(['assets.read', 'connections.read', 'connections.manage']);
  render(<App />);
  expect((await screen.findByRole('link', { name: 'Import from a connection' })).getAttribute('href')).toBe('#connections');
});

it('selecting an asset highlights it in the hierarchy and brings the asset page into view', async () => {
  window.location.hash = '#assets/' + assetId;
  const scroll = vi.fn();
  Element.prototype.scrollIntoView = scroll;
  vi.stubGlobal('fetch', vi.fn(async (url: string) => {
    if (url === '/api/v1/security/me') return response({ userId, identityName: 'FIELD\\link', isActive: true, roles: [], permissions: ['assets.read'], assetScopeIds: [] });
    if (url.includes('capabilities')) return response({ canCreateRoot: false, canCreateUnderAuthorizedParents: false });
    if (url.includes('/asset-types')) return response([{ id: typeId, key: 'well', displayName: 'Well', schemaVersion: 1, isActive: true }]);
    if (url.includes('/assets?')) return response([
      { id: parentId, assetTypeId: typeId, name: 'Pad 7', isActive: true },
      { id: assetId, assetTypeId: typeId, parentAssetId: parentId, name: 'North Well', isActive: true },
    ]);
    return response([]);
  }));
  render(<App />);
  await screen.findByText('Selected asset');
  const selected = Array.from(document.querySelectorAll('[role="treeitem"][aria-selected="true"]'));
  expect(selected).toHaveLength(1);
  expect(selected[0].textContent).toContain('North Well');
  expect(scroll).toHaveBeenCalled();
});

it('the Asset types tab lists types with how many assets each holds and links back to them', async () => {
  window.location.hash = '#assets/types';
  vi.stubGlobal('fetch', vi.fn(async (url: string) => {
    if (url === '/api/v1/security/me') return response({ userId, identityName: 'FIELD\\link', isActive: true, roles: [], permissions: ['assets.read'], assetScopeIds: [] });
    if (url.includes('capabilities')) return response({ canCreateRoot: false, canCreateUnderAuthorizedParents: false });
    if (url.includes('/asset-types')) return response([{ id: typeId, key: 'well', displayName: 'Well', schemaVersion: 1, isActive: true }]);
    if (url.includes('/assets?')) return response([
      { id: parentId, assetTypeId: typeId, name: 'Pad 7', isActive: true },
      { id: assetId, assetTypeId: typeId, parentAssetId: parentId, name: 'North Well', isActive: true },
    ]);
    return response([]);
  }));
  render(<App />);
  const show = await screen.findByRole('button', { name: 'Show 2 Well assets' });
  expect(screen.getByRole('link', { name: /Asset types/ }).getAttribute('aria-current')).toBe('page');
  show.click();
  await screen.findByRole('searchbox', { name: 'Search assets' });
  expect((screen.getByRole('searchbox', { name: 'Search assets' }) as HTMLInputElement).value).toBe('Well');
  expect(window.location.hash).toBe('#assets');
  expect(within(await screen.findByRole('list', { name: 'Matching assets' })).getByText('Well · Pad 7')).toBeTruthy();
});

it('an Asset type opens its details with readable attributes, and the add form can be cancelled', async () => {
  window.location.hash = '#assets/types';
  const schema = JSON.stringify({ type: 'object', properties: { apiNumber: { type: 'string', title: 'API number', maxLength: 32 } }, required: ['apiNumber'] });
  vi.stubGlobal('fetch', vi.fn(async (url: string) => {
    if (url === '/api/v1/security/me') return response({ userId, identityName: 'FIELD\\link', isActive: true, roles: [], permissions: ['assets.read', 'assets.create'], assetScopeIds: [] });
    if (url.includes('capabilities')) return response({ canCreateRoot: true, canCreateUnderAuthorizedParents: true });
    if (url.includes('/asset-types')) return response([{ id: typeId, key: 'well', displayName: 'Well', schemaVersion: 1, isActive: true, attributeSchemaJson: schema }]);
    return response([]);
  }));
  render(<App />);
  (await screen.findByRole('button', { name: 'Show details of Well' })).click();
  expect(await screen.findByText('API number (apiNumber)')).toBeTruthy();
  expect(screen.getByText('max length 32')).toBeTruthy();
  window.location.hash = '#assets';
  (await screen.findByRole('button', { name: 'Add asset' })).click();
  const cancel = (await screen.findAllByRole('button', { name: 'Cancel' }))[0];
  cancel.click();
  await vi.waitFor(() => expect(screen.queryByRole('button', { name: 'Cancel' })).toBeNull());
});

it('focusing on a root asset shows only that hierarchy and can be undone', async () => {
  window.location.hash = '#assets/' + parentId;
  vi.stubGlobal('fetch', vi.fn(async (url: string) => {
    if (url === '/api/v1/security/me') return response({ userId, identityName: 'FIELD\\link', isActive: true, roles: [], permissions: ['assets.read'], assetScopeIds: [] });
    if (url.includes('capabilities')) return response({ canCreateRoot: false, canCreateUnderAuthorizedParents: false });
    if (url.includes('/asset-types')) return response([{ id: typeId, key: 'well', displayName: 'Well', schemaVersion: 1, isActive: true }]);
    if (url.includes('/assets?')) return response([
      { id: parentId, assetTypeId: typeId, name: 'Pad 7', isActive: true },
      { id: assetId, assetTypeId: typeId, parentAssetId: parentId, name: 'North Well', isActive: true },
      { id: '99999999-9999-4999-8999-999999999999', assetTypeId: typeId, name: 'Other Pad', isActive: true },
    ]);
    return response([]);
  }));
  render(<App />);
  (await screen.findByRole('button', { name: 'Focus on Pad 7 hierarchy' })).click();
  expect(await screen.findByText('Showing only Pad 7 and what is under it')).toBeTruthy();
  expect(screen.queryByRole('button', { name: 'Open Other Pad from the hierarchy' })).toBeNull();
  expect(screen.getByRole('button', { name: 'Open North Well from the hierarchy' })).toBeTruthy();
  screen.getByRole('button', { name: 'Show all assets' }).click();
  expect(await screen.findByRole('button', { name: 'Open Other Pad from the hierarchy' })).toBeTruthy();
});

it('an asset owned by a connection names the connection once and does not repeat it as a location', async () => {
  vi.stubGlobal('fetch', vi.fn(async () => response([])));
  const asset = { id: assetId, assetTypeId: typeId, name: 'North Well', isActive: true };
  render(<AssetDetail asset={asset} assets={[asset]} typeName="Well" canReadRuns={false} canReadRecommendations={false}
    onSelect={() => undefined} onClose={() => undefined} owner={{ connectionId: userId, name: 'ForeSite Production' }} />);
  expect(await screen.findByText(/Owned by connection/)).toBeTruthy();
  expect(screen.queryByText(/Located under|Top-level/)).toBeNull();
});

it('filters the asset tree by connection when more than one connection owns assets', async () => {
  window.location.hash = '#assets';
  const c1 = 'cccccccc-cccc-4ccc-8ccc-ccccccccccc1';
  const c2 = 'cccccccc-cccc-4ccc-8ccc-ccccccccccc2';
  vi.stubGlobal('fetch', vi.fn(async (url: string) => {
    if (url === '/api/v1/security/me') return response({ userId, identityName: 'FIELD\\link', isActive: true, roles: [], permissions: ['assets.read'], assetScopeIds: [] });
    if (url.includes('capabilities')) return response({ canCreateRoot: false, canCreateUnderAuthorizedParents: false });
    if (url.includes('/asset-types')) return response([{ id: typeId, key: 'well', displayName: 'Well', schemaVersion: 1, isActive: true }]);
    if (url.includes('/assets/owners')) return response([
      { connectionId: c1, connectionName: 'North field', assetCount: 1 },
      { connectionId: c2, connectionName: 'South field', assetCount: 1 },
    ]);
    if (url.includes('/assets?')) return response([
      { id: parentId, assetTypeId: typeId, name: 'Alpha', isActive: true, ownerConnectionId: c1 },
      { id: assetId, assetTypeId: typeId, name: 'Beta', isActive: true, ownerConnectionId: c2 },
    ]);
    return response([]);
  }));
  render(<App />);
  const tree = await screen.findByRole('navigation', { name: 'Asset hierarchy' });
  expect(within(tree).getByText('Alpha')).toBeTruthy();
  expect(within(tree).getByText('Beta')).toBeTruthy();
  fireEvent.click(screen.getByRole('button', { name: 'Filters' }));
  fireEvent.change(screen.getByLabelText('Connection'), { target: { value: c1 } });
  const filtered = await screen.findByRole('navigation', { name: 'Asset hierarchy' });
  expect(within(filtered).getByText('Alpha')).toBeTruthy();
  expect(within(filtered).queryByText('Beta')).toBeNull();
});
