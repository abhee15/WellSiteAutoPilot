import type { RecommendationStatus, RecommendationSummaryResponse } from '../api/generated/v1/types.gen';
import { humanize } from './auditPresentation';

/**
 * Which review states to show. None chosen means every recommendation. "ready" is an approval that still waits for a
 * person to execute it: open work, not a closed decision, so it is shown by default beside those awaiting a decision.
 */
export type RecommendationInboxFilter = 'awaiting' | 'ready' | 'expired' | 'decided';
export const RECOMMENDATION_INBOX_FILTERS: readonly RecommendationInboxFilter[] = ['awaiting', 'ready', 'expired', 'decided'];
export type RecommendationInboxSort = 'newest' | 'oldest';
export type RecommendationInboxCriteria = {
  search: string;
  filters: readonly RecommendationInboxFilter[];
  sort: RecommendationInboxSort;
};

export const DEFAULT_RECOMMENDATION_INBOX_CRITERIA: RecommendationInboxCriteria = {
  search: '', filters: ['awaiting', 'ready'], sort: 'newest',
};

// `satisfies` makes the compiler check each name against the server's RecommendationStatus.
const pendingStates = new Set<string>(['Created', 'Pending'] satisfies RecommendationStatus[]);
// Executed stays with the decided ones: it is what an approved recommendation becomes once its command has been sent.
// An approval that is still ready to execute is taken out of them (recommendationIsReadyToExecute).
const decidedStates = new Set<string>(['Approved', 'Rejected', 'Executed'] satisfies RecommendationStatus[]);

function isExpired(item: RecommendationSummaryResponse, nowUtc: number): boolean {
  if (!item.expiresAtUtc) return false;
  const expiresAt = Date.parse(item.expiresAtUtc);
  // Invalid timing metadata is never considered safely actionable.
  return !Number.isFinite(expiresAt) || expiresAt <= nowUtc;
}

/** True once the recommendation's expiry has passed, or its expiry cannot be read. */
export const recommendationExpiryPassed = isExpired;

export function recommendationIsAwaiting(
  item: RecommendationSummaryResponse,
  nowUtc: number,
): boolean {
  return pendingStates.has(item.status ?? '') && !isExpired(item, nowUtc);
}

/**
 * Approved by a person and still waiting for someone to execute it. The server decides it (the same rule as its
 * totals, including how old an approval the gate accepts); the page only stops showing it once its expiry passes
 * between refreshes.
 */
export function recommendationIsReadyToExecute(
  item: RecommendationSummaryResponse,
  nowUtc: number,
): boolean {
  return item.readyToExecute === true && !isExpired(item, nowUtc);
}

/** Waits for a person: a decision, or the execution of an approval. */
export function recommendationNeedsPerson(
  item: RecommendationSummaryResponse,
  nowUtc: number,
): boolean {
  return recommendationIsAwaiting(item, nowUtc) || recommendationIsReadyToExecute(item, nowUtc);
}

function recommendationIsDecided(item: RecommendationSummaryResponse, nowUtc: number): boolean {
  return decidedStates.has(item.status ?? '') && !recommendationIsReadyToExecute(item, nowUtc);
}

export function recommendationIsExpired(
  item: RecommendationSummaryResponse,
  nowUtc: number,
): boolean {
  return pendingStates.has(item.status ?? '') && isExpired(item, nowUtc);
}

export function inboxCounts(
  items: readonly RecommendationSummaryResponse[],
  nowUtc: number,
) {
  return {
    awaiting: items.filter(item => recommendationIsAwaiting(item, nowUtc)).length,
    ready: items.filter(item => recommendationIsReadyToExecute(item, nowUtc)).length,
    expired: items.filter(item => recommendationIsExpired(item, nowUtc)).length,
    decided: items.filter(item => recommendationIsDecided(item, nowUtc)).length,
  };
}

export function filterRecommendationInbox(
  authorizedItems: readonly RecommendationSummaryResponse[],
  criteria: RecommendationInboxCriteria,
  nowUtc: number,
): RecommendationSummaryResponse[] {
  const query = criteria.search.trim().toLocaleLowerCase();
  return authorizedItems.filter(item => {
    if (criteria.filters.length > 0 && !criteria.filters.some(kind =>
      kind === 'awaiting' ? recommendationIsAwaiting(item, nowUtc)
        : kind === 'ready' ? recommendationIsReadyToExecute(item, nowUtc)
          : kind === 'expired' ? recommendationIsExpired(item, nowUtc)
            : recommendationIsDecided(item, nowUtc))) return false;

    if (!query) return true;
    return [item.assetId, item.moduleId, item.code, item.command,
      item.quantity, item.reasonCode, item.status]
      .some(value => (value ?? '').toLocaleLowerCase().includes(query));
  }).sort((left, right) => {
    const leftTime = Date.parse(left.createdAtUtc ?? '') || 0;
    const rightTime = Date.parse(right.createdAtUtc ?? '') || 0;
    const diff = criteria.sort === 'oldest' ? leftTime - rightTime : rightTime - leftTime;
    return diff || (left.id ?? '').localeCompare(right.id ?? '');
  });
}

/** The inbox reads this many recommendations; a count of them is "at least" this once the list is full. */
export const RECOMMENDATION_INBOX_LIMIT = 50;

export async function fetchRecommendationInbox(
  signal: AbortSignal,
  fetcher: typeof fetch = fetch,
  executionId?: string,
): Promise<RecommendationSummaryResponse[]> {
  const limit = executionId ? 100 : RECOMMENDATION_INBOX_LIMIT;
  const query = new URLSearchParams({ limit: String(limit) });
  if (executionId) query.set('executionId', executionId);
  const response = await fetcher('/api/v1/recommendations?' + query, {
    method: 'GET',
    credentials: 'same-origin',
    cache: 'no-store',
    signal,
  });
  if (response.status === 401 || response.status === 403) {
    throw new Error('RECOMMENDATION_INBOX_ACCESS_DENIED');
  }
  if (!response.ok) throw new Error('RECOMMENDATION_INBOX_UNAVAILABLE');

  let payload: unknown;
  try {
    payload = await response.json();
  } catch {
    throw new Error('RECOMMENDATION_INBOX_INVALID_RESPONSE');
  }
  if (!Array.isArray(payload) || payload.length > limit ||
      payload.some(item => item === null || typeof item !== 'object' ||
        typeof item.id !== 'string' ||
        typeof item.assetId !== 'string' ||
        typeof item.status !== 'string' || (executionId && item.executionId !== executionId))) {
    throw new Error('RECOMMENDATION_INBOX_INVALID_RESPONSE');
  }
  return payload as RecommendationSummaryResponse[];
}

/** Server totals over every recommendation the caller may read, not just the newest page. */
export type RecommendationCounts = { awaiting: number; ready: number; expired: number; decided: number };

/**
 * Exact totals, or null when they cannot be read. The counts are an improvement on what the loaded list shows,
 * never a requirement, so a failure falls back to counting the list.
 */
export async function fetchRecommendationCounts(signal: AbortSignal): Promise<RecommendationCounts | null> {
  try {
    const response = await fetch('/api/v1/recommendations/counts', { credentials: 'same-origin', cache: 'no-store', signal });
    if (!response.ok) return null;
    const payload: unknown = await response.json();
    if (payload === null || typeof payload !== 'object') return null;
    const { awaiting, readyToExecute, expired, decided } = payload as Record<string, unknown>;
    const valid = (value: unknown): value is number => Number.isInteger(value) && (value as number) >= 0;
    return valid(awaiting) && valid(readyToExecute) && valid(expired) && valid(decided)
      ? { awaiting, ready: readyToExecute, expired, decided } : null;
  } catch {
    return null;
  }
}

export async function fetchRecommendationById(id: string, signal: AbortSignal): Promise<RecommendationSummaryResponse> {
  const response = await fetch('/api/v1/recommendations/' + encodeURIComponent(id), {
    credentials: 'same-origin', cache: 'no-store', signal,
  });
  if (!response.ok) throw new Error('RECOMMENDATION_UNAVAILABLE');
  const item: RecommendationSummaryResponse | null = await response.json();
  if (item?.id !== id || typeof item.assetId !== 'string' || typeof item.status !== 'string') {
    throw new Error('RECOMMENDATION_INVALID_RESPONSE');
  }
  return item;
}

const squash = (text: string) => text.toLowerCase().replace(/[^a-z0-9]/g, '');

/** A command in words: sentences are kept as sent, identifiers such as SET_FREQUENCY are spaced out. */
export function proposalCommand(command?: string | null): string {
  if (!command) return '';
  return /\s/.test(command) ? command : humanize(command);
}

export function recommendationProposal(item: Pick<RecommendationSummaryResponse, 'command' | 'code' | 'quantity' | 'suggestedValue' | 'unit'>): string {
  const value = item.suggestedValue;
  const command = proposalCommand(item.command ?? item.code);
  const target = typeof value === 'number' && Number.isFinite(value) ? [String(value), item.unit].filter(Boolean).join(' ') : null;
  // The quantity is left out when the command already says it ("Set pump speed" for PumpSpeed).
  const quantity = item.quantity && !squash(command).includes(squash(item.quantity)) ? humanize(item.quantity) : null;
  return [command, [quantity, target].filter(Boolean).join(' · ')].filter(Boolean).join(': ');
}
