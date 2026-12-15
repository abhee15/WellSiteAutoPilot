import { useEffect, useState } from 'react';
import { TextField, SelectField } from '../components/FormFields';
import { Notice } from '../components/Notice';
import { CollapsibleSection, Section } from '../components/Section';
import { t } from '../localization';
import { buildAssignmentSchedule, scheduleErrorKeys, timeZoneChoices } from './assignmentSchedule';
import type { ScheduleDraft } from './assignmentSchedule';
import { ScheduleRecurrenceFields } from './ScheduleRecurrenceFields';
import { setupResponse } from './configuredLogicSetup';

export function AssignmentScheduleEditor({ value, onChange }: {
  value: ScheduleDraft; onChange: (value: ScheduleDraft) => void;
}) {
  const built = buildAssignmentSchedule(value);
  const key = JSON.stringify(built.schedule);
  const [preview, setPreview] = useState<{ key: string; times: string[]; error: boolean } | null>(null);
  useEffect(() => {
    if (key === 'null') return;
    const request = new AbortController();
    const timer = window.setTimeout(() => {
      void (async () => {
        try {
          const response = await fetch('/api/v1/configured-logic/schedule-preview', { method: 'POST', credentials: 'same-origin',
            signal: request.signal, headers: { 'Content-Type': 'application/json' }, body: key });
          const body = await setupResponse(response, 200, false);
          if (!Array.isArray(body) || body.some(item => typeof item !== 'string' || !Number.isFinite(Date.parse(item)))) throw new Error();
          if (!request.signal.aborted) setPreview({ key, times: body, error: false });
        } catch {
          if (!request.signal.aborted) setPreview({ key, times: [], error: true });
        }
      })();
    }, 250);
    return () => { window.clearTimeout(timer); request.abort(); };
  }, [key]);
  const change = (patch: Partial<ScheduleDraft>) => onChange({ ...value, ...patch });
  return <Section title={t('setupStep.schedule')}><div className="assignment-schedule">
    <SelectField label={t('assignment.runWhen')} value={value.scheduled ? 'scheduled' : 'manual'}
      onChange={event => change({ scheduled: event.target.value === 'scheduled' })}>
      <option value="manual">{t('assignment.onDemand')}</option><option value="scheduled">{t('assignment.scheduled')}</option>
    </SelectField>
    {value.scheduled && <>
      <div className="assignment-schedule-fields">
        <TextField label={t('assignment.startDate')} type="date" required value={value.date} onChange={event => change({ date: event.target.value })} />
        <TextField label={t('assignment.startTime')} type="time" step="1" required value={value.time} onChange={event => change({ time: event.target.value })} />
        <SelectField label={t('assignment.timeZone')} value={value.timeZone} onChange={event => change({ timeZone: event.target.value })}>
          {timeZoneChoices(value.timeZone).map(zone => <option key={zone} value={zone}>{zone}</option>)}
        </SelectField>
      </div>
      <ScheduleRecurrenceFields value={value} onChange={change} anchorDate={value.date} />
      {built.error && <Notice tone="error">{t(scheduleErrorKeys[built.error])}</Notice>}
      {!built.error && <CollapsibleSection title={t('assignment.nextStarts')} open>
        {preview?.key === key && !preview.error
          ? preview.times.length ? <ul>{preview.times.map(time => <li key={time}>{new Intl.DateTimeFormat(undefined, {
            timeZone: value.timeZone, dateStyle: 'medium', timeStyle: 'medium' }).format(new Date(time))}</li>)}</ul>
            : <p>{t('assignment.noStarts')}</p>
          : <p>{t(preview?.key === key && preview.error ? 'assignment.previewError' : 'assignment.previewLoading')}</p>}
        <small>{value.timeZone}</small>
      </CollapsibleSection>}
    </>}
  </div></Section>;
}
