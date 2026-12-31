import { afterEach, expect, it, vi } from 'vitest';
import { act, cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { ConfiguredLogicWorkspace } from '../../src/views/ConfiguredLogicWorkspace';
import { LiveUpdatesProvider } from '../../src/live/LiveUpdates';
import { ChangeSignalClient } from '../../src/live/changeSignal';
import type { HubConnectionLike } from '../../src/live/changeSignal';
import { accessibilityViolations } from './axe';
import type { ConfiguredLogicRevisionResponse } from '../../src/api/generated/v1/types.gen';

const id = (n: number) => `77777777-7777-4777-8777-${String(n).padStart(12, '0')}`;
const manifest = { moduleId: 'sample.complex', version: '1.0.0', executionProfile: 'Shadow',
  assetRequirements: [{ role: 'well', minimumCount: 1, maximumCount: 2, requiredAssetTypeKey: 'well' }],
  parameterSchema: { type: 'object', properties: { nested: { type: 'object' }, sequence: { type: 'array' } } },
  dataRequirements: [{ id: 'fillage', assetRole: 'well', quantity: 'PumpFillage' }, { id: 'calc', assetRole: 'well', quantity: 'CalculatedValue' }],
  commandRequirements: [{ command: 'SET_CHOKE' }] };
const parametersJson = '{"nested":{"limits":[30,40],"strategy":{"enabled":true}},"sequence":[[1,2],[3,4]]}';
const revision = { id: id(3), revisionNumber: 3, mode: 'Shadow' as ConfiguredLogicRevisionResponse['mode'], status: 'Active' as const,
  moduleId: 'sample.complex', moduleVersion: '1.0.0', moduleManifestJson: JSON.stringify(manifest), parametersJson,
  schedule: { enabled: true, cadenceSeconds: 300, startAtUtc: '2026-11-01T12:00:00Z', timeZoneId: 'America/Chicago' },
  assetBindings: [{ role: 'well', assetId: id(1), parameterOverridesJson: '{}' }],
  dataBindings: [{ requirementId: 'fillage', assetId: id(1), providerId: 'foresite', providerAssetExternalId: '42', providerMappingJson: '{"hidden":"MAPPING_NOT_FOR_DISPLAY"}' },
    { requirementId: 'calc', assetId: id(1), providerId: 'wami', providerAssetExternalId: 'calc-1', providerMappingJson: '{}' }] };
const configuration = { id: id(2), name: 'Complex observer', canManage: true, canRequestShadow: true, activeRevisionId: id(3),
  revisions: [revision, { ...revision, id: id(4), revisionNumber: 4, status: 'Draft' as const }] };
const assets = [{ id: id(1), assetTypeId: id(50), name: 'Well 101', isActive: true }];
const run = (n: number, status = 'Running') => ({ executionId: id(n), logicInstanceId: id(2), configurationRevisionId: id(3),
  status, mode: 'Shadow', requestedAtUtc: '2026-11-01T12:10:00Z' });
const response = (value: unknown, status = 200) => new Response(JSON.stringify(value), { status });
const props = { selectedId: id(2), canManage: true, userId: id(90), canRequestShadow: true,
  modules: [{ id: id(60), moduleId: manifest.moduleId, version: manifest.version, isEnabled: true, manifestJson: JSON.stringify(manifest) }],
  assets, assetTypes: [{ id: id(50), key: 'well', isActive: true }], executions: [], onClose: vi.fn(), onChanged: async () => {} };

function fixture() {
  const state = { config: configuration, runs: [run(11), run(10, 'Completed')], activityStatus: 200, activeRevisionId: id(3), historyRequests: [] as string[] };
  const http = vi.fn(async (url: string) => {
    if (url.endsWith('/activity')) return response({ activeRevisionId: state.activeRevisionId, observedAtUtc: '2026-11-01T12:12:00Z',
      nextScheduledAtUtc: '2026-11-01T12:15:00Z', recentRuns: state.runs }, state.activityStatus);
    if (url.startsWith('/api/v1/executions/history?')) { state.historyRequests.push(url); return response({ items: state.runs, nextCursor: null }); }
    if (url.startsWith('/api/v1/executions/')) return response(state.runs.find(r => r.executionId === url.split('/').at(-1)) ?? run(11));
    if (url === '/api/v1/configured-logic/' + id(2)) return response(state.config);
    return response([]);
  });
  vi.stubGlobal('fetch', http); return { state, http };
}
function liveHarness() {
  let emit: (...args: unknown[]) => void = () => {};
  let reconnect: () => void = () => {};
  const client = new ChangeSignalClient(() => ({ start: async () => {}, stop: async () => {},
    on: (_method, handler) => { emit = handler; }, onclose: () => {}, onreconnecting: () => {},
    onreconnected: handler => { reconnect = handler; } } as HubConnectionLike), { set: () => 0, clear: () => {} });
  return { client, emit: (area: string) => emit(area), reconnect: () => reconnect() };
}
afterEach(() => { cleanup(); vi.unstubAllGlobals(); sessionStorage.clear(); });

it('organizes read-only settings without limiting nested parameters or providers, and never renders mapping JSON', async () => {
  fixture(); const view = render(<ConfiguredLogicWorkspace {...props} />);
  await screen.findByText('Running');
  // The overview names the module's inputs, never the adapter keys behind them.
  expect(screen.getByText('PumpFillage, CalculatedValue')).toBeTruthy();
  expect(screen.queryByText('foresite, wami')).toBeNull();
  expect(screen.queryByRole('tab', { name: /Readiness/ })).toBeNull();
  const user = userEvent.setup();
  const overview = screen.getByRole('tab', { name: 'Overview', exact: true });
  overview.focus(); await user.keyboard('{ArrowRight}');
  const configurationTab = screen.getByRole('tab', { name: 'Revisions', exact: true });
  expect(document.activeElement).toBe(configurationTab);
  expect(configurationTab.getAttribute('aria-selected')).toBe('false');
  await user.keyboard('{Enter}');
  expect(configurationTab.getAttribute('aria-selected')).toBe('true');
  expect(screen.getByText('{"limits":[30,40],"strategy":{"enabled":true}}')).toBeTruthy();
  expect(screen.getByText('[[1,2],[3,4]]')).toBeTruthy();
  expect(view.container.textContent).not.toContain('MAPPING_NOT_FOR_DISPLAY');
  // Inputs read from two providers, so each input says which one; the ids stay in the technical table.
  const inputs = within(screen.getByRole('list', { name: 'Inputs this module reads' })).getAllByRole('listitem');
  expect(inputs.map(item => item.textContent)).toEqual([
    'PumpFillageCurrent values · From foresite', 'CalculatedValueCurrent values · From wami']);
  const technical = within(screen.getByRole('table', { name: 'Input bindings' }));
  expect(technical.getByText('calc')).toBeTruthy();
  expect(technical.getByText('wami')).toBeTruthy();
  expect(await accessibilityViolations(view.container)).toEqual([]);
});

it('lists each input by the name the module gives it and each target by its name, keeping ids and connections technical', async () => {
  // The photographed case: an authored module (generated input ids), two wells of one connection, one provider.
  const { state } = fixture();
  const authored = { ...manifest, moduleId: 'authoring.spm', assetRequirements: [{ role: 'asset', minimumCount: 1, maximumCount: 1 }],
    dataRequirements: [
      { id: 'input-1', assetRole: 'asset', quantity: 'CurrentSPM', access: 'Current', canonicalUnit: 'SPM',
        requiredCapability: 'engineering.current' },
      { id: 'input-2', assetRole: 'asset', quantity: 'PumpFillage', alias: 'AvgFillage', access: 'History', canonicalUnit: '%',
        requiredCapability: 'engineering.history', aggregation: 'average', windowMinutes: 360, required: false },
    ] };
  const binding = (requirementId: string, n: number) =>
    ({ requirementId, assetId: id(n), providerId: 'foresite', providerAssetExternalId: 'RPOC-0000' + n, providerMappingJson: '{}' });
  state.config = { ...configuration, revisions: [{ ...revision, moduleId: 'authoring.spm', moduleManifestJson: JSON.stringify(authored),
    parametersJson: '{}', assetBindings: [9, 7].map(n => ({ role: 'asset', assetId: id(n), parameterOverridesJson: '{}' })),
    dataBindings: [binding('input-1', 9), binding('input-2', 9), binding('input-1', 7), binding('input-2', 7)] }] };
  const source = id(45);
  const wells = [9, 7].map(n => ({ id: id(n), assetTypeId: id(50), name: 'RPOC-0000' + n, isActive: true, ownerConnectionId: source }));
  const view = render(<ConfiguredLogicWorkspace {...props} assets={wells as never}
    owners={[{ connectionId: source, name: 'ForeSite - MEINWESSWKS6 (Kerberos, https)', assetCount: 2, topLevelCount: 2, isEnabled: true }] as never} />);
  await screen.findByText('Running');
  const overview = within(screen.getByRole('region', { name: 'Overview' }));
  expect(overview.getByText('CurrentSPM, AvgFillage')).toBeTruthy();
  expect(overview.getByText('RPOC-00009, RPOC-00007')).toBeTruthy();
  expect(overview.queryByText(/MEINWESSWKS6|foresite/)).toBeNull();
  await userEvent.setup().click(screen.getByRole('tab', { name: 'Revisions', exact: true }));
  expect(screen.getByText('Targets (2)')).toBeTruthy();
  expect(screen.getByText('Inputs (2)')).toBeTruthy();
  const targets = within(screen.getByRole('list', { name: 'Targets of this revision' })).getAllByRole('listitem');
  expect(targets.map(item => item.textContent)).toEqual(['RPOC-00009', 'RPOC-00007']);
  const inputs = within(screen.getByRole('list', { name: 'Inputs this module reads' })).getAllByRole('listitem');
  expect(inputs.map(item => item.textContent)).toEqual([
    'CurrentSPMCurrent values · SPM', 'AvgFillageAverage, 6 h · PumpFillage · % · Optional']);
  for (const list of ['Targets of this revision', 'Inputs this module reads']) {
    const text = screen.getByRole('list', { name: list }).textContent ?? '';
    for (const technical of ['input-1', 'foresite', 'MEINWESSWKS6', ' · asset']) expect(text).not.toContain(technical);
  }
  // Everything that was shown before is still one disclosure away.
  const targetTable = within(screen.getByRole('table', { name: 'Target bindings' }));
  expect(targetTable.getAllByText('RPOC-00009 (ForeSite - MEINWESSWKS6 (Kerberos, https))')).toHaveLength(1);
  expect(targetTable.getAllByText('asset')).toHaveLength(2);
  const inputTable = within(screen.getByRole('table', { name: 'Input bindings' }));
  expect(inputTable.getAllByText('input-1')).toHaveLength(2);
  expect(inputTable.getAllByText('foresite')).toHaveLength(4);
  expect(inputTable.getAllByText('RPOC-00007', { selector: 'code' })).toHaveLength(2);
  expect(await accessibilityViolations(view.container)).toEqual([]);
});

it('moves focus across detail tabs without fetching Activity until keyboard activation', async () => {
  const { state } = fixture();
  render(<ConfiguredLogicWorkspace {...props} />);
  await screen.findByText('Running');
  const user = userEvent.setup();
  screen.getByRole('tab', { name: 'Overview', exact: true }).focus();
  await user.keyboard('{ArrowRight}{ArrowRight}');
  const activity = screen.getByRole('tab', { name: 'Activity', exact: true });
  expect(document.activeElement).toBe(activity);
  expect(activity.getAttribute('aria-selected')).toBe('false');
  expect(state.historyRequests).toHaveLength(0);
  await user.keyboard('{Enter}');
  await screen.findAllByRole('button', { name: /Inspect run/ });
  expect(activity.getAttribute('aria-selected')).toBe('true');
  expect(state.historyRequests).toHaveLength(1);
  await user.keyboard('{Home}');
  expect(document.activeElement).toBe(screen.getByRole('tab', { name: 'Overview', exact: true }));
  expect(activity.getAttribute('aria-selected')).toBe('true');
});

it('uses the shared focused run history beside run details and restores the normal workspace', async () => {
  fixture();
  const onActivityFocusedChange = vi.fn();
  const view = render(<ConfiguredLogicWorkspace {...props} onActivityFocusedChange={onActivityFocusedChange} />);
  await screen.findByText('Running');
  const user = userEvent.setup();
  await user.click(screen.getByRole('tab', { name: 'Activity', exact: true }));
  await screen.findAllByRole('button', { name: /Inspect run/ });
  expect(view.container.querySelector('.execution-history-focus')).toBeTruthy();
  expect(onActivityFocusedChange).toHaveBeenCalledWith(true);
  await user.click(screen.getByRole('tab', { name: 'Overview', exact: true }));
  expect(onActivityFocusedChange).toHaveBeenLastCalledWith(false);
  expect(view.container.querySelector('.configured-detail')).toBeTruthy();
});

it('copies the chosen immutable revision into the existing editor and protects it from tab navigation', async () => {
  fixture(); render(<ConfiguredLogicWorkspace {...props} />); const user = userEvent.setup();
  await user.click(await screen.findByRole('button', { name: 'Create revision', exact: true }));
  expect(screen.getByRole('textbox', { name: 'Parameters (JSON object)' })).toHaveProperty('value', parametersJson);
  expect(screen.getByRole('tab', { name: 'Overview', exact: true })).toHaveProperty('disabled', true);
  expect(screen.getByRole('tab', { name: 'Activity', exact: true })).toHaveProperty('disabled', true);
  await user.click(screen.getByRole('button', { name: 'Cancel editor' }));
  expect(screen.getByRole('tab', { name: 'Overview', exact: true })).toHaveProperty('disabled', false);
  expect(configuration.revisions[0]!.parametersJson).toBe(parametersJson);
});

it('refreshes only operational observations on signals/reconnect without replacing an editor or reviewed configuration', async () => {
  const { state, http } = fixture(); const live = liveHarness(); const user = userEvent.setup();
  render(<LiveUpdatesProvider client={live.client}><ConfiguredLogicWorkspace {...props} /></LiveUpdatesProvider>);
  await act(async () => live.client.setEnabled(true));
  await screen.findByText('Running');
  state.runs = [run(12, 'Starting'), run(11, 'Completed')];
  act(() => live.emit('executions'));
  await screen.findByText('Starting');
  state.runs = [run(12, 'Completed'), run(11, 'Completed')];
  act(() => live.reconnect());
  await waitFor(() => expect(screen.getAllByText('Completed')).toHaveLength(2));
  await user.click(screen.getByRole('button', { name: 'Create revision', exact: true }));
  const input = screen.getByRole('textbox', { name: 'Parameters (JSON object)' });
  await user.clear(input); await user.click(input); await user.paste('{"kept":{"provider":"wami"}}');
  state.activeRevisionId = id(4);
  act(() => live.emit('configured-logic'));
  await screen.findByText(/active revision changed elsewhere/);
  expect(input).toHaveProperty('value', '{"kept":{"provider":"wami"}}');
  expect(http.mock.calls.filter(([url]) => url === '/api/v1/configured-logic/' + id(2))).toHaveLength(1);
});

it('keeps scoped Activity independent of transient overview failures and clears protected detail after denial', async () => {
  const { state } = fixture(); const live = liveHarness(); const user = userEvent.setup();
  render(<LiveUpdatesProvider client={live.client}><ConfiguredLogicWorkspace {...props} /></LiveUpdatesProvider>);
  await act(async () => live.client.setEnabled(true)); await screen.findByText('Running');
  state.activityStatus = 503; act(() => live.emit('executions'));
  await screen.findByText(/Operational updates could not be refreshed/);
  await user.click(screen.getByRole('tab', { name: 'Activity', exact: true }));
  await screen.findAllByRole('button', { name: /Inspect run/ });
  expect(new URL(state.historyRequests[0]!, 'http://test').searchParams.get('configuredLogicId')).toBe(id(2));
  expect(new URL(state.historyRequests[0]!, 'http://test').searchParams.has('assetId')).toBe(false);
  const panel = screen.getByRole('tabpanel');
  expect(within(panel).getAllByRole('listitem')).toHaveLength(2);
  expect(await accessibilityViolations(panel)).toEqual([]);
  state.activityStatus = 403; act(() => live.emit('configured-logic'));
  await waitFor(() => expect(screen.queryByText('Complex observer')).toBeNull());
  expect(screen.queryByRole('tab', { name: 'Revisions' })).toBeNull();
});

it('edits and copies a revision of any mode in that mode, and offers the Shadow run only for Shadow (gap 65)', async () => {
  const { state } = fixture(); const user = userEvent.setup();
  state.config = { ...configuration, revisions: configuration.revisions.map(r => ({ ...r, mode: 'Recommendation' })) } as typeof configuration;
  render(<ConfiguredLogicWorkspace {...props} />);
  await screen.findByText('Complex observer');
  expect(screen.queryByRole('button', { name: /Run active revision/ })).toBeNull();
  await user.click(screen.getByRole('tab', { name: 'Revisions', exact: true }));
  expect(screen.queryByText(/refined separately/)).toBeNull();
  await user.click(screen.getByRole('button', { name: 'Copy revision 3' }));
  // The copy starts in the source revision's own mode; the person can still change it before saving.
  expect(await screen.findByRole('combobox', { name: 'Run mode' })).toHaveProperty('value', 'Recommendation');
  await user.click(screen.getByRole('button', { name: 'Cancel editor' }));
  expect(screen.getByRole('button', { name: 'Create revision', exact: true })).toBeTruthy();
});

it('puts the next step first and primary in the revision actions', async () => {
  fixture();
  render(<ConfiguredLogicWorkspace {...props} />);
  await screen.findByText('Complex observer');
  await userEvent.click(screen.getByRole('tab', { name: 'Revisions', exact: true }));
  await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Saved revision' }), screen.getByRole('option', { name: /Revision 4/ }));
  const next = await screen.findByRole('button', { name: /^Validate revision/ });
  expect(next.className).toContain('primary-button');
  const row = next.parentElement!;
  expect(row.firstElementChild).toBe(next);
  expect(within(row).getByRole('button', { name: /^Copy revision/ })).toBeTruthy();
});

it('hides the configuration policy while inspecting a Shadow draft', async () => {
  const { state, http } = fixture();
  state.config = { ...configuration, revisions: [{ ...revision, mode: 'Recommendation' }, configuration.revisions[1]!] };
  render(<ConfiguredLogicWorkspace {...props} canReadControl canManageControl />);
  const user = userEvent.setup();
  await user.click(await screen.findByRole('tab', { name: 'Revisions', exact: true }));
  await screen.findByRole('heading', { name: 'Autonomy policy' });

  const picker = screen.getByRole('combobox', { name: 'Saved revision' });
  const requestsBefore = http.mock.calls.filter(([url]) => url.startsWith('/api/v1/control/policies/')).length;
  await user.selectOptions(picker, id(4));
  expect(screen.getByText('Shadow (read-only)')).toBeTruthy();
  expect(screen.getByText(/cannot create recommendations or send commands/)).toBeTruthy();
  expect(screen.queryByRole('heading', { name: 'Autonomy policy' })).toBeNull();
  expect(http.mock.calls.filter(([url]) => url.startsWith('/api/v1/control/policies/'))).toHaveLength(requestsBefore);

  await user.selectOptions(picker, id(3));
  await screen.findByRole('heading', { name: 'Autonomy policy' });
});

it('keeps Refresh and Close together in the detail header when a configuration cannot load', async () => {
  vi.stubGlobal('fetch', vi.fn(async (url: string) =>
    url === '/api/v1/configured-logic/' + id(2)
      ? new Response('', { status: 503 }) : response([])));
  render(<ConfiguredLogicWorkspace {...props} />);
  await screen.findByRole('alert');
  const region = screen.getByRole('region', { name: 'Configured logic setup' });
  const group = region.querySelector('.logic-detail-header-actions') as HTMLElement;
  expect(group).toBeTruthy();
  const buttons = within(group).getAllByRole('button');
  expect(buttons).toHaveLength(2);
  expect(buttons.map(button => button.getAttribute('aria-label'))).toEqual(['Reload persisted revisions', 'Close']);
  expect(region.querySelector('.setup-panel > button')).toBeNull();
});

it('names an asset alone in the revision summary and lists, with its connection in technical details and editor choices', async () => {
  fixture();
  const sourceId = id(45);
  render(<ConfiguredLogicWorkspace {...props}
    assets={[{ ...assets[0], ownerConnectionId: sourceId }] as never}
    owners={[{ connectionId: sourceId, name: 'ForeSite Production', assetCount: 1, topLevelCount: 1, isEnabled: true }] as never} />);
  await screen.findByText('Complex observer');
  const overview = within(screen.getByRole('region', { name: 'Overview' }));
  expect(overview.getByText('Well 101')).toBeTruthy();
  expect(overview.queryByText(/ForeSite Production/)).toBeNull();
  const user = userEvent.setup();
  await user.click(screen.getByRole('tab', { name: 'Revisions', exact: true }));
  const targets = within(screen.getByRole('list', { name: 'Targets of this revision' }));
  expect(targets.getByText('Well 101')).toBeTruthy();
  expect(within(screen.getByRole('table', { name: 'Target bindings' })).getByText('Well 101 (ForeSite Production)')).toBeTruthy();
  await user.click(screen.getByRole('button', { name: 'Create revision', exact: true }));
  expect(screen.getByRole('option', { name: 'Well 101 (ForeSite Production)' })).toBeTruthy();
});

it('lists each asset of a logic that runs once per asset with its own latest run, failures first (ADR-017)', async () => {
  const { state, http } = fixture();
  const two = { ...configuration, revisions: [{ ...revision, assetBindings: [...revision.assetBindings,
    { role: 'well', assetId: id(5), parameterOverridesJson: '{}' }] }] };
  state.config = two;
  state.runs = [{ ...run(11, 'Failed'), assetIds: [id(5)] }, { ...run(10, 'Completed'), assetIds: [id(1)] }];
  http.mockImplementation(async (url: string) => {
    if (url.endsWith('/activity')) return response({ activeRevisionId: id(3), observedAtUtc: '2026-11-01T12:12:00Z',
      recentRuns: state.runs, fanOut: { memberCount: 3, healthyCount: 1, failedCount: 1, pendingCount: 1, assets: [
        { assetId: id(5), executionId: id(11), status: 'Failed', requestedAtUtc: '2026-11-01T12:10:00Z' },
        { assetId: id(1), executionId: id(10), status: 'Completed', requestedAtUtc: '2026-11-01T12:10:00Z' }] } });
    if (url === '/api/v1/configured-logic/' + id(2)) return response(two);
    return response([]);
  });
  render(<ConfiguredLogicWorkspace {...props} assets={[...assets, { id: id(5), assetTypeId: id(50), name: 'Well 105', isActive: true }]} />);
  // The summary line already says how many assets; the list sits under it in the same section, with no second heading.
  const section = await screen.findByRole('region', { name: 'Assets' });
  expect(within(section).getByText('3 assets: 1 healthy, 1 failed, 1 pending')).toBeTruthy();
  expect(within(section).queryByRole('heading')).toBeNull();
  const list = within(within(section).getByRole('list'));
  const links = list.getAllByRole('link');
  expect(links.map(link => link.textContent)).toEqual(['Well 105', 'Well 101']);
  expect(links[0].getAttribute('href')).toContain(encodeURIComponent(id(5)));
  expect(links[0].getAttribute('href')).toContain(id(11));
  expect(list.getAllByText('Failed').length).toBe(1);
  expect(screen.getByText('1 more asset')).toBeTruthy();
  // Each recent run names its own asset, so one asset's failure never reads as the whole logic's.
  expect(screen.getAllByText('Well 105').length).toBeGreaterThan(1);
});
