import type { ExecutionResponse } from '../api/generated/v1/types.gen';

/** Which kinds of run to show. None chosen means every run. */
export type OperationsStatusFilter = 'active' | 'attention' | 'completed';
export type OperationsSort = 'newest' | 'oldest';
export type OperationsViewCriteria = {
  search: string;
  statuses: readonly OperationsStatusFilter[];
  /** Empty string means every connection/asset/configuration; a non-empty value is the chosen id. */
  connectionId: string;
  assetId: string;
  configurationId: string;
  sort: OperationsSort;
};

/** What filterOperations needs to know about a row beyond what it itself carries, resolved from the loaded context. */
export type OperationsRowLookup = {
  names?: readonly (string | null | undefined)[];
  assetIds?: readonly string[];
  connectionIds?: readonly string[];
};

export type SavedOperationsView = {
  id: string;
  name: string;
  criteria: OperationsViewCriteria;
};

export const MAX_SAVED_OPERATIONS_VIEWS = 20;
export const DEFAULT_OPERATIONS_VIEW: OperationsViewCriteria = {
  search: '',
  statuses: [],
  connectionId: '',
  assetId: '',
  configurationId: '',
  sort: 'newest',
};

const activeStates = new Set(['requested', 'queued', 'starting', 'running', 'waiting']);
const attentionStates = new Set(['failed', 'suspended', 'timedout']);
export const OPERATIONS_STATUS_FILTERS: readonly OperationsStatusFilter[] = ['active', 'attention', 'completed'];
const allowedStatus = new Set<string>(OPERATIONS_STATUS_FILTERS);
const allowedSort = new Set<OperationsSort>(['newest', 'oldest']);

/**
 * `lookup` adds what a row does not itself carry but the loaded context knows: the customer's
 * names for its logic and assets (for search), and which assets/connections it belongs to (for
 * the matching filters). It is only called for a row when a filter that needs it is active.
 */
export function filterOperations(
  recentExecutions: readonly ExecutionResponse[],
  criteria: OperationsViewCriteria,
  lookup?: (row: ExecutionResponse) => OperationsRowLookup,
): ExecutionResponse[] {
  const query = criteria.search.trim().toLowerCase();
  return recentExecutions.filter(row => {
    const status = row.status?.toLowerCase() ?? '';
    if (criteria.statuses.length > 0 && !criteria.statuses.some(kind =>
      kind === 'active' ? activeStates.has(status) : kind === 'attention' ? attentionStates.has(status) : status === 'completed')) return false;
    if (criteria.configurationId && row.logicInstanceId !== criteria.configurationId) return false;
    const needsLookup = Boolean(criteria.assetId || criteria.connectionId || query);
    const context = needsLookup ? lookup?.(row) : undefined;
    if (criteria.assetId && row.assetId !== criteria.assetId && !context?.assetIds?.includes(criteria.assetId)) return false;
    if (criteria.connectionId && !context?.connectionIds?.includes(criteria.connectionId)) return false;
    if (!query) return true;
    return [
      row.assetExternalId, row.quantity, row.moduleId, row.moduleVersion,
      row.mode, row.status, row.resultCode, row.failureCode, ...(context?.names ?? []),
    ].some(value => (value ?? '').toLowerCase().includes(query));
  }).sort((left, right) => {
    const leftTime = Date.parse(left.requestedAtUtc ?? '') || 0;
    const rightTime = Date.parse(right.requestedAtUtc ?? '') || 0;
    const delta = criteria.sort === 'oldest' ? leftTime - rightTime : rightTime - leftTime;
    return delta || (left.executionId ?? '').localeCompare(right.executionId ?? '');
  });
}

/** Whether two views show the same runs in the same order (the order the statuses were picked in does not matter). */
export function sameCriteria(left: OperationsViewCriteria, right: OperationsViewCriteria): boolean {
  return left.search === right.search && left.sort === right.sort &&
    left.connectionId === right.connectionId && left.assetId === right.assetId &&
    left.configurationId === right.configurationId &&
    left.statuses.length === right.statuses.length && left.statuses.every(kind => right.statuses.includes(kind));
}

/** Whether the list is showing exactly one kind of run, such as only the ones that need attention. */
export function showsOnly(criteria: OperationsViewCriteria, kind: OperationsStatusFilter): boolean {
  return criteria.statuses.length === 1 && criteria.statuses[0] === kind;
}

/** What clicking a summary card does: show only that kind of run, or, if that is already so, show every kind again. */
export function toggleOnly(criteria: OperationsViewCriteria, kind: OperationsStatusFilter): OperationsViewCriteria {
  return { ...criteria, statuses: showsOnly(criteria, kind) ? [] : [kind] };
}

export function savedViewsKey(userId: string): string {
  return 'wsa:operations:views:v1:' + encodeURIComponent(userId);
}

/** Reads the chosen statuses; views saved before multi-select kept one value in `status` ('all' meant none). */
function savedStatuses(item: Record<string, unknown>): OperationsStatusFilter[] | null {
  if (Array.isArray(item.statuses)) {
    return item.statuses.every(value => allowedStatus.has(value as string))
      ? OPERATIONS_STATUS_FILTERS.filter(kind => (item.statuses as unknown[]).includes(kind)) : null;
  }
  if (item.status === 'all') return [];
  return allowedStatus.has(item.status as string) ? [item.status as OperationsStatusFilter] : null;
}

/** A saved id filter from before this field existed reads as "all" (''), not as invalid. */
function savedId(item: Record<string, unknown>, name: string): string | null {
  if (item[name] === undefined) return '';
  return typeof item[name] === 'string' && (item[name] as string).length <= 100 ? (item[name] as string) : null;
}

function readCriteria(value: unknown): OperationsViewCriteria | null {
  if (typeof value !== 'object' || value === null) return null;
  const item = value as Record<string, unknown>;
  const statuses = savedStatuses(item);
  const connectionId = savedId(item, 'connectionId');
  const assetId = savedId(item, 'assetId');
  const configurationId = savedId(item, 'configurationId');
  if (typeof item.search !== 'string' || item.search.length > 120 || !statuses ||
      !allowedSort.has(item.sort as OperationsSort) ||
      connectionId === null || assetId === null || configurationId === null) return null;
  return { search: item.search, statuses, connectionId, assetId, configurationId, sort: item.sort as OperationsSort };
}

export function parseSavedOperationsViews(raw: string | null): SavedOperationsView[] {
  if (!raw || raw.length > 50000) return [];
  try {
    const envelope: unknown = JSON.parse(raw);
    if (!envelope || typeof envelope !== 'object') return [];
    const parsed = envelope as { version?: unknown; views?: unknown };
    if (parsed.version !== 1 || !Array.isArray(parsed.views)) return [];
    const views: SavedOperationsView[] = [];
    const ids = new Set<string>();
    const names = new Set<string>();
    for (const candidate of parsed.views) {
      if (!candidate || typeof candidate !== 'object') continue;
      const view = candidate as Partial<SavedOperationsView>;
      if (typeof view.id !== 'string' || !view.id.trim() || view.id.length > 80 ||
          typeof view.name !== 'string' || view.name.trim() !== view.name ||
          view.name.length === 0 || view.name.length > 48 ||
          !readCriteria(view.criteria)) continue;

      const uniqueName = view.name.toLowerCase();
      if (ids.has(view.id) || names.has(uniqueName)) continue;
      ids.add(view.id);
      names.add(uniqueName);
      views.push({
        id: view.id,
        name: view.name,
        criteria: readCriteria(view.criteria)!,
      });
      if (views.length === MAX_SAVED_OPERATIONS_VIEWS) break;
    }
    return views;
  } catch {
    return [];
  }
}

export function loadSavedOperationsViews(
  userId: string | null | undefined,
  storage: Pick<Storage, 'getItem'> | null,
): SavedOperationsView[] {
  if (!userId || !storage) return [];
  try {
    return parseSavedOperationsViews(storage.getItem(savedViewsKey(userId)));
  } catch {
    return [];
  }
}

export function persistSavedOperationsViews(
  userId: string | null | undefined,
  views: readonly SavedOperationsView[],
  storage: Pick<Storage, 'setItem'> | null,
): boolean {
  if (!userId || !storage || views.length > MAX_SAVED_OPERATIONS_VIEWS) return false;
  try {
    storage.setItem(savedViewsKey(userId), JSON.stringify({ version: 1, views }));
    return true;
  } catch {
    return false;
  }
}
