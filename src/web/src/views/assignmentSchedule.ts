import type { ConfiguredLogicScheduleRequest, ConfiguredLogicScheduleResponse } from '../api/generated/v1/types.gen';

export type ScheduleDraft = {
  scheduled: boolean; enabled: boolean; date: string; time: string; timeZone: string;
  every: string; unit: string; hasEnd: boolean; endDate: string; skipMissingMonthDay: boolean;
};
export const scheduleErrorKeys = {
  interval: 'assignment.scheduleError.interval', start: 'assignment.scheduleError.start', end: 'assignment.scheduleError.end',
} as const;
export const scheduleUnitKeys: Record<string, 'assignment.unitSeconds' | 'assignment.unitMinutes' | 'assignment.unitHours' |
  'assignment.unitDays' | 'assignment.unitWeeks' | 'assignment.unitMonths'> = {
  Seconds: 'assignment.unitSeconds', Minutes: 'assignment.unitMinutes', Hours: 'assignment.unitHours',
  Days: 'assignment.unitDays', Weeks: 'assignment.unitWeeks', Months: 'assignment.unitMonths',
};
export const SCHEDULE_UNITS = ['Seconds', 'Minutes', 'Hours', 'Days', 'Weeks', 'Months'] as const;
const factors: Record<string, number> = { Seconds: 1, Minutes: 60, Hours: 3600, Days: 86400, Weeks: 604800, Months: 2419200 };

export function wallTime(instant: Date, timeZone: string): string {
  const parts = Object.fromEntries(new Intl.DateTimeFormat('en-CA', { timeZone, year: 'numeric', month: '2-digit',
    day: '2-digit', hour: '2-digit', minute: '2-digit', second: '2-digit', hourCycle: 'h23' })
    .formatToParts(instant).map(part => [part.type, part.value]));
  return `${parts.year}-${parts.month}-${parts.day}T${parts.hour}:${parts.minute}:${parts.second}`;
}

/** Pick the earlier instant for a repeated local time and reject a missing local time. */
export function localScheduleInstant(date: string, time: string, timeZone: string): string | null {
  if (!date || !time) return null;
  const local = date + 'T' + (time.length === 5 ? time + ':00' : time);
  const wall = Date.parse(local + 'Z');
  if (!Number.isFinite(wall)) return null;
  try {
    const offsets = [-86400000, 0, 86400000].map(delta => {
      const point = new Date(wall + delta);
      return Date.parse(wallTime(point, timeZone) + 'Z') - point.getTime();
    });
    const candidates = [...new Set(offsets)].map(offset => new Date(wall - offset))
      .filter(instant => wallTime(instant, timeZone) === local).sort((a, b) => a.getTime() - b.getTime());
    return candidates[0]?.toISOString() ?? null;
  } catch { return null; }
}

/**
 * Every time zone the browser knows, led by the zone already chosen (kept even if the browser does not list it),
 * the browser's own zone and UTC, which the browser's list leaves out. No zone is named in the app itself.
 */
export function timeZoneChoices(current: string): string[] {
  const known = typeof Intl.supportedValuesOf === 'function' ? Intl.supportedValuesOf('timeZone') : [];
  const browser = Intl.DateTimeFormat().resolvedOptions().timeZone;
  return [...new Set([current, browser, 'UTC', ...known])].filter(Boolean);
}

/**
 * The every/unit pair a cadence is shown as: the server's own unit when it sent one, otherwise the largest
 * non-calendar unit the cadence divides evenly by (Months is excluded because it is never implied -- a bare
 * cadence in seconds is never a calendar recurrence). Shared by the "configure a schedule" flow and the live
 * "change frequency" flow, both of which must show the same every/unit for the same cadence.
 */
export function cadenceToRecurrenceDraft(cadenceSeconds: number, every?: number | null, unit?: string | null): { every: string; unit: string } {
  const resolvedUnit = unit ?? [...SCHEDULE_UNITS].reverse().find(candidate =>
    candidate !== 'Months' && cadenceSeconds % factors[candidate] === 0) ?? 'Seconds';
  return { every: String(every ?? cadenceSeconds / factors[resolvedUnit]), unit: resolvedUnit };
}

export function initialScheduleDraft(schedule?: ConfiguredLogicScheduleResponse | null): ScheduleDraft {
  const timeZone = schedule?.timeZoneId || Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC';
  const start = new Date(schedule?.startAtUtc ?? Date.now() + 60_000);
  const local = wallTime(start, timeZone);
  const seconds = schedule?.cadenceSeconds ?? 3600;
  const { every, unit } = cadenceToRecurrenceDraft(seconds, schedule?.every, schedule?.unit);
  return { scheduled: Boolean(schedule), enabled: schedule?.enabled ?? true, date: local.slice(0, 10),
    time: local.slice(11), timeZone, every, unit,
    hasEnd: Boolean(schedule?.endAtUtc), endDate: schedule?.endAtUtc ? wallTime(new Date(schedule.endAtUtc), timeZone).slice(0, 10) : '',
    skipMissingMonthDay: schedule?.skipMissingMonthDay ?? false };
}

export function buildAssignmentSchedule(draft: ScheduleDraft): { schedule: ConfiguredLogicScheduleRequest | null; error: 'interval' | 'start' | 'end' | null } {
  if (!draft.scheduled) return { schedule: null, error: null };
  const { cadence, error: cadenceError } = buildScheduleCadence(draft);
  if (!cadence) return { schedule: null, error: cadenceError };
  const startAtUtc = localScheduleInstant(draft.date, draft.time, draft.timeZone);
  if (!startAtUtc) return { schedule: null, error: 'start' };
  const { endAtUtc, error: endError } = buildScheduleEnd(draft, draft.date, draft.timeZone);
  if (endError) return { schedule: null, error: endError };
  return { error: null, schedule: { enabled: draft.enabled, cadenceSeconds: cadence.cadenceSeconds, startAtUtc,
    timeZoneId: draft.timeZone, every: cadence.every, unit: cadence.unit, endAtUtc, skipMissingMonthDay: draft.skipMissingMonthDay } };
}

export type ScheduleCadence = { cadenceSeconds: number; every: number; unit: string };

/** The "repeat every N [unit]" half of a schedule, shared by every flow that lets a user pick a cadence. */
export function buildScheduleCadence(draft: { every: string; unit: string }): { cadence: ScheduleCadence | null; error: 'interval' | null } {
  const every = Number(draft.every);
  if (!Number.isInteger(every) || every < 1 || every > 999 || !factors[draft.unit]) return { cadence: null, error: 'interval' };
  const cadenceSeconds = every * factors[draft.unit];
  if (cadenceSeconds > 2147483647) return { cadence: null, error: 'interval' };
  return { cadence: { cadenceSeconds, every, unit: draft.unit }, error: null };
}

/**
 * The optional end-date half of a schedule, shared by every flow that lets a user pick one. anchorDate bounds how
 * early an end date may be (it may not precede the schedule's own start date) and, together with timeZone, fixes
 * the day boundary used to turn an inclusive end date into an exclusive end instant.
 */
export function buildScheduleEnd(draft: { hasEnd: boolean; endDate: string }, anchorDate: string, timeZone: string):
  { endAtUtc: string | null; error: 'end' | null } {
  if (!draft.hasEnd) return { endAtUtc: null, error: null };
  if (!draft.endDate || draft.endDate < anchorDate) return { endAtUtc: null, error: 'end' };
  const next = new Date(draft.endDate + 'T12:00:00Z');
  next.setUTCDate(next.getUTCDate() + 1);
  const midnight = localScheduleInstant(next.toISOString().slice(0, 10), '00:00', timeZone);
  if (!midnight) return { endAtUtc: null, error: 'end' };
  return { endAtUtc: new Date(Date.parse(midnight) - 1).toISOString(), error: null };
}
