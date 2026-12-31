import type {
  AssetResponse,
  ConfiguredLogicResponse,
  ExecutionResponse,
  LogicModuleResponse,
  RecommendationSummaryResponse,
} from '../api/generated/v1/types.gen';
import { setupManifest } from './configuredLogicSetup';
import { recommendationIsAwaiting } from './recommendationInbox';
import { FAILED_RUN_STATUSES, runAssetIds } from './runContext';

export type AttentionKind = 'decide' | 'inDoubt' | 'failedRuns' | 'noAssets' | 'noLogic' | 'idleLogic';

export type AttentionItem = {
  kind: AttentionKind;
  count: number;
  /** Section address to open, e.g. "#recommendations". */
  href: string;
};

const PROBLEM_STATUSES = new Set<string>(FAILED_RUN_STATUSES);
const RECENT_MS = 24 * 60 * 60 * 1000;

/**
 * What needs a person, from data already loaded. Only families the person may read are considered, so
 * the list never hints at records they cannot open. Authorization stays on the server.
 */
export function attentionItems(input: {
  permissions: readonly string[];
  executions: readonly ExecutionResponse[];
  recommendations: readonly RecommendationSummaryResponse[];
  assets: readonly AssetResponse[];
  configuredLogic: readonly ConfiguredLogicResponse[];
  /** Control actions sent but not confirmed, as the server listed them for this person. */
  openControlActions?: number;
  nowUtc: number;
}): AttentionItem[] {
  const can = (permission: string) => input.permissions.includes(permission);
  const items: AttentionItem[] = [];

  if (can('recommendations.read')) {
    const waiting = input.recommendations.filter((item) => recommendationIsAwaiting(item, input.nowUtc)).length;
    if (waiting > 0) items.push({ kind: 'decide', count: waiting, href: '#recommendations' });
  }
  if (can('recommendations.read') && (input.openControlActions ?? 0) > 0) {
    items.push({ kind: 'inDoubt', count: input.openControlActions ?? 0, href: '#recommendations' });
  }
  if (can('executions.read')) {
    const problems = input.executions.filter((run) => {
      const time = Date.parse(run.requestedAtUtc ?? '');
      return PROBLEM_STATUSES.has(run.status ?? '') && Number.isFinite(time) && input.nowUtc - time <= RECENT_MS;
    }).length;
    if (problems > 0) items.push({ kind: 'failedRuns', count: problems, href: '#operations' });
  }
  if (can('assets.read') && input.assets.length === 0) {
    items.push({ kind: 'noAssets', count: 0, href: '#assets' });
  } else if (can('configured-logic.read') && input.configuredLogic.length === 0) {
    items.push({ kind: 'noLogic', count: 0, href: '#logic' });
  }
  if (
    can('configured-logic.read') &&
    can('executions.read') &&
    input.assets.length > 0 &&
    input.configuredLogic.length > 0
  ) {
    const ran = new Set(input.executions.map((run) => run.logicInstanceId));
    const idle = input.configuredLogic.filter((item) => item.id && !ran.has(item.id)).length;
    if (idle > 0) items.push({ kind: 'idleLogic', count: idle, href: '#logic' });
  }
  return items;
}

/**
 * A count read from a list that was cut off at `limit` is "at least" that many, so say so instead of
 * presenting the cut-off as the total.
 */
export function cappedCount(loaded: number, limit: number): string {
  return loaded >= limit ? `${limit}+` : String(loaded);
}

/** The assets everyone can see: the owners' own totals when the server gave them, else the capped list. */
export function assetTotalLabel(
  owners: readonly { assetCount: number }[] | null,
  loaded: number,
  limit: number,
): string {
  if (owners && owners.length > 0) return String(owners.reduce((sum, owner) => sum + owner.assetCount, 0));
  return cappedCount(loaded, limit);
}

export type ProposalGroup = {
  /** The newest recommendation, which the person reviews. */
  latest: RecommendationSummaryResponse;
  /** How many runs proposed exactly this change for this asset. */
  count: number;
};

/** Runs that keep proposing the same change for the same asset read as one line, newest first. */
export function groupProposals(
  items: readonly RecommendationSummaryResponse[],
  proposal: (item: RecommendationSummaryResponse) => string,
): ProposalGroup[] {
  const groups = new Map<string, ProposalGroup>();
  const time = (item: RecommendationSummaryResponse) => Date.parse(item.createdAtUtc ?? '') || 0;
  for (const item of items) {
    const key = [item.assetId, item.configuredLogicId, proposal(item)].join('|');
    const group = groups.get(key);
    if (!group) groups.set(key, { latest: item, count: 1 });
    else {
      group.count += 1;
      if (time(item) > time(group.latest)) group.latest = item;
    }
  }
  return [...groups.values()].sort((a, b) => time(b.latest) - time(a.latest));
}

export type LogicCoverage = {
  /** Distinct assets bound to a live (active) revision, in any mode. */
  assetCount: number;
  /** The modes in use across those assets, so the tile can say what kind of logic runs. */
  modes: string[];
};

/** Only active configurations count: the live revision of each, never drafts, validated-only or superseded ones. */
export function logicCoverage(configurations: readonly ConfiguredLogicResponse[]): LogicCoverage {
  const assetIds = new Set<string>();
  const modes = new Set<string>();
  for (const configuration of configurations) {
    const active = configuration.revisions?.find((revision) => revision.id === configuration.activeRevisionId);
    if (!active) continue;
    let bound = false;
    for (const binding of active.assetBindings ?? []) {
      if (!binding.assetId) continue;
      assetIds.add(binding.assetId);
      bound = true;
    }
    if (bound && active.mode) modes.add(String(active.mode));
  }
  return { assetCount: assetIds.size, modes: [...modes].sort() };
}

/** One row per configuration: its newest run, so a fast schedule cannot fill the list with identical rows. */
export function latestRunPerConfiguration(
  executions: readonly ExecutionResponse[],
  limit: number,
): ExecutionResponse[] {
  const newest = new Map<string, ExecutionResponse>();
  for (const run of executions) {
    if (!run.executionId) continue;
    // A run with no configuration is its own row; nothing can be folded into it.
    const key = run.logicInstanceId ?? `run:${run.executionId}`;
    const current = newest.get(key);
    if (!current || Date.parse(run.requestedAtUtc ?? '') > Date.parse(current.requestedAtUtc ?? ''))
      newest.set(key, run);
  }
  return [...newest.values()]
    .sort((a, b) => Date.parse(b.requestedAtUtc ?? '') - Date.parse(a.requestedAtUtc ?? ''))
    .slice(0, limit);
}

export type ConnectionHealth = {
  total: number;
  /** Enabled connections whose current check says they need attention or cannot be reached. */
  failing: number;
  /** Enabled connections never checked, or changed since their last check. */
  unchecked: number;
  /** When the least recently checked connection was last checked; null when none has been. */
  oldestCheckUtc: string | null;
};

export function connectionHealth(
  connections: readonly {
    isEnabled: boolean;
    lastTest: { outcome: string; testedAtUtc: string } | null;
    lastTestIsCurrent: boolean;
  }[],
): ConnectionHealth {
  let failing = 0;
  let unchecked = 0;
  let oldest: number | null = null;
  for (const connection of connections) {
    if (!connection.isEnabled) continue;
    if (!connection.lastTest) {
      unchecked++;
      continue;
    }
    if (!connection.lastTestIsCurrent) unchecked++;
    else if (connection.lastTest.outcome !== 'Healthy') failing++;
    const tested = Date.parse(connection.lastTest.testedAtUtc);
    if (Number.isFinite(tested) && (oldest === null || tested < oldest)) oldest = tested;
  }
  return {
    total: connections.length,
    failing,
    unchecked,
    oldestCheckUtc: oldest === null ? null : new Date(oldest).toISOString(),
  };
}

export type LogicAssetStatus = 'decide' | 'failed' | 'ok' | 'noRuns';

export type LogicAssetRow = {
  assetId: string;
  /** Names of the active configurations on this asset, in order. */
  configurations: string[];
  modes: string[];
  status: LogicAssetStatus;
  /** Recommendations waiting on this asset, when the status is "decide". */
  waiting: number;
};

const STATUS_ORDER: Record<LogicAssetStatus, number> = { decide: 0, failed: 1, noRuns: 2, ok: 3 };

/**
 * The assets that have active logic, one row each, the ones that need a person first. A recommendation waiting beats
 * a recent failed run, which beats a healthy run; an asset whose logic has not run yet says so.
 */
export function assetsWithLogic(input: {
  configurations: readonly ConfiguredLogicResponse[];
  executions: readonly ExecutionResponse[];
  recommendations: readonly RecommendationSummaryResponse[];
  nowUtc: number;
}): LogicAssetRow[] {
  const rows = new Map<string, LogicAssetRow & { runStatus: string | null; runAt: number }>();
  for (const configuration of input.configurations) {
    const active = configuration.revisions?.find((revision) => revision.id === configuration.activeRevisionId);
    if (!configuration.id || !active) continue;
    const assetIds = [
      ...new Set((active.assetBindings ?? []).flatMap((binding) => (binding.assetId ? [binding.assetId] : []))),
    ];
    for (const assetId of assetIds) {
      const row = rows.get(assetId) ?? {
        assetId,
        configurations: [],
        modes: [],
        status: 'noRuns' as const,
        waiting: 0,
        runStatus: null,
        runAt: 0,
      };
      row.configurations.push(configuration.name ?? '');
      if (active.mode && !row.modes.includes(String(active.mode))) row.modes.push(String(active.mode));
      rows.set(assetId, row);
    }
  }
  for (const run of input.executions) {
    const requested = Date.parse(run.requestedAtUtc ?? '');
    if (!Number.isFinite(requested) || requested > input.nowUtc) continue;
    // A run counts only for the assets it ran for, never for every asset its configuration covers.
    const assetIds = runAssetIds(run);
    for (const assetId of assetIds) {
      const row = rows.get(assetId);
      if (row && requested > row.runAt) {
        row.runAt = requested;
        row.runStatus = run.status ?? null;
      }
    }
  }
  for (const item of input.recommendations) {
    const row = item.assetId ? rows.get(item.assetId) : undefined;
    if (row && recommendationIsAwaiting(item, input.nowUtc)) row.waiting++;
  }
  return [...rows.values()]
    .map(({ runStatus, runAt, ...row }): LogicAssetRow => {
      const failed = runStatus !== null && PROBLEM_STATUSES.has(runStatus) && input.nowUtc - runAt <= RECENT_MS;
      const status: LogicAssetStatus =
        row.waiting > 0 ? 'decide' : failed ? 'failed' : runStatus === null ? 'noRuns' : 'ok';
      return { ...row, status };
    })
    .sort(
      (a, b) =>
        STATUS_ORDER[a.status] - STATUS_ORDER[b.status] ||
        (a.configurations[0] ?? '').localeCompare(b.configurations[0] ?? '') ||
        a.assetId.localeCompare(b.assetId),
    );
}

/** A count read from a list that may have been cut off: "n+" when the list is full, since there may be more. */
export function atLeast(count: number, listIsFull: boolean): string {
  return listIsFull ? `${count}+` : String(count);
}

/** The modules Logic setup offers: enabled and configurable, counted once however many versions are installed. */
export function approvedModuleCount(modules: readonly LogicModuleResponse[]): number {
  return new Set(modules.filter((module) => setupManifest(module)).map((module) => module.moduleId)).size;
}

export type ConnectionGroup<T> = {
  /** The connection id, or null for work whose connection is not known. */
  connectionId: string | null;
  name: string | null;
  items: T[];
};

/**
 * Work grouped under the connection its asset belongs to. Groups follow the order their first item arrives in
 * (the lists are newest first), and work with no known connection goes last so it is never hidden.
 */
export function groupByConnection<T>(
  items: readonly T[],
  connectionOf: (item: T) => { id: string; name: string } | null,
): ConnectionGroup<T>[] {
  const groups = new Map<string, ConnectionGroup<T>>();
  for (const item of items) {
    const connection = connectionOf(item);
    const key = connection?.id ?? '';
    const group = groups.get(key) ?? {
      connectionId: connection?.id ?? null,
      name: connection?.name ?? null,
      items: [],
    };
    group.items.push(item);
    groups.set(key, group);
  }
  return [...groups.values()].sort((a, b) => Number(a.connectionId === null) - Number(b.connectionId === null));
}

export type FailureGroup = {
  /** The newest failed run, which the person inspects. */
  latest: ExecutionResponse;
  /** How many failed runs of this logic are in the window. */
  count: number;
  /** The assets (one asset, or the asset set of a run that combines several) with a failed run, newest first. */
  failedAssets: string[][];
  /** How many assets this logic ran for in the loaded runs, so a line can say "2 of 10 assets failed". */
  assetTotal: number;
};

/**
 * One line per logic, not per run or per asset: a logic that runs once per asset (ADR-017) and fails on several wells
 * reads as one line saying how many, so it cannot push every other failure out of view. A run with no configuration
 * stays its own line per asset and module.
 */
export function groupFailures(
  runs: readonly ExecutionResponse[],
  loaded: readonly ExecutionResponse[] = runs,
): FailureGroup[] {
  const time = (run: ExecutionResponse) => Date.parse(run.requestedAtUtc ?? '') || 0;
  const keyOf = (run: ExecutionResponse) =>
    run.logicInstanceId ? `logic:${run.logicInstanceId}` : `${runAssetIds(run).join(',')}|${run.moduleId ?? ''}`;
  const assetsOf = new Map<string, Set<string>>();
  for (const run of loaded) {
    const key = keyOf(run);
    assetsOf.set(key, (assetsOf.get(key) ?? new Set()).add(runAssetIds(run).join(',')));
  }
  const groups = new Map<string, FailureGroup & { seen: Set<string> }>();
  for (const run of [...runs].sort((a, b) => time(b) - time(a))) {
    const key = keyOf(run);
    const assets = runAssetIds(run);
    const group = groups.get(key) ?? {
      latest: run,
      count: 0,
      failedAssets: [],
      assetTotal: 0,
      seen: new Set<string>(),
    };
    groups.set(key, group);
    group.count += 1;
    if (!group.seen.has(assets.join(','))) {
      group.seen.add(assets.join(','));
      group.failedAssets.push(assets);
    }
  }
  return [...groups].map(([key, { seen, ...group }]) => ({
    ...group,
    assetTotal: Math.max(seen.size, assetsOf.get(key)?.size ?? 0),
  }));
}

/**
 * Failed runs in the last 24 hours against the 24 hours before. The comparison is only given when the loaded runs are
 * known to reach back that far, which is when the list did not stop at its limit.
 */
export function failedRunsTrend(
  executions: readonly ExecutionResponse[],
  now: number,
  listIsFull: boolean,
): { difference: number } | null {
  if (listIsFull) return null;
  let today = 0;
  let yesterday = 0;
  for (const run of executions) {
    if (!run.executionId || !PROBLEM_STATUSES.has(run.status ?? '')) continue;
    const age = now - Date.parse(run.requestedAtUtc ?? '');
    if (!Number.isFinite(age) || age < 0) continue;
    if (age <= RECENT_MS) today++;
    else if (age <= 2 * RECENT_MS) yesterday++;
  }
  return { difference: today - yesterday };
}

/** When the longest-waiting proposal was made, or null when none is waiting. */
export function oldestWaitingUtc(
  recommendations: readonly RecommendationSummaryResponse[],
  now: number,
): string | null {
  let oldest: number | null = null;
  for (const item of recommendations) {
    if (!recommendationIsAwaiting(item, now)) continue;
    const created = Date.parse(item.createdAtUtc ?? '');
    if (Number.isFinite(created) && (oldest === null || created < oldest)) oldest = created;
  }
  return oldest === null ? null : new Date(oldest).toISOString();
}
