import type { ExecutionResponse, ExecutionStatus } from '../api/generated/v1/types.gen';
import { t } from '../localization';

/** Statuses of a run that has not finished. `satisfies` has the compiler check each name against the server's ExecutionStatus. */
export const IN_FLIGHT_EXECUTION_STATUSES: readonly string[] =
  ['Requested', 'Queued', 'Starting', 'Running', 'Waiting'] satisfies ExecutionStatus[];

export type ExecutionDetailErrorKind =
  | 'invalidRequest'
  | 'accessDenied'
  | 'notFound'
  | 'unavailable'
  | 'invalidResponse';

export class ExecutionDetailError extends Error {
  constructor(public readonly kind: ExecutionDetailErrorKind) {
    super(kind);
    this.name = 'ExecutionDetailError';
  }
}

const executionIdPattern =
  /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export const isGuid = (value: string): boolean => executionIdPattern.test(value);

/**
 * Fetch detail from the authoritative, asset-scoped API. Do not reuse cached
 * data across operator sessions or fall back to a previously visible result.
 */
export async function fetchExecutionDetail(
  executionId: string,
  signal: AbortSignal,
  fetcher: typeof fetch = fetch,
): Promise<ExecutionResponse> {
  if (!executionIdPattern.test(executionId)) {
    throw new ExecutionDetailError('invalidRequest');
  }

  const response = await fetcher(
    `/api/v1/executions/${encodeURIComponent(executionId)}`,
    {
      method: 'GET',
      credentials: 'same-origin',
      cache: 'no-store',
      signal,
    },
  );
  if (response.status === 401 || response.status === 403) {
    throw new ExecutionDetailError('accessDenied');
  }
  if (response.status === 404) {
    throw new ExecutionDetailError('notFound');
  }
  if (!response.ok) {
    throw new ExecutionDetailError('unavailable');
  }

  let payload: unknown;
  try {
    payload = await response.json();
  } catch {
    throw new ExecutionDetailError('invalidResponse');
  }

  if (payload === null || typeof payload !== 'object' || Array.isArray(payload)) {
    throw new ExecutionDetailError('invalidResponse');
  }

  const detail = payload as Partial<ExecutionResponse>;
  if (
    typeof detail.executionId !== 'string' ||
    detail.executionId.toLowerCase() !== executionId.toLowerCase() ||
    typeof detail.status !== 'string'
  ) {
    throw new ExecutionDetailError('invalidResponse');
  }

  return detail as ExecutionResponse;
}

export function formatDetailTimestamp(value?: string | null): string {
  if (!value) return '—';
  const timestamp = new Date(value);
  if (Number.isNaN(timestamp.getTime())) return '—';
  return timestamp.toLocaleString(undefined, { timeZoneName: 'short' });
}

export const MAX_EXECUTION_OUTPUT_PREVIEW = 4096;

export function previewExecutionOutput(value?: string | null): {
  text: string;
  truncated: boolean;
} {
  if (!value) return { text: '', truncated: false };
  return {
    text: value.slice(0, MAX_EXECUTION_OUTPUT_PREVIEW),
    truncated: value.length > MAX_EXECUTION_OUTPUT_PREVIEW,
  };
}

const SECOND = 1000;
/** A length of time in the largest sensible units, for example "45 s", "3 min 5 s" or "1 h 2 min". */
export function formatDuration(milliseconds: number, roundToMinutes = false): string {
  if (!Number.isFinite(milliseconds) || milliseconds < 0) return '—';
  let seconds = Math.round(milliseconds / SECOND);
  // An age of "41 min 54 s" is false precision; from one minute up it reads "42 min".
  if (roundToMinutes && seconds >= 60) seconds = Math.round(seconds / 60) * 60;
  if (seconds < 60) return `${seconds} s`;
  const minutes = Math.floor(seconds / 60);
  if (minutes < 60) return seconds % 60 === 0 ? `${minutes} min` : `${minutes} min ${seconds % 60} s`;
  const hours = Math.floor(minutes / 60);
  return minutes % 60 === 0 ? `${hours} h` : `${hours} h ${minutes % 60} min`;
}

/** How long a finished run took, from the times the server recorded; null until it has both. */
export function runDuration(detail: Pick<ExecutionResponse, 'startedAtUtc' | 'completedAtUtc'>): string | null {
  const started = Date.parse(detail.startedAtUtc ?? '');
  const completed = Date.parse(detail.completedAtUtc ?? '');
  return Number.isFinite(started) && Number.isFinite(completed) && completed >= started
    ? formatDuration(completed - started) : null;
}

/** How old a measurement was when it was read, for example "35 min old when read"; null when the times do not allow it. */
export function ageWhenRead(timestampUtc?: string | null, retrievedAtUtc?: string | null): string | null {
  const measured = Date.parse(timestampUtc ?? '');
  const read = Date.parse(retrievedAtUtc ?? '');
  return Number.isFinite(measured) && Number.isFinite(read) && read >= measured
    ? `${formatDuration(read - measured, true)} old when read` : null;
}

/** "pump-fillage" and "PumpFillage" read as "Pump fillage". */
export function humanizeName(value: string): string {
  const words = value.replace(/([a-z0-9])([A-Z])/g, '$1 $2').replace(/[_\-.]+/g, ' ').trim().toLowerCase();
  return words ? words[0].toUpperCase() + words.slice(1) : value;
}

export type OutputEntry = { label: string; value: string };
/** Output fields with their own presentation (readings, and the module's result collections), so the generic rows skip them. */
const OUTPUT_KEYS_SHOWN_ELSEWHERE = new Set(['inputDiagnostics', 'inputObservations', 'outcomeCode', 'engineeringResults',
  'recommendations', 'controlIntents', 'stateUpdates', 'alarmIntents', 'actionGroups', 'decisions', 'rule']);
const MAX_OUTPUT_ENTRIES = 20;
const MAX_OUTPUT_VALUE = 200;
/**
 * A run's result as label and value rows, for people. Input readings are left out because the Inputs section
 * shows them. Returns no rows when the output is not a JSON object; the raw text stays available beside it.
 * Values are plain text and never markup.
 */
export function describeExecutionOutput(output?: string | null): OutputEntry[] {
  if (!output || output.length > 1048576) return [];
  try {
    const parsed: unknown = JSON.parse(output);
    if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) return [];
    return Object.entries(parsed as Record<string, unknown>)
      .filter(([key]) => !OUTPUT_KEYS_SHOWN_ELSEWHERE.has(key))
      .slice(0, MAX_OUTPUT_ENTRIES)
      .map(([key, value]) => {
        const text = typeof value === 'string' ? value
          : typeof value === 'number' || typeof value === 'boolean' ? String(value)
            : value === null ? '—' : JSON.stringify(value);
        return { label: humanizeName(key), value: text.length > MAX_OUTPUT_VALUE ? text.slice(0, MAX_OUTPUT_VALUE) + '…' : text };
      });
  } catch { return []; }
}

/** Setpoints recommended to be applied together, with the values to restore if the set is undone. A held group has no rollback. */
export type ActionGroupSummary = {
  groupId: string; status: 'proposed' | 'held'; reason: string | null; reasonCode: string | null; failedInvariant: string | null;
  members: Array<{ setpoint: string; suggestedValue: number; previousValue: number; unit: string | null; changed: boolean }>;
  rollback: Array<{ setpoint: string; value: number; unit: string | null }>;
};

export type ResultSummary = {
  engineering: Array<{ id: string; assetId: string | null; quantity: string | null; value: number; unit: string | null }>;
  recommendations: Array<{ title: string; detail: string | null; assetId: string | null; value: number | null; unit: string | null }>;
  controlIntents: Array<{ command: string; assetId: string | null; value: number | null; unit: string | null; reasonCode: string | null }>;
  stateUpdates: OutputEntry[];
  alarmIntents: Array<{ alarmId: string; action: 'set' | 'clear'; source: string | null }>;
  actionGroups: ActionGroupSummary[];
  /** In a module that makes several decisions, what each decided: the rule that did, or none, its title, and why. */
  decisions: Array<{ decisionId: string; outcomeCode: string; ruleId: string | null; title: string | null; reason: string | null;
    reasonCode: string | null }>;
  /** In a module that makes one decision, the rule that decided it: its title as the author wrote it, and why (gap 64). */
  rule: { ruleId: string | null; title: string | null; reason: string | null; reasonCode: string | null } | null;
};
const MAX_RESULT_ITEMS = 64;
const text = (value: unknown, maximum = 256): string | null =>
  typeof value === 'string' && value.length > 0 && value.length <= maximum && ![...value].some(c => c.charCodeAt(0) < 32) ? value : null;
const finite = (value: unknown): number | null => typeof value === 'number' && Number.isFinite(value) ? value : null;
const records = (value: unknown): Array<Record<string, unknown>> => Array.isArray(value)
  ? value.slice(0, MAX_RESULT_ITEMS).filter((item): item is Record<string, unknown> => !!item && typeof item === 'object' && !Array.isArray(item)) : [];

/**
 * What a module produced, split into the collections the module contract defines: engineering results,
 * recommendations, control intents and state updates. Bounded and defensive; a field that is missing or the wrong
 * shape yields nothing for that collection, and the raw output stays available under Technical details.
 */
export function executionResultSummary(output?: string | null): ResultSummary {
  const empty: ResultSummary = { engineering: [], recommendations: [], controlIntents: [], stateUpdates: [], alarmIntents: [], actionGroups: [], decisions: [], rule: null };
  if (!output || output.length > 1048576) return empty;
  try {
    const parsed: unknown = JSON.parse(output);
    if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) return empty;
    const body = parsed as Record<string, unknown>;
    const stateUpdates = body.stateUpdates && typeof body.stateUpdates === 'object' && !Array.isArray(body.stateUpdates)
      ? Object.entries(body.stateUpdates as Record<string, unknown>).slice(0, MAX_OUTPUT_ENTRIES).flatMap(([key, value]) => {
        const shown = text(value, MAX_OUTPUT_VALUE);
        return shown === null || key.length > 128 ? [] : [{ label: humanizeName(key), value: shown }];
      }) : [];
    return {
      // A structured value (an object, not a number) is shown by the structured-evidence section instead.
      engineering: records(body.engineeringResults).flatMap(item => {
        const id = text(item.id, 128); const value = finite(item.value);
        return id === null || value === null ? [] : [{ id, assetId: text(item.assetId, 64), quantity: text(item.quantity, 128), value, unit: text(item.unit, 32) }];
      }),
      recommendations: records(body.recommendations).flatMap(item => {
        const title = text(item.title, 256);
        return title === null ? [] : [{ title, detail: text(item.detail, 1024), assetId: text(item.assetId, 64),
          value: finite(item.suggestedValue), unit: text(item.unit, 32) }];
      }),
      controlIntents: records(body.controlIntents).flatMap(item => {
        const command = text(item.command, 128);
        return command === null ? [] : [{ command, assetId: text(item.assetId, 64), value: finite(item.requestedValue),
          unit: text(item.unit, 32), reasonCode: text(item.reasonCode, 128) }];
      }),
      stateUpdates,
      alarmIntents: records(body.alarmIntents).flatMap(item => {
        const alarmId = text(item.alarmId, 128);
        return alarmId === null || (item.action !== 'set' && item.action !== 'clear') ? []
          : [{ alarmId, action: item.action, source: text(item.source, 128) }];
      }),
      actionGroups: records(body.actionGroups).flatMap(item => {
        const groupId = text(item.groupId, 128);
        if (groupId === null || (item.status !== 'proposed' && item.status !== 'held')) return [];
        const members = records(item.members).flatMap(member => {
          const setpoint = text(member.setpoint, 128); const suggestedValue = finite(member.suggestedValue); const previousValue = finite(member.previousValue);
          return setpoint === null || suggestedValue === null || previousValue === null ? []
            : [{ setpoint, suggestedValue, previousValue, unit: text(member.unit, 32), changed: member.changed === true }];
        });
        const rollback = records(item.rollback).flatMap(step => {
          const setpoint = text(step.setpoint, 128); const value = finite(step.value);
          return setpoint === null || value === null ? [] : [{ setpoint, value, unit: text(step.unit, 32) }];
        });
        return [{ groupId, status: item.status, reason: text(item.reason, 1024), reasonCode: text(item.reasonCode, 128),
          failedInvariant: text(item.failedInvariant, 128), members, rollback }];
      }),
      decisions: records(body.decisions).flatMap(item => {
        const decisionId = text(item.decisionId, 64); const outcomeCode = text(item.outcomeCode, 128);
        return decisionId === null || outcomeCode === null ? [] : [{ decisionId, outcomeCode, ruleId: text(item.ruleId, 64),
          title: text(item.title, 256), reason: text(item.reason, 1024), reasonCode: text(item.reasonCode, 128) }];
      }),
      rule: body.rule && typeof body.rule === 'object' && !Array.isArray(body.rule) ? (() => {
        const rule = body.rule as Record<string, unknown>;
        return { ruleId: text(rule.ruleId, 64), title: text(rule.title, 256), reason: text(rule.reason, 1024), reasonCode: text(rule.reasonCode, 128) };
      })() : null,
    };
  } catch { return empty; }
}

/** The output as indented JSON when it parses, so the raw view is readable; otherwise unchanged. */
export function prettyExecutionOutput(output?: string | null): string {
  if (!output || output.length > 1048576) return output ?? '';
  try { return JSON.stringify(JSON.parse(output), null, 2); } catch { return output; }
}

export type HistoryWindow = { windowStartUtc: string; windowEndUtc: string; sampleCount: number;
  excludedSampleCount: number; coveredSeconds: number; firstSampleUtc: string; lastSampleUtc: string };
type InputObservation = { requirementId: string; assetId: string; quantity: string;
  value: number | null; unit: string | null; timestampUtc: string | null; quality: string; source: string;
  outcomeCode?: string; retrievedAtUtc?: string | null; timestampKind?: string | null; history?: HistoryWindow;
  providerMessage?: string; declaredUnit?: string };

/** The longest unit label the platform carries (LogicModuleInputValidation.MaximumUnitLength). */
export const UNIT_MAXIMUM = 32;

/**
 * Gap 62: when a reading was refused only for its unit, what it came in beside what the module declares, so the author knows
 * which declaration to change. Null when either unit is unknown, or when they agree.
 */
export function unitMismatchText(reported: string | null | undefined, declared: string | null | undefined): string | null {
  return reported && declared && reported !== declared ? t('execution.unitMismatch', { reported, declared }) : null;
}

/** The longest provider message the platform keeps (ADR-014); anything longer, or not one line of text, is not shown. */
export const PROVIDER_MESSAGE_MAXIMUM = 500;

/** One line saying how much of the window a history value rests on. */
export function historySummary(history: Partial<HistoryWindow>): string {
  const covered = t('execution.historyCoverage', { count: history.sampleCount ?? 0, covered: Math.round((history.coveredSeconds ?? 0) / 60),
    window: Math.round((Date.parse(history.windowEndUtc ?? '') - Date.parse(history.windowStartUtc ?? '')) / 60000) || 0 });
  return (history.excludedSampleCount ?? 0) > 0
    ? `${covered} · ${t('execution.historyExcluded', { count: history.excludedSampleCount ?? 0 })}` : covered;
}

function inputHistoryWindows(value: unknown): Map<string, HistoryWindow> {
  const windows = new Map<string, HistoryWindow>();
  if (!Array.isArray(value)) return windows;
  const count = (number: unknown): number is number => typeof number === 'number' && Number.isInteger(number) && number >= 0;
  const stamp = (text: unknown): text is string => typeof text === 'string' && text.length <= 64 && Number.isFinite(Date.parse(text));
  for (const item of value.slice(0, 100)) {
    const window = item?.window;
    if (typeof item?.requirementId === 'string' && typeof item?.assetId === 'string' && window && count(window.sampleCount) &&
      count(window.excludedSampleCount) && count(window.coveredSeconds) && stamp(window.windowStartUtc) &&
      stamp(window.windowEndUtc) && stamp(window.firstSampleUtc) && stamp(window.lastSampleUtc))
      windows.set(`${item.requirementId}:${item.assetId}`, window);
  }
  return windows;
}
/**
 * What the provider said about the read that failed the run: the message on the input whose outcome is the run's own failure
 * code, so a down controller reads as such and not as a stale feed (gap 28).
 */
export function failureProviderMessage(failureCode: string | null | undefined, observations: readonly InputObservation[]) {
  return failureCode ? observations.find(o => o.outcomeCode === failureCode && o.providerMessage)?.providerMessage ?? null : null;
}

/** Bounded, defensive view of worker telemetry; never render arbitrary output as HTML. */
export function executionInputObservations(output?: string | null): InputObservation[] {
  if (!output || output.length > 1048576) return [];
  try {
    const value = JSON.parse(output) as { inputObservations?: unknown; inputDiagnostics?: unknown; inputHistory?: unknown };
    if (Array.isArray(value.inputDiagnostics)) {
      const boundedText = (text: unknown, maximum: number): text is string =>
        typeof text === 'string' && text.length > 0 && text.length <= maximum && ![...text].some(character => character.charCodeAt(0) < 32);
      const timestamp = (text: unknown): text is string | null => text === null ||
        boundedText(text, 64) && Number.isFinite(Date.parse(text));
      return value.inputDiagnostics.slice(0, 64).filter(o => o && typeof o === 'object' &&
        boundedText(o.requirementId, 128) && boundedText(o.assetId, 64) && boundedText(o.quantity, 256) &&
        (o.value === null || typeof o.value === 'number' && Number.isFinite(o.value)) &&
        (o.unit === null || boundedText(o.unit, UNIT_MAXIMUM)) && timestamp(o.timestampUtc) && timestamp(o.retrievedAtUtc) &&
        (o.connectionId === null || typeof o.connectionId === 'string' && executionIdPattern.test(o.connectionId)) &&
        ['Good', 'Uncertain', 'Bad', 'Unknown'].includes(o.quality) &&
        (o.timestampKind === null || o.timestampKind === 'UnverifiedScan' || o.timestampKind === 'ControllerScan' || o.timestampKind === 'CardCapture') &&
        boundedText(o.outcomeCode, 128) && /^[A-Z][A-Z0-9_]*$/.test(o.outcomeCode))
        .map(o => ({ requirementId: o.requirementId, assetId: o.assetId, quantity: o.quantity,
          value: o.value, unit: o.unit, timestampUtc: o.timestampUtc, quality: o.quality,
          source: o.connectionId ?? '—', outcomeCode: o.outcomeCode,
          retrievedAtUtc: o.retrievedAtUtc, timestampKind: o.timestampKind,
          // What the provider itself said about a refused read: shown as text, only when it is one bounded line.
          ...(boundedText(o.providerMessage, PROVIDER_MESSAGE_MAXIMUM) ? { providerMessage: o.providerMessage } : {}),
          // The unit the module declares, which the Server adds from the run's own snapshot beside a unit mismatch (gap 62).
          ...(o.outcomeCode === 'EXECUTION_INPUT_UNIT_MISMATCH' && boundedText(o.declaredUnit, UNIT_MAXIMUM)
            ? { declaredUnit: o.declaredUnit } : {}) }));
    }
    if (!Array.isArray(value.inputObservations)) return [];
    const windows = inputHistoryWindows(value.inputHistory);
    return value.inputObservations.slice(0, 100).filter((o: InputObservation) =>
      !!o && typeof o === 'object' && Number.isFinite(o.value) &&
      ['requirementId', 'assetId', 'quantity', 'unit', 'timestampUtc', 'quality', 'source'].every(key =>
        typeof o[key as keyof InputObservation] === 'string' &&
        String(o[key as keyof InputObservation]).length <= 512))
      .map((o: InputObservation) => {
        const history = windows.get(`${o.requirementId}:${o.assetId}`);
        return history ? { ...o, history } : o;
      });
  } catch { return []; }
}


/** Only the execution detail response carries pinned provenance; cached catalog data cannot replace it. */
export function executionProvenance(detail: ExecutionResponse) {
  const value = detail.provenance;
  if (!value || !/^[a-f0-9]{64}$/.test(value.packageSha256 ?? '') ||
      typeof value.connectionsTruncated !== 'boolean' || !Array.isArray(value.connections) || value.connections.length > 64 ||
      !value.connections.every(connection => executionIdPattern.test(connection.connectionId ?? '') &&
        Number.isSafeInteger(connection.revision) && (connection.revision ?? 0) > 0 &&
        Number.isSafeInteger(connection.assetCount) && (connection.assetCount ?? 0) > 0)) return null;
  return value;
}


/** Structured evidence remains typed JSON; never coerce arrays into a scalar display. */
export function structuredExecutionValues(output?: string | null): Array<{ kind: string; label: string; schemaId: string; json: string }> {
  if (!output || output.length > 524288) return [];
  try {
    const envelope = JSON.parse(output) as Record<string, unknown>;
    if (envelope.valueContractVersion !== 2) return [];
    const entries: Array<{ kind: string; label: string; schemaId: string; json: string }> = [];
    for (const [key, kind] of [['inputObservations', 'Input'], ['engineeringResults', 'Result']]) {
      const values = envelope[key];
      if (!Array.isArray(values) || values.length > 64) continue;
      for (const item of values) {
        if (!item || typeof item !== 'object' || !item.value || typeof item.value !== 'object') continue;
        const label = item.requirementId ?? item.id;
        const schemaId = item.value.schemaId;
        if (typeof label !== 'string' || label.length > 128 || typeof schemaId !== 'string' || schemaId.length > 128 ||
            !Object.hasOwn(item.value, 'data')) continue;
        const json = JSON.stringify(item.value.data, null, 2);
        if (json.length > 131072) continue;
        entries.push({ kind, label, schemaId, json });
      }
    }
    return entries;
  } catch { return []; }
}
