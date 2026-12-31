      return response([onAsset(1, 95, { ...approved, readyToExecute: true }), onAsset(2, 96, { ...approved, readyToExecute: true }),
        onAsset(3, 97, { ...approved, readyToExecute: false })]);
    }
    if (url === '/api/v1/control/kill-switch') return response({ engaged: false, autonomousControlEnabled: true });
    return response([]);
  }));
  render(<RecommendationsPage userId={userId} permissions={['recommendations.read', 'recommendations.decide', 'control.manage']}
    configuredLogic={[{ id: logicId, name: 'Speed window' }] as never} />);
  const toggle = await screen.findByRole('button', { name: 'Hide the proposals of Speed window for each asset' });
  expect(toggle.getAttribute('aria-expanded')).toBe('true');
  expect(screen.getByText('2 ready to execute')).toBeTruthy();
  expect(screen.getByText('Proposal 1')).toBeTruthy();
  expect(screen.getByText('Proposal 2')).toBeTruthy();
  // Approved but no longer executable is a closed decision, out of the default view.
  expect(screen.queryByText('Proposal 3')).toBeNull();
  expect(screen.getAllByRole('button', { name: 'Execute' })).toHaveLength(2);
});import { afterEach, expect, it, vi } from 'vitest';
import { cleanup, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { RecommendationsPage } from '../../src/views/RecommendationsPage';

const userId = '11111111-1111-4111-8111-111111111111';
const id = (n: number) => `88888888-8888-4888-8888-${String(n).padStart(12, '0')}`;
const proposal = (n: number, run: number) => ({
  id: id(n), assetId: id(90), executionId: id(run), moduleId: 'pump.watch',
  status: 'Created', canDecide: true, command: `Proposal ${n}`, suggestedValue: n,
  createdAtUtc: new Date(Date.now() - n * 1000).toISOString(),
  expiresAtUtc: new Date(Date.now() + 3600000).toISOString(),
});
const response = (value: unknown, status = 200) => new Response(JSON.stringify(value), { status });
afterEach(() => { cleanup(); vi.unstubAllGlobals(); window.location.hash = ''; });

function fixture() {
  const items = [proposal(1, 11), proposal(2, 11), proposal(3, 12), proposal(4, 13), proposal(5, 14)];
  const extra = proposal(6, 11);
  const state = { scopedFailure: false, counts: null as null | object };
  const http = vi.fn(async (url: string) => {
    if (url.startsWith('/api/v1/recommendations?')) {
      const run = new URL(url, 'http://localhost').searchParams.get('executionId');
      return run ? state.scopedFailure ? response({}, 403) : response([...items, extra].filter(item => item.executionId === run)) : response(items);
    }
    if (url === '/api/v1/recommendations/counts') return state.counts ? response(state.counts) : response({}, 500);
    if (url.startsWith('/api/v1/recommendations/')) return response(proposal(70, 77));
    if (url === '/api/v1/control/kill-switch') return response({ engaged: false, autonomousControlEnabled: true });
    return response([]);
  });
  vi.stubGlobal('fetch', http);
  const view = render(<RecommendationsPage userId={userId} permissions={['recommendations.read', 'recommendations.decide', 'executions.read']} />);
  return { http, state, ...view };
}

it('lists every proposal without picking a run; a logic on one asset is plain rows (ADR-017)', async () => {
  const { http } = fixture();
  expect(await screen.findByText('Proposal 1')).toBeTruthy();
  for (const n of [2, 3, 4, 5]) expect(screen.getByText(`Proposal ${n}`)).toBeTruthy();
  expect(screen.queryByRole('combobox', { name: 'Recommendation runs' })).toBeNull();
  expect(screen.queryByRole('button', { name: /for each asset/ })).toBeNull();
  expect(http.mock.calls.some(([url]) => String(url).includes('executionId='))).toBe(false);
});

it('puts the proposals of a logic that runs once per asset under one row, open while any awaits a decision', async () => {
  const logicId = id(40);
  const onAsset = (n: number, asset: number, extra: Record<string, unknown> = {}) =>
    ({ ...proposal(n, 20 + n), assetId: id(asset), configuredLogicId: logicId, ...extra });
  const items = [onAsset(1, 91), onAsset(2, 92), onAsset(3, 93, { status: 'Approved' })];
  const state = { items };
  vi.stubGlobal('fetch', vi.fn(async (url: string) => {
    if (url.startsWith('/api/v1/recommendations?')) return response(state.items);
    if (url === '/api/v1/control/kill-switch') return response({ engaged: false, autonomousControlEnabled: true });
    return response([]);
  }));
  const view = render(<RecommendationsPage userId={userId} permissions={['recommendations.read', 'recommendations.decide']}
    configuredLogic={[{ id: logicId, name: 'Pump watch' }] as never} />);
  const toggle = await screen.findByRole('button', { name: 'Hide the proposals of Pump watch for each asset' });
  expect(toggle.getAttribute('aria-expanded')).toBe('true');
  expect(toggle.textContent).toBe('2 assets');
  expect(screen.getByText('2 awaiting decision')).toBeTruthy();
  expect(view.container.querySelectorAll('tr.run-asset-row')).toHaveLength(2);
  await userEvent.setup().click(toggle);
  expect(screen.queryByText('Proposal 1')).toBeNull();
  expect(screen.getByRole('button', { name: 'Show the proposals of Pump watch for each asset' }).getAttribute('aria-expanded')).toBe('false');
  // A refresh with a new proposal changes the summary, never whether the row is open.
  state.items = [...items, onAsset(4, 94)];
  await userEvent.setup().click(screen.getByRole('button', { name: 'Reload inbox' }));
  expect(await screen.findByText('3 awaiting decision')).toBeTruthy();
  expect(screen.getByRole('button', { name: 'Show the proposals of Pump watch for each asset' }).textContent).toBe('3 assets');
  expect(screen.queryByText('Proposal 4')).toBeNull();
});

it('preserves direct review links outside the loaded runs', async () => {
  window.location.hash = '#recommendations/' + id(70);
  fixture();
  expect(await screen.findByRole('region', { name: 'Recommendation decision review' })).toBeTruthy();
  expect(screen.getByRole('link', { name: 'See the run that produced this' }).getAttribute('href')).toBe('#operations/' + id(77));
});

it('routes a command deep link to its open-command context instead of attempting recommendation review', async () => {
  window.location.hash = '#recommendations/actions%2F' + id(50);
  const { http } = fixture();
  expect(await screen.findByText(/no longer in the authorized open-command list/)).toBeTruthy();
  expect(http.mock.calls.some(([url]) => url.includes('/recommendations/actions'))).toBe(false);
  expect(screen.queryByRole('region', { name: 'Recommendation decision review' })).toBeNull();
});

it('shows the server totals on the summary cards instead of counting the loaded page', async () => {
  const { state } = fixture();
  state.counts = { awaiting: 137, readyToExecute: 6, expired: 4, decided: 900 };
  render(<RecommendationsPage userId={userId} permissions={['recommendations.read', 'executions.read']} />);
  expect(await screen.findAllByText('137')).not.toHaveLength(0);
  expect(screen.getAllByText('900')).not.toHaveLength(0);
  expect(screen.getAllByText('6')).not.toHaveLength(0);
});

it('keeps an approval that still waits to be executed in view, with its logic row open (gap 70)', async () => {
  const logicId = id(41);
  const onAsset = (n: number, asset: number, extra: Record<string, unknown> = {}) =>
    ({ ...proposal(n, 30 + n), assetId: id(asset), configuredLogicId: logicId, ...extra });
  const approved = { status: 'Approved', decisionBy: 'FIELD\\reviewer', decisionAtUtc: new Date().toISOString() };
  vi.stubGlobal('fetch', vi.fn(async (url: string) => {
    if (url.startsWith('/api/v1/recommendations?')) {
      return response([onAsset(1, 95, { ...approved, readyToExecute: true }), onAsset(2, 96, { ...approved, readyToExecute: true }),
        onAsset(3, 97, { ...approved, readyToExecute: false })]);
    }
    if (url === '/api/v1/control/kill-switch') return response({ engaged: false, autonomousControlEnabled: true });
    return response([]);
  }));
  render(<RecommendationsPage userId={userId} permissions={['recommendations.read', 'recommendations.decide', 'control.manage']}
    configuredLogic={[{ id: logicId, name: 'Speed window' }] as never} />);
  const toggle = await screen.findByRole('button', { name: 'Hide the proposals of Speed window for each asset' });
  expect(toggle.getAttribute('aria-expanded')).toBe('true');
  expect(screen.getByText('2 ready to execute')).toBeTruthy();
  expect(screen.getByText('Proposal 1')).toBeTruthy();
  expect(screen.getByText('Proposal 2')).toBeTruthy();
  // Approved but no longer executable is a closed decision, out of the default view.
  expect(screen.queryByText('Proposal 3')).toBeNull();
  expect(screen.getAllByRole('button', { name: 'Execute' })).toHaveLength(2);
});
