import { useEffect, useRef, useState } from 'react';
import { Download, RefreshCw } from 'lucide-react';
import type { AdapterOperationsResponse } from '../api/generated/v1/types.gen';
import { ActionButton, ActionLink } from '../components/ActionButton';
import { PanelLoading } from '../components/LoadingIndicator';
import { SelectField } from '../components/FormFields';
import { Notice } from '../components/Notice';
import { SectionTabs } from '../components/SectionTabs';
import { t } from '../localization';
import { AdapterFailures, AdapterOverview, AdapterSetup } from './AdapterDescription';
import { AdapterReadings } from './AdapterReadings';
import { adapterFileUrl, loadAdapterOperations } from './adapterOperations';
import { ConnectionsError, loadAdapters, loadConnections } from './connections';
import type { Adapter, Connection } from './connections';
import './connections.css';
import './splitLayout.css';
import './adapterOperations.css';

/** Sort the picker without changing provider registration or execution order. */
function orderAdapters(adapters: AdapterOperationsResponse[]): AdapterOperationsResponse[] {
  return [...adapters].sort((left, right) =>
    Number((left.adapterKey ?? '').toLowerCase() === 'simulator') - Number((right.adapterKey ?? '').toLowerCase() === 'simulator') ||
    (left.displayName ?? '').localeCompare(right.displayName ?? '', undefined, { sensitivity: 'base' }) ||
    (left.adapterKey ?? '').localeCompare(right.adapterKey ?? ''));
}

export type AdapterSection = 'overview' | 'readings' | 'setup' | 'failures';

/** A part that loads beside the description; it fails on its own, so the rest of the page still shows. */
export type Part<T> = { state: 'loading' } | { state: 'ready'; value: T } | { state: 'failed' };

/**
 * What each installed adapter is and offers, from the same description authoring and the offline kit use (ADR-013): what it
 * reads from, what modules can read, what it can write, what a connection needs and what its failures mean. It reads no
 * provider data; the connections that use an adapter are the only saved records it names.
 */
export function AdaptersPanel({ adapterKey: requested = null, onSelectAdapter }: {
  /** The adapter the address names, if any; an unknown one is shown as unavailable. */
  adapterKey?: string | null;
  onSelectAdapter?: (adapterKey: string) => void;
}) {
  const [profiles, setProfiles] = useState<AdapterOperationsResponse[]>([]);
  const [chosen, setChosen] = useState(requested ?? '');
  const [section, setSection] = useState<AdapterSection>('overview');
  // The chosen reading group and search belong to one adapter; they survive a refresh and reset when the adapter changes.
  const [selection, setSelection] = useState<string | null>(null);
  const [query, setQuery] = useState('');
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [setup, setSetup] = useState<Part<Adapter[]>>({ state: 'loading' });
  const [connections, setConnections] = useState<Part<Connection[]>>({ state: 'loading' });
  const [attempt, setAttempt] = useState(0);

  // The address can name another adapter (Back, or a link from a connection): follow it as if it were picked here.
  const shown = useRef(chosen);
  shown.current = chosen;
  useEffect(() => {
    if (!requested || requested === shown.current) return;
    setChosen(requested); setSelection(null); setQuery('');
  }, [requested]);

  useEffect(() => {
    const abort = new AbortController();
    setLoading(true); setError(null);
    void loadAdapterOperations(abort.signal).then(adapters => {
      if (abort.signal.aborted) return;
      const ordered = orderAdapters(adapters);
      setProfiles(ordered);
      setChosen(current => current || ordered.find(item => item.adapterKey?.toLowerCase() === 'foresite')?.adapterKey || ordered[0]?.adapterKey || '');
    }).catch((caught: unknown) => {
      if (!abort.signal.aborted) {
        setProfiles([]);
        setError(caught instanceof ConnectionsError && caught.kind === 'accessDenied' ? t('adapterReference.denied') : t('adapterReference.failed'));
      }
    }).finally(() => { if (!abort.signal.aborted) setLoading(false); });
    setSetup({ state: 'loading' }); setConnections({ state: 'loading' });
    void loadAdapters(abort.signal).then(value => { if (!abort.signal.aborted) setSetup({ state: 'ready', value }); },
      () => { if (!abort.signal.aborted) setSetup({ state: 'failed' }); });
    void loadConnections(abort.signal).then(value => { if (!abort.signal.aborted) setConnections({ state: 'ready', value }); },
      () => { if (!abort.signal.aborted) setConnections({ state: 'failed' }); });
    return () => abort.abort();
  }, [attempt]);

  const adapter = profiles.find(profile => profile.adapterKey === chosen);
  const choose = (key: string) => { setChosen(key); setSelection(null); setQuery(''); onSelectAdapter?.(key); };
  const ready = !loading && !error && !!adapter;
  const tabs = [
    { id: 'overview' as const, label: t('adapterReference.tabOverview') },
    { id: 'readings' as const, label: t('adapterReference.tabReadings') },
    { id: 'setup' as const, label: t('adapterReference.tabSetup') },
    { id: 'failures' as const, label: t('adapterReference.tabFailures') },
  ];
  const prefix = 'adapter-sections';

  return <div className="split-layout adapter-description">
    <div className="panel operation-controls">
      <SelectField label={t('adapterReference.adapter')} value={chosen} disabled={loading || !!error || profiles.length === 0}
        onChange={event => choose(event.target.value)}>
        {chosen && !adapter && <option value={chosen}>{t('adapterReference.missingOption', { adapter: chosen })}</option>}
        {profiles.map(profile => <option key={profile.adapterKey} value={profile.adapterKey ?? ''}>{profile.displayName}</option>)}
      </SelectField>
      <ActionButton label={t('adapterReference.refresh')} icon={RefreshCw} iconOnly onClick={() => setAttempt(value => value + 1)} busy={loading} />
      {ready && adapter.authorable && <ActionLink label={t('adapterReference.download')} icon={Download}
        href={adapterFileUrl(adapter.adapterKey ?? '')} download="adapter.json" />}
    </div>
    {!loading && !error && chosen && !adapter && <Notice>{t('adapterReference.missing')}</Notice>}
    {error && <Notice tone="error">{error}</Notice>}
    {loading ? <PanelLoading label={t('adapterReference.loading')} /> : ready && <>
      <SectionTabs prefix={prefix} label={t('adapterReference.sections')} selected={section} onSelect={setSection} tabs={tabs} />
      <div role="tabpanel" id={prefix + '-' + section} aria-labelledby={prefix + '-tab-' + section}>
        {section === 'overview' && <AdapterOverview adapter={adapter} setup={setup} connections={connections} />}
        {section === 'readings' && <AdapterReadings key={adapter.adapterKey} adapter={adapter}
          selection={selection} onSelect={setSelection} query={query} onQuery={setQuery} />}
        {section === 'setup' && <AdapterSetup adapter={adapter} setup={setup} />}
        {section === 'failures' && <AdapterFailures adapter={adapter} />}
      </div>
    </>}
  </div>;
}
