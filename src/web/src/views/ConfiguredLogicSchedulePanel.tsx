import { useCallback, useEffect, useRef, useState } from 'react';
import { CollapsibleSection } from '../components/Section';
import { ActionButton } from '../components/ActionButton';
import { CheckboxField, FormActions, TextAreaField } from '../components/FormFields';
import { LoadingIndicator } from '../components/LoadingIndicator';
import { Notice } from '../components/Notice';
import { formatTimestamp } from '../format';
import { t } from '../localization';
import type { MessageKey } from '../localization';
import { cadenceToRecurrenceDraft, buildScheduleCadence, buildScheduleEnd, scheduleErrorKeys, wallTime } from './assignmentSchedule';
import type { ScheduleRecurrenceDraft } from './ScheduleRecurrenceFields';
import { formatDuration } from './executionDetail';
import { intervalText } from './logicSummary';
import { SCHEDULE_REASON_MAX, ScheduleControlError, canResume, changeSchedule, fetchScheduleControl, scheduleRunState } from './scheduleControl';
import type { ScheduleChange, ScheduleControl, ScheduleControlErrorKind } from './scheduleControl';
import { ScheduleRecurrenceFields } from './ScheduleRecurrenceFields';
import { useLiveResource } from './useLiveResource';
import './scheduleControl.css';

const EMPTY_RECURRENCE: ScheduleRecurrenceDraft = { every: '', unit: 'Seconds', hasEnd: false, endDate: '', skipMissingMonthDay: false };

type Props = {
  configuredLogicId: string;
  /** The live revision the page is showing; a different live revision makes this view stale. */
  activeRevisionId: string | null | undefined;
  /** configured-logic.manage on this configuration; the server decides again on every change. */
  mayManage: boolean;
  /** A revision is being edited, a change is in flight, or the live revision changed elsewhere. */
  disabled: boolean;
};

type Form = 'frequency' | 'resume' | null;

const KIND_KEY: Record<ScheduleChange['kind'], MessageKey> = {
  Paused: 'scheduleControl.kindPaused',
  Resumed: 'scheduleControl.kindResumed',
  FrequencyChanged: 'scheduleControl.kindFrequency',
  Reset: 'scheduleControl.kindReset',
};

const interval = (seconds: number | null) => seconds === null ? '—' : formatDuration(seconds * 1000);

function blockedReason(code: string): string {
  if (code === 'EXECUTION_READ_AUTHORITY_REQUIRED') return t('scheduleControl.blocked.readAuthority');
  if (code === 'EXECUTION_READ_QUANTITY_UNSUPPORTED') return t('scheduleControl.blocked.readUnsupported');
  if (code.startsWith('EXECUTION_READ_')) return t('scheduleControl.blocked.read', { code });
  return t('scheduleControl.blocked.other', { code });
}

function changeText(change: ScheduleChange): string {
  const detail = change.kind === 'FrequencyChanged' && change.schedule.cadenceSeconds !== null
    ? ' ' + t('scheduleControl.toEvery', { interval: interval(change.schedule.cadenceSeconds) }) : '';
  return `${formatTimestamp(change.changedAtUtc)} · ${change.changedBy} · ${t(KIND_KEY[change.kind])}${detail}` +
    (change.reason ? ` · “${change.reason}”` : '');
}

/**
 * Pause, resume and change the frequency of the live schedule. None of these create a revision: the saved revision
 * keeps what it declares and the changes are recorded beside it. Pausing only ever stops runs, so it asks for no
 * confirmation; resuming and a new frequency start runs again, so they ask.
 */
export function ConfiguredLogicSchedulePanel({ configuredLogicId, activeRevisionId, mayManage, disabled }: Props) {
  const load = useCallback((signal: AbortSignal) => fetchScheduleControl(configuredLogicId, signal), [configuredLogicId]);
  const live = useLiveResource(`${configuredLogicId}:schedule`, load, ['configured-logic'], Boolean(activeRevisionId));
  const [saved, setSaved] = useState<ScheduleControl | null>(null);
  const [form, setForm] = useState<Form>(null);
  const [reason, setReason] = useState('');
  const [recurrence, setRecurrence] = useState<ScheduleRecurrenceDraft>(EMPTY_RECURRENCE);
  const [acknowledged, setAcknowledged] = useState(false);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<ScheduleControlErrorKind | null>(null);
  const request = useRef<AbortController | null>(null);
  useEffect(() => () => request.current?.abort(), []);

  // A change's own answer is shown at once; a later live read replaces it.
  const control = saved ?? live.data ?? null;
  useEffect(() => { if (live.data) setSaved(null); }, [live.data]);

  const close = () => { setForm(null); setReason(''); setRecurrence(EMPTY_RECURRENCE); setAcknowledged(false); setError(null); };
  const run = async (change: Parameters<typeof changeSchedule>[1]) => {
    if (!control || saving) return;
    request.current?.abort();
    const controller = new AbortController();
    request.current = controller;
    setSaving(true); setError(null);
    try {
      const next = await changeSchedule(control, change, reason, controller.signal);
      if (controller.signal.aborted) return;
      setSaved(next); close(); live.refresh();
    } catch (failure) {
      if (controller.signal.aborted) return;
      setError(failure instanceof ScheduleControlError ? failure.kind : 'unavailable');
      live.refresh();
    } finally {
      if (request.current === controller) { request.current = null; setSaving(false); }
    }
  };

  const errors: Record<ScheduleControlErrorKind, string> = {
    invalid: t('scheduleControl.invalid'),
    accessDenied: t('scheduleControl.accessDenied'),
    stale: t('scheduleControl.stale'),
    unavailable: t('scheduleControl.unavailable'),
    invalidResponse: t('scheduleControl.invalidResponse'),
  };
  const heading = <h4 className="detail-section-title">{t('scheduleControl.heading')}</h4>;
  if (!activeRevisionId) return null;
  if (live.denied) return null;
  if (!control) {
    return <section className="logic-detail-section" aria-label={t('scheduleControl.heading')}>
      {heading}
      {live.loading && <LoadingIndicator size="small" label={t('scheduleControl.loading')} />}
      {live.failed && <Notice tone="error">{t('scheduleControl.unavailable')} <ActionButton variant="quiet" label={t('assetDetail.retry')} onClick={live.refresh} /></Notice>}
    </section>;
  }

  const state = scheduleRunState(control);
  const manage = mayManage && control.canManage && state !== 'none' && state !== 'ended';
  const busy = disabled || saving;
  const timeZone = control.effective?.timeZoneId || Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC';
  const anchorDate = wallTime(new Date(), timeZone).slice(0, 10);
  const cadenceBuild = buildScheduleCadence(recurrence);
  const endBuild = buildScheduleEnd(recurrence, anchorDate, timeZone);
  const cadenceSeconds = cadenceBuild.cadence?.cadenceSeconds ?? null;
  const boundsError = cadenceSeconds !== null && (cadenceSeconds < control.minimumCadenceSeconds || cadenceSeconds > control.maximumCadenceSeconds)
    ? 'interval' as const : null;
  const recurrenceError = cadenceBuild.error ?? boundsError ?? endBuild.error;
  const cadenceValid = cadenceSeconds !== null && !recurrenceError;
  const latest = control.changes[0];
  const summary = state === 'ended' ? t('assignment.ended') : state === 'none' ? t('scheduleControl.none')
    : state === 'paused'
      ? t('scheduleControl.pausedBy', { by: latest?.kind === 'Paused' ? latest.changedBy : '—' }) +
        (latest?.kind === 'Paused' && latest.reason ? ` “${latest.reason}”.` : '')
      : t('scheduleControl.running', { interval: control.effective?.unit ? intervalText(control.effective.every, control.effective.unit) : interval(control.effective?.cadenceSeconds ?? null) });
  const next = state === 'running'
    ? `${t('logicDetail.nextScheduled')}: ${control.nextRunAtUtc ? formatTimestamp(control.nextRunAtUtc) : t('logicDetail.notAvailable')}`
    : state === 'paused' ? `${t('logicDetail.nextScheduled')}: ${t('scheduleControl.nextNone')}` : null;

  // Pause and resume are alternatives: exactly one is offered, and it is the primary action of the row.
  const primaryAction = state === 'running'
    ? <ActionButton variant="primary" label={t('scheduleControl.pause')} busy={saving} disabled={busy} onClick={() => void run({ kind: 'pause' })} />
    : <ActionButton variant="primary" label={t('scheduleControl.resume')} disabled={busy || !canResume(control) || control.belowMinimum} onClick={() => { setError(null); setForm('resume'); }} />;

  return <section className="logic-detail-section schedule-control" aria-label={t('scheduleControl.heading')}
    data-state={state} data-differs={control.differsFromRevision}>
    {heading}
    <p>{summary}{next && <> {next}</>}</p>
    {state === 'running' && control.lastBlocked && <Notice tone="warning" announce={false}>{t('scheduleControl.blocked', {
      time: formatTimestamp(control.lastBlocked.scheduledForUtc ?? control.lastBlocked.observedAtUtc),
      reason: blockedReason(control.lastBlocked.reasonCode),
    })}</Notice>}
    {control.belowMinimum && <Notice tone="warning" announce={false}>{t('scheduleControl.belowMinimum', { interval: interval(control.minimumCadenceSeconds) })}</Notice>}
    {control.differsFromRevision && <Notice announce={false}>{t('scheduleControl.differs', {
      interval: control.declared?.unit ? intervalText(control.declared.every, control.declared.unit) : interval(control.declared?.cadenceSeconds ?? null),
    })}</Notice>}
    {manage && form === null && <FormActions>
      <ActionButton label={t('scheduleControl.changeFrequency')} disabled={busy} onClick={() => {
        setError(null);
        const effective = control.effective;
        const seedCadence = effective?.cadenceSeconds ?? control.minimumCadenceSeconds;
        const seeded = cadenceToRecurrenceDraft(seedCadence, effective?.every, effective?.unit);
        setRecurrence({ ...seeded, hasEnd: Boolean(effective?.endAtUtc),
          endDate: effective?.endAtUtc ? wallTime(new Date(effective.endAtUtc), effective?.timeZoneId || timeZone).slice(0, 10) : '',
          skipMissingMonthDay: effective?.skipMissingMonthDay ?? false });
        setForm('frequency');
      }} />
      {primaryAction}
    </FormActions>}
    {manage && form !== null && <div className="schedule-control-form">
      {form === 'frequency' && <ScheduleRecurrenceFields value={recurrence} disabled={busy} anchorDate={anchorDate}
        onChange={patch => { setRecurrence({ ...recurrence, ...patch }); setError(null); }} />}
      {form === 'frequency' && recurrenceError && <Notice tone="error">{t(scheduleErrorKeys[recurrenceError])}</Notice>}
      {form === 'frequency' && cadenceValid && <Notice announce={false}>{t('scheduleControl.preview', { interval: interval(cadenceSeconds) })}</Notice>}
      {form === 'resume' && <>
        <p>{t('scheduleControl.resumeNote', { interval: control.effective?.unit ? intervalText(control.effective.every, control.effective.unit) : interval(control.effective?.cadenceSeconds ?? null) })}</p>
        <CheckboxField label={t('scheduleControl.resumeConfirmation')} checked={acknowledged} disabled={busy}
          onChange={event => setAcknowledged(event.target.checked)} />
      </>}
      <TextAreaField label={t('scheduleControl.reasonLabel')} optional rows={2} maxLength={SCHEDULE_REASON_MAX} value={reason} disabled={busy}
        onChange={event => { setReason(event.target.value); setError(null); }} />
      <FormActions>
        <ActionButton label={t('decision.cancel')} disabled={saving} onClick={close} />
        <ActionButton variant="primary" busy={saving}
          label={form === 'resume' ? t('scheduleControl.confirmResume') : t('scheduleControl.confirmFrequency')}
          disabled={disabled || (form === 'resume' ? !acknowledged : !cadenceValid)}
          onClick={() => void run(form === 'resume' ? { kind: 'resume' } : { kind: 'frequency',
            cadenceSeconds: cadenceBuild.cadence!.cadenceSeconds, every: cadenceBuild.cadence!.every, unit: cadenceBuild.cadence!.unit,
            skipMissingMonthDay: recurrence.skipMissingMonthDay, endAtUtc: endBuild.endAtUtc })} />
      </FormActions>
    </div>}
    {error && <Notice tone="error">{errors[error]}</Notice>}
    {saving && <Notice>{t('scheduleControl.saving')}</Notice>}
    {control.changes.length > 0 && <CollapsibleSection title={t('scheduleControl.changes', { count: control.changes.length })}>
      <ul className="asset-page-list">{control.changes.map(change => <li key={change.id}>{changeText(change)}</li>)}</ul>
    </CollapsibleSection>}
  </section>;
}
