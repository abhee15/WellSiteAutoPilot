import type {
  AssetResponse,
  ConfiguredLogicResponse,
  ExecutionResponse,
  ExecutionStatus,
  RecommendationSummaryResponse,
} from '../api/generated/v1/types.gen';
import { recommendationIsAwaiting } from './recommendationInbox';

export type AttentionKind = 'decide' | 'inDoubt' | 'failedRuns' | 'noAssets' | 'noLogic' | 'idleLogic';

export type AttentionItem = {
  kind: AttentionKind;
  count: number;
  /** Section address to open, e.g. "#recommendations". */
  href: string;
};

const PROBLEM_STATUSES = new Set<string>(['Failed', 'TimedOut', 'Suspended'] satisfies ExecutionStatus[]);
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
