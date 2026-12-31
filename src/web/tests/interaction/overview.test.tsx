import { afterEach, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { OverviewPage } from '../../src/views/OverviewPage';
import { SummaryCard } from '../../src/components/common';

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});
const response = (value: unknown) => new Response(JSON.stringify(value), { status: 200 });
const permissions = ['recommendations.read', 'executions.read', 'assets.read', 'configured-logic.read'];
const props = {
  permissions,
  systemInfo: null,
  isLoaded: true,
  assets: [{ id: 'a1', name: 'North Well' }],
  configuredLogic: [{ id: 'c1', name: 'Pressure watch' }],
  executions: [{ logicInstanceId: 'c1', status: 'Completed', requestedAtUtc: new Date().toISOString() }],
};

it('puts what needs a person first, with a link to act on it', async () => {
  vi.stubGlobal(
    'fetch',
    vi.fn(async () =>
      response([
        {
          id: 'r1',
          assetId: 'a1',
          executionId: 'e1',
          command: 'Set frequency',
          suggestedValue: 48,
          unit: 'Hz',
          canDecide: true,
          status: 'Pending',
          expiresAtUtc: new Date(Date.now() + 3600_000).toISOString(),
        },
      ]),
    ),
  );
  render(<OverviewPage {...(props as never)} />);
  expect(await screen.findByRole('region', { name: 'Awaiting your decision' })).toBeTruthy();
  expect(screen.getByText('Set frequency: 48 Hz')).toBeTruthy();
  expect(screen.getByRole('link', { name: 'Review change' }).getAttribute('href')).toBe('#recommendations/r1');
});

it('shows repeated identical proposals for one asset as a single reviewable row', async () => {
  const proposal = (id: string, minutes: number) => ({
    id,
    assetId: 'a1',
    configuredLogicId: 'c1',
    executionId: 'e' + id,
    command: 'Set frequency',
    suggestedValue: 48,
    unit: 'Hz',
    canDecide: true,
    status: 'Pending',
    createdAtUtc: new Date(Date.now() - minutes * 60_000).toISOString(),
    expiresAtUtc: new Date(Date.now() + 3600_000).toISOString(),
  });
  vi.stubGlobal(
    'fetch',
    vi.fn(async () => response([proposal('r1', 30), proposal('r2', 5), proposal('r3', 60)])),
  );
  render(<OverviewPage {...(props as never)} />);
  const group = within(await screen.findByRole('region', { name: 'Awaiting your decision' }));
  expect(group.getAllByRole('listitem')).toHaveLength(1);
  expect(group.getByText(/Pressure watch · 3 runs proposed this/)).toBeTruthy();
  expect(group.getByRole('link', { name: 'Review change' }).getAttribute('href')).toBe('#recommendations/r2');
});

it('says so when nothing needs attention  without the generic Shadow footer', async () => {
  vi.stubGlobal(
    'fetch',
    vi.fn(async () => response([])),
  );
  render(
    <OverviewPage
      {...(props as never)}
      executions={[{ logicInstanceId: 'c1', status: 'Completed', requestedAtUtc: new Date().toISOString() }] as never}
    />,
  );
  expect(await screen.findByText('Nothing is waiting for your decision.')).toBeTruthy();
  expect(screen.queryByText(/nothing is sent to equipment/)).toBeNull();
});

it('guides a brand-new installation to the first asset', async () => {
  vi.stubGlobal(
    'fetch',
    vi.fn(async () => response([])),
  );
  render(<OverviewPage {...(props as never)} assets={[]} configuredLogic={[]} executions={[]} />);
  expect(await screen.findByText(/No assets yet/)).toBeTruthy();
});

it('links each Overview KPI to its authorized page, including when the count is zero', () => {
  vi.stubGlobal(
    'fetch',
    vi.fn(async () => response([])),
  );
  render(
    <OverviewPage
      {...(props as never)}
      permissions={[...permissions, 'connections.read']}
      systemHealth={{ unhealthyCount: 0 } as never}
    />,
  );
  const glance = within(screen.getByRole('region', { name: 'At a glance' }));
  const destinations = [
    [/^Decisions waiting/i, '#recommendations'],
    [/^Failed runs/i, '#operations'],
    [/^Connections/i, '#connections'],
    [/^Services/i, '#status'],
    [/^Assets running logic/i, '#logic'],
  ] as const;
  for (const [label, href] of destinations) {
    const link = glance.getByRole('link', { name: label });
    expect(link.getAttribute('href')).toBe(href);
    expect(link.classList.contains('summary-card-link')).toBe(true);
    expect(link.hasAttribute('aria-pressed')).toBe(false);
  }
  expect(glance.getByRole('link', { name: /^Services/ }).textContent).toContain('All healthy');
});

it('never links to an inaccessible Status page, but permits status-only readers', () => {
  vi.stubGlobal(
    'fetch',
    vi.fn(async () => response([])),
  );
  const view = render(<OverviewPage {...(props as never)} permissions={['executions.read']} />);
  expect(
    within(screen.getByRole('region', { name: 'At a glance' })).queryByRole('link', {
      name: /^Services/,
    }),
  ).toBeNull();
  view.unmount();
  render(<OverviewPage {...(props as never)} permissions={['connections.read']} />);
  const glance = within(screen.getByRole('region', { name: 'At a glance' }));
  expect(glance.getByRole('link', { name: /^Services/ }).getAttribute('href')).toBe('#status');
  expect(glance.queryByRole('link', { name: /Failed runs/ })).toBeNull();
});

it('preserves SummaryCard filter buttons when a card does not navigate', () => {
  const onSelect = vi.fn();
  render(<SummaryCard label="Active executions" value="3" detail="Running" onSelect={onSelect} selected />);
  const button = screen.getByRole('button', { name: /Active executions/ });
  expect(button.getAttribute('aria-pressed')).toBe('true');
  expect(button.querySelector('.summary-card-cue')?.getAttribute('aria-hidden')).toBe('true');
  fireEvent.click(button);
  expect(onSelect).toHaveBeenCalledOnce();
  expect(screen.queryByRole('link')).toBeNull();
});

const run = (executionId: string, extra: Record<string, unknown> = {}) => ({
  executionId,
  assetId: 'a1',
  moduleId: 'esp-optimizer',
  status: 'Completed',
  requestedAtUtc: new Date(Date.now() - 60_000).toISOString(),
  ...extra,
});

it('lists the latest five runs, newest first, naming the asset and linking to the run', async () => {
  vi.stubGlobal(
    'fetch',
    vi.fn(async () => response([])),
  );
  const runs = Array.from({ length: 7 }, (_, index) =>
    run(`e${index}`, {
      requestedAtUtc: new Date(Date.now() - (index + 1) * 600_000).toISOString(),
    }),
  );
  render(<OverviewPage {...(props as never)} executions={[...runs].reverse() as never} />);
  const list = (await screen.findByRole('region', { name: 'Latest runs' })).querySelectorAll('li');
  expect(list).toHaveLength(5);
  expect(list[0].textContent).toContain('North Well');
  expect(list[0].querySelector('a')?.getAttribute('href')).toBe('#operations/e0');
  expect(list[4].querySelector('a')?.getAttribute('href')).toBe('#operations/e4');
});

it('names both assets of a run that combines two roles', async () => {
  vi.stubGlobal(
    'fetch',
    vi.fn(async () => response([])),
  );
  render(
    <OverviewPage
      {...(props as never)}
      assets={
        [
          { id: 'a1', name: 'North Well' },
          { id: 'a2', name: 'South Well' },
        ] as never
      }
      configuredLogic={
        [
          {
            id: 'c1',
            name: 'Pressure watch',
            revisions: [
              {
                id: 'rev2',
                revisionNumber: 2,
                assetBindings: [
                  { role: 'primary', assetId: 'a1' },
                  { role: 'secondary', assetId: 'a2' },
                ],
              },
            ],
          },
        ] as never
      }
      executions={
        [
          run('e1', {
            assetId: null,
            assetIds: ['a1', 'a2'],
            assetExternalId: null,
            logicInstanceId: 'c1',
            configurationRevisionId: 'rev2',
          }),
        ] as never
      }
    />,
  );
  const panel = await screen.findByRole('region', { name: 'Latest runs' });
  expect(panel.querySelector('a[href="#operations/e1"]')?.textContent).toBe('Pressure watch');
  expect(panel.querySelector('li')?.textContent).toContain('North Well, South Well');
});

it('still lists a run that has no request time, without a time, and never throws', async () => {
  vi.stubGlobal(
    'fetch',
    vi.fn(async () => response([])),
  );
  render(<OverviewPage {...(props as never)} executions={[run('e1', { requestedAtUtc: undefined })] as never} />);
  const item = (await screen.findByRole('region', { name: 'Latest runs' })).querySelector('li') as HTMLElement;
  expect(item.querySelector('time')).toBeNull();
  expect(item.textContent).toContain('North Well');
});

it('leaves the panel out when there are no runs to show', async () => {
  vi.stubGlobal(
    'fetch',
    vi.fn(async () => response([])),
  );
  render(<OverviewPage {...(props as never)} executions={[]} />);
  await screen.findByText('Nothing is waiting for your decision.');
  expect(screen.queryByText(/no recorded runs yet/)).toBeNull();
  expect(screen.queryByRole('region', { name: 'Latest runs' })).toBeNull();
});

it('resolves missing configured run asset names outside the 100-asset snapshot with owning Connection', async () => {
  const well = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa';
  const owner = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb';
  const http = vi.fn(async (url: string) => {
    if (url === '/api/v1/assets/' + well) return response({ id: well, name: 'RPOC_00002', ownerConnectionId: owner });
    if (url === '/api/v1/assets/owners')
      return response([{ connectionId: owner, connectionName: 'ForeSite Production', assetCount: 1500 }]);
    return response([]);
  });
  vi.stubGlobal('fetch', http);
  render(
    <OverviewPage
      {...(props as never)}
      assets={[]}
      userId="11111111-1111-4111-8111-111111111111"
      configuredLogic={[{ id: 'cfg', revisions: [{ id: 'rev', assetBindings: [{ assetId: well }] }] }] as never}
      executions={
        [
          run('e1', {
            assetId: well,
            assetIds: [well],
            assetExternalId: null,
            logicInstanceId: 'cfg',
            configurationRevisionId: 'rev',
          }),
        ] as never
      }
    />,
  );
  // The row names the well; its connection is added only when two wells share a name.
  expect(await screen.findByText('RPOC_00002')).toBeTruthy();
  expect(http.mock.calls.some(([url]) => url === '/api/v1/assets/' + well)).toBe(true);
});

it('groups a scheduled failed run under the connection of the asset it ran for and omits the connection from the row', async () => {
  const well = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa';
  const owner = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb';
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string) => {
      if (url === '/api/v1/assets/' + well) return response({ id: well, name: 'RPOC_00002', ownerConnectionId: owner });
      if (url === '/api/v1/assets/owners')
        return response([{ connectionId: owner, connectionName: 'ForeSite Production', assetCount: 1 }]);
      return response([]);
    }),
  );
  render(
    <OverviewPage
      {...(props as never)}
      assets={[]}
      userId="11111111-1111-4111-8111-111111111111"
      configuredLogic={[{ id: 'cfg', revisions: [{ id: 'rev', assetBindings: [{ assetId: well }] }] }] as never}
      executions={
        [
          run('e1', {
            status: 'Failed',
            assetId: well,
            assetIds: [well],
            assetExternalId: null,
            logicInstanceId: 'cfg',
            configurationRevisionId: 'rev',
          }),
        ] as never
      }
    />,
  );
  const failed = await screen.findByRole('region', { name: /Failed runs/ });
  expect(await within(failed).findByText('ForeSite Production')).toBeTruthy();
  expect(failed.textContent).toContain('RPOC_00002');
  expect(failed.textContent).not.toContain('RPOC_00002 (');
  expect(failed.textContent).not.toContain('Connection not known');
});

it('keeps KPIs above Latest runs and offers one Inspect action for multiple unconfirmed commands', async () => {
  const actionId = '22222222-2222-4222-8222-222222222222';
  const actions = [actionId, '33333333-3333-4333-8333-333333333333'].map((id) => ({
    id,
    recommendationId: '44444444-4444-4444-8444-444444444444',
    executionId: 'e1',
    assetId: 'a1',
    command: 'Set speed',
    value: 48,
    unit: 'Hz',
    gateCode: 'SINK_AMBIGUOUS',
    status: 'Ambiguous',
    createdAtUtc: new Date().toISOString(),
  }));
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string) => response(url.startsWith('/api/v1/control/actions?') ? actions : [])),
  );
  render(<OverviewPage {...(props as never)} executions={[run('e1')] as never} />);
  const link = await screen.findByRole('link', { name: 'Inspect actions' });
  expect(screen.getAllByRole('link', { name: 'Inspect actions' })).toHaveLength(1);
  expect(link.getAttribute('href')).toBe('#recommendations/actions%2F' + actionId);
  const metrics = screen.getByRole('region', { name: 'At a glance' });
  const latest = screen.getByRole('region', { name: 'Latest runs' });
  expect(metrics.compareDocumentPosition(latest) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
});

it('keeps a passive metric quiet and pairs an attention count with a shape and text', () => {
  const { rerender } = render(
    <SummaryCard label="Services needing attention" value="2" detail="" href="#status" tone="warning" />,
  );
  const card = screen.getByRole('link', { name: 'Services needing attention 2' });
  expect(card.querySelector('.status-indicator')?.getAttribute('data-tone')).toBe('warning');
  expect(card.querySelector('.summary-card-cue')?.getAttribute('aria-hidden')).toBe('true');
  rerender(<SummaryCard label="Services needing attention" value="0" detail="" />);
  expect(screen.queryByRole('link')).toBeNull();
  expect(document.querySelector('.summary-card-cue')).toBeNull();
  expect(document.querySelector('.status-indicator')).toBeNull();
});

it('shows the connections count with how many failed their last check, apart from Services', async () => {
  const stamp = new Date().toISOString();
  const connection = (n: number, outcome: string) => ({
    id: `00000000-0000-4000-8000-00000000000${n}`,
    name: `Connection ${n}`,
    adapterKey: 'foresite',
    settingsVersion: 1,
    settings: {},
    revision: 1,
    isEnabled: true,
    createdAtUtc: stamp,
    updatedAtUtc: stamp,
    lastTest: { outcome, message: '', actingAs: null, testedAtUtc: stamp, testedRevision: 1 },
    lastTestIsCurrent: true,
    hasImports: false,
  });
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string) =>
      response(url === '/api/v1/connections' ? [connection(1, 'Healthy'), connection(2, 'Unreachable')] : []),
    ),
  );
  render(
    <OverviewPage
      {...(props as never)}
      permissions={[...permissions, 'connections.read']}
      systemHealth={{ unhealthyCount: 0 } as never}
    />,
  );
  const glance = within(screen.getByRole('region', { name: 'At a glance' }));
  const card = await glance.findByRole('link', { name: /^Connections 2/ });
  expect(card.textContent).toContain('1 needs attention');
  expect(card.getAttribute('href')).toBe('#connections');
  expect(glance.getByRole('link', { name: /^Services/ }).textContent).toContain('All healthy');
});

it('counts assets running logic from active configurations only', async () => {
  vi.stubGlobal(
    'fetch',
    vi.fn(async () => response([])),
  );
  render(
    <OverviewPage
      {...(props as never)}
      configuredLogic={
        [
          {
            id: 'c1',
            name: 'Pressure watch',
            activeRevisionId: 'r1',
            revisions: [{ id: 'r1', mode: 'Shadow', assetBindings: [{ assetId: 'a1' }, { assetId: 'a2' }] }],
          },
          {
            id: 'c2',
            name: 'Draft only',
            revisions: [{ id: 'r2', mode: 'Shadow', assetBindings: [{ assetId: 'a3' }] }],
          },
        ] as never
      }
    />,
  );
  const card = within(screen.getByRole('region', { name: 'At a glance' })).getByRole('link', {
    name: /^Assets running logic/,
  });
  expect(card.textContent).toContain('2');
  expect(card.textContent).toContain('In active configurations');
});

it('lists the assets that have active logic with what each needs, most urgent first', async () => {
  vi.stubGlobal(
    'fetch',
    vi.fn(async () => response([])),
  );
  render(
    <OverviewPage
      {...(props as never)}
      assets={
        [
          { id: 'a1', name: 'North Well' },
          { id: 'a2', name: 'South Well' },
        ] as never
      }
      configuredLogic={
        [
          {
            id: 'c1',
            name: 'Pressure watch',
            activeRevisionId: 'r1',
            revisions: [{ id: 'r1', mode: 'Recommendation', assetBindings: [{ assetId: 'a1' }, { assetId: 'a2' }] }],
          },
        ] as never
      }
      executions={
        [
          run('e1', { assetId: 'a1', logicInstanceId: 'c1', status: 'Failed' }),
          run('e2', { assetId: 'a2', logicInstanceId: 'c1', status: 'Completed' }),
        ] as never
      }
    />,
  );
  const panel = await screen.findByRole('region', { name: 'Assets running logic' });
  const rows = within(panel).getAllByRole('listitem');
  expect(rows).toHaveLength(2);
  expect(rows[0]!.textContent).toContain('North Well');
  expect(rows[0]!.textContent).toContain('Failed');
  expect(rows[0]!.textContent).toContain('Pressure watch');
  expect(rows[1]!.textContent).toContain('South Well');
  expect(rows[1]!.textContent).toContain('OK');
  expect(within(panel).queryByRole('button', { name: /Show all/ })).toBeNull();
  expect(within(panel).getByRole('link', { name: 'North Well' }).getAttribute('href')).toBe('#assets/a1');
});

it('shows the first five assets with logic and expands the rest in place', async () => {
  vi.stubGlobal(
    'fetch',
    vi.fn(async () => response([])),
  );
  const ids = ['a1', 'a2', 'a3', 'a4', 'a5', 'a6', 'a7'];
  render(
    <OverviewPage
      {...(props as never)}
      assets={ids.map((id) => ({ id, name: `Well ${id}` })) as never}
      configuredLogic={
        [
          {
            id: 'c1',
            name: 'Pressure watch',
            activeRevisionId: 'r1',
            revisions: [{ id: 'r1', mode: 'Shadow', assetBindings: ids.map((assetId) => ({ assetId })) }],
          },
        ] as never
      }
    />,
  );
  const panel = await screen.findByRole('region', { name: 'Assets running logic' });
  expect(within(panel).getAllByRole('listitem')).toHaveLength(5);
  const toggle = within(panel).getByRole('button', { name: 'Show all 7' });
  expect(toggle.getAttribute('aria-expanded')).toBe('false');
  fireEvent.click(toggle);
  expect(within(panel).getAllByRole('listitem')).toHaveLength(7);
  expect(within(panel).getByRole('button', { name: 'Show fewer' }).getAttribute('aria-expanded')).toBe('true');
});

it('leaves the assets-with-logic panel out when nothing has active logic', async () => {
  vi.stubGlobal(
    'fetch',
    vi.fn(async () => response([])),
  );
  render(<OverviewPage {...(props as never)} />);
  await screen.findByText('Nothing is waiting for your decision.');
  expect(screen.queryByRole('region', { name: 'Assets running logic' })).toBeNull();
});

it('shows the approved modules total and says "at least" when the lists are full', async () => {
  const manifest = (moduleId: string, version: string) =>
    JSON.stringify({ moduleId, version, executionProfile: 'Shadow', assetRequirements: [], dataRequirements: [] });
  const module = (moduleId: string, version: string) => ({
    moduleId,
    version,
    isEnabled: true,
    runtime: 'DotNet',
    manifestJson: manifest(moduleId, version),
  });
  const proposals = Array.from({ length: 50 }, (_, index) => ({
    id: 'r' + index,
    assetId: 'a1',
    executionId: 'e' + index,
    command: 'Set frequency',
    suggestedValue: 48 + index,
    unit: 'Hz',
    canDecide: true,
    status: 'Pending',
    expiresAtUtc: new Date(Date.now() + 3600_000).toISOString(),
  }));
  vi.stubGlobal(
    'fetch',
    vi.fn(async () => response(proposals)),
  );
  render(
    <OverviewPage
      {...(props as never)}
      permissions={[...permissions, 'logic.read']}
      modules={[module('a', '1'), module('a', '2'), module('b', '1')] as never}
    />,
  );
  const glance = within(screen.getByRole('region', { name: 'At a glance' }));
  expect(glance.getByRole('link', { name: /^Approved modules/ }).textContent).toContain('2');
  expect(glance.getByRole('link', { name: /^Approved modules/ }).getAttribute('href')).toBe('#logic/modules');
  expect((await glance.findByRole('link', { name: /^Decisions waiting/ })).textContent).toContain('50+');
});

it('says how long the longest-waiting decision has waited, and compares failed runs with the day before', async () => {
  const proposal = (id: string, minutes: number) => ({
    id,
    assetId: 'a1',
    executionId: 'e' + id,
    command: 'Set frequency',
    suggestedValue: 48,
    unit: 'Hz',
    canDecide: true,
    status: 'Pending',
    createdAtUtc: new Date(Date.now() - minutes * 60_000).toISOString(),
    expiresAtUtc: new Date(Date.now() + 3600_000).toISOString(),
  });
  vi.stubGlobal(
    'fetch',
    vi.fn(async () => response([proposal('r1', 40), proposal('r2', 5)])),
  );
  const failedAgo = (id: string, hours: number) => ({
    executionId: id,
    logicInstanceId: 'c1',
    status: 'Failed',
    requestedAtUtc: new Date(Date.now() - hours * 3_600_000).toISOString(),
  });
  render(
    <OverviewPage
      {...(props as never)}
      executions={[failedAgo('f1', 1), failedAgo('f2', 2), failedAgo('f3', 3), failedAgo('f4', 30)] as never}
    />,
  );
  const glance = within(await screen.findByRole('region', { name: 'At a glance' }));
  expect(await glance.findByText('Oldest 40 minutes ago')).toBeTruthy();
  expect(glance.getByText('Last 24 hours, up 2')).toBeTruthy();
});

it('keeps the plain 24-hour note when the loaded runs stop at their limit', async () => {
  vi.stubGlobal(
    'fetch',
    vi.fn(async () => response([])),
  );
  const many = Array.from({ length: 1000 }, (_, index) => ({
    executionId: 'x' + index,
    logicInstanceId: 'c1',
    status: 'Completed',
    requestedAtUtc: new Date(Date.now() - 3_600_000).toISOString(),
  }));
  render(<OverviewPage {...(props as never)} executions={many as never} />);
  const glance = within(await screen.findByRole('region', { name: 'At a glance' }));
  expect(glance.getByText('In the last 24 hours')).toBeTruthy();
});

it('lists the wells one logic failed on in one line, without repeating the connection its group already names', async () => {
  const wells = ['aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaa7', 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaa9'];
  const owner = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb';
  const elsewhere = 'cccccccc-cccc-4ccc-8ccc-cccccccccccc';
  const heading = 'ForeSite - HOST (Kerberos, https)';
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string) =>
      url === '/api/v1/assets/owners'
        ? response([
            { connectionId: owner, connectionName: heading, assetCount: 2 },
            { connectionId: elsewhere, connectionName: 'Second source', assetCount: 1 },
          ])
        : response([]),
    ),
  );
  render(
    <OverviewPage
      {...(props as never)}
      assets={
        [
          { id: wells[0], name: 'RPOC-00007', ownerConnectionId: owner },
          { id: wells[1], name: 'RPOC-00009', ownerConnectionId: owner },
          // The same well imported through another connection must not pull the heading's name back into the row.
          { id: 'dddddddd-dddd-4ddd-8ddd-dddddddddddd', name: 'RPOC-00007', ownerConnectionId: elsewhere },
        ] as never
      }
      userId="11111111-1111-4111-8111-111111111111"
      configuredLogic={
        [{ id: 'cfg', revisions: [{ id: 'rev', assetBindings: wells.map((assetId) => ({ assetId })) }] }] as never
      }
      executions={
        // One logic on two wells makes two runs, one per well; each fails on its own.
        wells.map((well, index) =>
          run('e' + index, {
            status: 'Failed',
            assetId: well,
            assetIds: [well],
            assetExternalId: null,
            logicInstanceId: 'cfg',
            configurationRevisionId: 'rev',
          }),
        ) as never
      }
    />,
  );
  const failed = await screen.findByRole('region', { name: /Failed runs/ });
  expect(await within(failed).findByText(heading)).toBeTruthy();
  // One logic on two wells is one line naming both wells and how many failed (ADR-017), not a line per well.
  expect(within(failed).getByText('RPOC-00007, RPOC-00009')).toBeTruthy();
  expect(failed.textContent).toContain('2 of 2 assets failed');
  expect(failed.textContent?.split(heading)).toHaveLength(2);
});

it('reads a logic that failed on several of its assets as one line, and its latest run as how its assets went (ADR-017)', async () => {
  vi.stubGlobal(
    'fetch',
    vi.fn(async () => response([])),
  );
  const wells = ['w1', 'w2', 'w3'];
  const runOn = (id: string, asset: string, status: string) =>
    run(id, { status, assetId: asset, assetIds: [asset], logicInstanceId: 'cfg', configurationRevisionId: 'rev' });
  render(
    <OverviewPage
      {...(props as never)}
      assets={wells.map((id) => ({ id, name: id.toUpperCase() })) as never}
      configuredLogic={
        [
          {
            id: 'cfg',
            name: 'Pump watch',
            revisions: [{ id: 'rev', assetBindings: wells.map((assetId) => ({ assetId })) }],
          },
        ] as never
      }
      executions={[runOn('e1', 'w1', 'Failed'), runOn('e2', 'w2', 'Failed'), runOn('e3', 'w3', 'Completed')] as never}
    />,
  );
  const failed = await screen.findByRole('region', { name: /Failed runs/ });
  expect(within(failed).getAllByRole('link', { name: 'See assets' })).toHaveLength(1);
  expect(within(failed).getByRole('link', { name: 'See assets' }).getAttribute('href')).toBe('#logic/cfg');
  expect(failed.textContent).toContain('2 of 3 assets failed');
  expect(within(failed).queryByRole('link', { name: 'Inspect run' })).toBeNull();
  const latest = screen.getByRole('region', { name: 'Latest runs' });
  expect(within(latest).getAllByRole('listitem')).toHaveLength(1);
  expect(latest.textContent).toContain('2 of 3 assets failed');
  expect(within(latest).getByRole('link', { name: 'Pump watch' }).getAttribute('href')).toBe('#logic/cfg');
});
