import { Fragment } from 'react';
import type { GuidedRulesDecisionResponse, GuidedRulesPreviewResponse } from '../api/generated/v1/types.gen';
import { NumberField, SelectField } from '../components/FormFields';
import { CollapsibleSection } from '../components/Section';
import { t } from '../localization';
import { isCondition, rulesOfDecision, type RulesModel } from './rulesModel';

/**
 * What a scenario checks beyond its outcome: calculated values, the reason code and each alarm the run asks for. An id
 * left out is not checked. The server compares them, in a preview's Run all and again at submission.
 */
export interface ScenarioChecks {
  expectedCalculations?: Record<string, number>;
  /** What each yes or no calculation must come to, by name. */
  expectedConditions?: Record<string, boolean>;
  /** The reason code the run must give; NONE when it must give none. */
  expectedReasonCode?: string;
  /** Per alarm id: set, clear or none (the run asks nothing of it). */
  expectedAlarms?: Record<string, string>;
  /** In a module that makes several decisions, what each decision must do, by decision name; one left out is not checked. */
  expectedDecisions?: Record<string, DecisionExpectation>;
}

/** What one decision must do: its outcome (NONE when no rule matched), reason code and group status; absent is unchecked. */
export interface DecisionExpectation {
  outcome?: string;
  reasonCode?: string;
  groupStatus?: string;
}

const groupStatuses = ['proposed', 'held', 'NONE'] as const;

/** A yes or no calculation's value as a reader says it. */
export const conditionText = (value: boolean) => (value ? t('flow.conditionYes') : t('flow.conditionNo'));

/** What a run's yes or no calculations came to, on one line beside its calculated values; nothing when it has none. */
export function ConditionsLine({ conditions }: { conditions: GuidedRulesPreviewResponse['conditions'] }) {
  const made = (conditions ?? []).flatMap((item) =>
    item.name && typeof item.value === 'boolean' ? [item.name + ' ' + conditionText(item.value)] : [],
  );
  return made.length > 0 ? <p className="authoring-result-line">{made.join(', ')}</p> : null;
}

/**
 * What each decision of a run did, as the checks a kept scenario starts with: its outcome and reason code always, and its
 * group status when it acted on a group. Undefined for a run of a module that makes one decision.
 */
export function decisionChecksOf(
  decisions:
    | readonly Pick<GuidedRulesDecisionResponse, 'decisionId' | 'outcomeCode' | 'reasonCode' | 'groupStatus'>[]
    | null
    | undefined,
): Record<string, DecisionExpectation> | undefined {
  const made = (decisions ?? []).flatMap(({ decisionId, outcomeCode, reasonCode, groupStatus }) =>
    decisionId && outcomeCode
      ? [
          [
            decisionId,
            {
              outcome: outcomeCode === 'NO_RULE_MATCHED' ? 'NONE' : outcomeCode,
              reasonCode: reasonCode ?? 'NONE',
              ...(groupStatus ? { groupStatus } : {}),
            } satisfies DecisionExpectation,
          ] as const,
        ]
      : [],
  );
  return made.length === 0 ? undefined : Object.fromEntries(made);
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

/** The reason codes some rules can give, from each rule and its group's invariants. */
function ruleReasonCodes(rules: RulesModel['rules']): string[] {
  return rules.flatMap((rule) => [
    ...(rule.reasonCode ? [rule.reasonCode] : []),
    ...(rule.group?.invariants ?? []).flatMap((invariant) => (invariant.reasonCode ? [invariant.reasonCode] : [])),
  ]);
}

/**
 * Every reason code the run itself can give: from its rules and its audits, or, in a module that makes several decisions,
 * only from its audits, because each decision gives its own and the run gives none of theirs.
 */
function reasonCodesOf(rules: RulesModel): string[] {
  return [
    ...new Set([
      ...(rules.decisions ? [] : ruleReasonCodes(rules.rules)),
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
  const conditions = result.conditions ?? [];
  const alarms = result.alarms ?? [];
  const ids = alarmIdsOf(rules);
  const decisions = decisionChecksOf(result.decisions);
  return {
    ...(calculations.length > 0
      ? { expectedCalculations: Object.fromEntries(calculations.map((item) => [item.name, item.value])) }
      : {}),
    ...(conditions.length > 0
      ? { expectedConditions: Object.fromEntries(conditions.map((item) => [item.name, item.value])) }
      : {}),
    expectedReasonCode: result.reasonCode ?? 'NONE',
    ...(decisions ? { expectedDecisions: decisions } : {}),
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

const groupLabel = (status: string) =>
  status === 'proposed'
    ? t('flow.checkGroupProposed')
    : status === 'held'
      ? t('flow.checkGroupHeld')
      : t('flow.checkGroupNone');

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
  const calculationIds = rules.calculations.flatMap((item) => (isCondition(item) ? [] : [item.id]));
  const conditionIds = rules.calculations.flatMap((item) => (isCondition(item) ? [item.id] : []));
  const shownConditions = [...new Set([...conditionIds, ...Object.keys(checks.expectedConditions ?? {})])];
  const alarmIds = alarmIdsOf(rules);
  const reasonCodes = reasonCodesOf(rules);
  const shownCalculations = [...new Set([...calculationIds, ...Object.keys(checks.expectedCalculations ?? {})])];
  const shownAlarms = [...new Set([...alarmIds, ...Object.keys(checks.expectedAlarms ?? {})])];
  const reason = checks.expectedReasonCode ?? '';
  const decisionIds = (rules.decisions ?? []).map((decision) => decision.id);
  const shownDecisions = [...new Set([...decisionIds, ...Object.keys(checks.expectedDecisions ?? {})])];
  const count =
    Object.keys(checks.expectedCalculations ?? {}).length +
    Object.keys(checks.expectedConditions ?? {}).length +
    Object.keys(checks.expectedAlarms ?? {}).length +
    Object.values(checks.expectedDecisions ?? {}).reduce((total, item) => total + Object.keys(item).length, 0) +
    (checks.expectedReasonCode === undefined ? 0 : 1);
  // One decision's expectation, with one part set or cleared; a decision with nothing left to check is dropped.
  const changeDecision = (id: string, part: keyof DecisionExpectation, value: string) => {
    const kept: DecisionExpectation = without({ ...checks.expectedDecisions?.[id] }, part);
    const next: DecisionExpectation = value === '' ? kept : { ...kept, [part]: value };
    change({
      expectedDecisions: filled(
        Object.keys(next).length === 0
          ? without(checks.expectedDecisions, id)
          : { ...checks.expectedDecisions, [id]: next },
      ),
    });
  };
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
        {shownDecisions.map((id) => {
          const expected = checks.expectedDecisions?.[id] ?? {};
          const known = decisionIds.includes(id);
          const own = known ? rulesOfDecision(rules, id).map(({ rule }) => rule) : [];
          const outcomes = [
            ...new Set([...own.map((rule) => rule.outcomeCode), ...(expected.outcome ? [expected.outcome] : [])]),
          ];
          const reasons = [
            ...new Set([...ruleReasonCodes(own), ...(expected.reasonCode ? [expected.reasonCode] : [])]),
          ];
          const grouped = own.some((rule) => rule.group) || expected.groupStatus !== undefined;
          const label = (key: 'flow.checkDecisionOutcome' | 'flow.checkDecisionReason' | 'flow.checkDecisionGroup') =>
            t(key, { name: id }) + gone(decisionIds, id);
          return (
            <Fragment key={'decision:' + id}>
              <SelectField
                label={label('flow.checkDecisionOutcome')}
                value={expected.outcome ?? ''}
                disabled={!onChange}
                onChange={(event) => changeDecision(id, 'outcome', event.target.value)}
              >
                <option value="">{t('flow.checkNotChecked')}</option>
                <option value="NONE">{t('flow.testNoRule')}</option>
                {outcomes
                  .filter((code) => code !== 'NONE')
                  .map((code) => (
                    <option key={code} value={code}>
                      {code}
                    </option>
                  ))}
              </SelectField>
              <SelectField
                label={label('flow.checkDecisionReason')}
                value={expected.reasonCode ?? ''}
                disabled={!onChange}
                onChange={(event) => changeDecision(id, 'reasonCode', event.target.value)}
              >
                <option value="">{t('flow.checkNotChecked')}</option>
                <option value="NONE">{t('flow.checkReasonNone')}</option>
                {reasons
                  .filter((code) => code !== 'NONE')
                  .map((code) => (
                    <option key={code} value={code}>
                      {code}
                    </option>
                  ))}
              </SelectField>
              {grouped && (
                <SelectField
                  label={label('flow.checkDecisionGroup')}
                  value={expected.groupStatus ?? ''}
                  disabled={!onChange}
                  onChange={(event) => changeDecision(id, 'groupStatus', event.target.value)}
                >
                  <option value="">{t('flow.checkNotChecked')}</option>
                  {groupStatuses.map((status) => (
                    <option key={status} value={status}>
                      {groupLabel(status)}
                    </option>
                  ))}
                </SelectField>
              )}
            </Fragment>
          );
        })}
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
        {shownConditions.map((id) => {
          const value = checks.expectedConditions?.[id];
          return (
            <SelectField
              key={'condition:' + id}
              label={t('flow.checkCalculation', { name: id }) + gone(conditionIds, id)}
              value={value === undefined ? '' : String(value)}
              disabled={!onChange}
              onChange={(event) =>
                change({
                  expectedConditions: filled(
                    event.target.value === ''
                      ? without(checks.expectedConditions, id)
                      : { ...checks.expectedConditions, [id]: event.target.value === 'true' },
                  ),
                })
              }
            >
              <option value="">{t('flow.checkNotChecked')}</option>
              <option value="true">{t('flow.checkYes')}</option>
              <option value="false">{t('flow.checkNo')}</option>
            </SelectField>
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
