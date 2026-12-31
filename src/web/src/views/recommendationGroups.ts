import type { RecommendationSummaryResponse } from '../api/generated/v1/types.gen';
import {
  recommendationIsAwaiting,
  recommendationIsReadyToExecute,
  recommendationNeedsPerson,
} from './recommendationInbox';

/**
 * The proposals of one logic (one configured logic, or one module for proposals with no configuration). A logic that
 * runs once per asset (ADR-017) proposes for each asset on its own, so its proposals are listed together under it,
 * awaiting ones first, instead of one run at a time.
 */
export type ProposalLogicGroup = {
  key: string;
  configuredLogicId: string | null;
  moduleId: string | null;
  items: RecommendationSummaryResponse[];
  /** How many distinct assets the logic's proposals are for; two or more get a logic row with the assets under it. */
  assetCount: number;
  awaiting: number;
  /** Approvals still waiting for a person to execute them; with awaiting ones, what keeps a logic row open. */
  ready: number;
  latestAtUtc: string | null;
};

export type ProposalConnectionGroup = {
  connectionId: string | null;
  name: string | null;
  logics: ProposalLogicGroup[];
  awaiting: number;
  proposalCount: number;
};

const time = (value?: string | null) => Date.parse(value ?? '') || 0;
const needsPerson = (logic: Pick<ProposalLogicGroup, 'awaiting' | 'ready'>) => logic.awaiting + logic.ready > 0;

/**
 * Proposals under the connection their asset reads from, then under their logic, then one row each. Connections with
 * the most awaiting proposals come first and an unknown connection last; within a connection, a logic with awaiting
 * proposals comes before one without, newest first. Nothing is dropped or merged: every proposal stays a row.
 */
export function groupProposalsByLogic(
  items: readonly RecommendationSummaryResponse[],
  connectionOf: (item: RecommendationSummaryResponse) => { id: string; name: string } | null,
  nowUtc: number,
): ProposalConnectionGroup[] {
  const connections = new Map<string, ProposalConnectionGroup & { byLogic: Map<string, ProposalLogicGroup> }>();
  for (const item of items) {
    const connection = connectionOf(item);
    const group = connections.get(connection?.id ?? '') ?? {
      connectionId: connection?.id ?? null,
      name: connection?.name ?? null,
      logics: [],
      awaiting: 0,
      proposalCount: 0,
      byLogic: new Map(),
    };
    connections.set(connection?.id ?? '', group);
    const key = item.configuredLogicId ? `logic:${item.configuredLogicId}` : `module:${item.moduleId ?? ''}`;
    const logic = group.byLogic.get(key) ?? {
      key,
      configuredLogicId: item.configuredLogicId ?? null,
      moduleId: item.moduleId ?? null,
      items: [],
      assetCount: 0,
      awaiting: 0,
      ready: 0,
      latestAtUtc: null,
    };
    group.byLogic.set(key, logic);
    logic.items.push(item);
    const awaiting = recommendationIsAwaiting(item, nowUtc);
    if (awaiting) {
      logic.awaiting += 1;
      group.awaiting += 1;
    }
    if (recommendationIsReadyToExecute(item, nowUtc)) logic.ready += 1;
    group.proposalCount += 1;
    if (time(item.createdAtUtc) > time(logic.latestAtUtc)) logic.latestAtUtc = item.createdAtUtc ?? null;
  }
  return [...connections.values()]
    .map(({ byLogic, ...group }) => ({
      ...group,
      logics: [...byLogic.values()]
        .map((logic) => ({
          ...logic,
          assetCount: new Set(logic.items.map((item) => item.assetId ?? '')).size,
          items: [...logic.items].sort(
            (a, b) =>
              Number(recommendationNeedsPerson(b, nowUtc)) - Number(recommendationNeedsPerson(a, nowUtc)) ||
              time(b.createdAtUtc) - time(a.createdAtUtc),
          ),
        }))
        .sort((a, b) => Number(needsPerson(b)) - Number(needsPerson(a)) || time(b.latestAtUtc) - time(a.latestAtUtc)),
    }))
    .sort((a, b) => {
      if ((a.connectionId === null) !== (b.connectionId === null)) return a.connectionId === null ? 1 : -1;
      return b.awaiting - a.awaiting || b.proposalCount - a.proposalCount || (a.name ?? '').localeCompare(b.name ?? '');
    });
}
