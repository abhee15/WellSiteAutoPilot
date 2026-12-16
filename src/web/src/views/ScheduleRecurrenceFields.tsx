import { useId } from 'react';
import { CheckboxField, NumberField, SelectField, TextField } from '../components/FormFields';
import { t } from '../localization';
import { SCHEDULE_UNITS, scheduleUnitKeys } from './assignmentSchedule';

export type ScheduleRecurrenceDraft = {
  every: string;
  unit: string;
  hasEnd: boolean;
  endDate: string;
  skipMissingMonthDay: boolean;
};

/**
 * The "repeat every N [unit]", optional end date, and short-month-rule fields a schedule's recurrence is made of --
 * shared by the "configure a schedule" flow (AssignmentScheduleEditor, which also picks a start date/time/zone
 * around this) and the "change a live schedule's frequency" flow (ConfiguredLogicSchedulePanel, which keeps the
 * running schedule's own start and changes only what is rendered here), so both give the same controls for the
 * same choice instead of one offering a plain NumberField and the other this full set.
 */
export function ScheduleRecurrenceFields({
  value,
  onChange,
  anchorDate,
  disabled,
}: {
  value: ScheduleRecurrenceDraft;
  onChange: (patch: Partial<ScheduleRecurrenceDraft>) => void;
  /** The earliest date an end date may fall on; the schedule's own start date, or today for a live schedule. */
  anchorDate: string;
  disabled?: boolean;
}) {
  const repeatId = useId();
  const change = onChange;
  return (
    <>
      <div className="assignment-repeat" role="group" aria-labelledby={repeatId}>
        <span id={repeatId} className="ui-field-label">
          {t('assignment.repeatEvery')}
        </span>
        <div className="assignment-frequency">
          <NumberField
            label={t('assignment.interval')}
            min="1"
            max="999"
            step="1"
            required
            value={value.every}
            disabled={disabled}
            onChange={(event) => change({ every: event.target.value })}
          />
          <SelectField
            label={t('assignment.unit')}
            value={value.unit}
            disabled={disabled}
            onChange={(event) => change({ unit: event.target.value })}
          >
            {SCHEDULE_UNITS.map((unit) => (
              <option key={unit} value={unit}>
                {t(scheduleUnitKeys[unit])}
              </option>
            ))}
          </SelectField>
        </div>
      </div>
      <CheckboxField
        label={t('assignment.setEnd')}
        optional
        checked={value.hasEnd}
        disabled={disabled}
        onChange={(event) => change({ hasEnd: event.target.checked })}
      />
      {value.hasEnd && (
        <TextField
          label={t('assignment.endDate')}
          type="date"
          required
          min={anchorDate}
          value={value.endDate}
          disabled={disabled}
          helper={t('assignment.endHint')}
          onChange={(event) => change({ endDate: event.target.value })}
        />
      )}
      {value.unit === 'Months' && (
        <SelectField
          label={t('assignment.shortMonth')}
          value={value.skipMissingMonthDay ? 'skip' : 'last'}
          disabled={disabled}
          onChange={(event) => change({ skipMissingMonthDay: event.target.value === 'skip' })}
        >
          <option value="last">{t('assignment.lastDay')}</option>
          <option value="skip">{t('assignment.skipMonth')}</option>
        </SelectField>
      )}
      <p className="setup-step-hint">
        {t(['Days', 'Weeks', 'Months'].includes(value.unit) ? 'assignment.calendarHint' : 'assignment.intervalHint')}
      </p>
    </>
  );
}
