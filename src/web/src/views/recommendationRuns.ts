import type { RecommendationSummaryResponse } from '../api/generated/v1/types.gen';

export type RecommendationRun = {
  key: string;
  executionId: string | null;
  items: RecommendationSummaryResponse[];
  latestAtUtc: string | null;
};

/** The inbox is already authorized and filtered. Never fabricate a run for legacy proposals. */
export function groupRecommendationRuns(items: readonly RecommendationSummaryResponse[]): RecommendationRun[] {
  const groups = new Map<string, RecommendationRun>();
  for (const item of items) {
    const executionId = item.executionId || null;
    const key = executionId ?? 'unlinked';
    let group = groups.get(key);
    if (!group) {
      group = { key, executionId, items: [], latestAtUtc: null };
      groups.set(key, group);
    }
    group.items.push(item);
    if (item.createdAtUtc && (!group.latestAtUtc || Date.parse(item.createdAtUtc) > Date.parse(group.latestAtUtc))) {
      group.latestAtUtc = item.createdAtUtc;
    }
  }
  return [...groups.values()];
}

export type RunConnectionGroup = {
  connectionId: string | null;
  name: string | null;
  runs: RecommendationRun[];
  /** How many proposed changes the connection's runs hold. */
  proposalCount: number;
};

/**
 * Runs listed under the connection their asset reads from, busiest connection first, so a person picks a run by
 * where it happened. Runs whose connection is not known come last and stay reachable.
 */
export function groupRunsByConnection(
  runs: readonly RecommendationRun[],
  connectionOf: (run: RecommendationRun) => { id: string; name: string } | null,
): RunConnectionGroup[] {
  const groups = new Map<string, RunConnectionGroup>();
  for (const run of runs) {
    const connection = connectionOf(run);
    const key = connection?.id ?? '';
    const group = groups.get(key) ?? {
      connectionId: connection?.id ?? null,
      name: connection?.name ?? null,
      runs: [],
      proposalCount: 0,
    };
    group.runs.push(run);
    group.proposalCount += run.items.length;
    groups.set(key, group);
  }
  return [...groups.values()].sort((a, b) => {
    if ((a.connectionId === null) !== (b.connectionId === null)) return a.connectionId === null ? 1 : -1;
    return b.proposalCount - a.proposalCount || (a.name ?? '').localeCompare(b.name ?? '');
  });
}
