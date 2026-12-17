import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { StrictMode } from 'react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { App } from '../../src/App';
import { LiveUpdatesProvider } from '../../src/live/LiveUpdates';
import { addCurrentInput, blankContractManifest } from '../../src/views/contractManifest';
import { emptyRules, serializeRules } from '../../src/views/rulesModel';
import {
  getGuidedModuleAuthoringGuidance,
  getGuidedModuleDraft,
  listAdapterOperations,
  listConnectionAdapters,
  listGuidedModuleDrafts,
  listGuidedModuleProviders,
  listGuidedModuleQuantitySources,
  listGuidedModuleSamples,
  listLogicModules,
  listPendingGuidedModuleSubmissions,
} from '../../src/api/generated/v1/sdk.gen';

vi.mock('../../src/api/generated/v1/sdk.gen', () => ({
  getGuidedModuleAuthoringGuidance: vi.fn(),
  getGuidedModuleDraft: vi.fn(),
  listAdapterOperations: vi.fn(),
  listConnectionAdapters: vi.fn(),
  listGuidedModuleDrafts: vi.fn(),
  listGuidedModuleProviders: vi.fn(),
  listGuidedModuleQuantitySources: vi.fn(),
  listGuidedModuleSamples: vi.fn(),
  listLogicModules: vi.fn(),
  listPendingGuidedModuleSubmissions: vi.fn(),
}));

// P221 as reported: in the whole app, clicking a page in the left navigation with unsaved authoring edits must ask
// first, also after the background refresh has run (with every read allowed, and with one refused).

const user = {
  userId: '99999999-9999-4999-8999-999999999999',
  identityName: 'author',
  isActive: true,
  displayName: 'Author',
  permissions: ['logic.authoring.manage', 'logic.read', 'assets.read', 'executions.read', 'configured-logic.read'],
};
const manifest = addCurrentInput(blankContractManifest('Guarded', 'foresite'), {
  quantity: 'casing_pressure',
  capabilityId: 'engineering.current',
  unit: 'psi',
  adapters: ['foresite'],
});

const settle = () =>
  act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 20));
  });

beforeEach(() => {
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({
    data: [{ adapterKey: 'foresite', displayName: 'ForeSite', externalSources: [] }],
  } as never);
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({
    data: { id: 'dg', revision: 1, manifestJson: manifest, sourceHints: [], rulesJson: serializeRules(emptyRules) },
  } as never);
  for (const empty of [
    listLogicModules,
    listGuidedModuleDrafts,
    listAdapterOperations,
    listConnectionAdapters,
    listGuidedModuleSamples,
    listPendingGuidedModuleSubmissions,
  ])
    vi.mocked(empty).mockResolvedValue({ data: [] } as never);
  vi.mocked(getGuidedModuleAuthoringGuidance).mockResolvedValue({ data: { readings: [] } } as never);
  vi.mocked(listGuidedModuleQuantitySources).mockResolvedValue({ data: { sources: [] } } as never);
});
afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  cleanup();
  window.history.replaceState(null, '', '/');
});

it.each(['', '/configured-logic'])('asks before a left navigation page (refused read: %s)', async (refused) => {
  vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] });
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (refused && url.includes(refused)) return new Response('{}', { status: 403 });
      const body = url.endsWith('/security/me')
        ? user
        : url.includes('/system/health')
          ? { status: 'Healthy' }
          : url.includes('capabilities')
            ? { canCreateRoot: false, canCreateUnderAuthorizedParents: false }
            : [];
      return new Response(JSON.stringify(body), { status: 200, headers: { 'content-type': 'application/json' } });
    }),
  );
  window.history.replaceState(null, '', '/#authoring');
  render(
    <StrictMode>
      <LiveUpdatesProvider>
        <App />
      </LiveUpdatesProvider>
    </StrictMode>,
  );
  await waitFor(() => expect(screen.getAllByRole('link', { name: 'Overview' }).length).toBeGreaterThan(0));
  window.location.hash = '#authoring/draft:dg';
  fireEvent.change(await waitFor(() => screen.getByLabelText('Module name')), { target: { value: 'Renamed' } });

  await act(async () => {
    vi.advanceTimersByTime(61_000);
  });
  await settle();
  const sessionReads = vi.mocked(fetch).mock.calls.filter(([url]) => String(url).endsWith('/security/me'));
  expect(sessionReads.length).toBeGreaterThan(1);
  expect((screen.getByLabelText('Module name') as HTMLInputElement).value).toBe('Renamed');

  // The poll has run. Real intervals again from here: waitFor polls with setInterval, and with a faked one it only
  // re-checks on a DOM change, so it could miss the address coming back (that changes no DOM) and time out.
  vi.useRealTimers();
  fireEvent.click(screen.getAllByRole('link', { name: 'Overview' })[0]!);
  await settle();
  expect(screen.queryByRole('heading', { name: 'Leave without saving?' })).toBeTruthy();
  await waitFor(() => expect(window.location.hash).toBe('#authoring/draft:dg'));
  expect((screen.getByLabelText('Module name') as HTMLInputElement).value).toBe('Renamed');
});
