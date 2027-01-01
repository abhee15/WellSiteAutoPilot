import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { ConnectionsPage } from '../../src/views/ConnectionsPage';
import { UnsavedChangesPrompt } from '../../src/components/UnsavedChangesPrompt';
import * as api from '../../src/views/connections';
import type { Adapter, Connection } from '../../src/views/connections';

vi.mock('../../src/views/connections', async importOriginal => ({
  ...await importOriginal<typeof import('../../src/views/connections')>(),
  loadConnections: vi.fn(), loadAdapters: vi.fn(), createConnection: vi.fn(), updateConnection: vi.fn(),
  setConnectionEnabled: vi.fn(), testConnection: vi.fn(), deleteConnection: vi.fn(), discoverConnection: vi.fn(),
  previewImport: vi.fn(), importFromConnection: vi.fn(), searchDiscovered: vi.fn(), loadSuggestions: vi.fn(),
}));

const snapshotId = '11111111-1111-4111-8111-111111111111';
const adapter: Adapter = {
  key: 'simulator', displayName: 'Provider Simulator', description: 'A built-in simulated provider.',
  settingsVersion: 1, capabilities: ['Current engineering data'], canDiscover: false, groupingFields: [], assetNoun: { singular: 'well', plural: 'wells' },
  fields: [{ key: 'baseUrl', label: 'Simulator address', helpText: 'Where it listens.', kind: 'Url', required: true, maxLength: 256 }],
};
const saved = (extra: Partial<Connection> = {}): Connection => ({
  id: '00000000-0000-4000-8000-000000000001', name: 'Field simulator', adapterKey: 'simulator', settingsVersion: 1,
  settings: { baseUrl: 'http://127.0.0.1:5091' }, isEnabled: true, revision: 1,
  createdAtUtc: '2026-10-20T10:00:00Z', updatedAtUtc: '2026-10-20T10:00:00Z', lastTest: null, lastTestIsCurrent: false, hasImports: false, ...extra,
});

beforeEach(() => {
  vi.resetAllMocks();
  window.location.hash = '#connections';
  vi.mocked(api.loadAdapters).mockResolvedValue([adapter]);
});
afterEach(cleanup);

describe('Connections page', () => {
  it('restores the Adapters tab from the URL after a refresh and supports browser navigation', async () => {
    vi.mocked(api.loadConnections).mockResolvedValue([]);
    window.location.hash = '#connections/adapters';
    const page = render(<ConnectionsPage canManage />);
    expect(screen.getByRole('tab', { name: 'Adapters' }).getAttribute('aria-selected')).toBe('true');
    page.unmount();
    render(<ConnectionsPage canManage />);
    expect(screen.getByRole('tab', { name: 'Adapters' }).getAttribute('aria-selected')).toBe('true');
    await userEvent.click(screen.getByRole('tab', { name: 'Connections' }));
    await waitFor(() => expect(window.location.hash).toBe('#connections'));
    expect(screen.getByRole('tab', { name: 'Connections' }).getAttribute('aria-selected')).toBe('true');
    window.location.hash = '#connections/adapters';
    await waitFor(() => expect(screen.getByRole('tab', { name: 'Adapters' }).getAttribute('aria-selected')).toBe('true'));
  });

  it('puts the list and the details in the shared panes, so each scrolls on its own and the page does not', async () => {
    vi.mocked(api.loadConnections).mockResolvedValue([saved()]);
    render(<ConnectionsPage canManage />);
    await screen.findByText('Field simulator');
    const panes = document.querySelector('.split-panes');
    expect(panes?.querySelector(':scope > .split-browse')).toBeTruthy();
    expect(panes?.querySelector(':scope > .split-selected')).toBeTruthy();
  });

  it('lists connections with their state and opens one', async () => {
    vi.mocked(api.loadConnections).mockResolvedValue([saved()]);
    render(<ConnectionsPage canManage />);
    await screen.findByText('Field simulator');
    expect(screen.getByText('Not tested')).toBeTruthy();
    await userEvent.click(screen.getByText('Field simulator'));
    expect((await screen.findByLabelText(/^Simulator address/) as HTMLInputElement).value).toBe('http://127.0.0.1:5091');
    expect(screen.getByText(/system cannot be changed/i)).toBeTruthy();
    // The connection links to its adapter's description, which the address keeps.
    const about = screen.getByRole('link', { name: 'About Provider Simulator' });
    expect(about.getAttribute('href')).toBe('#connections/adapters%3Asimulator');
    window.location.hash = about.getAttribute('href')!;
    await waitFor(() => expect(screen.getByRole('tab', { name: 'Adapters' }).getAttribute('aria-selected')).toBe('true'));
  });

  it('creates a connection from the fields the adapter declares', async () => {
    vi.mocked(api.loadConnections).mockResolvedValue([]);
    vi.mocked(api.createConnection).mockResolvedValue(saved());
    render(<ConnectionsPage canManage />);
    await screen.findByText('There are no connections yet.');
    await userEvent.click(screen.getByText('New connection'));
    await userEvent.type(await screen.findByLabelText(/^Name/), 'Field simulator');
    await userEvent.selectOptions(screen.getByLabelText('System'), 'simulator');
    await userEvent.type(screen.getByLabelText(/^Simulator address/), 'http://127.0.0.1:5091');
    await userEvent.click(screen.getByText('Create connection'));
    await waitFor(() => expect(api.createConnection).toHaveBeenCalledTimes(1));
    const [chosen, draft] = vi.mocked(api.createConnection).mock.calls[0];
    expect(chosen.key).toBe('simulator');
    expect(draft).toEqual({ name: 'Field simulator', settings: { baseUrl: 'http://127.0.0.1:5091' } });
  });

  it('says so when the name is taken or the settings are refused', async () => {
    vi.mocked(api.loadConnections).mockResolvedValue([saved()]);
    vi.mocked(api.updateConnection)
      .mockRejectedValueOnce(new api.ConnectionsError('nameTaken'))
      .mockRejectedValueOnce(new api.ConnectionsError('invalidSettings', 'baseUrl: Enter a full http or https address.'));
    render(<ConnectionsPage canManage />);
    await userEvent.click(await screen.findByText('Field simulator'));
    const name = await screen.findByLabelText(/^Name/);
    await userEvent.type(name, ' 2');
    await userEvent.click(screen.getByText('Save'));
    expect((await screen.findByRole('alert')).textContent).toBe('Another connection already uses that name.');
    await userEvent.click(screen.getByText('Save'));
    await waitFor(() => expect(screen.getByRole('alert').textContent).toContain('Enter a full http or https address.'));
  });

  it('tests only saved settings and shows the outcome, the account used and when it is out of date', async () => {
    const tested = saved({
      revision: 1, lastTestIsCurrent: true,
      lastTest: { outcome: 'Healthy', message: 'The simulator answered.', actingAs: 'NT AUTHORITY\\LOCAL SERVICE',
        testedAtUtc: '2026-10-20T10:05:00Z', testedRevision: 1 },
    });
    vi.mocked(api.loadConnections).mockResolvedValue([saved()]);
    vi.mocked(api.testConnection).mockResolvedValue(tested);
    render(<ConnectionsPage canManage />);
    await userEvent.click(await screen.findByText('Field simulator'));
    const test = (await screen.findByText('Test connection')).closest('button') as HTMLButtonElement;
    await userEvent.type(screen.getByLabelText(/^Name/), 'x');
    expect(test.disabled).toBe(true);
    expect(screen.getByText('Save your changes before testing.')).toBeTruthy();
    await userEvent.clear(screen.getByLabelText(/^Name/));
    await userEvent.type(screen.getByLabelText(/^Name/), 'Field simulator');
    expect(test.disabled).toBe(false);
    await userEvent.click(test);
    expect(await screen.findByText(/Reached as NT AUTHORITY/)).toBeTruthy();
    expect(screen.getByText('The simulator answered.')).toBeTruthy();
  });

  it('does not offer a test for a disabled connection', async () => {
    vi.mocked(api.loadConnections).mockResolvedValue([saved({ isEnabled: false })]);
    render(<ConnectionsPage canManage />);
    await userEvent.click(await screen.findByText('Field simulator'));
    expect(((await screen.findByText('Test connection')).closest('button') as HTMLButtonElement).disabled).toBe(true);
    expect(screen.getAllByText('Disabled').length).toBeGreaterThan(0);
    expect(screen.getByText('Enable')).toBeTruthy();
  });

  it('groups actions by purpose and lets unsaved edits be discarded', async () => {
    vi.mocked(api.loadConnections).mockResolvedValue([saved()]);
    render(<ConnectionsPage canManage />);
    await userEvent.click(await screen.findByText('Field simulator'));
    const name = await screen.findByLabelText(/^Name/) as HTMLInputElement;
    expect(screen.queryByText('Discard changes')).toBeNull();
    const checks = screen.getByRole('group', { name: 'Check this connection' });
    expect(checks.textContent).toContain('Test connection');
    const manage = screen.getByRole('region', { name: 'Manage connection' });
    expect(manage.textContent).toContain('Disable');
    expect(manage.textContent).toContain('Delete');
    await userEvent.type(name, ' 2');
    expect(name.value).toBe('Field simulator 2');
    expect(checks.textContent).toContain('Save your changes before testing.');
    await userEvent.click(screen.getByText('Discard changes'));
    expect(name.value).toBe('Field simulator');
    expect(screen.queryByText('Discard changes')).toBeNull();
  });

  it('asks before deleting', async () => {
    vi.mocked(api.loadConnections).mockResolvedValueOnce([saved()]).mockResolvedValue([]);
    vi.mocked(api.deleteConnection).mockResolvedValue();
    render(<ConnectionsPage canManage />);
    await userEvent.click(await screen.findByText('Field simulator'));
    await userEvent.click(await screen.findByText('Delete'));
    expect(api.deleteConnection).not.toHaveBeenCalled();
    await userEvent.click(screen.getByText('Yes, delete'));
    await waitFor(() => expect(api.deleteConnection).toHaveBeenCalledTimes(1));
  });

  it('asks before another connection replaces an edit in progress, and not for a clean form', async () => {
    vi.mocked(api.loadConnections).mockResolvedValue([saved(), saved({ id: 'other', name: 'Second simulator' })]);
    render(<><UnsavedChangesPrompt /><ConnectionsPage canManage /></>);
    await userEvent.click(await screen.findByText('Field simulator'));
    await userEvent.click(await screen.findByText('Second simulator'));
    expect((await screen.findByLabelText(/^Name/) as HTMLInputElement).value).toBe('Second simulator');
    await userEvent.type(screen.getByLabelText(/^Name/), ' edited');
    await userEvent.click(screen.getByText('Field simulator'));
    expect(screen.getByRole('heading', { name: 'Leave without saving?' }).textContent).toBeTruthy();
    expect((screen.getByLabelText(/^Name/) as HTMLInputElement).value).toBe('Second simulator edited');
  });

  it('moves focus to the delete question, and back to Delete when kept', async () => {
    vi.mocked(api.loadConnections).mockResolvedValue([saved()]);
    render(<ConnectionsPage canManage />);
    await userEvent.click(await screen.findByText('Field simulator'));
    await userEvent.click(await screen.findByRole('button', { name: 'Delete' }));
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(document.activeElement).toBe(screen.getByRole('heading', { name: 'Delete this connection?' }));
    await userEvent.click(screen.getByRole('button', { name: 'Keep' }));
    expect(screen.queryByRole('heading', { name: 'Delete this connection?' })).toBeNull();
    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Delete' })));
  });

  it('is read only without the manage permission', async () => {
    vi.mocked(api.loadConnections).mockResolvedValue([saved()]);
    render(<ConnectionsPage canManage={false} />);
    await userEvent.click(await screen.findByText('Field simulator'));
    expect((await screen.findByLabelText(/^Name/) as HTMLInputElement).disabled).toBe(true);
    expect(screen.queryByText('New connection')).toBeNull();
    expect(screen.queryByText('Save')).toBeNull();
    expect(screen.queryByText('Delete')).toBeNull();
    expect(screen.getByText('You can view connections but not change them.')).toBeTruthy();
  });

  it('says why the details are read only inside the details, never at the card edge', async () => {
    vi.mocked(api.loadConnections).mockResolvedValue([saved()]);
    render(<ConnectionsPage canManage={false} />);
    const details = await screen.findByRole('region', { name: 'Connection details' });
    // Nothing chosen: the note is the empty state's hint, centred with it.
    expect(within(details).getByText('You can view connections but not change them.').closest('.empty-state')).toBeTruthy();
    await userEvent.click(await screen.findByText('Field simulator'));
    // A connection open: the note takes Save's place in the form, inside its padding.
    await waitFor(() => expect(within(details).getByText('You can view connections but not change them.').closest('form')).toBeTruthy());
    expect(within(details).getAllByText('You can view connections but not change them.')).toHaveLength(1);
  });

  describe('required settings', () => {
    const withOptional: Adapter = {
      ...adapter,
      fields: [...adapter.fields,
        { key: 'filter', label: 'Facility filter', helpText: 'Optional.', kind: 'Text', required: false, maxLength: 64 }],
    };

    it('are locked, with the reason, once assets were imported', async () => {
      vi.mocked(api.loadAdapters).mockResolvedValue([withOptional]);
      vi.mocked(api.loadConnections).mockResolvedValue([saved({ hasImports: true })]);
      render(<ConnectionsPage canManage />);
      await userEvent.click(await screen.findByText('Field simulator'));
      const address = await screen.findByLabelText(/^Simulator address/) as HTMLInputElement;
      expect(address.readOnly).toBe(true);
      expect(address.value).toBe('http://127.0.0.1:5091');
      const reason = screen.getByText('Settings marked required are locked because assets were imported from this connection.');
      expect(address.getAttribute('aria-describedby')).toContain(reason.id);
      await userEvent.type(address, 'x');
      expect(address.value).toBe('http://127.0.0.1:5091');
      expect((screen.getByText('Save').closest('button') as HTMLButtonElement).disabled).toBe(true);
    });

    it('stay editable, with no lock message, before anything is imported', async () => {
      vi.mocked(api.loadAdapters).mockResolvedValue([withOptional]);
      vi.mocked(api.loadConnections).mockResolvedValue([saved({ hasImports: false })]);
      render(<ConnectionsPage canManage />);
      await userEvent.click(await screen.findByText('Field simulator'));
      const address = await screen.findByLabelText(/^Simulator address/) as HTMLInputElement;
      expect(address.readOnly).toBe(false);
      await userEvent.type(address, '/x');
      expect(address.value).toBe('http://127.0.0.1:5091/x');
    });

    it('lock only the required settings: the name and optional settings can still be changed', async () => {
      vi.mocked(api.loadAdapters).mockResolvedValue([withOptional]);
      vi.mocked(api.loadConnections).mockResolvedValue([saved({ hasImports: true })]);
      render(<ConnectionsPage canManage />);
      await userEvent.click(await screen.findByText('Field simulator'));
      const filter = await screen.findByLabelText(/^Facility filter/) as HTMLInputElement;
      const name = screen.getByLabelText(/^Name/) as HTMLInputElement;
      expect(filter.readOnly).toBe(false);
      expect(name.readOnly).toBe(false);
      await userEvent.type(filter, 'RPOC*');
      expect(filter.value).toBe('RPOC*');
      expect((screen.getByText('Save').closest('button') as HTMLButtonElement).disabled).toBe(false);
    });
  });

  it('keeps existing connections visible when the adapter list cannot be loaded', async () => {
    vi.mocked(api.loadConnections).mockResolvedValue([saved()]);
    vi.mocked(api.loadAdapters).mockRejectedValue(new api.ConnectionsError('gatewayUnavailable'));
    render(<ConnectionsPage canManage />);
    await screen.findByText('Field simulator');
    expect(screen.getByText(/could not be loaded, so new connections cannot be created/)).toBeTruthy();
    expect((screen.getByText('New connection').closest('button') as HTMLButtonElement).disabled).toBe(true);
  });

  it('shows when the found list is kept until and warns when settings changed after looking', async () => {
    const finder: Adapter = { ...adapter, key: 'foresite', displayName: 'ForeSite', canDiscover: true };
    vi.mocked(api.loadAdapters).mockResolvedValue([finder]);
    vi.mocked(api.loadConnections).mockResolvedValue([saved({ adapterKey: 'foresite' })]);
    vi.mocked(api.discoverConnection).mockResolvedValue({
      complete: true, actingAs: null, warnings: [], totalCount: 1, snapshotId, expiresAtUtc: '2026-10-21T10:15:00Z',
      facets: [], items: [{ externalId: '1', displayName: 'Alpha 1', kind: 'foresite.well', metadata: {} }],
    });
    render(<ConnectionsPage canManage />);
    await userEvent.click(await screen.findByText('Field simulator'));
    await userEvent.click(await screen.findByText('Discover'));
    await screen.findByText('Alpha 1');
    expect(screen.getByText(/This list is kept until/)).toBeTruthy();
    expect(screen.getByText('Step 1 of 2 · Discover')).toBeTruthy();
    expect(screen.queryByText(/You have unsaved changes\. This list was read/)).toBeNull();
    await userEvent.type(screen.getByLabelText(/^Name/), ' 2');
    expect(screen.getByText(/You have unsaved changes\. This list was read/)).toBeTruthy();
  });

  it('finds what a connection holds, searchable, and says who it looked as', async () => {
    const finder: Adapter = { ...adapter, key: 'foresite', displayName: 'ForeSite', canDiscover: true,
      groupingFields: [{ key: 'wellType', label: 'Well type' }] };
    vi.mocked(api.loadAdapters).mockResolvedValue([finder]);
    vi.mocked(api.loadConnections).mockResolvedValue([saved({ adapterKey: 'foresite' })]);
    vi.mocked(api.discoverConnection).mockResolvedValue({
      complete: true, actingAs: 'CORP\\svc-wsa', warnings: ['Asset names were not available.'],
      totalCount: 2, snapshotId, expiresAtUtc: '2026-10-21T10:15:00Z',
      facets: [{ key: 'wellType', label: 'Well type', hasMore: false, values: [{ value: 'ESP', count: 1 }, { value: 'RRL', count: 1 }] }],
      items: [
        { externalId: '1', displayName: 'Alpha 1', kind: 'foresite.well', metadata: { wellType: 'RRL', field: 'Alpha' } },
        { externalId: '2', displayName: 'Bravo 1', kind: 'foresite.well', metadata: { wellType: 'ESP', field: 'Bravo' } },
      ],
    });
    render(<ConnectionsPage canManage />);
    await userEvent.click(await screen.findByText('Field simulator'));
    await userEvent.click(await screen.findByText('Discover'));
    await screen.findByText('Wells discovered');
    expect(screen.getByText('Alpha 1')).toBeTruthy();
    expect(screen.getByText('Asset names were not available.')).toBeTruthy();
    expect(screen.getByText(/Found as CORP/)).toBeTruthy();
    expect(screen.queryByText(/list is incomplete/)).toBeNull();
    vi.mocked(api.searchDiscovered).mockResolvedValue({
      matchCount: 1, items: [{ externalId: '2', displayName: 'Bravo 1', kind: 'foresite.well', metadata: { wellType: 'ESP', field: 'Bravo' } }],
    });
    await userEvent.type(screen.getByLabelText('Search what was found'), 'esp');
    await userEvent.click(screen.getByRole('button', { name: 'Apply filters' }));
    await screen.findByText('Showing 1–1 of 1 matching well.');
    expect(vi.mocked(api.searchDiscovered).mock.calls[0][1]).toEqual({ snapshotId, query: 'esp', facets: {} });
    expect(screen.queryByText('Alpha 1')).toBeNull();
    expect(screen.getByText('Bravo 1')).toBeTruthy();
  });

  it('shows how many were found, narrows by a fact value, and imports only the chosen part', async () => {
    const finder: Adapter = { ...adapter, key: 'foresite', displayName: 'ForeSite', canDiscover: true,
      groupingFields: [{ key: 'wellType', label: 'Well type' }] };
    vi.mocked(api.loadAdapters).mockResolvedValue([finder]);
    vi.mocked(api.loadConnections).mockResolvedValue([saved({ adapterKey: 'foresite' })]);
    vi.mocked(api.discoverConnection).mockResolvedValue({
      complete: true, actingAs: 'CORP\\svc', warnings: [], totalCount: 12000, snapshotId, expiresAtUtc: '2026-10-21T10:15:00Z',
      facets: [{ key: 'wellType', label: 'Well type', hasMore: false, values: [{ value: 'ESP', count: 4000 }, { value: 'RRL', count: 8000 }] }],
      items: [{ externalId: '1', displayName: 'Alpha 1', kind: 'foresite.well', metadata: { wellType: 'RRL' } }],
    });
    vi.mocked(api.searchDiscovered).mockResolvedValue({ matchCount: 4000, items: [{ externalId: '2', displayName: 'ESP well', kind: 'foresite.well', metadata: { wellType: 'ESP' } }] });
    vi.mocked(api.previewImport).mockResolvedValue({
      fingerprint: 'F', levels: [], objectCount: 4000, groupCount: 0, fallbackObjectCount: 0, rootObjectCount: 4000, groups: [],
      warnings: [], conflicts: [], typesToCreate: [], canImport: true, actingAs: null, alreadyImported: 0,
    });
    render(<ConnectionsPage canManage />);
    await userEvent.click(await screen.findByText('Field simulator'));
    await userEvent.click(await screen.findByText('Discover'));
    await screen.findByText('Wells discovered');
    expect(screen.getByText('Showing 1–1 of 12000 matching wells.')).toBeTruthy();
    expect(screen.getByText('Everything found (12000) is selected for import.')).toBeTruthy();
    await userEvent.click(screen.getByRole('button', { name: 'Filters' }));
    await userEvent.click(screen.getByText('Well type', { selector: 'summary' }));
    await userEvent.click(screen.getByRole('checkbox', { name: 'ESP (4000)' }));
    expect(api.searchDiscovered).not.toHaveBeenCalled();
    await userEvent.click(screen.getByRole('button', { name: 'Apply filters' }));
    await screen.findByText('Showing 1–1 of 4000 matching wells.');
    expect(vi.mocked(api.searchDiscovered).mock.calls[0][1]).toEqual({ snapshotId, query: '', facets: { wellType: ['ESP'] } });
    expect(screen.getByText('4000 of the 12000 found are selected for import.')).toBeTruthy();
    await userEvent.click(screen.getByRole('button', { name: 'Review import' }));
    await waitFor(() => expect(api.previewImport).toHaveBeenCalled());
    expect(vi.mocked(api.previewImport).mock.calls[0][2]).toEqual({ snapshotId, query: '', facets: { wellType: ['ESP'] } });
    // Choosing something else makes the review stale, so it is not left on screen.
    await screen.findByLabelText('Import review');
    await userEvent.click(screen.getByRole('checkbox', { name: 'RRL (8000)' }));
    await waitFor(() => expect(screen.queryByLabelText('Import review')).toBeNull());
  });

  it('says to find again when the kept list has expired', async () => {
    const finder: Adapter = { ...adapter, key: 'foresite', displayName: 'ForeSite', canDiscover: true,
      groupingFields: [{ key: 'wellType', label: 'Well type' }] };
    vi.mocked(api.loadAdapters).mockResolvedValue([finder]);
    vi.mocked(api.loadConnections).mockResolvedValue([saved({ adapterKey: 'foresite' })]);
    vi.mocked(api.discoverConnection).mockResolvedValue({
      complete: true, actingAs: null, warnings: [], totalCount: 2, snapshotId, expiresAtUtc: '2026-10-21T10:15:00Z',
      facets: [], items: [{ externalId: '1', displayName: 'Alpha 1', kind: 'foresite.well', metadata: {} },
        { externalId: '2', displayName: 'Bravo 1', kind: 'foresite.well', metadata: {} }],
    });
    vi.mocked(api.searchDiscovered).mockRejectedValue(new api.ConnectionsError('snapshotExpired'));
    render(<ConnectionsPage canManage />);
    await userEvent.click(await screen.findByText('Field simulator'));
    await userEvent.click(await screen.findByText('Discover'));
    await userEvent.type(await screen.findByLabelText('Search what was found'), 'x');
    await userEvent.click(screen.getByRole('button', { name: 'Apply filters' }));
    expect((await screen.findByRole('alert')).textContent).toMatch(/expired/);
  });

  it('never presents an incomplete answer as "nothing there"', async () => {
    const finder: Adapter = { ...adapter, canDiscover: true };
    vi.mocked(api.loadAdapters).mockResolvedValue([finder]);
    vi.mocked(api.loadConnections).mockResolvedValue([saved()]);
    vi.mocked(api.discoverConnection).mockResolvedValue({
      complete: false, actingAs: null, warnings: ['The system could not be reached.'], items: [],
      totalCount: 0, snapshotId, facets: [], expiresAtUtc: '2026-10-21T10:15:00Z',
    });
    render(<ConnectionsPage canManage />);
    await userEvent.click(await screen.findByText('Field simulator'));
    await userEvent.click(await screen.findByText('Discover'));
    expect((await screen.findByRole('alert')).textContent).toMatch(/incomplete/);
    expect(screen.getByText('The system could not be reached.')).toBeTruthy();
    expect(screen.queryByText('Nothing was found.')).toBeNull();
  });

  it('offers Find only when the system can list what it holds', async () => {
    vi.mocked(api.loadConnections).mockResolvedValue([saved()]);
    render(<ConnectionsPage canManage />);
    await userEvent.click(await screen.findByText('Field simulator'));
    await screen.findByLabelText(/^Name/);
    expect(screen.queryByText('Discover')).toBeNull();
  });

  const importer: Adapter = {
    ...adapter, key: 'foresite', displayName: 'ForeSite', canDiscover: true,
    groupingFields: [{ key: 'assetName', label: 'ForeSite asset' }, { key: 'wellType', label: 'Well type' }],
  };
  const preview = (extra: Partial<api.ImportPreview> = {}): api.ImportPreview => ({
    fingerprint: 'ABC', levels: ['assetName'], objectCount: 3, groupCount: 2, fallbackObjectCount: 1, rootObjectCount: 0,
    warnings: [], conflicts: [], typesToCreate: ['well', 'group'], canImport: true, actingAs: 'CORP\\svc', alreadyImported: 0,
    groups: [
      { name: 'North', isFallback: false, objectCount: 2, sampleNames: ['Alpha 1', 'Alpha 2'], children: [] },
      { name: 'Unassigned', isFallback: true, objectCount: 1, sampleNames: ['Orphan'], children: [] },
    ], ...extra,
  });
  const openImporter = async () => {
    vi.mocked(api.loadAdapters).mockResolvedValue([importer]);
    vi.mocked(api.loadConnections).mockResolvedValue([saved({ adapterKey: 'foresite' })]);
    render(<ConnectionsPage canManage />);
    await userEvent.click(await screen.findByText('Field simulator'));
    expect(screen.queryByText('Import into assets')).toBeNull();
    vi.mocked(api.discoverConnection).mockResolvedValue({ complete: true, actingAs: null, warnings: [], totalCount: 3,
      snapshotId, expiresAtUtc: '2026-10-21T10:15:00Z', facets: [], items: [
        { externalId: '1', displayName: 'Sample well', kind: 'foresite.well', metadata: {} }] });
    await userEvent.click(screen.getByText('Discover'));
    await screen.findByText('Wells discovered');
    await userEvent.click(screen.getByText('Flat wells'));
    await userEvent.click(screen.getByText('Customize grouping levels'));
  };

  it('reviews the grouped tree before anything is created, then imports exactly what was reviewed', async () => {
    vi.mocked(api.previewImport).mockResolvedValue(preview());
    vi.mocked(api.importFromConnection).mockResolvedValue({
      wellsCreated: 3, groupsCreated: 2, groupsReused: 1, alreadyImported: 0, typesCreated: ['well', 'group'],
    });
    await openImporter();
    await userEvent.selectOptions(screen.getByLabelText('Add a grouping level'), 'assetName');
    await userEvent.click(screen.getByText('Add level'));
    await userEvent.click(screen.getByText('Review import'));
    await screen.findByText('3 wells to import · 2 groups to create or reuse.');
    expect(vi.mocked(api.previewImport).mock.calls[0][1]).toEqual(['assetName']);
    expect(screen.getByText('North')).toBeTruthy();
    expect(screen.getByText(/Unassigned \(no value\)/)).toBeTruthy();
    expect(screen.getByText(/asset types will be created first: well, group/)).toBeTruthy();
    expect(api.importFromConnection).not.toHaveBeenCalled();
    await userEvent.click(screen.getByText('Import 3 wells'));
    expect(api.importFromConnection).not.toHaveBeenCalled();
    await userEvent.click(screen.getByText('Yes, import'));
    await screen.findByText('Imported 3 wells and created 2 groups.');
    expect(vi.mocked(api.importFromConnection).mock.calls[0].slice(1)).toEqual([['assetName'], 'ABC', { snapshotId, query: '', facets: {} }]);
    expect(screen.getByText('1 group already existed and was reused.')).toBeTruthy();
    expect(screen.queryByText('3 wells to import · 2 groups to create or reuse.')).toBeNull();
  });

  it('drops a reviewed plan when the grouping changes and when the source moved on', async () => {
    vi.mocked(api.previewImport).mockResolvedValue(preview());
    vi.mocked(api.importFromConnection).mockRejectedValue(new api.ConnectionsError('planChanged'));
    await openImporter();
    await userEvent.click(screen.getByText('Review import'));
    await screen.findByText('3 wells to import · 2 groups to create or reuse.');
    await userEvent.selectOptions(screen.getByLabelText('Add a grouping level'), 'wellType');
    await userEvent.click(screen.getByText('Add level'));
    expect(screen.queryByText('3 wells to import · 2 groups to create or reuse.')).toBeNull();
    await userEvent.click(screen.getByText('Review import'));
    await userEvent.click(await screen.findByText('Import 3 wells'));
    await userEvent.click(screen.getByText('Yes, import'));
    expect((await screen.findByRole('alert')).textContent).toMatch(/has changed since you reviewed it/);
    expect(screen.queryByText('3 wells to import · 2 groups to create or reuse.')).toBeNull();
  });

  it('will not import while there are conflicts, and says why a scoped manager is refused', async () => {
    vi.mocked(api.previewImport).mockResolvedValueOnce(preview({ canImport: false, conflicts: ['The existing asset type “well” does not accept the values for 1.'] }))
      .mockRejectedValueOnce(new api.ConnectionsError('needsAllAssets'));
    await openImporter();
    await userEvent.click(screen.getByText('Review import'));
    expect((await screen.findByText(/does not accept the values/)).closest('[role="alert"]')).not.toBeNull();
    expect((screen.getByText('Import 3 wells').closest('button') as HTMLButtonElement).disabled).toBe(true);
    await userEvent.click(screen.getByText('Review import'));
    await waitFor(() => expect(screen.getByRole('alert').textContent).toMatch(/permission to manage all assets/));
    expect(screen.queryByText('Import 3 wells')).toBeNull();
  });

  it('reorders and removes grouping levels', async () => {
    vi.mocked(api.previewImport).mockResolvedValue(preview());
    await openImporter();
    await userEvent.selectOptions(screen.getByLabelText('Add a grouping level'), 'assetName');
    await userEvent.click(screen.getByText('Add level'));
    await userEvent.selectOptions(screen.getByLabelText('Add a grouping level'), 'wellType');
    await userEvent.click(screen.getByText('Add level'));
    await userEvent.click(screen.getByLabelText('Move Well type up'));
    await userEvent.click(screen.getByText('Review import'));
    await waitFor(() => expect(api.previewImport).toHaveBeenCalled());
    expect(vi.mocked(api.previewImport).mock.calls[0][1]).toEqual(['wellType', 'assetName']);
    await userEvent.click(screen.getByLabelText('Remove ForeSite asset'));
    expect(screen.getByText('Level 1: Well type')).toBeTruthy();
  });

  it('offers no import to someone who cannot manage connections or when the connection is disabled', async () => {
    vi.mocked(api.loadAdapters).mockResolvedValue([importer]);
    vi.mocked(api.loadConnections).mockResolvedValue([saved({ adapterKey: 'foresite', isEnabled: false })]);
    render(<ConnectionsPage canManage />);
    await userEvent.click(await screen.findByText('Field simulator'));
    await screen.findByLabelText(/^Name/);
    expect(screen.queryByText('Import into assets')).toBeNull();
  });
});

it('shows inventory and hierarchy only after Discover and clears them when rediscovery fails or the Connection changes', async () => {
  const discoverable: Adapter = { ...adapter, canDiscover: true, groupingFields: [{ key: 'wellType', label: 'Well type' }] };
  vi.mocked(api.loadAdapters).mockResolvedValue([discoverable]);
  vi.mocked(api.loadConnections).mockResolvedValue([saved(), saved({ id: '00000000-0000-4000-8000-000000000002', name: 'Other Connection' })]);
  vi.mocked(api.discoverConnection).mockResolvedValueOnce({ complete: true, actingAs: null, warnings: [], totalCount: 1,
    snapshotId, expiresAtUtc: '2026-10-22T10:15:00Z', facets: [], items: [{ kind: 'well', externalId: '1', displayName: 'Discovered well', metadata: {} }] });
  render(<ConnectionsPage canManage />); const user = userEvent.setup();
  await user.click(await screen.findByText('Field simulator'));
  expect(screen.queryByText('Discovered wells')).toBeNull();
  expect(screen.queryByText('Import into assets')).toBeNull();
  expect(api.discoverConnection).not.toHaveBeenCalled();
  await user.click(screen.getByRole('button', { name: 'Discover', exact: true }));
  await screen.findByText('Discovered well');
  expect(screen.getByText('Import into assets')).toBeTruthy();
  let fail!: (reason: Error) => void;
  vi.mocked(api.discoverConnection).mockImplementationOnce(() => new Promise((_resolve, reject) => { fail = reject; }));
  await user.click(screen.getByRole('button', { name: 'Discover', exact: true }));
  expect(screen.queryByText('Discovered well')).toBeNull();
  expect(screen.queryByText('Import into assets')).toBeNull();
  fail(new api.ConnectionsError('gatewayUnavailable'));
  await screen.findByRole('alert');
  expect(screen.queryByText('Import into assets')).toBeNull();
  await user.click(screen.getByText('Other Connection'));
  expect(screen.queryByText('Discovered wells')).toBeNull();
  expect(screen.queryByText('Import into assets')).toBeNull();
  expect(api.discoverConnection).toHaveBeenCalledTimes(2);
});

it('offers the values the server already knows for a setting, and still accepts any other value', async () => {
  const cygnet: Adapter = {
    ...adapter, key: 'cygnet', displayName: 'CygNet',
    fields: [{ key: 'domain', label: 'Domain', helpText: 'The CygNet domain number.', kind: 'WholeNumber', required: true, maxLength: 5, hasSuggestions: true }],
  };
  vi.mocked(api.loadAdapters).mockResolvedValue([cygnet]);
  vi.mocked(api.loadConnections).mockResolvedValue([]);
  vi.mocked(api.loadSuggestions).mockResolvedValue([{ value: '27212', label: '27212 (known to this server)' }]);
  render(<ConnectionsPage canManage />);
  await userEvent.click(await screen.findByText('New connection'));
  await userEvent.selectOptions(screen.getByLabelText('System'), 'cygnet');
  const input = await screen.findByLabelText(/^Domain/) as HTMLInputElement;
  await waitFor(() => expect(input.getAttribute('list')).toBeTruthy());
  const options = document.getElementById(input.getAttribute('list')!)!.querySelectorAll('option');
  expect(Array.from(options).map(option => option.value)).toEqual(['27212']);
  expect(api.loadSuggestions).toHaveBeenCalledWith('cygnet', 'domain', expect.anything());
  await userEvent.type(input, '22567');
  expect(input.value).toBe('22567');
});
