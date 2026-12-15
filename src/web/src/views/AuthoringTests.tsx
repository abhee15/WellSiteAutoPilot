import { useState } from 'react';
import { Trash2 } from 'lucide-react';
import { previewGuidedModuleRules } from '../api/generated/v1/sdk.gen';
import type { GuidedRulesPreviewResponse } from '../api/generated/v1/types.gen';
import { ActionButton } from '../components/ActionButton';
import { CardHead } from './AuthoringCard';
import { NumberField, SelectField } from '../components/FormFields';
import { Notice } from '../components/Notice';
import { Section } from '../components/Section';
import { t } from '../localization';
import type { RulesRequestInput } from './rulesDiagnosticsApi';
import type { RulesModel } from './rulesModel';

/** A run the author kept: what went in and the outcome it gave, which submission checks again. */
export interface Scenario {
  name: string;
  values: { name: string; value: number }[];
  settings: { name: string; value: number }[];
  textValues?: { name: string; value: string }[];
  textSettings?: { name: string; value: string }[];
  expectedOutcome: string;
  /** Carried by saved scenarios from earlier runs and shown read-only; the checks honour them. */
  previousState?: Record<string, string>;
  expectedGroupStatus?: string;
  expectedGroup?: Record<string, number>;
  expectedState?: Record<string, string>;
}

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

const detailOf = (error: unknown) =>
  typeof error === 'object' && error !== null && typeof (error as { detail?: unknown }).detail === 'string'
    ? (error as { detail: string }).detail
    : t('flow.testFailed');

/** Type values for the module's inputs, run the saved rules, and see what they would do and why. */
export function TestsEditor({
  draftId,
  revision,
  saved,
  inputs,
  rules,
  scenarios,
  onAddScenario,
  onRemoveScenario,
  onChangeExpected,
}: {
  draftId: string | null;
  revision: number | null;
  saved: boolean;
  inputs: RulesRequestInput[];
  rules: RulesModel;
  scenarios: Scenario[];
  onAddScenario: (scenario: Scenario) => void;
  onRemoveScenario: (index: number) => void;
  onChangeExpected: (index: number, expectedOutcome: string) => void;
}) {
  const [values, setValues] = useState<Record<string, string>>({});
  const [settings, setSettings] = useState<Record<string, string>>({});
  const [result, setResult] = useState<GuidedRulesPreviewResponse | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [ran, setRan] = useState<Omit<Scenario, 'name'> | null>(null);

  const filled = (name: string) => (values[name] ?? '') !== '';
  const ready = inputs.length > 0 && inputs.every((input) => input.required === false || filled(input.name));

  async function run() {
    if (!draftId || revision === null) return;
    setBusy(true);
    setMessage(null);
    try {
      const given = inputs.filter((input) => filled(input.name));
      const chosen = rules.parameters.filter((item) => (settings[item.id] ?? '') !== '');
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
      };
      const { data, error } = await previewGuidedModuleRules({
        path: { id: draftId },
        body: { expectedRevision: revision, ...sent },
      });
      if (!data) throw error ?? new Error();
      setResult(data);
      setRan({
        ...sent,
        expectedOutcome: data.outcomeCode === 'NO_RULE_MATCHED' ? 'NONE' : (data.outcomeCode ?? 'NONE'),
      });
    } catch (error) {
      setResult(null);
      setRan(null);
      setMessage(detailOf(error));
    } finally {
      setBusy(false);
    }
  }

  if (!saved || rules.rules.length === 0)
    return (
      <Section title={t('flow.testsTitle')}>
        <Notice tone="info" announce={false}>
          {rules.rules.length === 0 ? t('flow.testNeedsRules') : t('flow.testNeedsSave')}
        </Notice>
      </Section>
    );

  const proposal = result?.proposal ?? null;
  return (
    <Section title={t('flow.testsTitle')}>
      <div className="authoring-flow-input">
        <div className="authoring-card-body">
          {inputs.map((input) => {
            const label =
              (input.unit ? input.name + ' (' + input.unit + ')' : input.name) +
              (input.required === false ? ' · ' + t('flow.editorOptional') : '');
            const change = (next: string) => setValues((previous) => ({ ...previous, [input.name]: next }));
            return input.kind === 'enum' ? (
              <SelectField
                key={input.name}
                label={label}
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
                  onChange={(event) => onChangeExpected(index, event.target.value)}
                >
                  <option value="NONE">{t('flow.testNoRule')}</option>
                  {[
                    ...new Set([
                      ...rules.rules.map((rule) => rule.outcomeCode),
                      ...(rules.audits ?? []).map((audit) => audit.onFail.outcomeCode),
                    ]),
                  ].map((code) => (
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
                {item.expectedState && (
                  <p className="authoring-result-line">
                    <strong>{t('flow.scenarioState')}</strong>
                    {' ' + pairs(item.expectedState)}
                  </p>
                )}
              </div>
            </li>
          ))}
        </ul>
      )}
      {result && (
        <div className="authoring-flow-input" aria-live="polite">
          <CardHead
            tag={t('flow.testOutcome')}
            name={result.outcomeCode === 'NO_RULE_MATCHED' ? t('flow.testNoRule') : (result.outcomeCode ?? '')}
            meta={[result.ruleId]}
          />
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
          {ran && (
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
