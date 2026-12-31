import { afterEach, describe, expect, it } from 'vitest';
import { cleanup, render, screen } from '@testing-library/react';
import type { ReactNode } from 'react';
import {
  adapterKeyOf,
  loadProviderNames,
  providerLabel,
  ProviderNames,
  sameProviderNames,
  useProviderName,
  withProviders,
} from '../../src/components/providerNames';
import type { NamedProvider, ProviderNameMap } from '../../src/components/providerNames';
import { ExecutionDetailContent } from '../../src/views/ExecutionDetailPanel';

afterEach(cleanup);

// A provider the app has never heard of stands beside the shipped ones: nothing here is special to ForeSite or CygNet.
const installed: ProviderNameMap = new Map([
  ['foresite', 'ForeSite'],
  ['cygnet', 'CygNet'],
  ['fakeflow', 'Fake flow'],
]);
const signal = () => new AbortController().signal;
const answer =
  (value: unknown, status = 200) =>
  async () =>
    new Response(JSON.stringify(value), { status });

function Names({ keys, providers }: { keys: (string | null)[]; providers?: readonly NamedProvider[] }) {
  const name = useProviderName(providers);
  return (
    <ul>
      {keys.map((key, index) => (
        <li key={index}>{name(key) || '(pending)'}</li>
      ))}
    </ul>
  );
}
const inApp = (names: ProviderNameMap, settled: boolean, children: ReactNode) => (
  <ProviderNames.Provider value={{ names, settled }}>{children}</ProviderNames.Provider>
);
const shown = () => screen.getAllByRole('listitem').map((item) => item.textContent);

describe('provider names', () => {
  it('names a key or a reading source by the adapter it belongs to', () => {
    expect(adapterKeyOf(' ForeSite ')).toBe('foresite');
    expect(adapterKeyOf('foresite:controller-scan')).toBe('foresite');
    expect(adapterKeyOf(':odd')).toBe(':odd');
    expect(providerLabel(installed, 'foresite')).toBe('ForeSite');
    expect(providerLabel(installed, 'CYGNET')).toBe('CygNet');
    expect(providerLabel(installed, 'cygnet:history')).toBe('CygNet');
    expect(providerLabel(installed, 'fakeflow')).toBe('Fake flow');
    // An adapter no longer installed has nothing but its key to identify it; no key at all is a dash.
    expect(providerLabel(installed, 'petrovisor')).toBe('petrovisor');
    expect(providerLabel(installed, '  ')).toBe('—');
    expect(providerLabel(installed, null)).toBe('—');
  });

  it("adds a screen's own adapter list, and keeps the same list when nothing changed", () => {
    const merged = withProviders(new Map(), [
      { key: 'Lab', displayName: ' Lab results ' },
      { adapterKey: 'x', displayName: '' },
    ]);
    expect([...merged]).toEqual([['lab', 'Lab results']]);
    expect(withProviders(installed, [])).toBe(installed);
    expect(sameProviderNames(installed, new Map(installed))).toBe(true);
    expect(sameProviderNames(installed, new Map([...installed, ['lab', 'Lab']]))).toBe(false);
    expect(sameProviderNames(installed, new Map([...installed].map(([key]) => [key, 'Renamed'])))).toBe(false);
  });

  it('reads the names from the Server and leaves out anything that is not a key with a name', async () => {
    const names = await loadProviderNames(
      signal(),
      answer([
        { adapterKey: 'ForeSite', displayName: 'ForeSite' },
        { adapterKey: 'cygnet', displayName: ' CygNet ' },
        { adapterKey: 'bad key', displayName: 'Spaced' },
        { adapterKey: 'blank', displayName: '  ' },
        { adapterKey: 'long', displayName: 'x'.repeat(129) },
        null,
        'cygnet',
      ]),
    );
    expect(names && [...names]).toEqual([
      ['foresite', 'ForeSite'],
      ['cygnet', 'CygNet'],
    ]);
    // A failure or an answer that is not a list is no names this time, so the names already shown stay.
    expect(await loadProviderNames(signal(), answer([], 503))).toBeNull();
    expect(await loadProviderNames(signal(), answer({ adapterKey: 'foresite' }))).toBeNull();
    expect(
      await loadProviderNames(signal(), async () => {
        throw new TypeError('offline');
      }),
    ).toBeNull();
  });

  it('shows the name, never the key, and nothing while the first read is still running', () => {
    const view = render(inApp(new Map(), false, <Names keys={['foresite', null]} providers={[]} />));
    expect(shown()).toEqual(['(pending)', '—']);
    // A screen that already holds its adapter list names them at once.
    view.rerender(
      inApp(
        new Map(),
        false,
        <Names keys={['fakeflow']} providers={[{ key: 'fakeflow', displayName: 'Fake flow' }]} />,
      ),
    );
    expect(shown()).toEqual(['Fake flow']);
    view.rerender(inApp(installed, true, <Names keys={['foresite', 'cygnet:history', 'gone']} />));
    expect(shown()).toEqual(['ForeSite', 'CygNet', 'gone']);
  });

  it("names the provider of each reading a run read, keeping the adapter's source out of sight", () => {
    const reading = (source: string) => ({
      requirementId: 'pressure',
      assetId: '11111111-1111-4111-8111-111111111111',
      quantity: 'TubingPressure',
      value: 120,
      unit: 'psi',
      timestampUtc: '2026-12-30T12:00:00Z',
      quality: 'Good',
      source,
    });
    const detail = {
      executionId: '44444444-4444-4444-8444-444444444444',
      requestContractVersion: 2,
      trigger: 'Manual',
      mode: 'Shadow',
      status: 'Completed',
      outputJson: JSON.stringify({ inputObservations: [reading('cygnet'), reading('foresite:controller-scan')] }),
    } as const;
    render(inApp(installed, true, <ExecutionDetailContent detail={detail} />));
    const inputs = screen.getByRole('region', { name: 'Inputs this run read' });
    expect(inputs.textContent).toContain('CygNet');
    expect(inputs.textContent).toContain('ForeSite');
    expect(inputs.textContent).not.toMatch(/cygnet|foresite/);
    expect(screen.getByText('ForeSite').getAttribute('title')).toBe('foresite:controller-scan');
  });
});
