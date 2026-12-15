import type { ExecutionResponse } from '../api/generated/v1/types.gen';

/** Runs of one logic on one asset, newest first; the newest run speaks for the fold. */
export type RunFold = {
  key: string;
  latest: ExecutionResponse;
  /** Every run in the fold, newest first, including `latest`. */
  runs: ExecutionResponse[];
  /** 0 needs action now, 1 is waiting for a person, 2 is everything else. */
  rank: number;
};

export type RunGroup = {
  connectionId: string | null;
  name: string | null;
  folds: RunFold[];
  /** How many runs the group holds, counting each fold's earlier runs. */
  runCount: number;
};

const FAILED = ['Failed', 'TimedOut', 'Suspended'];

/** Failed work first, then work waiting on a person, then the rest. */
export function runRank(run: Pick<ExecutionResponse, 'status'>, awaitingDecision: boolean): number {
  if (FAILED.includes(run.status ?? '')) return 0;
  return awaitingDecision ? 1 : 2;
}

const time = (run: ExecutionResponse) => Date.parse(run.requestedAtUtc ?? '') || 0;

/**
 * Runs grouped under the connection they read from, with repeats of one logic on one asset folded into a single
 * row. Groups with the most urgent work come first, then by name; runs with no known connection come last so they
 * are never hidden.
 */
export function groupRuns(
  runs: readonly ExecutionResponse[],
  options: {
    connectionOf: (run: ExecutionResponse) => { id: string; name: string } | null;
    foldKey: (run: ExecutionResponse) => string;
    awaitingDecision: (run: ExecutionResponse) => boolean;
  },
): RunGroup[] {
  const groups = new Map<string, { group: RunGroup; folds: Map<string, RunFold> }>();
  for (const run of [...runs].sort((a, b) => time(b) - time(a))) {
    const connection = options.connectionOf(run);
    const groupKey = connection?.id ?? '';
    const entry = groups.get(groupKey) ?? {
      group: { connectionId: connection?.id ?? null, name: connection?.name ?? null, folds: [], runCount: 0 },
      folds: new Map<string, RunFold>(),
    };
    groups.set(groupKey, entry);
    entry.group.runCount += 1;
    const key = options.foldKey(run);
    const fold = entry.folds.get(key);
    if (fold) fold.runs.push(run);
    else {
      const created = { key, latest: run, runs: [run], rank: runRank(run, options.awaitingDecision(run)) };
      entry.folds.set(key, created);
      entry.group.folds.push(created);
    }
  }
  const urgency = (group: RunGroup) => Math.min(...group.folds.map((fold) => fold.rank));
  return [...groups.values()]
    .map(({ group }) => ({
      ...group,
      // Stable sort keeps the newest-first order inside each rank.
      folds: [...group.folds].sort((a, b) => a.rank - b.rank),
    }))
    .sort((a, b) => {
      if ((a.connectionId === null) !== (b.connectionId === null)) return a.connectionId === null ? 1 : -1;
      return urgency(a) - urgency(b) || (a.name ?? '').localeCompare(b.name ?? '');
    });
}
