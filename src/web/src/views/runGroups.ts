import type { ExecutionResponse } from '../api/generated/v1/types.gen';
import { FAILED_RUN_STATUSES, PENDING_RUN_STATUSES } from './runContext';

/** Runs of one logic on one asset, newest first; the newest run speaks for the fold. */
export type RunFold = {
  key: string;
  latest: ExecutionResponse;
  /** Every run in the fold, newest first, including `latest`. */
  runs: ExecutionResponse[];
  /** 0 needs action now, 1 is waiting for a person, 2 is everything else. */
  rank: number;
};

/** Each well's latest run under one logic, counted by what it needs: the summary a logic row shows. */
export type RunLogicSummary = { failed: number; awaiting: number; pending: number; healthy: number };

/**
 * One row of a group. A logic on one asset is a single fold. A logic on several assets runs once per asset, so it is a
 * logic row with one fold per asset beneath it (ADR-017); the logic row speaks for its most urgent asset.
 */
export type RunEntry =
  | { kind: 'fold'; fold: RunFold }
  | {
      kind: 'logic';
      key: string;
      logicId: string;
      folds: RunFold[];
      rank: number;
      latest: ExecutionResponse;
      summary: RunLogicSummary;
    };

export type RunGroup = {
  connectionId: string | null;
  name: string | null;
  folds: RunFold[];
  /** The rows in order: single folds and logic rows, most urgent first. */
  entries: RunEntry[];
  /** How many runs the group holds, counting each fold's earlier runs. */
  runCount: number;
};

const FAILED = FAILED_RUN_STATUSES;
const PENDING = PENDING_RUN_STATUSES;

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
    /**
     * The logic a run belongs to when the run is for exactly one asset, else null. Folds of one logic on two or more
     * assets go under one logic row; a run that combines several assets stays a row of its own.
     */
    perAssetLogicOf?: (run: ExecutionResponse) => string | null;
  },
): RunGroup[] {
  const groups = new Map<string, { group: RunGroup; folds: Map<string, RunFold> }>();
  for (const run of [...runs].sort((a, b) => time(b) - time(a))) {
    const connection = options.connectionOf(run);
    const groupKey = connection?.id ?? '';
    const entry = groups.get(groupKey) ?? {
      group: {
        connectionId: connection?.id ?? null,
        name: connection?.name ?? null,
        folds: [],
        entries: [],
        runCount: 0,
      },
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
    .map(({ group }) => {
      // Stable sort keeps the newest-first order inside each rank.
      const folds = [...group.folds].sort((a, b) => a.rank - b.rank);
      return { ...group, folds, entries: entriesOf(folds, options) };
    })
    .sort((a, b) => {
      if ((a.connectionId === null) !== (b.connectionId === null)) return a.connectionId === null ? 1 : -1;
      return urgency(a) - urgency(b) || (a.name ?? '').localeCompare(b.name ?? '');
    });
}

/** Folds in order, with every logic that ran for two or more assets gathered into one logic row where its first fold was. */
function entriesOf(
  folds: readonly RunFold[],
  options: {
    awaitingDecision: (run: ExecutionResponse) => boolean;
    perAssetLogicOf?: (run: ExecutionResponse) => string | null;
  },
): RunEntry[] {
  const logicOf = (fold: RunFold) => options.perAssetLogicOf?.(fold.latest) ?? null;
  const byLogic = new Map<string, RunFold[]>();
  for (const fold of folds) {
    const logic = logicOf(fold);
    if (logic) byLogic.set(logic, [...(byLogic.get(logic) ?? []), fold]);
  }
  const placed = new Set<string>();
  const entries: RunEntry[] = [];
  for (const fold of folds) {
    const logic = logicOf(fold);
    const siblings = logic ? (byLogic.get(logic) ?? []) : [];
    if (!logic || siblings.length < 2) {
      entries.push({ kind: 'fold', fold });
      continue;
    }
    if (placed.has(logic)) continue;
    placed.add(logic);
    const latest = siblings.reduce(
      (newest, item) => (time(item.latest) > time(newest) ? item.latest : newest),
      siblings[0]!.latest,
    );
    entries.push({
      kind: 'logic',
      key: `logic:${logic}`,
      logicId: logic,
      folds: siblings,
      rank: siblings[0]!.rank,
      latest,
      summary: summarize(siblings, options.awaitingDecision),
    });
  }
  return entries;
}

function summarize(folds: readonly RunFold[], awaitingDecision: (run: ExecutionResponse) => boolean): RunLogicSummary {
  const summary: RunLogicSummary = { failed: 0, awaiting: 0, pending: 0, healthy: 0 };
  for (const { latest } of folds) {
    if (FAILED.includes(latest.status ?? '')) summary.failed += 1;
    else if (awaitingDecision(latest)) summary.awaiting += 1;
    else if (PENDING.includes(latest.status ?? '')) summary.pending += 1;
    else summary.healthy += 1;
  }
  return summary;
}
