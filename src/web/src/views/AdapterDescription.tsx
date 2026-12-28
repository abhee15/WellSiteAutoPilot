import type { AdapterOperationsResponse } from '../api/generated/v1/types.gen';
import { ContextLink } from '../components/ContextLink';
import { DataTable } from '../components/DataTable';
import { PanelLoading } from '../components/LoadingIndicator';
import { Notice } from '../components/Notice';
import { t } from '../localization';
import type { MessageKey } from '../localization';
import type { Part } from './AdaptersPanel';
import type { Adapter, Connection } from './connections';
import '../components/detailFacts.css';

const capitalized = (text: string) => text.charAt(0).toUpperCase() + text.slice(1);

/** What the adapter is: what it reads from, whether modules can be written for it, how it lists what a system holds, who uses it. */
export function AdapterOverview({
  adapter,
  setup,
  connections,
}: {
  adapter: AdapterOperationsResponse;
  setup: Part<Adapter[]>;
  connections: Part<Connection[]>;
}) {
  const settings = setup.state === 'ready' ? setup.value.find((item) => item.key === adapter.adapterKey) : undefined;
  const using =
    connections.state === 'ready'
      ? connections.value
          .filter((item) => item.adapterKey.toLowerCase() === (adapter.adapterKey ?? '').toLowerCase())
          .sort((left, right) => left.name.localeCompare(right.name, undefined, { sensitivity: 'base' }))
      : [];
  const sources = adapter.externalSources ?? [];
  return (
    <section className="panel adapter-summary" aria-label={t('adapterReference.tabOverview')}>
      <p>{adapter.description}</p>
      <dl className="detail-facts">
        <div>
          <dt>{t('adapterReference.factAssetTypes')}</dt>
          <dd>
            {(adapter.assetTypes ?? []).length === 0 ? (
              '—'
            ) : (
              <ul className="adapter-fact-list">
                {(adapter.assetTypes ?? []).map((type) => (
                  <li key={type.resourceKind}>
                    {capitalized(type.plural ?? type.resourceKind ?? '')}
                    {type.classification && (
                      <small>
                        {t('adapterReference.classifiedBy', {
                          label: type.classification.label ?? '',
                          classes: (type.classification.classes ?? []).map((item) => item.displayName).join(', '),
                        })}
                      </small>
                    )}
                  </li>
                ))}
              </ul>
            )}
          </dd>
        </div>
        <div>
          <dt>{t('adapterReference.factAuthoring')}</dt>
          <dd>
            {adapter.authorable
              ? t('adapterReference.authorable', { version: adapter.descriptionVersion ?? 1 })
              : t('adapterReference.notAuthorable')}
          </dd>
        </div>
        {sources.length > 0 && (
          <div>
            <dt>{t('adapterReference.factSources')}</dt>
            <dd>{sources.map((source) => source.displayName).join(', ')}</dd>
          </div>
        )}
        {settings && (
          <div>
            <dt>{t('adapterReference.factImport')}</dt>
            <dd>
              {!settings.canDiscover
                ? t('adapterReference.cannotImport')
                : settings.groupingFields.length > 0
                  ? t('adapterReference.canImportGrouped', {
                      fields: settings.groupingFields.map((field) => field.label).join(', '),
                    })
                  : t('adapterReference.canImport')}
            </dd>
          </div>
        )}
        <div>
          <dt>{t('adapterReference.factConnections')}</dt>
          <dd>
            {connections.state === 'loading' && <PanelLoading label={t('adapterReference.connectionsLoading')} />}
            {connections.state === 'failed' && t('adapterReference.connectionsFailed')}
            {connections.state === 'ready' &&
              (using.length === 0 ? (
                t('adapterReference.noConnections')
              ) : (
                <ul className="adapter-fact-list">
                  {using.map((item) => (
                    <li key={item.id}>
                      <ContextLink
                        appearance="record"
                        href={'#connections/' + encodeURIComponent(item.id)}
                        label={item.name}
                      />
                    </li>
                  ))}
                </ul>
              ))}
          </dd>
        </div>
      </dl>
    </section>
  );
}

const verification: Record<string, MessageKey> = {
  ReadBack: 'adapterReference.readBack',
  AcknowledgementOnly: 'adapterReference.acknowledgement',
};

/** What the adapter can write, and what a connection to it needs. Limits on commands belong to each connection, not here. */
export function AdapterSetup({ adapter, setup }: { adapter: AdapterOperationsResponse; setup: Part<Adapter[]> }) {
  if (setup.state === 'loading') return <PanelLoading label={t('adapterReference.setupLoading')} />;
  const settings = setup.state === 'ready' ? setup.value.find((item) => item.key === adapter.adapterKey) : undefined;
  if (!settings) return <Notice tone="error">{t('adapterReference.setupFailed')}</Notice>;
  const commands = settings.commands ?? [];
  const floor = adapter.minimumScheduleSeconds ?? 0;
  return (
    <section className="panel adapter-summary" aria-label={t('adapterReference.tabSetup')}>
      <h3>{t('adapterReference.commands')}</h3>
      {commands.length === 0 ? (
        <p className="empty-state">{t('adapterReference.noCommands')}</p>
      ) : (
        <>
          <DataTable label={t('adapterReference.commands')} stack="compact">
            <thead>
              <tr>
                <th scope="col">{t('adapterReference.colCommand')}</th>
                <th scope="col">{t('adapterReference.colWrites')}</th>
                <th scope="col">{t('adapterReference.colChecked')}</th>
              </tr>
            </thead>
            <tbody>
              {commands.map((command) => (
                <tr key={command.name}>
                  <th scope="row">
                    {command.displayName}
                    {command.description && <small>{command.description}</small>}
                  </th>
                  <td data-label={t('adapterReference.colWrites')}>
                    {command.unit
                      ? t('adapterReference.writesUnit', { quantity: command.quantity, unit: command.unit })
                      : command.quantity}
                  </td>
                  <td data-label={t('adapterReference.colChecked')}>
                    {verification[command.verification]
                      ? t(verification[command.verification]!, {
                          quantity: command.readbackQuantity ?? command.quantity,
                        })
                      : command.verification}
                  </td>
                </tr>
              ))}
            </tbody>
          </DataTable>
          <p className="connection-help">{t('adapterReference.commandLimits')}</p>
        </>
      )}
      <h3>{t('adapterReference.settings')}</h3>
      {settings.fields.length === 0 ? (
        <p className="empty-state">{t('adapterReference.noSettings')}</p>
      ) : (
        <DataTable label={t('adapterReference.settings')} stack="compact">
          <thead>
            <tr>
              <th scope="col">{t('adapterReference.colSetting')}</th>
              <th scope="col">{t('adapterReference.colRequired')}</th>
              <th scope="col">{t('adapterReference.colHelp')}</th>
            </tr>
          </thead>
          <tbody>
            {settings.fields.map((field) => (
              <tr key={field.key}>
                <th scope="row">{field.label}</th>
                <td data-label={t('adapterReference.colRequired')}>
                  {field.required ? t('adapterReference.yes') : t('adapterReference.no')}
                </td>
                <td data-label={t('adapterReference.colHelp')}>{field.helpText || '—'}</td>
              </tr>
            ))}
          </tbody>
        </DataTable>
      )}
      {floor > 0 && <p className="connection-help">{t('adapterReference.scheduleFloor', { count: floor })}</p>}
    </section>
  );
}

const meaning: Record<string, { label: MessageKey; effect: MessageKey }> = {
  NoValue: { label: 'adapterReference.meaningNoValue', effect: 'adapterReference.effectNoValue' },
  InvalidValue: { label: 'adapterReference.meaningInvalid', effect: 'adapterReference.effectInvalid' },
  NotServed: { label: 'adapterReference.meaningNotServed', effect: 'adapterReference.effectNotServed' },
};

/** The codes a refused read can carry and what each means for a module input: the adapter's own first, then the platform's. */
export function AdapterFailures({ adapter }: { adapter: AdapterOperationsResponse }) {
  const failures = [...(adapter.readFailures ?? [])].sort(
    (left, right) => Number(left.platform) - Number(right.platform),
  );
  return (
    <section className="panel adapter-summary" aria-label={t('adapterReference.tabFailures')}>
      {failures.length === 0 ? (
        <p className="empty-state">{t('adapterReference.noFailures')}</p>
      ) : (
        <DataTable label={t('adapterReference.tabFailures')} stack="compact">
          <thead>
            <tr>
              <th scope="col">{t('adapterReference.colCode')}</th>
              <th scope="col">{t('adapterReference.colMeaning')}</th>
              <th scope="col">{t('adapterReference.colEffect')}</th>
            </tr>
          </thead>
          <tbody>
            {failures.map((failure) => (
              <tr key={failure.code}>
                <th scope="row">
                  <code>{failure.code}</code>
                  {failure.platform && <small>{t('adapterReference.platformCode')}</small>}
                </th>
                <td data-label={t('adapterReference.colMeaning')}>
                  {meaning[failure.meaning ?? ''] ? t(meaning[failure.meaning ?? '']!.label) : failure.meaning}
                </td>
                <td data-label={t('adapterReference.colEffect')}>
                  {meaning[failure.meaning ?? ''] ? t(meaning[failure.meaning ?? '']!.effect) : '—'}
                </td>
              </tr>
            ))}
          </tbody>
        </DataTable>
      )}
      <p className="connection-help">{t('adapterReference.otherCodes')}</p>
    </section>
  );
}
