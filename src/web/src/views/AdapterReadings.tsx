import { useState } from 'react';
import type {
  AdapterAssetTypeResponse,
  AdapterOperationResponse,
  AdapterOperationsResponse,
} from '../api/generated/v1/types.gen';
import { ActionButton } from '../components/ActionButton';
import { PanelHeader } from '../components/common';
import { DataTable } from '../components/DataTable';
import { Notice } from '../components/Notice';
import { SearchInput } from '../components/SearchInput';
import { CollapsibleSection } from '../components/Section';
import { useSplitPaneFocus } from '../components/useSplitPaneFocus';
import { t } from '../localization';
import { AdapterCapabilityDetails } from './AdapterCapabilityDetails';

/** Where a reading is read from, and the classes of that asset type it exists for (all of them when it names none). */
export function appliesTo(operation: AdapterOperationResponse, types: AdapterAssetTypeResponse[]): string {
  const type = types.find((item) => item.resourceKind === operation.resourceKind);
  const plural = type?.plural ?? operation.resourceKind ?? '';
  const noun = plural.charAt(0).toUpperCase() + plural.slice(1);
  if (!operation.appliesTo?.length) return noun || t('adapterReference.everyAsset');
  const classes = operation.appliesTo.map(
    (key) => type?.classification?.classes?.find((item) => item.key === key)?.displayName ?? key,
  );
  return t('adapterReference.appliesToClasses', { type: noun, classes: classes.join(', ') });
}

/** One reading as an author declares it: its current read and, when the adapter has one, its history read. */
export type ReadingRow = {
  key: string;
  name: string;
  reading: AdapterOperationResponse;
  history?: AdapterOperationResponse;
};

/**
 * The group's reads as readings. An adapter declares a reading's current and history reads as two operations (ForeSite and
 * CygNet both do), so they share one row; any other read keeps its own row, in the order the adapter declares them.
 */
export function readingRows(operations: AdapterOperationResponse[]): ReadingRow[] {
  const rows: ReadingRow[] = [];
  const byIdentity = new Map<string, ReadingRow>();
  for (const operation of operations) {
    const name = operation.quantity ?? operation.displayName ?? operation.key ?? '';
    const isHistory = operation.capability === 'HistoricalData';
    const identity = [
      operation.resourceKind,
      name,
      operation.quantityPattern,
      operation.structuredSchemaId,
      isHistory ? 'CurrentData' : operation.capability,
    ].join('\u0000');
    const row = byIdentity.get(identity);
    if (row && isHistory && !row.history) {
      row.history = operation;
      continue;
    }
    if (row && !isHistory && row.reading === row.history) {
      row.reading = operation;
      continue;
    }
    const added: ReadingRow = {
      key: operation.key ?? identity,
      name,
      reading: operation,
      history: isHistory ? operation : undefined,
    };
    rows.push(added);
    if (!row) byIdentity.set(identity, added);
  }
  return rows;
}

/** How much history the reading can return, when the adapter reads its history at all. */
function historyLimit(operation: AdapterOperationResponse | undefined): string {
  if (!operation) return '—';
  const days = operation.limits?.maximumWindowDays;
  const samples = operation.limits?.maximumSamples;
  if (days != null && samples != null) return t('adapterReference.historyLimit', { days, samples });
  if (days != null) return t('adapterReference.days', { count: days });
  return t('adapterReference.historyAny');
}

/** The readings a module can declare, by the adapter's own groups; the Gateway's typed contracts are folded under each group. */
export function AdapterReadings({
  adapter,
  selection,
  onSelect,
  query,
  onQuery,
}: {
  adapter: AdapterOperationsResponse;
  /** The group the person chose, kept by the page so a refresh does not lose it. */
  selection: string | null;
  onSelect: (key: string | null) => void;
  query: string;
  onQuery: (query: string) => void;
}) {
  const [detailOpen, setDetailOpen] = useState(false);
  const types = adapter.assetTypes ?? [];
  const needle = query.trim().toLowerCase();
  const capabilities = (adapter.capabilities ?? []).filter((capability) => {
    const variants =
      adapter.operations?.filter((operation) => capability.operationKeys?.includes(operation.key ?? '')) ?? [];
    return [
      capability.displayName,
      capability.description,
      ...variants.flatMap((operation) => [operation.displayName, operation.quantity]),
    ].some((text) => text?.toLowerCase().includes(needle));
  });
  // Keep the explicit choice through search; show the first group only while that choice is filtered out or not yet made.
  const selected = capabilities.find((capability) => capability.key === selection) ?? capabilities[0];
  const selectedKey = selected?.key ?? null;
  // On narrow screens start on the list; only an explicit row click opens the detail pane (and moves keyboard focus).
  const splitFocus = useSplitPaneFocus(detailOpen ? selectedKey : null);
  const operations =
    adapter.operations?.filter((operation) => selected?.operationKeys?.includes(operation.key ?? '')) ?? [];
  // Providers are built differently: a column shows only when a reading of this group has something to put in it.
  const rows = readingRows(operations);
  const showUnit = rows.some((row) => !!row.reading.unit);
  const showHistory = rows.some((row) => !!row.history);
  const notes = [
    adapter.servesNamedPoints && t('adapterReference.namedPoints'),
    adapter.servesSetpoints && t('adapterReference.setpoints'),
    adapter.servesAlarmCounts && t('adapterReference.alarmCounts'),
  ].filter((note): note is string => !!note);

  return (
    <>
      {notes.map((note) => (
        <Notice key={note} announce={false}>
          {note}
        </Notice>
      ))}
      <div {...splitFocus} className="split-layout adapter-operations" data-has-selection={!!selected && detailOpen}>
        <div className="split-panes">
          <section className="panel split-browse" aria-label={t('adapterReference.capabilities')}>
            <PanelHeader title={t('adapterReference.capabilities')} count={capabilities.length} />
            <div className="operation-search">
              <SearchInput
                aria-label={t('adapterReference.search')}
                placeholder={t('adapterReference.search')}
                value={query}
                onChange={(event) => {
                  onQuery(event.target.value);
                  setDetailOpen(false);
                }}
              />
            </div>
            {capabilities.length === 0 && (
              <p className="empty-state">{needle ? t('adapterReference.noMatches') : t('adapterReference.empty')}</p>
            )}
            <ul className="split-results">
              {capabilities.map((capability) => (
                <li key={capability.key} data-selected={capability.key === selectedKey}>
                  <button
                    type="button"
                    className="connection-row"
                    aria-current={capability.key === selectedKey}
                    data-split-focus-key={capability.key}
                    onClick={() => {
                      onSelect(capability.key ?? null);
                      setDetailOpen(true);
                    }}
                  >
                    <strong>{capability.displayName}</strong>
                    <small>
                      {t('adapterReference.readingCount', {
                        count: readingRows(
                          adapter.operations?.filter((operation) =>
                            capability.operationKeys?.includes(operation.key ?? ''),
                          ) ?? [],
                        ).length,
                      })}
                    </small>
                  </button>
                </li>
              ))}
            </ul>
          </section>
          <section className="panel split-selected" tabIndex={-1} aria-label={t('adapterReference.selected')}>
            {selected ? (
              <>
                <ActionButton
                  className="split-back"
                  label={t('adapterReference.back')}
                  onClick={() => setDetailOpen(false)}
                />
                <PanelHeader title={selected.displayName ?? t('adapterReference.capability')} />
                <div className="adapter-readings">
                  <p>{selected.description}</p>
                  <DataTable
                    label={t('adapterReference.readingsTable', { group: selected.displayName ?? '' })}
                    stack="compact"
                  >
                    <thead>
                      <tr>
                        <th scope="col">{t('adapterReference.colReading')}</th>
                        {showUnit && <th scope="col">{t('adapterReference.colUnit')}</th>}
                        <th scope="col">{t('adapterReference.colAppliesTo')}</th>
                        {showHistory && <th scope="col">{t('adapterReference.colHistory')}</th>}
                      </tr>
                    </thead>
                    <tbody>
                      {rows.map(({ key, name, reading, history }) => (
                        <tr key={key}>
                          <th scope="row">
                            {name}
                            {reading.quantityPattern && <small>{t('adapterReference.family')}</small>}
                            {!!reading.valueExamples?.length && (
                              <small>
                                {t('adapterReference.valueExamples', { values: reading.valueExamples.join(', ') })}
                              </small>
                            )}
                            {reading.structuredSchemaId && <small>{t('adapterReference.structured')}</small>}
                          </th>
                          {showUnit && <td data-label={t('adapterReference.colUnit')}>{reading.unit || '—'}</td>}
                          <td data-label={t('adapterReference.colAppliesTo')}>{appliesTo(reading, types)}</td>
                          {showHistory && (
                            <td data-label={t('adapterReference.colHistory')}>{historyLimit(history)}</td>
                          )}
                        </tr>
                      ))}
                    </tbody>
                  </DataTable>
                  <CollapsibleSection
                    quiet
                    title={t('adapterReference.developers')}
                    hint={t('adapterReference.developersHint')}
                  >
                    <AdapterCapabilityDetails
                      key={adapter.adapterKey + '/' + selected.key}
                      capability={selected}
                      operations={operations}
                    />
                  </CollapsibleSection>
                </div>
              </>
            ) : (
              <p className="empty-state">{t('adapterReference.select')}</p>
            )}
          </section>
        </div>
      </div>
    </>
  );
}
