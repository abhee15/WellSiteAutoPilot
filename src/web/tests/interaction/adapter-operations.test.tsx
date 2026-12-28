import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { AdapterOperationsResponse, AdapterOperationResponse } from '../../src/api/generated/v1/types.gen';
import { AdaptersPanel } from '../../src/views/AdaptersPanel';
import { readAs, readingRows } from '../../src/views/AdapterReadings';
import { declarableSources } from '../../src/views/AuthoringInputCard';
import { loadAdapterOperations } from '../../src/views/adapterOperations';
import { ConnectionsError } from '../../src/views/connections';
import { accessibilityViolations } from './axe';

vi.mock('../../src/views/adapterOperations', async original => ({ ...await original<typeof import('../../src/views/adapterOperations')>(),
  loadAdapterOperations: vi.fn() }));
const limits = { maximumQuantities: 1, maximumValueBytes: 65536, maximumReplyBytes: 262144, timeoutSeconds: 6 };
const operation = (key: string, name: string, capabilityId = 'engineering.current'): AdapterOperationResponse => ({
  key, displayName: name, description: 'Bounded read', capability: 'CurrentData', capabilityId,
  contractVersion: '1.0', effect: 'ReadOnly', quantity: name, resourceKind: 'foresite.well', limits,
});
const history = (current: AdapterOperationResponse, key: string): AdapterOperationResponse => ({ ...current, key,
  capability: 'HistoricalData', capabilityId: 'engineering.history', limits: { ...limits, maximumWindowDays: 31, maximumSamples: 1000 } });
const pump = { ...operation('pump', 'PumpFillage'), unit: '%', appliesTo: ['rrl'] };
const profiles: AdapterOperationsResponse[] = [
  { adapterKey: 'foresite', displayName: 'ForeSite', description: 'ForeSite adapter reference', authorable: true, descriptionVersion: 4, servesSetpoints: true, externalSources: [{ key: 'wami', displayName: 'WAMI' }],
    assetTypes: [{ resourceKind: 'foresite.well', singular: 'well', plural: 'wells', classification: { attributeKey: 'wellType', label: 'Well type',
      classes: [{ key: 'rrl', displayName: 'Rod pump' }, { key: 'esp', displayName: 'Electric submersible pump' }] } }],
    readFailures: [{ code: 'EXECUTION_INPUT_HISTORY_EMPTY', meaning: 'NoValue', platform: true },
      { code: 'FORESITE_QUANTITY_NOT_APPLICABLE', meaning: 'NotServed', platform: false }],
    operations: [pump, history(pump, 'pump.history'), operation('average', 'AveragePumpFillage', 'engineering.daily'),
      operation('applicable', 'ApplicableQuantities', 'foresite.applicable-quantities'),
      { ...operation('cards', 'SurfaceCards'), quantity: undefined, structuredSchemaId: 'card/v1' },
      { ...operation('well', 'Lift type', 'asset.attribute'), capability: 'ConfigurationData', valueExamples: ['Rod pump', 'ESP'] },
      operation('setpoint', 'Setpoints', 'engineering.setpoint'),
      { ...operation('lookup', 'Well list', 'foresite.lookup'), capability: 'Discovery' }],
    capabilities: [
      { key: 'surveillance', displayName: 'Surveillance data', description: 'Supported current surveillance fields.', contractVersion: '1.0',
        operationKeys: ['pump', 'pump.history', 'average', 'applicable'] },
      { key: 'configuration', displayName: 'Well configuration data', description: 'Supported well details.', contractVersion: '1.0', operationKeys: ['well'] },
      { key: 'cards', displayName: 'Card data', description: 'Structured surface cards.', contractVersion: '1.0', operationKeys: ['cards'] },
      { key: 'setpoints', displayName: 'Setpoint data', description: 'Configured setpoints.', contractVersion: '1.0', operationKeys: ['setpoint'] },
      // A group of reads the adapter makes for itself: nothing in it is an input, so the page leaves the group out.
      { key: 'discovery', displayName: 'Well discovery', description: 'Lists wells to import.', contractVersion: '1.0', operationKeys: ['lookup'] },
    ] },
  { adapterKey: 'petrovisor', displayName: 'PetroVisor', description: 'Workspace inventory', operations: [], capabilities: [] },
];

beforeEach(() => { vi.mocked(loadAdapterOperations).mockResolvedValue(profiles); });
afterEach(() => { cleanup(); vi.restoreAllMocks(); });

describe('What a module can be written against', () => {
  it('prefers ForeSite, puts the simulator last, and shows the whole description in one view with no tabs', async () => {
    const simulator: AdapterOperationsResponse = {
      adapterKey: 'simulator', displayName: 'Provider Simulator', description: 'A built-in simulated provider.', operations: [], capabilities: [],
    };
    vi.mocked(loadAdapterOperations).mockResolvedValue([simulator, profiles[1]!, profiles[0]!]);
    const fetch = vi.spyOn(globalThis, 'fetch');
    const { container } = render(<AdaptersPanel />);
    const picker = screen.getByRole('combobox', { name: 'Adapter' }) as HTMLSelectElement;
    await waitFor(() => expect(picker.value).toBe('foresite'));
    expect(Array.from(picker.options, option => option.value)).toEqual(['foresite', 'petrovisor', 'simulator']);
    expect(screen.queryByRole('tab')).toBeNull();
    const summary = screen.getByRole('region', { name: 'What modules are written against' });
    expect(within(summary).getByText('ForeSite adapter reference')).toBeTruthy();
    expect(within(summary).getByText('Wells')).toBeTruthy();
    expect(within(summary).getByText('By Well type: Rod pump, Electric submersible pump')).toBeTruthy();
    expect(within(summary).getByText('Modules can be written for it, against description version 4.')).toBeTruthy();
    expect(within(summary).getByText('WAMI')).toBeTruthy();
    // What a module can read and what a failed read does sit on the same page.
    expect(screen.getByRole('table', { name: 'Surveillance data readings' })).toBeTruthy();
    expect(screen.getByText('When a read fails')).toBeTruthy();
    // Nothing an author cannot use: no commands, no connection settings, no connections.
    expect(screen.queryByText(/command/i)).toBeNull();
    expect(screen.queryByText(/connection/i)).toBeNull();
    const download = screen.getByRole('link', { name: 'Download adapter file' });
    expect(download.getAttribute('href')).toBe('/api/v1/connections/adapters/foresite/adapter-file');
    expect(download.getAttribute('download')).toBe('adapter.json');
    expect(await accessibilityViolations(container)).toEqual([]);
    // Metadata only: nothing reaches a provider or the network from this page.
    expect(fetch).not.toHaveBeenCalled();
  });

  it('offers no adapter file for an adapter modules cannot be written for', async () => {
    const user = userEvent.setup();
    render(<AdaptersPanel />);
    await user.selectOptions(await screen.findByRole('combobox', { name: 'Adapter' }), 'petrovisor');
    expect(screen.getByText('It reads no current values, so modules cannot be written for it.')).toBeTruthy();
    expect(screen.getByText('It declares no readings a module can use.')).toBeTruthy();
    expect(screen.queryByRole('link', { name: 'Download adapter file' })).toBeNull();
  });

  it('lists only what a module can declare, in the adapter\'s own groups, with how each is read', async () => {
    const user = userEvent.setup();
    render(<AdaptersPanel />);
    const groups = await screen.findAllByRole('button', { name: /data/ });
    expect(groups.map(group => group.querySelector('strong')?.textContent))
      .toEqual(['Surveillance data', 'Well configuration data', 'Card data', 'Setpoint data']);
    expect(screen.queryByRole('button', { name: /Well discovery/ })).toBeNull();
    expect(groups[0]!.textContent).toContain('2 readings');
    const table = screen.getByRole('table', { name: 'Surveillance data readings' });
    const rows = within(table).getAllByRole('row').slice(1).map(row => [...row.children].map(cell => cell.textContent));
    expect(rows).toEqual([
      ['PumpFillage', 'Current values, History over a window', '%', 'Wells: Rod pump only', 'Up to 31 days, 1000 samples'],
      ['AveragePumpFillage', 'Daily averages', '—', 'Wells', '—'],
    ]);
    expect(within(table).queryByText('ApplicableQuantities')).toBeNull();
    await user.click(screen.getByRole('button', { name: /Well configuration data/ }));
    const attributes = screen.getByRole('table', { name: 'Well configuration data readings' });
    expect(within(attributes).getByText('For example Rod pump, ESP')).toBeTruthy();
    expect(within(attributes).getByText('Asset attribute')).toBeTruthy();
    await user.click(screen.getByRole('button', { name: /Card data/ }));
    expect(within(screen.getByRole('table', { name: 'Card data readings' })).getByText('Structured value, in code modules')).toBeTruthy();
    await user.click(screen.getByRole('button', { name: /Setpoint data/ }));
    expect(screen.getByText('Configured setpoints are read by data group, an ordinal when it repeats, and element.')).toBeTruthy();
  });

  it('reads each source the way the authoring picker offers it, so the page and authoring cannot drift', () => {
    // Every source an author can declare has a label on this page; any other capability is the adapter's own business.
    for (const [capabilityId] of Object.entries(declarableSources))
      expect(readAs({ ...operation('x', 'X', capabilityId), capability: capabilityId === 'engineering.history' ? 'HistoricalData' : 'CurrentData' })).toBeTruthy();
    expect(readAs(operation('x', 'X', 'foresite.lookup'))).toBeNull();
    expect(readAs({ ...operation('x', 'X'), structuredSchemaId: 'card/v1' })).toBe('adapterReference.readStructured');
    expect(readAs({ ...operation('x', 'X'), structuredSchemaId: 'card/v1', capability: 'HistoricalData' })).toBeNull();
    expect(readingRows([operation('a', 'A', 'foresite.lookup')])).toEqual([]);
  });

  it('describes a provider built differently in its own terms, with no slot it does not fill', async () => {
    // A SCADA-style provider: facilities with no classification, points read by name, no units declared and no history.
    vi.mocked(loadAdapterOperations).mockResolvedValue([{ adapterKey: 'scada', displayName: 'SCADA', description: 'Points on facilities.',
      authorable: true, descriptionVersion: 1, servesNamedPoints: true,
      assetTypes: [{ resourceKind: 'scada.facility', singular: 'facility', plural: 'facilities', classification: null }],
      operations: [{ ...operation('point', 'AnyPoint'), resourceKind: 'scada.facility', quantityPattern: '[A-Z0-9_]+' }],
      capabilities: [{ key: 'points', displayName: 'Point values', description: 'Current point values.', contractVersion: '1.0', operationKeys: ['point'] }] }]);
    render(<AdaptersPanel />);
    const summary = await screen.findByRole('region', { name: 'What modules are written against' });
    expect(within(summary).getByText('Facilities')).toBeTruthy();
    expect(screen.queryByText(/^By /)).toBeNull();
    expect(screen.queryByText('Other sources a module can read')).toBeNull();
    const table = screen.getByRole('table', { name: 'Point values readings' });
    expect(within(table).getAllByRole('columnheader').map(cell => cell.textContent)).toEqual(['Reading', 'Read as', 'Applies to']);
    expect(within(table).getByText('Facilities')).toBeTruthy();
    expect(screen.getByText('Any point the provider names can be read, so the readings listed are suggestions.')).toBeTruthy();
    expect(screen.getByText('An example: any name the provider gives is read the same way.')).toBeTruthy();
    expect(screen.getByText('It declares no failure codes.', { exact: false })).toBeTruthy();
  });

  it("lists the adapter's own failure codes before the platform's, with what each does to an input", async () => {
    const user = userEvent.setup();
    render(<AdaptersPanel />);
    await user.click(await screen.findByText('When a read fails'));
    const rows = within(screen.getByRole('table', { name: 'When a read fails' })).getAllByRole('row').slice(1);
    expect(rows.map(row => row.querySelector('code')?.textContent)).toEqual(['FORESITE_QUANTITY_NOT_APPLICABLE', 'EXECUTION_INPUT_HISTORY_EMPTY']);
    expect(within(rows[0]!).getByText('Not served')).toBeTruthy();
    expect(within(rows[1]!).getByText('Any adapter')).toBeTruthy();
    expect(within(rows[1]!).getByText('An optional input is left out.')).toBeTruthy();
    expect(screen.getByText('Any other code is a read that failed.')).toBeTruthy();
  });

  it('opens on the adapter the address names, and reports each choice so the address follows', async () => {
    const user = userEvent.setup();
    const chosen = vi.fn();
    const { rerender } = render(<AdaptersPanel adapterKey="petrovisor" onSelectAdapter={chosen} />);
    const picker = await screen.findByRole('combobox', { name: 'Adapter' }) as HTMLSelectElement;
    await waitFor(() => expect(picker.value).toBe('petrovisor'));
    await user.selectOptions(picker, 'foresite');
    expect(chosen).toHaveBeenCalledWith('foresite');
    // The address now names ForeSite; Back names PetroVisor again.
    rerender(<AdaptersPanel adapterKey="foresite" onSelectAdapter={chosen} />);
    rerender(<AdaptersPanel adapterKey="petrovisor" onSelectAdapter={chosen} />);
    await waitFor(() => expect(picker.value).toBe('petrovisor'));
  });

  it('searches group names and readings, and resets the search when switching adapters', async () => {
    const user = userEvent.setup();
    render(<AdaptersPanel />);
    await user.click(await screen.findByRole('button', { name: /Card data/ }));
    await user.type(screen.getByRole('searchbox', { name: 'Search readings' }), 'PumpFillage');
    expect(screen.getByRole('button', { name: /Surveillance data/ })).toBeTruthy();
    expect(screen.queryByRole('button', { name: /Card data/ })).toBeNull();
    expect(screen.getByRole('button', { name: /Surveillance data/ }).getAttribute('aria-current')).toBe('true');
    await user.clear(screen.getByRole('searchbox', { name: 'Search readings' }));
    expect(screen.getByRole('button', { name: /Card data/ }).getAttribute('aria-current')).toBe('true');
    // A read no module can declare is not found by search either.
    await user.type(screen.getByRole('searchbox', { name: 'Search readings' }), 'ApplicableQuantities');
    expect(screen.getByText('No readings match your search.')).toBeTruthy();
    await user.selectOptions(screen.getByRole('combobox', { name: 'Adapter' }), 'petrovisor');
    expect((screen.getByRole('searchbox', { name: 'Search readings' }) as HTMLInputElement).value).toBe('');
  });

  it('shows loading/access failure and retries without retaining stale descriptions', async () => {
    vi.mocked(loadAdapterOperations).mockRejectedValueOnce(new ConnectionsError('accessDenied'));
    render(<AdaptersPanel />);
    expect(await screen.findByRole('alert')).toHaveProperty('textContent', 'You do not have access to adapter metadata.');
    expect(screen.queryByRole('region', { name: 'What modules are written against' })).toBeNull();
    await userEvent.click(screen.getByRole('button', { name: 'Refresh adapters' }));
    expect(await screen.findByRole('region', { name: 'What modules are written against' })).toBeTruthy();
  });

  it('distinguishes a metadata authorization failure from an uninstalled adapter', async () => {
    const user = userEvent.setup();
    render(<AdaptersPanel />);
    await screen.findByRole('region', { name: 'What modules are written against' });
    vi.mocked(loadAdapterOperations).mockRejectedValue(new ConnectionsError('accessDenied'));
    await user.click(screen.getByRole('button', { name: 'Refresh adapters' }));
    expect(await screen.findByRole('alert')).toHaveProperty('textContent', 'You do not have access to adapter metadata.');
    expect(screen.getByRole('option', { name: 'foresite (unavailable)' })).toBeTruthy();
    expect(screen.queryByText(/no longer installed/)).toBeNull();
  });

  it('does not substitute another adapter when a refresh removes the selected adapter', async () => {
    const user = userEvent.setup();
    render(<AdaptersPanel />);
    await screen.findByRole('region', { name: 'What modules are written against' });
    vi.mocked(loadAdapterOperations).mockResolvedValue([{ ...profiles[0]!, adapterKey: 'other', displayName: 'Another adapter' }]);
    await user.click(screen.getByRole('button', { name: 'Refresh adapters' }));
    expect(await screen.findByText(/The selected adapter is no longer installed/)).toBeTruthy();
    expect(screen.getByRole('combobox', { name: 'Adapter' })).toHaveProperty('value', 'foresite');
    expect(screen.queryByRole('region', { name: 'What modules are written against' })).toBeNull();
    await user.selectOptions(screen.getByRole('combobox', { name: 'Adapter' }), 'other');
    expect(screen.getByRole('region', { name: 'What modules are written against' })).toBeTruthy();
  });

  it('refreshes while keeping the chosen reading group', async () => {
    const user = userEvent.setup();
    render(<AdaptersPanel />);
    await user.click(await screen.findByRole('button', { name: /Card data/ }));
    await user.click(screen.getByRole('button', { name: 'Refresh adapters' }));
    await waitFor(() => expect(screen.getByRole('button', { name: /Card data/ }).getAttribute('aria-current')).toBe('true'));
    expect(loadAdapterOperations).toHaveBeenCalledTimes(2);
  });
});
