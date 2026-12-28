import { useState } from 'react';
import type {
  AdapterAssetTypeResponse,
  AdapterCapabilityGroupResponse,
  AdapterOperationResponse,
  AdapterOperationsResponse,
} from '../api/generated/v1/types.gen';
import { ActionButton } from '../components/ActionButton';
import { EmptyState, PanelHeader } from '../components/common';
import { DataTable } from '../components/DataTable';
import { Notice } from '../components/Notice';
import { SearchInput } from '../components/SearchInput';
import { useSplitPaneFocus } from '../components/useSplitPaneFocus';
import { t } from '../localization';
import type { MessageKey } from '../localization';
import { declarableSources, sourceLabels } from './AuthoringInputCard';
import { alarmCapability, scalarCurrentCapability, setpointCapability } from './contractManifest';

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

/**
 * How an author declares an input from this read: one of the module authoring sources, or a structured value, which only
 * a code module reads. Null for a read that is not an input at all (an adapter's own lookups).
 */
export function readAs(operation: AdapterOperationResponse): MessageKey | null {
  if (operation.structuredSchemaId)
    return operation.capability === 'CurrentData' ? 'adapterReference.readStructured' : null;
  const source = declarableSources[operation.capabilityId ?? ''];
  return source ? sourceLabels[source] : null;
}

/** One reading as an author declares it: its current read and, when the adapter has one, its history read. */
export type ReadingRow = {
  key: string;
  name: string;
  reading: AdapterOperationResponse;
  history?: AdapterOperationResponse;
};

/**
 * The reads an author can declare as inputs, as readings. An adapter declares a reading's current and history reads as two
 * operations (ForeSite and CygNet both do), so they share one row; any other read keeps its own row, in the adapter's order.
 */
export function readingRows(operations: AdapterOperationResponse[]): ReadingRow[] {
  const rows: ReadingRow[] = [];
  const byIdentity = new Map<string, ReadingRow>();
  for (const operation of operations) {
    if (!readAs(operation)) continue;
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

/** What an author must know about a group's reads that no row says: how a read by name or a setpoint is declared. */
function groupNotes(adapter: AdapterOperationsResponse, rows: ReadingRow[]): string[] {
  const capabilities = new Set(rows.flatMap((row) => [row.reading.capabilityId, row.history?.capabilityId]));
  const named = rows.some((row) => row.reading.quantityPattern && row.reading.capabilityId === scalarCurrentCapability);
  return [
    adapter.servesNamedPoints && named && t('adapterReference.namedPoints'),
    adapter.servesSetpoints && capabilities.has(setpointCapability) && t('adapterReference.setpoints'),
    adapter.servesAlarmCounts && capabilities.has(alarmCapability) && t('adapterReference.alarmCounts'),
  ].filter((note): note is string => !!note);
}

/** The group's own reads, in its order. */
const groupOperations = (adapter: AdapterOperationsResponse, group: AdapterCapabilityGroupResponse) =>
  adapter.operations?.filter((operation) => group.operationKeys?.includes(operation.key ?? '')) ?? [];

/**
 * What a module can read from this adapter, in the adapter's own groups: each reading, how it is declared, its unit, the
 * classes it applies to and how much history it serves. Only reads an author can declare are listed, and a group with none
 * is left out, so the page shows what authoring offers for this provider and nothing it does not.
 */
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
  const groups = (adapter.capabilities ?? [])
    .map((group) => ({ group, rows: readingRows(groupOperations(adapter, group)) }))
    .filter(({ rows }) => rows.length > 0);
  const shown = groups.filter(({ group, rows }) =>
    [group.displayName, group.description, ...rows.map((row) => row.name)].some((text) =>
      text?.toLowerCase().includes(needle),
    ),
  );
  // Keep the explicit choice through search; show the first group only while that choice is filtered out or not yet made.
  const selected = shown.find(({ group }) => group.key === selection) ?? shown[0];
  const selectedKey = selected?.group.key ?? null;
  // On narrow screens start on the list; only an explicit row click opens the detail pane (and moves keyboard focus).
  const splitFocus = useSplitPaneFocus(detailOpen ? selectedKey : null);
  const rows = selected?.rows ?? [];
  // Providers are built differently: a column shows only when a reading of this group has something to put in it.
  const showUnit = rows.some((row) => !!row.reading.unit);
  const showHistory = rows.some((row) => !!row.history);

  return (
    <div {...splitFocus} className="split-layout adapter-operations" data-has-selection={!!selected && detailOpen}>
      <div className="split-panes">
        <section className="panel split-browse" aria-label={t('adapterReference.capabilities')}>
          <PanelHeader title={t('adapterReference.capabilities')} count={shown.length} />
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
          {shown.length === 0 && (
            <EmptyState>{needle ? t('adapterReference.noMatches') : t('adapterReference.empty')}</EmptyState>
          )}
          <ul className="split-results">
            {shown.map(({ group, rows: groupRows }) => (
              <li key={group.key} data-selected={group.key === selectedKey}>
                <button
                  type="button"
                  className="connection-row"
                  aria-current={group.key === selectedKey}
                  data-split-focus-key={group.key}
                  onClick={() => {
                    onSelect(group.key ?? null);
                    setDetailOpen(true);
                  }}
                >
                  <strong>{group.displayName}</strong>
                  <small>{t('adapterReference.readingCount', { count: groupRows.length })}</small>
                </button>
              </li>
            ))}
          </ul>
        </section>
        {/* A tab stop: on a wide screen the pane scrolls and holds no control, so the keyboard needs it to reach the rows. */}
        <section
          className="panel split-selected"
          role="region"
          tabIndex={0}
          aria-label={t('adapterReference.selected')}
        >
          {selected ? (
            <>
              <ActionButton
                className="split-back"
                label={t('adapterReference.back')}
                onClick={() => setDetailOpen(false)}
              />
              <PanelHeader title={selected.group.displayName ?? t('adapterReference.capability')} />
              <div className="adapter-readings">
                <p>{selected.group.description}</p>
                {groupNotes(adapter, rows).map((note) => (
                  <Notice key={note} announce={false}>
                    {note}
                  </Notice>
                ))}
                <DataTable
                  label={t('adapterReference.readingsTable', { group: selected.group.displayName ?? '' })}
                  stack="compact"
                >
                  <thead>
                    <tr>
                      <th scope="col">{t('adapterReference.colReading')}</th>
                      <th scope="col">{t('adapterReference.colReadAs')}</th>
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
                        </th>
                        <td data-label={t('adapterReference.colReadAs')}>
                          {[
                            ...new Set(
                              [reading, history].flatMap((operation) => (operation ? [readAs(operation)] : [])),
                            ),
                          ]
                            .filter((label): label is MessageKey => !!label)
                            .map((label) => t(label))
                            .join(', ')}
                        </td>
                        {showUnit && <td data-label={t('adapterReference.colUnit')}>{reading.unit || '—'}</td>}
                        <td data-label={t('adapterReference.colAppliesTo')}>{appliesTo(reading, types)}</td>
                        {showHistory && <td data-label={t('adapterReference.colHistory')}>{historyLimit(history)}</td>}
                      </tr>
                    ))}
                  </tbody>
                </DataTable>
              </div>
            </>
          ) : (
            <EmptyState>{t('adapterReference.select')}</EmptyState>
          )}
        </section>
      </div>
    </div>
  );
}
