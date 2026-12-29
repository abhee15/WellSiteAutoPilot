import type { AdapterOperationsResponse } from '../api/generated/v1/types.gen';
import { DataTable } from '../components/DataTable';
import { CollapsibleSection } from '../components/Section';
import { EmptyState } from '../components/common';
import { t } from '../localization';
import type { MessageKey } from '../localization';
import '../components/detailFacts.css';

const capitalized = (text: string) => text.charAt(0).toUpperCase() + text.slice(1);

/**
 * What a module written for this adapter is written against: the kinds of object it reads from and how the adapter sorts
 * them into classes, the description version a project records, and any other source an input may read from.
 */
export function AdapterSummary({ adapter }: { adapter: AdapterOperationsResponse }) {
  const types = adapter.assetTypes ?? [];
  const sources = adapter.externalSources ?? [];
  return (
    <section className="panel adapter-summary" aria-label={t('adapterReference.summary')}>
      <p>{adapter.description}</p>
      <dl className="detail-facts">
        <div>
          <dt>{t('adapterReference.factAssetTypes')}</dt>
          <dd>
            {types.length === 0 ? (
              '—'
            ) : (
              <ul className="adapter-fact-list">
                {types.map((type) => (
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
      </dl>
    </section>
  );
}

const meaning: Record<string, { label: MessageKey; effect: MessageKey }> = {
  NoValue: { label: 'adapterReference.meaningNoValue', effect: 'adapterReference.effectNoValue' },
  InvalidValue: { label: 'adapterReference.meaningInvalid', effect: 'adapterReference.effectInvalid' },
  NotServed: { label: 'adapterReference.meaningNotServed', effect: 'adapterReference.effectNotServed' },
};

/** The codes a refused read can carry and what each does to a module input: the adapter's own first, then the platform's. */
export function AdapterFailures({ adapter }: { adapter: AdapterOperationsResponse }) {
  const failures = [...(adapter.readFailures ?? [])].sort(
    (left, right) => Number(left.platform) - Number(right.platform),
  );
  return (
    <section className="panel adapter-summary">
      <CollapsibleSection title={t('adapterReference.failures')} hint={t('adapterReference.failuresHint')}>
        {failures.length === 0 ? (
          <EmptyState>{t('adapterReference.noFailures')}</EmptyState>
        ) : (
          <DataTable label={t('adapterReference.failures')} stack="compact">
            <thead>
              <tr>
                <th scope="col">{t('adapterReference.colCode')}</th>
                <th scope="col">{t('adapterReference.colMeaning')}</th>
                <th scope="col">{t('adapterReference.colEffect')}</th>
              </tr>
            </thead>
            <tbody>
              {failures.map((failure) => {
                const known = meaning[failure.meaning ?? ''];
                return (
                  <tr key={failure.code}>
                    <th scope="row">
                      <code>{failure.code}</code>
                      {failure.platform && <small>{t('adapterReference.platformCode')}</small>}
                    </th>
                    <td data-label={t('adapterReference.colMeaning')}>{known ? t(known.label) : failure.meaning}</td>
                    <td data-label={t('adapterReference.colEffect')}>{known ? t(known.effect) : '—'}</td>
                  </tr>
                );
              })}
            </tbody>
          </DataTable>
        )}
        <p className="connection-help">{t('adapterReference.otherCodes')}</p>
      </CollapsibleSection>
    </section>
  );
}
