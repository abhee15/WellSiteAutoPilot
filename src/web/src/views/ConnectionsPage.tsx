import { SectionTabs } from '../components/SectionTabs';
import { AdaptersPanel } from './AdaptersPanel';
import './connections.css';
import { ConnectionInventory } from './ConnectionInventory';
import { ActionButton } from '../components/ActionButton';
import { ConfirmPanel, FormActions, SelectField, TextField } from '../components/FormFields';
import { ContextLink } from '../components/ContextLink';
import { HelpText } from '../components/HelpText';
import { Notice } from '../components/Notice';
import { useProviderName } from '../components/providerNames';
import { EmptyState, PanelHeader } from '../components/common';
import { ConnectionImport } from './ConnectionImport';
import { ConnectionSourceChanges } from './ConnectionSourceChanges';
import { Fragment, useCallback, useEffect, useRef, useState } from 'react';
import { t } from '../localization';
import type { MessageKey } from '../localization';
import { formatTimestamp } from '../format';
import { useUnsavedChangesGuard } from '../navigationGuard';
import { hashFor, useHashDetail } from '../routing';
import {
  assetWords, ConnectionsError, connectionStatus, createConnection, deleteConnection, discoverConnection, isDirty, loadAdapters, loadConnections,
  loadSuggestions, setConnectionEnabled, testConnection, updateConnection,
} from './connections';
import type { Adapter, Connection, ConnectionDraft, ConnectionStatus, Discovery, ImportSelection, SettingSuggestion } from './connections';
import { PanelLoading } from '../components/LoadingIndicator';
import { Status } from '../components/Status';
import { useChangeRefresh } from '../live/LiveUpdates';


const statusLabels: Record<ConnectionStatus, MessageKey> = {
  disabled: 'connections.statusDisabled', notTested: 'connections.statusNotTested',
  outdated: 'connections.statusOutdated', Healthy: 'connections.outcomeHealthy',
  NeedsAttention: 'connections.outcomeNeedsAttention', Unreachable: 'connections.outcomeUnreachable',
};

/** How a connection's last test reads in its notice: healthy is a success, anything that needs a look is a warning. */
const testTone: Partial<Record<ConnectionStatus, 'success' | 'warning' | 'error'>> = {
  Healthy: 'success', NeedsAttention: 'warning', outdated: 'warning', Unreachable: 'error',
};

function errorMessage(error: unknown): string {
  if (!(error instanceof ConnectionsError)) return t('connections.errUncertain');
  switch (error.kind) {
    case 'accessDenied': return t('connections.errDenied');
    case 'notFound': return t('connections.errNotFound');
    case 'nameTaken': return t('connections.errNameTaken');
    case 'stale': return t('connections.errStale');
    case 'disabled': return t('connections.errDisabled');
    case 'invalidSettings': return t('connections.errSettings', { detail: error.detail ?? '' });
    case 'unsupported': return t('connections.errUnsupported');
    case 'hasImports': return t('connections.errHasImports');
    case 'tooLarge': return t('connections.errTooLarge', { detail: error.detail ?? '' });
    case 'snapshotExpired': return t('connections.errSnapshotExpired');
    case 'invalid': return t('connections.errInvalid');
    case 'gatewayUnavailable': return t('connections.errGateway');
    default: return t('connections.errUncertain');
  }
}

const adapterDetail = 'adapters:';
/** The address of one adapter's description on the Adapters tab. */
export const adapterHref = (adapterKey: string) => hashFor('connections', adapterDetail + adapterKey);

/** Saved ways to reach outside systems. The server and the adapter decide what is valid; this only collects it. */
export function ConnectionsPage({ canManage }: { canManage: boolean }) {
  // Keep the tab in the section URL, consistent with other page tabs. Connection
  // record IDs continue to occupy the detail segment when Connections is active.
  // `adapters` opens the Adapters tab; `adapters:<key>` opens it on one adapter, so a connection can link to its own.
  const [detail, setDetail] = useHashDetail('connections');
  const tab = detail === 'adapters' || detail?.startsWith(adapterDetail) ? 'adapters' : 'connections';
  const setTab = (next: 'connections' | 'adapters') => setDetail(next === 'adapters' ? 'adapters' : null);
  return <div className="split-layout">
    <SectionTabs prefix="connections" label={t('connections.pageTitle')} selected={tab} onSelect={setTab}
      tabs={[{ id: 'connections', label: t('connections.pageTitle') }, { id: 'adapters', label: t('connections.tabAdapters') }]} />
    <div role="tabpanel" id={'connections-' + tab} aria-labelledby={'connections-tab-' + tab}>
      {tab === 'connections' ? <ConnectionWorkspace canManage={canManage} />
        : <AdaptersPanel adapterKey={detail?.startsWith(adapterDetail) ? detail.slice(adapterDetail.length) || null : null}
          onSelectAdapter={key => setDetail(adapterDetail + key)} />}
    </div>
  </div>;
}

function ConnectionWorkspace({ canManage }: { canManage: boolean }) {
  const [selected, setSelected] = useHashDetail('connections');
  const [connections, setConnections] = useState<Connection[]>([]);
  const [adapters, setAdapters] = useState<Adapter[]>([]);
  const providerName = useProviderName(adapters);
  const [adaptersFailed, setAdaptersFailed] = useState(false);
  const [loading, setLoading] = useState(true);
  const [loadError, setLoadError] = useState<string | null>(null);
  const request = useRef<AbortController | null>(null);

  // A quiet reload (after a live signal) swaps in fresh results without showing the loading state again.
  const reload = useCallback(async (quiet = false) => {
    request.current?.abort();
    const abort = new AbortController();
    request.current = abort;
    if (!quiet) { setLoading(true); setLoadError(null); }
    try {
      const list = await loadConnections(abort.signal);
      if (request.current !== abort) return;
      setConnections(list);
      try {
        const known = await loadAdapters(abort.signal);
        if (request.current !== abort) return;
        setAdapters(known); setAdaptersFailed(false);
      } catch (caught) {
        if (abort.signal.aborted) return;
        setAdaptersFailed(true);
        if (caught instanceof ConnectionsError && caught.kind === 'accessDenied') throw caught;
      }
    } catch (caught) {
      if (abort.signal.aborted || quiet) return;
      setLoadError(caught instanceof ConnectionsError && caught.kind === 'accessDenied'
        ? t('connections.denied') : t('connections.loadFailed'));
    } finally {
      if (request.current === abort) setLoading(false);
    }
  }, []);

  useEffect(() => {
    void reload();
    return () => { request.current?.abort(); };
  }, [reload]);
  useChangeRefresh(['connections'], () => void reload(true));

  const current = selected && selected !== 'new' ? connections.find(item => item.id === selected) ?? null : null;
  const replace = (saved: Connection) => setConnections(list => {
    const rest = list.filter(item => item.id !== saved.id);
    return [...rest, saved].sort((a, b) => a.name.localeCompare(b.name));
  });

  return (
    <div className="split-panes connections-layout">
      <section className="panel split-browse" aria-label={t('connections.listLabel')}>
        <PanelHeader title={t('connections.listLabel')}
          actions={canManage ? <ActionButton label={t('connections.new')} variant="primary"
            disabled={adapters.length === 0} onClick={() => setSelected('new')} /> : undefined} />
        {loading && connections.length === 0 && <PanelLoading label={t('connections.loading')} />}
        {loadError && <Notice tone="error">{loadError}</Notice>}
        {adaptersFailed && !loadError && <Notice tone="warning">{t('connections.adaptersUnavailable')}</Notice>}
        {!loading && !loadError && connections.length === 0 && <EmptyState>{t('connections.empty')}</EmptyState>}
        <ul className="connection-list">
          {connections.map(item => {
            const status = connectionStatus(item);
            return (
              <li key={item.id}>
                <button type="button" className="connection-row" aria-current={item.id === selected}
                  onClick={() => setSelected(item.id)}>
                  <strong>{item.name}</strong>
                  <small>{providerName(item.adapterKey)}</small>
                  <Status value={status} label={t(statusLabels[status])} />
                </button>
              </li>
            );
          })}
        </ul>
      </section>
      <section className="panel split-selected" aria-label={t('connections.details')}>
        {selected === 'new' && canManage && adapters.length > 0 && (
          <ConnectionForm key="new" connection={null} adapters={adapters} canManage
            onSaved={saved => { replace(saved); setSelected(saved.id); }} onGone={() => undefined} />
        )}
        {current && (
          <ConnectionForm key={`${current.id}:${String(current.revision)}`} connection={current} adapters={adapters}
            canManage={canManage}
            onSaved={replace}
            onGone={() => { setSelected(null); void reload(); }} />
        )}
        {!current && selected !== 'new' && (
          <EmptyState hint={canManage ? undefined : t('connections.readOnly')}>{t('connections.pick')}</EmptyState>
        )}
      </section>
    </div>
  );
}

function ConnectionForm({ connection, adapters, canManage, onSaved, onGone }: {
  connection: Connection | null;
  adapters: Adapter[];
  canManage: boolean;
  onSaved: (saved: Connection) => void;
  onGone: () => void;
}) {
  const [adapterKey, setAdapterKey] = useState(connection?.adapterKey ?? '');
  const providerName = useProviderName(adapters);
  const [draft, setDraft] = useState<ConnectionDraft>({
    name: connection?.name ?? '', settings: { ...(connection?.settings ?? {}) },
  });
  const [busy, setBusy] = useState<'save' | 'test' | 'toggle' | 'delete' | 'find' | null>(null);
  const [importBusy, setImportBusy] = useState(false);
  const [found, setFound] = useState<Discovery | null>(null);
  const [selection, setSelection] = useState<{ value: ImportSelection; count: number } | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [confirmDelete, setConfirmDelete] = useState(false);
  const deleteButton = useRef<HTMLButtonElement>(null);
  /** The Delete button is replaced by the question while it is open; Keep hands focus back to it. */
  const cancelDelete = () => { setConfirmDelete(false); requestAnimationFrame(() => deleteButton.current?.focus()); };
  const adapter = adapters.find(item => item.key === adapterKey) ?? null;
  const [suggestions, setSuggestions] = useState<Record<string, SettingSuggestion[]>>({});
  // Suggestions only help; when the server cannot offer any, the field stays a plain entry.
  useEffect(() => {
    setSuggestions({});
    if (!adapter || !canManage) return;
    const abort = new AbortController();
    for (const field of adapter.fields.filter(item => item.hasSuggestions))
      loadSuggestions(adapter.key, field.key, abort.signal)
        .then(offered => setSuggestions(current => ({ ...current, [field.key]: offered })), () => undefined);
    return () => abort.abort();
  }, [adapter, canManage]);
  const disabled = !canManage || busy !== null || importBusy;
  const dirty = connection && adapter ? isDirty(connection, adapter, draft) : true;
  const testBlocker = dirty ? t('connections.testDirty') : connection && !connection.isEnabled ? t('connections.testDisabled') : null;
  // "Unsaved" is narrower than "can be saved": a new, untouched form is saveable-looking but has nothing to lose.
  const initial = useRef(JSON.stringify({ adapterKey, draft }));
  const hasUnsaved = connection ? Boolean(adapter) && isDirty(connection, adapter!, draft)
    : JSON.stringify({ adapterKey, draft }) !== initial.current;
  const markSaved = useUnsavedChangesGuard(hasUnsaved);
  // The Server's rule: once assets were imported, the required settings (which say which system this is) cannot change.
  const sourceLocked = connection !== null && connection.hasImports && (adapter?.fields.some(field => field.required) ?? false);

  const run = async (kind: NonNullable<typeof busy>, action: () => Promise<void>) => {
    setBusy(kind); setError(null);
    try { await action(); } catch (caught) {
      setError(errorMessage(caught));
      if (caught instanceof ConnectionsError && caught.kind === 'notFound') onGone();
    } finally { setBusy(null); }
  };

  const save = () => run('save', async () => {
    if (!adapter) return;
    const saved = connection ? await updateConnection(connection, adapter, draft) : await createConnection(adapter, draft);
    markSaved();
    onSaved(saved);
  });

  const setValue = (key: string, value: string) =>
    setDraft(current => ({ ...current, settings: { ...current.settings, [key]: value } }));

  const test = connection?.lastTest ?? null;
  const status = connection ? connectionStatus(connection) : null;
  return (
    <form className="connection-form" onSubmit={event => { event.preventDefault(); void save(); }}>
      <TextField label={t('connections.name')} required value={draft.name} maxLength={100} disabled={disabled}
        onChange={event => setDraft(current => ({ ...current, name: event.target.value }))} />
      {connection === null ? (
        <SelectField label={t('connections.system')} value={adapterKey} disabled={disabled}
          onChange={event => { setAdapterKey(event.target.value); setDraft(current => ({ ...current, settings: {} })); }}>
          <option value="">{t('connections.chooseSystem')}</option>
          {adapters.map(item => <option key={item.key} value={item.key}>{item.displayName}</option>)}
        </SelectField>
      ) : (
        <div>
          <strong>{t('connections.system')}</strong>: {providerName(connection.adapterKey)}
          <p className="connection-help">{t('connections.systemFixed')}</p>
          {sourceLocked && <p className="connection-help" id="connection-source-locked">{t('connections.sourceLocked')}</p>}
        </div>
      )}
      {adapter && <p className="connection-help">{adapter.description}</p>}
      {adapter && <ContextLink href={adapterHref(adapter.key)} label={t('connections.aboutAdapter', { adapter: adapter.displayName })} />}
      {adapter?.fields.map(field => {
        const { label } = field;
        const value = draft.settings[field.key] ?? '';
        const id = `connection-setting-${field.key}`;
        const locked = sourceLocked && field.required;
        const lockedReason = locked ? 'connection-source-locked' : undefined;
        return field.kind === 'YesNo' ? (
          <SelectField key={field.key} id={id} label={label} required={field.required} optional={!field.required} helper={field.helpText} value={value} disabled={disabled || locked}
            aria-describedby={lockedReason} onChange={event => setValue(field.key, event.target.value)}>
            <option value="">{t('connections.notSet')}</option>
            <option value="yes">{t('connections.yes')}</option>
            <option value="no">{t('connections.no')}</option>
          </SelectField>
        ) : (
          <Fragment key={field.key}>
            <TextField id={id} label={label} required={field.required} optional={!field.required} helper={field.helpText}
              inputMode={field.kind === 'WholeNumber' ? 'numeric' : field.kind === 'Url' ? 'url' : 'text'}
              list={suggestions[field.key]?.length ? id + '-known' : undefined}
              value={value} maxLength={field.maxLength} disabled={disabled} readOnly={locked} aria-describedby={lockedReason}
              onChange={event => setValue(field.key, event.target.value)} />
            {suggestions[field.key]?.length ? (
              <datalist id={id + '-known'}>
                {suggestions[field.key].map(item => <option key={item.value} value={item.value}>{item.label}</option>)}
              </datalist>
            ) : null}
          </Fragment>
        );
      })}
      {connection && status && (
        <Notice announce={false} tone={testTone[status] ?? 'info'}>
          <div className="connection-test-result">
            {test ? <>
              <strong>{t(test.source === 'scheduled' ? 'connections.checkResult' : 'connections.testResult', { outcome: t(statusLabels[test.outcome]), time: formatTimestamp(test.testedAtUtc) })}</strong>
              <span>{test.message}</span>
              {test.actingAs && <span>{t('connections.testActingAs', { account: test.actingAs })}</span>}
              {!connection.lastTestIsCurrent && <span>{t('connections.testOutdated')}</span>}
            </> : <span>{t('connections.statusNotTested')}</span>}
          </div>
        </Notice>
      )}
      {error && <Notice tone="error">{error}</Notice>}
      {/* Where Save would be: why the fields above cannot be changed. */}
      {!canManage && <p className="connection-help">{t('connections.readOnly')}</p>}
      {canManage && (
        <FormActions>
          {connection && dirty && (
            <ActionButton label={t('connections.discard')} disabled={disabled} onClick={() => setDraft({ name: connection.name, settings: { ...connection.settings } })} />
          )}
          <ActionButton label={connection ? t('connections.save') : t('connections.create')} variant="primary" type="submit" disabled={disabled || !adapter || !draft.name.trim() || !dirty} />
        </FormActions>
      )}
      {canManage && connection && (
        <div className="connection-actions connection-actions-workflow" role="group" aria-label={t('connections.checkGroup')}>
          <ActionButton label={busy === 'test' ? t('connections.testing') : t('connections.test')} disabled={disabled || dirty || !connection.isEnabled} aria-describedby={testBlocker ? 'connection-check-blocker' : undefined} onClick={() => void run('test', async () => onSaved(await testConnection(connection)))} />
          {adapter?.canDiscover && (
            <ActionButton label={busy === 'find' ? t('connections.finding', assetWords(adapter)) : t('connections.find')} disabled={disabled || dirty || !connection.isEnabled} aria-describedby={testBlocker ? 'connection-check-blocker' : undefined} onClick={() => void run('find', async () => { setFound(null); setSelection(null); const result = await discoverConnection(connection); setFound(result); setSelection(result.complete ? { value: { snapshotId: result.snapshotId, query: '', facets: {} }, count: result.totalCount } : null); })} />
          )}
          {testBlocker && <HelpText id="connection-check-blocker">{testBlocker}</HelpText>}
        </div>
      )}
      {busy === 'find' && adapter && <Notice>{t('connections.finding', assetWords(adapter))}</Notice>}
      {canManage && connection && adapter?.canDiscover && !found && busy !== 'find' && <p className="connection-help">{t('inventory.discoverFirst', assetWords(adapter))}</p>}
      {found && connection && adapter && <ConnectionInventory key={'inventory-' + found.snapshotId} connection={connection} adapter={adapter} found={found} stale={dirty}
        disabled={disabled} onSelect={(value, count) => setSelection(value ? { value, count } : null)} />}
      {found?.complete && found.totalCount > 0 && canManage && connection && adapter?.canDiscover && adapter.groupingFields.length > 0 && connection.isEnabled && !dirty && (
        <ConnectionImport key={'import-' + found.snapshotId} connection={connection} adapter={adapter} hierarchy={found.hierarchy}
          selection={selection?.value ?? null} selectedCount={selection?.count ?? null}
          totalCount={found?.totalCount ?? null} disabled={disabled} onBusyChange={setImportBusy} />
      )}
      {connection && adapter?.canDiscover && <ConnectionSourceChanges connectionId={connection.id} connectionRevision={connection.revision}
        canCheck={canManage && connection.isEnabled && !dirty} disabled={busy !== null || importBusy} onBusyChange={setImportBusy} />}
      {canManage && connection && (
        <section className="connection-manage" aria-label={t('connections.manageHeading')}>
          <h3>{t('connections.manageHeading')}</h3>
          <div className="connection-actions">
            <ActionButton label={connection.isEnabled ? t('connections.disable') : t('connections.enable')} disabled={disabled} onClick={() => void run('toggle', async () => onSaved(await setConnectionEnabled(connection, !connection.isEnabled)))} />
            {!confirmDelete && <ActionButton ref={deleteButton} label={t('connections.delete')} disabled={disabled} onClick={() => setConfirmDelete(true)} />}
          </div>
          {confirmDelete && (
            <ConfirmPanel title={t('connections.deleteTitle')} level={3} focusOnOpen>
              <p>{t('connections.deleteConfirm', { name: connection.name })}</p>
              <FormActions>
                <ActionButton label={t('connections.deleteNo')} disabled={disabled} onClick={cancelDelete} />
                <ActionButton label={t('connections.deleteYes')} disabled={disabled} onClick={() => void run('delete', async () => { await deleteConnection(connection); onGone(); })} />
              </FormActions>
            </ConfirmPanel>
          )}
        </section>
      )}
    </form>
  );
}
