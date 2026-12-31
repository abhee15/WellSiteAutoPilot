import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { OperationsPage } from '../../src/views/OperationsPage';
import { runHistoryHash } from '../../src/views/assetActivity';

afterEach(() => { cleanup(); vi.unstubAllGlobals(); window.location.hash = ''; });

const wellNorth = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa';
const wellSouth = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb';
const connectionNorth = 'cccccccc-cccc-4ccc-8ccc-cccccccccccc';
const connectionSouth = 'dddddddd-dddd-4ddd-8ddd-dddddddddddd';

const configuredLogic = [
  { id: 'cfg-pressure', name: 'Pressure observer', revisions: [{ id: 'rev-pressure', revisionNumber: 1, assetBindings: [{ assetId: wellNorth }] }] },
  { id: 'cfg-fill', name: 'Fill monitor', revisions: [{ id: 'rev-fill', revisionNumber: 1, assetBindings: [{ assetId: wellSouth }] }] },
];
const assets = [
  { id: wellNorth, name: 'North Well', ownerConnectionId: connectionNorth },
  { id: wellSouth, name: 'South Well', ownerConnectionId: connectionSouth },
];
const base = { mode: 'Shadow', trigger: 'Manual', moduleId: 'm', moduleVersion: '1', requestContractVersion: 3, status: 'Completed' };
const runs = [
  { ...base, executionId: 'e-pressure', logicInstanceId: 'cfg-pressure', configurationRevisionId: 'rev-pressure',
    assetId: wellNorth, assetIds: [wellNorth], requestedAtUtc: '2026-10-28T03:00:00Z' },
  { ...base, executionId: 'e-fill', logicInstanceId: 'cfg-fill', configurationRevisionId: 'rev-fill',
    assetId: wellSouth, assetIds: [wellSouth], requestedAtUtc: '2026-10-28T02:00:00Z' },
];

function stubOwners() {
  vi.stubGlobal('fetch', vi.fn(async (url: string) => {
    if (url === '/api/v1/assets/owners') return new Response(JSON.stringify([
      { connectionId: connectionNorth, connectionName: 'CygNet North', assetCount: 1 },
      { connectionId: connectionSouth, connectionName: 'CygNet South', assetCount: 1 },
    ]));
    return new Response('{}', { status: 404 });
  }));
}

const shown = (container: HTMLElement) =>
  [...container.querySelectorAll('tbody tr')].map(row => row.textContent ?? '').join('|');
const openFilters = (user: ReturnType<typeof userEvent.setup>) =>
  user.click(screen.getByRole('button', { name: /^Filters/ }));
const renderPage = () => render(<OperationsPage executions={runs as never} configuredLogic={configuredLogic as never}
  assets={assets as never} userId="u1" canReadAssets />);

it('narrows the list to one configuration and shows it as a removable chip', async () => {
  stubOwners();
  const user = userEvent.setup();
  const { container } = renderPage();
  await screen.findByRole('button', { name: /North Well/ });
  await openFilters(user);
  await user.selectOptions(screen.getByLabelText('Configuration'), 'cfg-pressure');
  expect(shown(container)).toContain('North Well');
  expect(shown(container)).not.toContain('South Well');
  await user.click(screen.getByRole('button', { name: 'Remove filter: Pressure observer' }));
  expect(shown(container)).toContain('South Well');
});

it('narrows the list to one asset', async () => {
  stubOwners();
  const user = userEvent.setup();
  const { container } = renderPage();
  await screen.findByRole('button', { name: /South Well/ });
  await openFilters(user);
  await user.selectOptions(screen.getByLabelText('Asset'), wellSouth);
  expect(shown(container)).toContain('South Well');
  expect(shown(container)).not.toContain('North Well');
});

it('narrows the list to one connection', async () => {
  stubOwners();
  const user = userEvent.setup();
  const { container } = renderPage();
  await screen.findByRole('button', { name: /North Well/ });
  await openFilters(user);
  await user.selectOptions(screen.getByLabelText('Connection'), connectionSouth);
  expect(shown(container)).toContain('South Well');
  expect(shown(container)).not.toContain('North Well');
});

it('clearing filters restores every run, including after combining connection/asset/configuration filters', async () => {
  stubOwners();
  const user = userEvent.setup();
  const { container } = renderPage();
  await screen.findByRole('button', { name: /North Well/ });
  await openFilters(user);
  await user.selectOptions(screen.getByLabelText('Connection'), connectionNorth);
  await user.selectOptions(screen.getByLabelText('Asset'), wellNorth);
  await user.selectOptions(screen.getByLabelText('Configuration'), 'cfg-pressure');
  expect(shown(container)).toContain('North Well');
  expect(shown(container)).not.toContain('South Well');

  await user.click(screen.getAllByRole('button', { name: 'Clear filters' })[0]);
  expect(shown(container)).toContain('North Well');
  expect(shown(container)).toContain('South Well');
  expect((screen.getByLabelText('Connection') as HTMLSelectElement).value).toBe('');
  expect((screen.getByLabelText('Asset') as HTMLSelectElement).value).toBe('');
  expect((screen.getByLabelText('Configuration') as HTMLSelectElement).value).toBe('');
});

it('offers no connection/asset/configuration dropdowns when nothing is loaded to filter by', () => {
  render(<OperationsPage executions={[]} userId="u1" />);
  expect(screen.queryByLabelText('Connection')).toBeNull();
  expect(screen.queryByLabelText('Asset')).toBeNull();
  expect(screen.queryByLabelText('Configuration')).toBeNull();
});

// One logic on several wells of one connection makes one run per well (ADR-017). Each well gets its own row under its
// connection's heading, and the heading names the connection once, so no row repeats it, even when the same wells were
// also imported through another connection.
describe('one logic on several wells of one connection', () => {
  const rpoc7 = '11111111-1111-4111-8111-111111111111';
  const rpoc9 = '22222222-2222-4222-8222-222222222222';
  const rpoc7Elsewhere = '33333333-3333-4333-8333-333333333333';
  const heading = 'ForeSite - HOST (Kerberos, https)';
  const wells = [
    { id: rpoc7, name: 'RPOC-00007', ownerConnectionId: connectionNorth },
    { id: rpoc9, name: 'RPOC-00009', ownerConnectionId: connectionNorth },
    { id: rpoc7Elsewhere, name: 'RPOC-00007', ownerConnectionId: connectionSouth },
  ];
  const speedWatch = [{ id: 'cfg-speed', name: 'Speed watch', revisions: [
    { id: 'rev-speed', revisionNumber: 1, assetBindings: [{ assetId: rpoc7 }, { assetId: rpoc9 }] }] }];
  const speedRuns = [rpoc7, rpoc9].map((well, index) => ({ ...base, executionId: 'e-speed-' + index,
    logicInstanceId: 'cfg-speed', configurationRevisionId: 'rev-speed', assetId: well, assetIds: [well],
    requestedAtUtc: '2026-10-28T03:00:00Z' }));
  const renderSpeed = (runs: object[] = speedRuns) => {
    vi.stubGlobal('fetch', vi.fn(async (url: string) => {
      if (url === '/api/v1/assets/owners') return new Response(JSON.stringify([
        { connectionId: connectionNorth, connectionName: heading, assetCount: 2 },
        { connectionId: connectionSouth, connectionName: 'Second source', assetCount: 1 },
      ]));
      return new Response('{}', { status: 404 });
    }));
    return render(<OperationsPage executions={runs as never} configuredLogic={speedWatch as never}
      assets={wells as never} userId="u1" canReadAssets />);
  };

  it('gives each well its own row under one logic row, under the heading that names the connection', async () => {
    const user = userEvent.setup();
    const { container } = renderSpeed();
    // Both wells are healthy, so the logic row stays closed and says so.
    const toggle = await screen.findByRole('button', { name: 'Show the runs of Speed watch for each asset' });
    expect(toggle.textContent).toBe('2 assets');
    expect(toggle.getAttribute('aria-expanded')).toBe('false');
    expect(shown(container)).toContain('2 healthy');
    expect(screen.queryByRole('button', { name: /inspect run/ })).toBeNull();
    await user.click(toggle);
    expect(screen.getByRole('button', { name: /^RPOC-00007: inspect run/ }).textContent).toBe('RPOC-00007');
    expect(screen.getByRole('button', { name: /^RPOC-00009: inspect run/ }).textContent).toBe('RPOC-00009');
    expect(screen.queryByRole('button', { name: /RPOC-00007, RPOC-00009/ })).toBeNull();
    // Neither well's run hides behind the other's as an "earlier run".
    expect(screen.queryByRole('button', { name: /earlier run/ })).toBeNull();
    expect(container.querySelector('.run-group-heading')?.textContent).toContain(heading);
    expect(shown(container).split(heading)).toHaveLength(2);
  });

  it('opens the logic row by itself when a well needs a person, and sends earlier runs to the history of that well', async () => {
    const failed = [{ ...speedRuns[0], status: 'Failed' }, speedRuns[1],
      { ...speedRuns[0], executionId: 'e-speed-older', status: 'Completed', requestedAtUtc: '2026-10-28T02:00:00Z' }];
    const { container } = renderSpeed(failed);
    const toggle = await screen.findByRole('button', { name: 'Hide the runs of Speed watch for each asset' });
    expect(toggle.getAttribute('aria-expanded')).toBe('true');
    expect(shown(container)).toContain('1 failed');
    expect(shown(container)).toContain('1 healthy');
    // The failed well leads; its older run is reached through its own history, not a third level of rows.
    const rows = [...container.querySelectorAll('tbody tr:not(.run-group-row)')].map(row => row.textContent ?? '');
    expect(rows[1]).toContain('RPOC-00007');
    const history = screen.getByRole('link', { name: '1 earlier run' });
    expect(history.getAttribute('href')).toBe(runHistoryHash(rpoc7, 'cfg-speed', 'e-speed-0'));
  });

  it('keeps a closed logic row closed when a refresh brings a failure, and says so in its summary', async () => {
    const { container, rerender } = renderSpeed();
    const toggle = await screen.findByRole('button', { name: 'Show the runs of Speed watch for each asset' });
    rerender(<OperationsPage executions={[{ ...speedRuns[0], status: 'Failed' }, speedRuns[1]] as never}
      configuredLogic={speedWatch as never} assets={wells as never} userId="u1" canReadAssets />);
    expect(toggle.getAttribute('aria-expanded')).toBe('false');
    expect(shown(container)).toContain('1 failed');
    expect(shown(container)).toContain('1 healthy');
  });

  it('filters to one well without showing the run of the other well', async () => {
    const user = userEvent.setup();
    const { container } = renderSpeed();
    await screen.findByRole('button', { name: 'Show the runs of Speed watch for each asset' });
    await openFilters(user);
    await user.selectOptions(screen.getByLabelText('Asset'), 'RPOC-00009');
    // With one well left, its run is a row of its own, not a logic row of one.
    expect(screen.queryByRole('button', { name: /runs of Speed watch for each asset/ })).toBeNull();
    expect(screen.getByRole('button', { name: /^RPOC-00009: inspect run/ })).toBeTruthy();
    expect(shown(container)).toContain('RPOC-00009');
    expect(shown(container)).not.toContain('RPOC-00007');
  });

  it('still finds the run by its connection name and offers the wells by name', async () => {
    const user = userEvent.setup();
    const { container } = renderSpeed();
    await user.click(await screen.findByRole('button', { name: 'Show the runs of Speed watch for each asset' }));
    await user.type(screen.getByRole('searchbox', { name: 'Search' }), 'Kerberos');
    expect(shown(container)).toContain('RPOC-00009');
    await user.clear(screen.getByRole('searchbox', { name: 'Search' }));
    await user.type(screen.getByRole('searchbox', { name: 'Search' }), 'no such connection');
    expect(shown(container)).not.toContain('RPOC-00009');
    await user.clear(screen.getByRole('searchbox', { name: 'Search' }));
    await openFilters(user);
    const options = [...(screen.getByLabelText('Asset') as HTMLSelectElement).options].map(option => option.textContent);
    // The connection is a filter of its own; a choice names it only to tell the RPOC-00007 namesakes apart.
    expect(options).toContain('RPOC-00009');
    expect(options).toContain(`RPOC-00007 (${heading})`);
  });
});
