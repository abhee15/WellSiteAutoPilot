import { afterEach, expect, it, vi } from 'vitest';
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
