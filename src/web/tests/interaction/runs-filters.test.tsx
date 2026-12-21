import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { OperationsPage } from '../../src/views/OperationsPage';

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
    assetId: null, requestedAtUtc: '2026-10-28T03:00:00Z' },
  { ...base, executionId: 'e-fill', logicInstanceId: 'cfg-fill', configurationRevisionId: 'rev-fill',
    assetId: null, requestedAtUtc: '2026-10-28T02:00:00Z' },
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

// A configured run over several wells sits under its connection's heading. The heading names the connection once, so
// the asset cell must not repeat it after every well, even when the same wells were also imported through another
// connection.
describe('a run over several wells of one connection', () => {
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
  const speedRun = { ...base, executionId: 'e-speed', logicInstanceId: 'cfg-speed', configurationRevisionId: 'rev-speed',
    assetId: null, requestedAtUtc: '2026-10-28T03:00:00Z' };
  const renderSpeed = () => {
    vi.stubGlobal('fetch', vi.fn(async (url: string) => {
      if (url === '/api/v1/assets/owners') return new Response(JSON.stringify([
        { connectionId: connectionNorth, connectionName: heading, assetCount: 2 },
        { connectionId: connectionSouth, connectionName: 'Second source', assetCount: 1 },
      ]));
      return new Response('{}', { status: 404 });
    }));
    return render(<OperationsPage executions={[speedRun] as never} configuredLogic={speedWatch as never}
      assets={wells as never} userId="u1" canReadAssets />);
  };

  it('names each well once, under the heading that names the connection', async () => {
    const { container } = renderSpeed();
    const asset = await screen.findByRole('button', { name: /^RPOC-00007, RPOC-00009: inspect run/ });
    expect(asset.textContent).toBe('RPOC-00007, RPOC-00009');
    expect(container.querySelector('.run-group-heading')?.textContent).toContain(heading);
    expect(shown(container).split(heading)).toHaveLength(2);
  });

  it('still finds the run by its connection name and offers the wells by name', async () => {
    const user = userEvent.setup();
    const { container } = renderSpeed();
    await screen.findByRole('button', { name: /RPOC-00009/ });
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
