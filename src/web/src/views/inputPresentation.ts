import { t } from '../localization';
import type { MessageKey } from '../localization';
import { formatDuration } from './executionDetail';
import {
  alarmCapability,
  attributeCapability,
  dailyCapability,
  historyCapability,
  scalarCurrentCapability,
  setpointCapability,
  wellTestCapability,
  wellTestValidCapability,
} from './contractManifest';
import type { HistoryAggregation } from './contractManifest';

// How a module's declared input is described to people. Authoring (the Workflow list, the Flow step, the review page),
// the adapters page and a saved configuration all describe an input the same way, so the wording lives here once.
// Everything here reads the input as the module declares it, never a provider's own vocabulary.

export const sourceLabels = {
  current: 'flow.sourceCurrent',
  daily: 'flow.sourceDaily',
  wellTest: 'flow.sourceWellTest',
  wellTestValid: 'flow.sourceWellTestValid',
  setpoint: 'flow.sourceSetpoint',
  alarm: 'flow.sourceAlarm',
  attribute: 'flow.sourceAttribute',
  history: 'flow.sourceHistory',
  external: 'flow.sourceExternal',
} as const;

/**
 * The sources an author can declare an input from, by the capability an adapter's read is served under. A read under any
 * other capability (a well's identity details, a list of applicable quantities) is the adapter's own business, not an input.
 */
export const declarableSources: Readonly<Record<string, Exclude<keyof typeof sourceLabels, 'external'>>> = {
  [scalarCurrentCapability]: 'current',
  [historyCapability]: 'history',
  [dailyCapability]: 'daily',
  [wellTestCapability]: 'wellTest',
  [wellTestValidCapability]: 'wellTestValid',
  [setpointCapability]: 'setpoint',
  [alarmCapability]: 'alarm',
  [attributeCapability]: 'attribute',
};

/** The source an input was declared from, by its capability; the adapters page names each read with the same labels. */
export const sourceOf = (capability: unknown): keyof typeof sourceLabels =>
  (typeof capability === 'string' && declarableSources[capability]) || 'current';

export const aggregationLabels: Record<HistoryAggregation, MessageKey> = {
  last: 'flow.aggregationLast',
  min: 'flow.aggregationMin',
  max: 'flow.aggregationMax',
  average: 'flow.aggregationAverage',
  sum: 'flow.aggregationSum',
  count: 'flow.aggregationCount',
};

export const text = (value: unknown) => (typeof value === 'string' ? value : '');

/** How a history input reads: its reduction and, when it has one, its window in minutes or hours ("Average, 6 h"). */
export function historyLabel(input: Record<string, unknown>): string {
  const aggregation = t(aggregationLabels[text(input.aggregation) as HistoryAggregation]);
  return typeof input.windowMinutes === 'number'
    ? t('flow.historySummary', { aggregation, window: formatDuration(input.windowMinutes * 60_000) })
    : aggregation;
}

/** Where an input reads from: a history input by its reduction and window, any other by its source ("Current values"). */
export function inputSourceLabel(input: Record<string, unknown>): string {
  return input.requiredCapability === historyCapability
    ? historyLabel(input)
    : t(sourceLabels[sourceOf(input.requiredCapability)]);
}

/**
 * What an input reads, as short facts in reading order: where from, the quantity behind an alias, the values it accepts,
 * the setting that sizes its window, its sample filter and its unit. Only facts the input declares appear.
 */
export function inputReadFacts(input: Record<string, unknown>): string[] {
  return [
    inputSourceLabel(input),
    text(input.alias) && text(input.quantity),
    Array.isArray(input.values) && t('flow.inputChoices', { values: (input.values as string[]).join(', ') }),
    text(input.windowMinutesFrom) && t('flow.inputWindowFrom', { name: text(input.windowMinutesFrom) }),
    text(input.where) && t('flow.inputFilter', { filter: text(input.where) }),
    text(input.canonicalUnit),
  ].filter((fact): fact is string => Boolean(fact));
}
