import { useState } from 'react';
import { Trash2 } from 'lucide-react';
import { checkGuidedModuleRulesCases, previewGuidedModuleRules } from '../api/generated/v1/sdk.gen';
import type {
  GuidedRulesCaseCheckResponse,
  GuidedRulesPreviewResponse,
  GuidedUnsavedDefinitionRequest,
} from '../api/generated/v1/types.gen';
import { ActionButton } from '../components/ActionButton';
import { CardHead } from './AuthoringCard';
import { NumberField, SelectField, TextField } from '../components/FormFields';
import { Notice } from '../components/Notice';
import { Section } from '../components/Section';
import { t } from '../localization';
import type { RulesRequestInput } from './rulesDiagnosticsApi';
import { decisionsOutcome, type RuleStateItem, type RulesModel } from './rulesModel';
import { checksOf, ConditionsLine, ScenarioChecksEditor, type ScenarioChecks } from './ScenarioChecks';
import { DecisionResults } from './AuthoringDecisions';

/** A run the author kept: what went in and what it gave, which Run all and submission check again. */
export interface Scenario extends ScenarioChecks {
  name: string;
  values: { name: string; value: number }[];
  settings: { name: string; value: number }[];
  textValues?: { name: string; value: string }[];
  textSettings?: { name: string; value: string }[];
  expectedOutcome: string;
  /** What the previous run left, by declared state name; absent for a first run. Submission checks run with it. */
  previousState?: Record<string, string>;
  expectedGroupStatus?: string;
  expectedGroup?: Record<string, number>;
  /** The declared state the run must leave; a state not listed here is not checked. */
  expectedState?: Record<string, string>;
}

const outcomeName = (code: string | null | undefined) =>
  code === 'NO_RULE_MATCHED'
    ? t('flow.testNoRule')
    : code === decisionsOutcome
      ? t('flow.testDecisions')
      : (code ?? '');

const pairs = (value: Record<string, string | number> | undefined) =>
  Object.entries(value ?? {})
    .map(([name, entry]) => name + ' = ' + entry)
    .join(', ');

export function parseScenarios(json: string | null | undefined): Scenario[] {
  if (!json) return [];
  try {
    const value: unknown = JSON.parse(json);
    return Array.isArray(value) ? (value as Scenario[]) : [];
  } catch {
    return [];
  }
}

/** The filled entries for the module's declared state, in declaration order; an empty value means not set. */
function declaredOf(states: RuleStateItem[], values: Record<string, string> | null | undefined) {
  const filled = states.flatMap((item) => {
    const value = values?.[item.name];
    return value === undefined || value === '' ? [] : [[item.name, value] as const];
  });
  return filled.length > 0 ? Object.fromEntries(filled) : undefined;
}

/** One run state value in the form the rules engine stores it: true or false, a number, or text. */
function StateField({
  item,
  label,
  value,
  onChange,
}: {
  item: RuleStateItem;
  label: string;
  value: string;
  onChange: (next: string) => void;
}) {
  if (item.kind === 'bool')
    return (
      <SelectField label={label} value={value} onChange={(event) => onChange(event.target.value)}>
        <option value="" />
        <option value="true">{t('flow.parameterDefaultYes')}</option>
        <option value="false">{t('flow.parameterDefaultNo')}</option>
      </SelectField>
    );
  return item.kind === 'number' ? (
    <NumberField label={label} value={value} step="any" onChange={(event) => onChange(event.target.value)} />
  ) : (
    <TextField label={label} value={value} maxLength={256} onChange={(event) => onChange(event.target.value)} />
  );
}

const detailOf = (error: unknown) =>
  typeof error === 'object' && error !== null && typeof (error as { detail?: unknown }).detail === 'string'
    ? (error as { detail: string }).detail
    : t('flow.testFailed');

type ScenarioReport = GuidedRulesCaseCheckResponse & { key: string };

/** The last Run all, by scenario name, with the module it ran against (see basisOf). */
interface CheckedRun {
  basis: string;
  results: Map<string, ScenarioReport>;
}

/**
 * What a try ran against: the saved revision, plus the unsaved definition when there was one. A result holds only while
 * this is unchanged, so an edit, a save or a reload makes earlier results stale rather than quietly wrong.
 */
const basisOf = (revision: number | null, unsaved: GuidedUnsavedDefinitionRequest | null | undefined) =>
  JSON.stringify([revision, unsaved ?? null]);

/** What a scenario sends, so a report can tell whether the scenario changed since it ran. */
const keyOf = (scenario: Scenario | undefined) => JSON.stringify(scenario ?? null);

/** One scenario's line from the last Run all: passed, or what failed. */
function ScenarioCheckResult({ result }: { result: ScenarioReport | undefined }) {
  if (!result) return null;
  return (
    <p className="authoring-result-line" data-passed={result.passed}>
      <strong>{result.passed ? t('flow.scenarioPassed') : t('flow.scenarioFailed')}</strong>
      {result.failure ? ' ' + result.failure : ''}
    </p>
  );
}

/**
 * Type values for the module's inputs, run the rules as they are on screen, and see what they would do and why. Changes
 * that are not saved yet run exactly as they would once saved: the server checks them as Save does and saves nothing.
 */
export function TestsEditor({
  draftId,
  revision,
  unsaved,
  blocked,
  inputs,
  rules,
  scenarios,
  onAddScenario,
  onRemoveScenario,
  onChangeExpected,
  onChangeExpectedState,
  onChangeChecks,
}: {
  /** The draft on the server; a module that was never saved has none yet and cannot be tried. */
  draftId: string | null;
  revision: number | null;
  /** The module definition on screen when it differs from the saved revision; tries run it in place of the saved one. */
  unsaved?: GuidedUnsavedDefinitionRequest | null;
  /** Why the changes on screen cannot be tried yet, when they cannot (Save would refuse them too). */
  blocked?: string | null;
  inputs: RulesRequestInput[];
  rules: RulesModel;
  scenarios: Scenario[];
  onAddScenario: (scenario: Scenario) => void;
  onRemoveScenario: (index: number) => void;
  onChangeExpected: (index: number, expectedOutcome: string) => void;
  /** Edits a saved scenario's expected state; without it the expected state is shown read-only. */
  onChangeExpectedState?: (index: number, expectedState: Record<string, string> | undefined) => void;
  /** Edits a saved scenario's calculated value, reason code and alarm checks; without it they are shown read-only. */
  onChangeChecks?: (index: number, checks: ScenarioChecks) => void;
}) {
  const [values, setValues] = useState<Record<string, string>>({});
  const [settings, setSettings] = useState<Record<string, string>>({});
  const [previous, setPrevious] = useState<Record<string, string>>({});
  const [result, setResult] = useState<GuidedRulesPreviewResponse | null>(null);
  const [resultBasis, setResultBasis] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [ran, setRan] = useState<Omit<Scenario, 'name'> | null>(null);
  const [checking, setChecking] = useState(false);
  const [checked, setChecked] = useState<CheckedRun | null>(null);

  const states = rules.state ?? [];
  const filled = (name: string) => (values[name] ?? '') !== '';
  const ready = inputs.length > 0 && inputs.every((input) => input.required === false || filled(input.name));
  const basis = basisOf(revision, unsaved);
  const withUnsaved = unsaved ? { unsaved } : {};

  async function run() {
    if (!draftId || revision === null) return;
    setBusy(true);
    setMessage(null);
    try {
      const given = inputs.filter((input) => filled(input.name));
      const chosen = rules.parameters.filter((item) => (settings[item.id] ?? '') !== '');
      const previousState = declaredOf(states, previous);
      const sent: Omit<Scenario, 'name' | 'expectedOutcome'> = {
        values: given
          .filter((input) => input.kind !== 'enum')
          .map((input) => ({ name: input.name, value: Number(values[input.name]) })),
        settings: chosen
          .filter((item) => item.kind !== 'enum')
          .map((item) => ({ name: item.id, value: Number(settings[item.id]) })),
        textValues: given
          .filter((input) => input.kind === 'enum')
          .map((input) => ({ name: input.name, value: values[input.name] })),
        textSettings: chosen
          .filter((item) => item.kind === 'enum')
          .map((item) => ({ name: item.id, value: settings[item.id] })),
        ...(previousState ? { previousState } : {}),
      };
      const { data, error } = await previewGuidedModuleRules({
        path: { id: draftId },
        body: { expectedRevision: revision, ...sent, ...withUnsaved },
      });
      if (!data) throw error ?? new Error();
      setResult(data);
      setResultBasis(basis);
      // Like the outcome, the expected state starts as what this run left; the author can change it once kept.
      const expectedState = declaredOf(states, data.state);
      setRan({
        ...sent,
        expectedOutcome: data.outcomeCode === 'NO_RULE_MATCHED' ? 'NONE' : (data.outcomeCode ?? 'NONE'),
        ...(expectedState ? { expectedState } : {}),
        ...checksOf(data, rules),
      });
    } catch (error) {
      setResult(null);
      setRan(null);
      setMessage(detailOf(error));
    } finally {
      setBusy(false);
    }
  }

  /** Runs every scenario as it stands now against the rules on screen and reports each one, passed or not. */
  async function runAll() {
    if (!draftId || revision === null || scenarios.length === 0) return;
    setChecking(true);
    setMessage(null);
    try {
      const { data, error } = await checkGuidedModuleRulesCases({
        path: { id: draftId },
        body: { expectedRevision: revision, cases: scenarios, ...withUnsaved },
      });
      if (!data) throw error ?? new Error();
      // The server reports the scenarios in the order they were sent, so each report belongs to the scenario at its place.
      setChecked({
        basis,
        results: new Map(
          (data.cases ?? []).flatMap((item, index) => {
            const sent = scenarios[index];
            return sent ? [[sent.name, { ...item, key: keyOf(sent) }] as const] : [];
          }),
        ),
      });
    } catch (error) {
      setChecked(null);
      setMessage(detailOf(error));
    } finally {
      setChecking(false);
    }
  }

  if (!draftId || rules.rules.length === 0 || blocked)
    return (
      <Section title={t('flow.testsTitle')}>
        <Notice tone="info" announce={false}>
          {rules.rules.length === 0 ? t('flow.testNeedsRules') : !draftId ? t('flow.testNeedsSave') : blocked}
        </Notice>
      </Section>
    );

  const proposal = result?.proposal ?? null;
  // In a module that makes several decisions the run itself ends with each decision made, or with the audit that stopped it.
  const expectable = rules.decisions
    ? {
        first: <option value={decisionsOutcome}>{t('flow.testDecisions')}</option>,
        codes: [...new Set((rules.audits ?? []).map((audit) => audit.onFail.outcomeCode))],
      }
    : {
        first: <option value="NONE">{t('flow.testNoRule')}</option>,
        codes: [
          ...new Set([
            ...rules.rules.map((rule) => rule.outcomeCode),
            ...(rules.audits ?? []).map((audit) => audit.onFail.outcomeCode),
          ]),
        ],
      };
  const resultCurrent = resultBasis === basis;
  // A report holds only while the rules and the scenario are as they were when it ran; an edit makes it stale.
  const resultOf = (item: Scenario) => {
    const found = checked?.basis === basis ? checked.results.get(item.name) : undefined;
    return found && found.key === keyOf(item) ? found : undefined;
  };
  const reported = scenarios.map(resultOf);
  const current =
    reported.length > 0 && reported.every(Boolean)
      ? { total: reported.length, failed: reported.filter((item) => item && !item.passed).length }
      : null;
  return (
    <Section title={t('flow.testsTitle')} hint={unsaved ? t('flow.testUnsaved') : undefined}>
      <div className="authoring-flow-input">
        <div className="authoring-card-body">
          {inputs.map((input) => {
            const label = input.unit ? input.name + ' (' + input.unit + ')' : input.name;
            const optional = input.required === false;
            const change = (next: string) => setValues((previous) => ({ ...previous, [input.name]: next }));
            return input.kind === 'enum' ? (
              <SelectField
                key={input.name}
                label={label}
                optional={optional}
                value={values[input.name] ?? ''}
                onChange={(event) => change(event.target.value)}
              >
                <option value="" />
                {(input.values ?? []).map((choice) => (
                  <option key={choice} value={choice}>
                    {choice}
                  </option>
                ))}
              </SelectField>
            ) : (
              <NumberField
                key={input.name}
                label={label}
                optional={optional}
                value={values[input.name] ?? ''}
                step="any"
                onChange={(event) => change(event.target.value)}
              />
            );
          })}
          {rules.parameters.map((item) => {
            const label = item.id + (item.unit ? ' (' + item.unit + ')' : '');
            const change = (next: string) => setSettings((previous) => ({ ...previous, [item.id]: next }));
            const choices =
              item.kind === 'enum'
                ? (item.values ?? []).map((choice) => ({ value: choice, text: choice }))
                : item.kind === 'bool'
                  ? [
                      { value: '1', text: t('flow.parameterDefaultYes') },
                      { value: '0', text: t('flow.parameterDefaultNo') },
                    ]
                  : null;
            return choices ? (
              <SelectField
                key={item.id}
                label={label}
                value={settings[item.id] ?? ''}
                onChange={(event) => change(event.target.value)}
              >
                <option value="" />
                {choices.map((choice) => (
                  <option key={choice.value} value={choice.value}>
                    {choice.text}
                  </option>
                ))}
              </SelectField>
            ) : (
              <NumberField
                key={item.id}
                label={label}
                value={settings[item.id] ?? ''}
                placeholder={item.default === null ? '' : String(item.default)}
                step="any"
                onChange={(event) => change(event.target.value)}
              />
            );
          })}
          {states.map((item) => (
            <StateField
              key={'previous:' + item.name}
              item={item}
              label={t('flow.previousRunLeft', { name: item.name })}
              value={previous[item.name] ?? ''}
              onChange={(next) => setPrevious((current) => ({ ...current, [item.name]: next }))}
            />
          ))}
        </div>
        <div>
          <ActionButton
            label={t('flow.runTest')}
            variant="primary"
            busy={busy}
            disabled={!ready}
            onClick={() => void run()}
          />
        </div>
      </div>
      {message && <Notice tone="error">{message}</Notice>}
      {scenarios.length > 0 && (
        <div>
          <ActionButton label={t('flow.runAll')} busy={checking} onClick={() => void runAll()} />
        </div>
      )}
      {current && (
        <Notice tone={current.failed === 0 ? 'success' : 'warning'}>
          {current.failed === 0
            ? t('flow.runAllPassed', { count: current.total })
            : t('flow.runAllFailed', { failed: current.failed, count: current.total })}
        </Notice>
      )}
      {scenarios.length > 0 && (
        <ul className="authoring-flow-inputs">
          {scenarios.map((item, index) => (
            <li key={item.name} className="authoring-flow-input">
              <CardHead
                tag={t('flow.scenarioName')}
                name={item.name}
                meta={[
                  [...item.values, ...(item.textValues ?? [])]
                    .map((value) => value.name + ' ' + value.value)
                    .join(', '),
                ]}
                actions={
                  <ActionButton
                    iconOnly
                    icon={Trash2}
                    variant="quiet"
                    label={t('flow.removeScenario')}
                    onClick={() => onRemoveScenario(index)}
                  />
                }
              />
              <div className="authoring-card-body authoring-card-body-wide">
                <SelectField
                  label={t('flow.scenarioExpects')}
                  value={item.expectedOutcome}
                  helper={rules.decisions ? t('flow.testDecisionsHint') : undefined}
                  onChange={(event) => onChangeExpected(index, event.target.value)}
                >
                  {expectable.first}
                  {expectable.codes.map((code) => (
                    <option key={code} value={code}>
                      {code}
                    </option>
                  ))}
                </SelectField>
                {item.previousState && (
                  <p className="authoring-result-line">
                    <strong>{t('flow.scenarioPrevious')}</strong>
                    {' ' + pairs(item.previousState)}
                  </p>
                )}
                {(item.expectedGroupStatus || item.expectedGroup) && (
                  <p className="authoring-result-line">
                    <strong>{t('flow.scenarioGroup')}</strong>
                    {' ' + [item.expectedGroupStatus, pairs(item.expectedGroup)].filter(Boolean).join(' · ')}
                  </p>
                )}
                {states.length > 0 && onChangeExpectedState
                  ? states.map((state) => (
                      <StateField
                        key={'expected:' + state.name}
                        item={state}
                        label={t('flow.scenarioStateOf', { name: state.name })}
                        value={item.expectedState?.[state.name] ?? ''}
                        onChange={(next) =>
                          onChangeExpectedState(
                            index,
                            declaredOf(states, { ...item.expectedState, [state.name]: next }),
                          )
                        }
                      />
                    ))
                  : item.expectedState && (
                      <p className="authoring-result-line">
                        <strong>{t('flow.scenarioState')}</strong>
                        {' ' + pairs(item.expectedState)}
                      </p>
                    )}
                <ScenarioCheckResult result={resultOf(item)} />
              </div>
              <ScenarioChecksEditor
                checks={item}
                rules={rules}
                onChange={
                  onChangeChecks
                    ? (next) =>
                        onChangeChecks(index, {
                          expectedCalculations: next.expectedCalculations,
                          expectedConditions: next.expectedConditions,
                          expectedReasonCode: next.expectedReasonCode,
                          expectedAlarms: next.expectedAlarms,
                          expectedDecisions: next.expectedDecisions,
                        })
                    : undefined
                }
              />
            </li>
          ))}
        </ul>
      )}
      {result && (
        <div className="authoring-flow-input" aria-live="polite">
          {!resultCurrent && (
            <Notice tone="info" announce={false}>
              {t('flow.testStale')}
            </Notice>
          )}
          <CardHead tag={t('flow.testOutcome')} name={outcomeName(result.outcomeCode)} meta={[result.ruleId]} />
          <DecisionResults decisions={result.decisions} />
          {proposal && (
            <p className="authoring-result-line">
              <strong>{proposal.setpoint}</strong>
              {' → ' + proposal.suggestedValue + (proposal.unit ? ' ' + proposal.unit : '')}
              {proposal.limited && ' (' + t('flow.testLimited') + ' ' + proposal.requestedValue + ')'}
            </p>
          )}
          {result.reason && (
            <p className="authoring-result-line">
              <strong>{t('flow.testReason')}</strong>
              {' ' + result.reason + (result.reasonCode ? ' (' + result.reasonCode + ')' : '')}
            </p>
          )}
          {(result.calculations ?? []).length > 0 && (
            <p className="authoring-result-line">
              {(result.calculations ?? []).map((item) => item.name + ' = ' + item.value).join(', ')}
            </p>
          )}
          <ConditionsLine conditions={result.conditions} />
          {(result.alarms ?? []).length > 0 && (
            <p className="authoring-result-line">
              <strong>{t('flow.testAlarms')}</strong>
              {' ' + (result.alarms ?? []).map((alarm) => alarm.id + ' ' + alarm.action).join(', ')}
            </p>
          )}
          {states.length > 0 && (
            <p className="authoring-result-line">
              <strong>{t('flow.testStateLeft')}</strong>
              {' ' + (pairs(declaredOf(states, result.state)) || t('flow.testStateNone'))}
            </p>
          )}
          {ran && resultCurrent && (
            <div>
              <ActionButton
                label={t('flow.addScenario')}
                onClick={() => {
                  onAddScenario({ name: t('flow.scenarioName') + ' ' + (scenarios.length + 1), ...ran });
                  setRan(null);
                }}
              />
            </div>
          )}
          <ol className="authoring-trace">
            {(result.trace ?? []).map((step, index) => (
              <li key={index}>
                <span>{step.kind}</span> {step.id} <span>{step.detail}</span>
              </li>
            ))}
          </ol>
        </div>
      )}
    </Section>
  );
}
