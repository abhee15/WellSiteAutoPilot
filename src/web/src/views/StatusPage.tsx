import { PageRefresh } from '../components/PageRefresh';
import { EmptyState, PanelHeader } from '../components/common';
import { ContextLink } from '../components/ContextLink';
import './connections.css';
import { useCallback, useEffect, useRef, useState } from 'react';
import { t } from '../localization';
import { Notice } from '../components/Notice';
import { useProviderName } from '../components/providerNames';
import type { MessageKey } from '../localization';
import { formatTimestamp } from '../format';
import { connectionStatus, loadAdapters, loadConnections } from './connections';
import type { Adapter, Connection, ConnectionStatus } from './connections';
import { PanelLoading } from '../components/LoadingIndicator';
import { Status, statusTone } from '../components/Status';
import { useChangeRefresh, usePollingRefresh } from '../live/LiveUpdates';

const statusLabels: Record<ConnectionStatus, MessageKey> = {
  disabled: 'connections.statusDisabled', notTested: 'connections.statusNotTested',
  outdated: 'connections.statusOutdated', Healthy: 'connections.outcomeHealthy',
  NeedsAttention: 'connections.outcomeNeedsAttention', Unreachable: 'connections.outcomeUnreachable',
};

type ServiceInfo = { components: { name: string; version: string; status: string }[] };

type Part<T> = { state: 'loading' } | { state: 'failed' } | { state: 'ready'; value: T };

async function loadServices(signal: AbortSignal): Promise<ServiceInfo> {
  const response = await fetch('/api/v1/system/info', { signal, credentials: 'same-origin', cache: 'no-store' });
  if (!response.ok) throw new Error('services');
  const body: unknown = await response.json();
  const info = body as Partial<ServiceInfo> | null;
  if (!info || !Array.isArray(info.components)) throw new Error('services');
  return info as ServiceInfo;
}

/** One place to see whether the platform and the systems it reaches are working. Each part loads on its own. */
export function StatusPage({ canSeeServices, canSeeConnections }: { canSeeServices: boolean; canSeeConnections: boolean }) {
  const [services, setServices] = useState<Part<ServiceInfo>>({ state: 'loading' });
  const [connections, setConnections] = useState<Part<{ items: Connection[]; adapters: Adapter[] }>>({ state: 'loading' });
  const providerName = useProviderName(connections.state === 'ready' ? connections.value.adapters : undefined);
  const [updatedAt, setUpdatedAt] = useState<string | null>(null);
  const request = useRef<AbortController | null>(null);

  const reload = useCallback(async () => {
    request.current?.abort();
    const abort = new AbortController();
    request.current = abort;
    const current = () => request.current === abort;
    const tasks: Promise<void>[] = [];
    if (canSeeServices) {
      tasks.push(loadServices(abort.signal).then(
        value => { if (current()) setServices({ state: 'ready', value }); },
        () => { if (current() && !abort.signal.aborted) setServices({ state: 'failed' }); }));
    }
    if (canSeeConnections) {
      tasks.push((async () => {
        try {
          const items = await loadConnections(abort.signal);
          const adapters = await loadAdapters(abort.signal).catch(() => [] as Adapter[]);
          if (current()) setConnections({ state: 'ready', value: { items, adapters } });
        } catch {
          if (current() && !abort.signal.aborted) setConnections({ state: 'failed' });
        }
      })());
    }
    await Promise.all(tasks);
    if (current()) setUpdatedAt(new Date().toISOString());
  }, [canSeeServices, canSeeConnections]);

  useEffect(() => {
    void reload();
    return () => { request.current?.abort(); };
  }, [reload]);
  // Platform services are read live, so the page polls (slowly while live updates are connected). Connection results
  // are written by the Server's monitor, which names the 'connections' area when one changes.
  usePollingRefresh(() => void reload());
  useChangeRefresh(['connections'], () => { if (canSeeConnections) void reload(); });

  return (
    <div className="status-page">
      <PageRefresh label={t('status.refresh')} onRefresh={() => void reload()}
        updatedAt={updatedAt ? new Date(updatedAt) : null} />
      {canSeeServices && (
        <section aria-label={t('status.services')}>
          <PanelHeader title={t('status.services')} />
          {services.state === 'loading' && <PanelLoading label={t('status.loading')} />}
          {services.state === 'failed' && <Notice tone="error">{t('status.servicesFailed')}</Notice>}
          {services.state === 'ready' && (
            <div className="health-list">
              {services.value.components.map(component => (
                <div className="health-row" data-tone={statusTone(component.status)} key={component.name}>
                  <div>
                    <strong>{component.name}</strong>
                    <small>{t('status.version', { version: component.version })}</small>
                  </div>
                  <Status value={component.status} label={component.status} />
                </div>
              ))}
            </div>
          )}
        </section>
      )}
      {canSeeConnections && (
        <section aria-label={t('status.connections')}>
          <PanelHeader title={t('status.connections')} />
          {connections.state === 'loading' && <PanelLoading label={t('status.loading')} />}
          {connections.state === 'failed' && <Notice tone="error">{t('status.connectionsFailed')}</Notice>}
          {connections.state === 'ready' && connections.value.items.length === 0 && <EmptyState>{t('status.noConnections')}</EmptyState>}
          {connections.state === 'ready' && connections.value.items.length > 0 && (
            <div className="health-list">
              {connections.value.items.map(item => {
                const status = connectionStatus(item);
                const system = providerName(item.adapterKey);
                return (
                  <div className="health-row" data-tone={statusTone(status)} key={item.id}>
                    <div>
                      <ContextLink appearance="record" href={`#connections/${item.id}`} label={item.name} />
                      <small>{system} · {item.lastTest
                        ? t(item.lastTest.source === 'scheduled' ? 'status.checked' : 'status.tested',
                          { when: formatTimestamp(item.lastTest.testedAtUtc) })
                        : t('status.neverTested')}</small>
                    </div>
                    <div className="health-row-end">
                      <Status value={status} label={t(statusLabels[status])} />
                      <ContextLink href={`#connections/${item.id}`}
                        aria-label={t('status.openConnection', { name: item.name })} label={t('status.open')} />
                    </div>
                  </div>
                );
              })}
            </div>
          )}
        </section>
      )}
    </div>
  );
}
