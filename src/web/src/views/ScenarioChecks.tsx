import type { GuidedRulesPreviewResponse } from '../api/generated/v1/types.gen';
import { NumberField, SelectField } from '../components/FormFields';
import { CollapsibleSection } from '../components/Section';
import { t } from '../localization';
import type { RulesModel } from './rulesModel';

/**
 * What a scenario checks beyond its outcome: calculated values, the reason code and each alarm the run asks for. An id
 * left out is not checked. The server compares them, in a preview's Run all and again at submission.
 */
export interface ScenarioChecks {
  expectedCalculations?: Record<string, number>;
  /** The reason code the run must give; NONE when it must give none. */
  expectedReasonCode?: string;
  /** Per alarm id: set, clear or none (the run asks nothing of it). */
  expectedAlarms?: Record<string, string>;
}

const alarmActions = ['set', 'clear', 'none'] as const;

/** Every alarm id the module can ask for: from its rules, its audits and the alarms every run clears. */
export function alarmIdsOf(rules: RulesModel): string[] {
  return [
    ...new Set([
      ...rules.rules.flatMap((rule) => (rule.alarm ? [rule.alarm.id] : [])),
      ...(rules.audits ?? []).flatMap((audit) => (audit.onFail.alarm ? [audit.onFail.alarm.id] : [])),
      ...(rules.clearAlarms ?? []),
    ]),
  ];
}

/** Every reason code the module can give: from its rules, their group invariants and its audits. */
function reasonCodesOf(rules: RulesModel): string[] {
  return [
    ...new Set([
      ...rules.rules.flatMap((rule) => [
        ...(rule.reasonCode ? [rule.reasonCode] : []),
        ...(rule.group?.invariants ?? []).flatMap((invariant) => (invariant.reasonCode ? [invariant.reasonCode] : [])),
      ]),
      ...(rules.audits ?? []).flatMap((audit) => (audit.onFail.reasonCode ? [audit.onFail.reasonCode] : [])),
    ]),
  ];
}

/**
 * The checks a kept run starts with: every value it calculated, the reason code it gave and what it asked of each of the
 * module's alarms. Like the outcome, they are what the run did, and the author changes any that should differ.
 */
export function checksOf(result: GuidedRulesPreviewResponse, rules: RulesModel): ScenarioChecks {
  const calculations = result.calculations ?? [];
  const alarms = result.alarms ?? [];
  const ids = alarmIdsOf(rules);
  return {
    ...(calculations.length > 0
      ? { expectedCalculations: Object.fromEntries(calculations.map((item) => [item.name, item.value])) }
      : {}),
    expectedReasonCode: result.reasonCode ?? 'NONE',
    ...(ids.length > 0
      ? {
          expectedAlarms: Object.fromEntries(
            ids.map((id) => [id, alarms.find((alarm) => alarm.id === id)?.action ?? 'none']),
          ),
        }
      : {}),
  };
}

/** Drops an emptied record, so a scenario with nothing left to check there stores nothing. */
function filled<Value>(record: Record<string, Value>): Record<string, Value> | undefined {
  return Object.keys(record).length > 0 ? record : undefined;
}

function without<Value>(record: Record<string, Value> | undefined, key: string): Record<string, Value> {
  return Object.fromEntries(Object.entries(record ?? {}).filter(([name]) => name !== key));
}

const alarmLabel = (action: string) =>
  action === 'set'
    ? t('flow.checkAlarmSet')
    : action === 'clear'
      ? t('flow.checkAlarmClear')
      : t('flow.checkAlarmNone');

/**
 * A kept scenario's other checks, folded away under its outcome. Fields follow the module's calculations, reason codes
 * and alarms, plus any check that names one the module no longer has, so the author can see and clear it. Without
 * onChange it is read-only.
 */
export function ScenarioChecksEditor({
  checks,
  rules,
  onChange,
}: {
  checks: ScenarioChecks;
  rules: RulesModel;
  onChange?: (next: ScenarioChecks) => void;
}) {
  const calculationIds = rules.calculations.map((item) => item.id);
  const alarmIds = alarmIdsOf(rules);
  const reasonCodes = reasonCodesOf(rules);
  const shownCalculations = [...new Set([...calculationIds, ...Object.keys(checks.expectedCalculations ?? {})])];
  const shownAlarms = [...new Set([...alarmIds, ...Object.keys(checks.expectedAlarms ?? {})])];
  const reason = checks.expectedReasonCode ?? '';
  const count =
    Object.keys(checks.expectedCalculations ?? {}).length +
    Object.keys(checks.expectedAlarms ?? {}).length +
    (checks.expectedReasonCode === undefined ? 0 : 1);
  const gone = (known: string[], id: string) => (known.includes(id) ? '' : ' · ' + t('flow.checkGone'));
  const change = (patch: ScenarioChecks) => onChange?.({ ...checks, ...patch });

  return (
    <CollapsibleSection
      title={t('flow.checksTitle')}
      meta={t('flow.checksCount', { count })}
      hint={t('flow.checksHint')}
    >
      <div className="authoring-card-body authoring-card-body-wide">
        <SelectField
          label={t('flow.checkReasonCode')}
          value={reason}
          disabled={!onChange}
          onChange={(event) =>
            change({ expectedReasonCode: event.target.value === '' ? undefined : event.target.value })
          }
        >
          <option value="">{t('flow.checkNotChecked')}</option>
          <option value="NONE">{t('flow.checkReasonNone')}</option>
          {[...new Set([...reasonCodes, ...(reason && reason !== 'NONE' ? [reason] : [])])].map((code) => (
            <option key={code} value={code}>
              {code + gone(reasonCodes, code)}
            </option>
          ))}
        </SelectField>
        {shownCalculations.map((id) => {
          const value = checks.expectedCalculations?.[id];
          return (
            <NumberField
              key={'calculation:' + id}
              label={t('flow.checkCalculation', { name: id }) + gone(calculationIds, id)}
              value={value === undefined ? '' : String(value)}
              placeholder={t('flow.checkNotChecked')}
              step="any"
              readOnly={!onChange}
              onChange={(event) =>
                change({
                  expectedCalculations: filled(
                    event.target.value === ''
                      ? without(checks.expectedCalculations, id)
                      : { ...checks.expectedCalculations, [id]: Number(event.target.value) },
                  ),
                })
              }
            />
          );
        })}
        {shownAlarms.map((id) => (
          <SelectField
            key={'alarm:' + id}
            label={t('flow.checkAlarm', { name: id }) + gone(alarmIds, id)}
            value={checks.expectedAlarms?.[id] ?? ''}
            disabled={!onChange}
            onChange={(event) =>
              change({
                expectedAlarms: filled(
                  event.target.value === ''
                    ? without(checks.expectedAlarms, id)
                    : { ...checks.expectedAlarms, [id]: event.target.value },
                ),
              })
            }
          >
            <option value="">{t('flow.checkNotChecked')}</option>
            {alarmActions.map((action) => (
              <option key={action} value={action}>
                {alarmLabel(action)}
              </option>
            ))}
          </SelectField>
        ))}
      </div>
    </CollapsibleSection>
  );
}
