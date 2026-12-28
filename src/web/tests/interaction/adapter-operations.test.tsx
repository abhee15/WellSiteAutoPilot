import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { AdapterOperationsResponse, AdapterOperationResponse } from '../../src/api/generated/v1/types.gen';
import { AdaptersPanel } from '../../src/views/AdaptersPanel';
import { loadAdapterOperations } from '../../src/views/adapterOperations';
import { ConnectionsError, loadAdapters, loadConnections } from '../../src/views/connections';
import type { Adapter, Connection } from '../../src/views/connections';
import { accessibilityViolations } from './axe';

vi.mock('../../src/views/adapterOperations', async original => ({ ...await original<typeof import('../../src/views/adapterOperations')>(),
  loadAdapterOperations: vi.fn() }));
vi.mock('../../src/views/connections', async original => ({ ...await original<typeof import('../../src/views/connections')>(),
  loadConnections: vi.fn(), loadAdapters: vi.fn() }));
const operation = (key: string, name: string): AdapterOperationResponse => ({
  key, displayName: name, description: 'Bounded read', capability: 'CurrentData', capabilityId: 'engineering.current',
  contractVersion: '1.0', effect: 'ReadOnly', quantity: name, timestampSemantics: 'Source timestamp in UTC', qualitySemantics: 'Source reliability',
  request: { id: 'request/v1', fields: [{ name: 'externalId', dataType: 'string', required: true, description: 'Imported object' }] },
  response: { id: 'value/v1', fields: [{ name: 'value', dataType: 'decimal', required: true, description: 'Engineering value' }] },
  limits: { maximumQuantities: 1, maximumValueBytes: 65536, maximumReplyBytes: 262144, timeoutSeconds: 6 },
  documentation: { invocation: 'ICurrentDataProvider.GetCurrentAsync(externalId, quantity, cancellationToken)',
    executionBoundary: 'Adapter contract in the Integration Gateway; runtime authorization applies.',
    requestExampleJson: '{"externalId":"101","quantity":"PumpFillage"}', responseExampleJson: '{"value":62.5}' },
});
const profiles: AdapterOperationsResponse[] = [
  { adapterKey: 'foresite', displayName: 'ForeSite', description: 'ForeSite adapter reference', authorable: true, descriptionVersion: 4,
    minimumScheduleSeconds: 60, servesSetpoints: true, externalSources: [{ key: 'wami', displayName: 'WAMI' }],
    assetTypes: [{ resourceKind: 'foresite.well', singular: 'well', plural: 'wells', classification: { attributeKey: 'wellType', label: 'Well type',
      classes: [{ key: 'rrl', displayName: 'Rod pump' }, { key: 'esp', displayName: 'Electric submersible pump' }] } }],
    readFailures: [{ code: 'EXECUTION_INPUT_HISTORY_EMPTY', meaning: 'NoValue', platform: true },
      { code: 'FORESITE_QUANTITY_NOT_APPLICABLE', meaning: 'NotServed', platform: false }],
    operations: [operation('pump', 'PumpFillage'), operation('average', 'AveragePumpFillage'),
    operation('cards', 'SurfaceCards'), operation('well', 'Well details'), operation('trend', 'PumpFillage history')], capabilities: [
    { key: 'surveillance', displayName: 'Surveillance data', description: 'Supported current surveillance fields.', contractVersion: '1.0', operationKeys: ['pump', 'average'],
      workflows: [{ key: 'applicable', displayName: 'Read an applicable point', purpose: 'Discover then read.', readiness: 'ReferenceOnly',
        contractVersion: '1.0', operationKeys: ['pump', 'average'],
        steps: [{ key: 'discover', description: 'Check applicable quantities', providerApi: 'GET Surveillance/AvailableQuantities/{wellId}',
          requirement: 'Map WellQuantity ids', onFailure: 'Stop when not applicable' },
          { key: 'read', description: 'Fetch well status', providerApi: 'GET Surveillance/well/{wellId}' }] }] },
    { key: 'configuration', displayName: 'Well configuration data', description: 'Supported well details.', contractVersion: '1.0', operationKeys: ['well'] },
    { key: 'trends', displayName: 'Well trend data', description: 'Bounded time-range reads.', contractVersion: '1.0', operationKeys: ['trend'] },
    { key: 'cards', displayName: 'Card data', description: 'Structured surface cards.', contractVersion: '1.0', operationKeys: ['cards'] },
  ] },
  { adapterKey: 'petrovisor', displayName: 'PetroVisor', description: 'Workspace inventory', operations: [], capabilities: [] },
];
const settings: Adapter[] = [{ key: 'foresite', displayName: 'ForeSite', description: 'ForeSite', settingsVersion: 1, capabilities: [],
  fields: [{ key: 'baseUrl', label: 'Server address', helpText: 'The ForeSite web address.', kind: 'Url', required: true, maxLength: 200 }],
  canDiscover: true, groupingFields: [{ key: 'wellType', label: 'Well type' }], assetNoun: { singular: 'well', plural: 'wells' },
  commands: [{ name: 'setpoint', displayName: 'Change a setpoint', description: 'Writes one controller setpoint.', quantity: 'Setpoint', unit: null,
    valueKind: 'Number', verification: 'ReadBack', readbackQuantity: 'Setpoint value' }] },
{ key: 'petrovisor', displayName: 'PetroVisor', description: 'PetroVisor', settingsVersion: 1, capabilities: [], fields: [],
  canDiscover: false, groupingFields: [], assetNoun: { singular: 'item', plural: 'items' }, commands: [] }];
const connection = (id: string, name: string, adapterKey: string): Connection => ({ id, name, adapterKey, settingsVersion: 1, settings: {},
  isEnabled: true, revision: 1, createdAtUtc: '2026-12-01T00:00:00Z', updatedAtUtc: '2026-12-01T00:00:00Z', lastTest: null, lastTestIsCurrent: false });
// Trend reads are history reads, bounded by the adapter; one reading exists only on rod pumps.
profiles[0]!.operations![4] = { ...profiles[0]!.operations![4]!, capability: 'HistoricalData', resourceKind: 'foresite.well', unit: '%',
  limits: { maximumQuantities: 1, maximumValueBytes: 65536, maximumReplyBytes: 262144, maximumWindowDays: 31, maximumSamples: 1000 } };
profiles[0]!.operations![0] = { ...profiles[0]!.operations![0]!, resourceKind: 'foresite.well', unit: '%', appliesTo: ['rrl'] };

beforeEach(() => {
  vi.mocked(loadAdapterOperations).mockResolvedValue(profiles);
  vi.mocked(loadAdapters).mockResolvedValue(settings);
  vi.mocked(loadConnections).mockResolvedValue([connection('c2', 'South field', 'foresite'), connection('c1', 'North field', 'ForeSite'),
    connection('c3', 'Inventory', 'petrovisor')]);
});
afterEach(() => { cleanup(); vi.restoreAllMocks(); });

const openSection = async (name: string) => userEvent.click(await screen.findByRole('tab', { name }));

describe('Adapter description', () => {
  it('prefers ForeSite, puts the simulator last, and opens on what the adapter is', async () => {
    const simulator: AdapterOperationsResponse = {
      adapterKey: 'simulator', displayName: 'Provider Simulator', description: 'A built-in simulated provider.', operations: [], capabilities: [],
    };
    vi.mocked(loadAdapterOperations).mockResolvedValue([simulator, profiles[1]!, profiles[0]!]);
    const { container } = render(<AdaptersPanel />);
    const picker = screen.getByRole('combobox', { name: 'Adapter' }) as HTMLSelectElement;
    await waitFor(() => expect(picker.value).toBe('foresite'));
    expect(Array.from(picker.options, option => option.value)).toEqual(['foresite', 'petrovisor', 'simulator']);
    expect(screen.getByRole('tab', { name: 'Overview' }).getAttribute('aria-selected')).toBe('true');
    expect(screen.getByText('ForeSite adapter reference')).toBeTruthy();
    expect(screen.getByText('Wells')).toBeTruthy();
    expect(screen.getByText('By Well type: Rod pump, Electric submersible pump')).toBeTruthy();
    expect(screen.getByText('Modules can be written for it, against description version 4.')).toBeTruthy();
    expect(screen.getByText('WAMI')).toBeTruthy();
    expect(await screen.findByText('Lists what the system holds, to import, grouped by Well type.')).toBeTruthy();
    // The connections that use it, by name and in order, whatever case their key was saved in; another adapter's are left out.
    const links = await screen.findAllByRole('link', { name: /field/ });
    expect(links.map(link => [link.textContent, link.getAttribute('href')])).toEqual([['North field', '#connections/c1'], ['South field', '#connections/c2']]);
    expect(screen.queryByText('Inventory')).toBeNull();
    const download = screen.getByRole('link', { name: 'Download adapter file' });
    expect(download.getAttribute('href')).toBe('/api/v1/connections/adapters/foresite/adapter-file');
    expect(download.getAttribute('download')).toBe('adapter.json');
    expect(container.querySelector('.operation-controls.panel')).toBeTruthy();
    expect(await accessibilityViolations(container)).toEqual([]);
  });

  it('offers no adapter file for an adapter modules cannot be written for, and says when nothing uses it', async () => {
    const user = userEvent.setup();
    vi.mocked(loadConnections).mockResolvedValue([]);
    render(<AdaptersPanel />);
    await user.selectOptions(await screen.findByRole('combobox', { name: 'Adapter' }), 'petrovisor');
    expect(screen.getByText('It reads no current values, so modules cannot be written for it.')).toBeTruthy();
    expect(screen.getByText('Cannot list what the system holds.')).toBeTruthy();
    expect(await screen.findByText('No connection uses it yet.')).toBeTruthy();
    expect(screen.queryByRole('link', { name: 'Download adapter file' })).toBeNull();
  });

  it('lists readings with their units, the classes they apply to and their history limits, and folds the Gateway contracts', async () => {
    const user = userEvent.setup();
    const fetch = vi.spyOn(globalThis, 'fetch');
    const { container } = render(<AdaptersPanel />);
    await openSection('Readings');
    expect(screen.getByText('Configured setpoints are read by data group, an ordinal when it repeats, and element.')).toBeTruthy();
    const surveillance = await screen.findByRole('button', { name: /Surveillance data/ });
    expect(surveillance.getAttribute('aria-current')).toBe('true');
    expect(surveillance.textContent).toContain('2 readings');
    expect(screen.queryByRole('combobox', { name: 'Connection' })).toBeNull();
    const table = screen.getByRole('table', { name: 'Surveillance data readings' });
    expect(within(table).getByText('Wells: Rod pump only')).toBeTruthy();
    expect(within(table).getAllByText('%')).toHaveLength(1);
    await user.click(screen.getByRole('button', { name: /Well trend data/ }));
    expect(within(screen.getByRole('table', { name: 'Well trend data readings' })).getByText('Up to 31 days, 1000 samples')).toBeTruthy();
    // The Gateway's typed contracts are still there for whoever writes an adapter, folded away.
    await user.click(screen.getByRole('button', { name: /Surveillance data/ }));
    await user.click(screen.getByText('For adapter developers'));
    await user.click(screen.getByRole('tab', { name: 'API and examples' }));
    expect(screen.getByText(/ICurrentDataProvider.GetCurrentAsync/)).toBeTruthy();
    expect(screen.getByText('GET Surveillance/AvailableQuantities/{wellId}')).toBeTruthy();
    await user.selectOptions(screen.getByRole('combobox', { name: 'Supported data example' }), 'average');
    await user.click(screen.getByRole('tab', { name: 'Contracts' }));
    expect(screen.getByRole('table', { name: 'Request contract' })).toBeTruthy();
    await user.click(screen.getByRole('tab', { name: 'Limits' }));
    expect(screen.getByText('6 seconds')).toBeTruthy();
    expect(await accessibilityViolations(container)).toEqual([]);
    // Metadata only: nothing reaches a provider or the network from this page.
    expect(fetch).not.toHaveBeenCalled();
  });

  it('describes a provider built differently in its own terms, with no slot it does not fill', async () => {
    // A SCADA-style provider: facilities with no classification, points read by name, no units declared, no history and no commands.
    vi.mocked(loadAdapterOperations).mockResolvedValue([{ adapterKey: 'scada', displayName: 'SCADA', description: 'Points on facilities.',
      authorable: true, descriptionVersion: 1, servesNamedPoints: true,
      assetTypes: [{ resourceKind: 'scada.facility', singular: 'facility', plural: 'facilities', classification: null }],
      operations: [{ ...operation('point', 'AnyPoint'), resourceKind: 'scada.facility', quantityPattern: '[A-Z0-9_]+' }],
      capabilities: [{ key: 'points', displayName: 'Point values', description: 'Current point values.', contractVersion: '1.0', operationKeys: ['point'] }] }]);
    vi.mocked(loadAdapters).mockResolvedValue([{ ...settings[1]!, key: 'scada', displayName: 'SCADA', canDiscover: true, groupingFields: [] }]);
    render(<AdaptersPanel />);
    expect(await screen.findByText('Facilities')).toBeTruthy();
    expect(screen.queryByText(/^By /)).toBeNull();
    await openSection('Readings');
    const table = await screen.findByRole('table', { name: 'Point values readings' });
    expect(within(table).getAllByRole('columnheader').map(cell => cell.textContent)).toEqual(['Reading', 'Applies to']);
    expect(within(table).getByText('Facilities')).toBeTruthy();
    await openSection('Commands and setup');
    expect(await screen.findByText('It carries out no commands.')).toBeTruthy();
    expect(screen.queryByRole('table', { name: 'Commands' })).toBeNull();
    expect(screen.getByText('A connection needs no settings.')).toBeTruthy();
    expect(screen.queryByText(/Schedules read it/)).toBeNull();
  });

  it("shows a reading's current and history reads as one row, and counts readings, not reads", async () => {
    const current = { ...operation('current.casing', 'CasingPressure'), resourceKind: 'foresite.well', unit: 'psia' };
    const history = { ...current, key: 'history.casing', capability: 'HistoricalData',
      limits: { maximumQuantities: 1, maximumValueBytes: 65536, maximumReplyBytes: 262144, maximumWindowDays: 31, maximumSamples: 1000 } };
    const tubing = { ...operation('current.tubing', 'TubingPressure'), resourceKind: 'foresite.well', unit: 'psia' };
    vi.mocked(loadAdapterOperations).mockResolvedValue([{ ...profiles[0]!, operations: [current, tubing, history],
      capabilities: [{ key: 'surveillance', displayName: 'Surveillance data', description: 'Current and history.', contractVersion: '1.0',
        operationKeys: ['current.casing', 'current.tubing', 'history.casing'] }] }]);
    render(<AdaptersPanel />);
    await openSection('Readings');
    expect((await screen.findByRole('button', { name: /Surveillance data/ })).textContent).toContain('2 readings');
    const rows = within(screen.getByRole('table', { name: 'Surveillance data readings' })).getAllByRole('row').slice(1);
    expect(rows.map(row => [...row.children].map(cell => cell.textContent))).toEqual([
      ['CasingPressure', 'psia', 'Wells', 'Up to 31 days, 1000 samples'], ['TubingPressure', 'psia', 'Wells', '—']]);
  });

  it('marks a reading family and an attribute, whose values are only examples', async () => {
    vi.mocked(loadAdapterOperations).mockResolvedValue([{ adapterKey: 'fixture', displayName: 'Fixture', description: 'Fixture',
      servesNamedPoints: true, operations: [{ ...operation('tag', 'AnyTag'), quantityPattern: '[A-Z]+' },
        { ...operation('panel', 'PanelModel'), capability: 'ConfigurationData', valueExamples: ['PLC-A', 'PLC-B'] }],
      capabilities: [{ key: 'points', displayName: 'Points', description: 'Named points.', contractVersion: '1.0', operationKeys: ['tag', 'panel'] }] }]);
    render(<AdaptersPanel />);
    await openSection('Readings');
    expect(await screen.findByText('Any point the provider names can be read, so the readings listed are suggestions.')).toBeTruthy();
    expect(screen.getByText('An example: any name the provider gives is read the same way.')).toBeTruthy();
    expect(screen.getByText('For example PLC-A, PLC-B')).toBeTruthy();
    expect(screen.getAllByText('Every asset')).toHaveLength(2);
  });

  it('shows what the adapter can write and what a connection needs, and only that part fails when settings do not load', async () => {
    render(<AdaptersPanel />);
    await openSection('Commands and setup');
    const commands = await screen.findByRole('table', { name: 'Commands' });
    expect(within(commands).getByText('Change a setpoint')).toBeTruthy();
    expect(within(commands).getByText('Reading back Setpoint value')).toBeTruthy();
    expect(screen.getByText('Each connection sets its own limits for these commands.')).toBeTruthy();
    expect(within(screen.getByRole('table', { name: 'Connection settings' })).getByText('Server address')).toBeTruthy();
    expect(screen.getByText('Schedules read it at most every 60 seconds.')).toBeTruthy();
    cleanup();

    vi.mocked(loadAdapters).mockRejectedValue(new ConnectionsError('gatewayUnavailable'));
    render(<AdaptersPanel />);
    await openSection('Commands and setup');
    expect(await screen.findByText('Commands and settings could not be loaded. Refresh to try again.')).toBeTruthy();
    await openSection('Overview');
    expect(screen.getByText('Modules can be written for it, against description version 4.')).toBeTruthy();
    expect(screen.queryByText(/Lists what the system holds/)).toBeNull();
  });

  it("lists the adapter's own failure codes before the platform's, with what each means for an input", async () => {
    render(<AdaptersPanel />);
    await openSection('Failures');
    const rows = within(await screen.findByRole('table', { name: 'Failures' })).getAllByRole('row').slice(1);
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
    await openSection('Readings');
    await user.click(await screen.findByRole('button', { name: /Card data/ }));
    await user.type(screen.getByRole('searchbox', { name: 'Search capabilities' }), 'PumpFillage');
    expect(screen.getByRole('button', { name: /Surveillance data/ })).toBeTruthy();
    expect(screen.getByRole('button', { name: /Well trend data/ })).toBeTruthy();
    expect(screen.queryByRole('button', { name: /Card data/ })).toBeNull();
    expect(screen.getByRole('button', { name: /Surveillance data/ }).getAttribute('aria-current')).toBe('true');
    await user.clear(screen.getByRole('searchbox', { name: 'Search capabilities' }));
    expect(screen.getByRole('button', { name: /Card data/ }).getAttribute('aria-current')).toBe('true');
    await user.type(screen.getByRole('searchbox', { name: 'Search capabilities' }), 'no match');
    expect(screen.getByText('No capabilities match your search.')).toBeTruthy();
    await user.selectOptions(screen.getByRole('combobox', { name: 'Adapter' }), 'petrovisor');
    expect(screen.getByText('No operations are published in this adapter reference yet. This does not indicate whether the provider can be connected or used elsewhere.')).toBeTruthy();
    expect((screen.getByRole('searchbox', { name: 'Search capabilities' }) as HTMLInputElement).value).toBe('');
  });

  it('renders a new adapter-defined group without application-specific inventory changes', async () => {
    vi.mocked(loadAdapterOperations).mockResolvedValue([{ adapterKey: 'fixture', displayName: 'Fixture', description: 'Calculation fixture',
      operations: [{ ...operation('calculate', 'Pressure calculation'), capability: 'Calculation' }],
      capabilities: [{ key: 'pressure-model', displayName: 'Engineering calculations', description: 'Typed calculations.', contractVersion: '1.0', operationKeys: ['calculate'] }] }]);
    render(<AdaptersPanel />);
    await openSection('Readings');
    await userEvent.click(await screen.findByRole('button', { name: /Engineering calculations/ }));
    expect(within(screen.getByRole('table', { name: 'Engineering calculations readings' })).getByText('Pressure calculation')).toBeTruthy();
  });

  it('shows loading/access failure and retries without retaining stale descriptions', async () => {
    vi.mocked(loadAdapterOperations).mockRejectedValueOnce(new ConnectionsError('accessDenied'));
    render(<AdaptersPanel />);
    expect(await screen.findByRole('alert')).toHaveProperty('textContent', 'You do not have access to adapter metadata.');
    expect(screen.queryByRole('tab', { name: 'Overview' })).toBeNull();
    await userEvent.click(screen.getByRole('button', { name: 'Refresh capabilities' }));
    expect(await screen.findByRole('tab', { name: 'Overview' })).toBeTruthy();
  });

  it('distinguishes a metadata authorization failure from an uninstalled adapter', async () => {
    const user = userEvent.setup();
    render(<AdaptersPanel />);
    await screen.findByRole('tab', { name: 'Overview' });
    vi.mocked(loadAdapterOperations).mockRejectedValue(new ConnectionsError('accessDenied'));
    await user.click(screen.getByRole('button', { name: 'Refresh capabilities' }));
    expect(await screen.findByRole('alert')).toHaveProperty('textContent', 'You do not have access to adapter metadata.');
    expect(screen.getByRole('option', { name: 'foresite (unavailable)' })).toBeTruthy();
    expect(screen.queryByText(/no longer installed/)).toBeNull();
  });

  it('does not substitute another adapter when a refresh removes the selected adapter', async () => {
    const user = userEvent.setup();
    render(<AdaptersPanel />);
    await screen.findByRole('tab', { name: 'Overview' });
    vi.mocked(loadAdapterOperations).mockResolvedValue([{ ...profiles[0]!, adapterKey: 'other', displayName: 'Another adapter' }]);
    await user.click(screen.getByRole('button', { name: 'Refresh capabilities' }));
    expect(await screen.findByText(/The selected adapter is no longer installed/)).toBeTruthy();
    expect(screen.getByRole('combobox', { name: 'Adapter' })).toHaveProperty('value', 'foresite');
    expect(screen.queryByRole('tab', { name: 'Overview' })).toBeNull();
    await user.selectOptions(screen.getByRole('combobox', { name: 'Adapter' }), 'other');
    expect(screen.getByRole('tab', { name: 'Overview' })).toBeTruthy();
  });

  it('refreshes while keeping the chosen part of the page and reading group', async () => {
    const user = userEvent.setup();
    render(<AdaptersPanel />);
    await openSection('Readings');
    await user.click(await screen.findByRole('button', { name: /Card data/ }));
    await user.click(screen.getByRole('button', { name: 'Refresh capabilities' }));
    await waitFor(() => expect(screen.getByRole('button', { name: /Card data/ }).getAttribute('aria-current')).toBe('true'));
    expect(screen.getByRole('tab', { name: 'Readings' }).getAttribute('aria-selected')).toBe('true');
    expect(loadAdapterOperations).toHaveBeenCalledTimes(2);
  });
});
