import { DataTable } from '../components/DataTable';
import { TableRows, matchText } from './AuthoringTables';
import { Section } from '../components/Section';
import { t } from '../localization';
import { aggregationLabels, sourceLabels, sourceOf, text } from './AuthoringInputCard';
import { historyCapability, inputIsOptional, inputName, inputsOf } from './contractManifest';
import type { HistoryAggregation } from './contractManifest';
import { auditFormOf, emptyRules, isCondition, parseRules, rulesOfDecision } from './rulesModel';
import { conditionText } from './ScenarioChecks';

interface ScenarioEvidence {
  name: string;
  values: Record<string, number>;
  outcomeCode: string;
  ruleId: string | null;
  proposal: { setpoint: string; suggestedValue: number; unit: string | null; limited: boolean } | null;
  expectedCalculations?: Record<string, number> | null;
  expectedConditions?: Record<string, boolean> | null;
  expectedReasonCode?: string | null;
  expectedAlarms?: Record<string, string> | null;
  expectedDecisions?: Record<string, { outcome?: string; reasonCode?: string; groupStatus?: string }> | null;
  decisions?:
    { decisionId: string; outcomeCode: string; reasonCode?: string | null; groupStatus?: string | null }[] | null;
}

const outcomeText = (code: string) => (code === 'NO_RULE_MATCHED' ? t('flow.testNoRule') : code);

/** What else a scenario held true beyond its outcome; submission refuses one whose checks fail, so these all passed. */
function checksText(item: ScenarioEvidence) {
  return [
    ...Object.entries(item.expectedCalculations ?? {}).map(([name, value]) => name + ' = ' + value),
    ...Object.entries(item.expectedConditions ?? {}).map(([name, value]) => name + ' ' + conditionText(value)),
    ...(item.expectedReasonCode ? [t('review.checkedReason', { code: item.expectedReasonCode })] : []),
    ...Object.entries(item.expectedAlarms ?? {}).map(([id, action]) => id + ' ' + action),
    ...Object.entries(item.expectedDecisions ?? {}).map(([name, expected]) =>
      t('review.checkedDecision', {
        name,
        checks: [expected.outcome, expected.reasonCode, expected.groupStatus].filter(Boolean).join(' '),
      }),
    ),
  ].join(', ');
}

function evidenceOf(json: string | null | undefined): ScenarioEvidence[] {
  if (!json) return [];
  try {
    const parsed: unknown = JSON.parse(json);
    return Array.isArray(parsed) ? (parsed as ScenarioEvidence[]) : [];
  } catch {
    return [];
  }
}

/** A step's name in a review table, with the author's note on why the step is there under it. */
function StepName({ name, note }: { name: string; note?: string }) {
  return (
    <th scope="row">
      {name}
      {note && <small className="review-step-note">{note}</small>}
    </th>
  );
}

/** What a reviewer reads before approving a rules module: its rules, then what the author's scenarios did. */
export function RulesReview({
  rulesJson,
  evidenceJson,
  manifestJson,
}: {
  rulesJson: string;
  evidenceJson?: string | null;
  manifestJson?: string | null;
}) {
  const rules = parseRules(rulesJson) ?? emptyRules;
  const scenarios = evidenceOf(evidenceJson);
  const inputNames = [...new Set(scenarios.flatMap((item) => Object.keys(item.values)))];
  const anyChecks = scenarios.some((item) => checksText(item) !== '');
  const inputs = manifestJson ? inputsOf(manifestJson) : [];
  const commands = [
    ...new Set(
      rules.rules.flatMap((rule) =>
        [rule.recommend, ...(rule.group?.members ?? [])]
          .map((recommend) => recommend?.command)
          .filter((command): command is string => Boolean(command)),
      ),
    ),
  ];
  const sourceOfInput = (input: Record<string, unknown>) =>
    input.requiredCapability === historyCapability
      ? input.windowMinutes == null
        ? t(aggregationLabels[text(input.aggregation) as HistoryAggregation])
        : t('flow.historySummary', {
            aggregation: t(aggregationLabels[text(input.aggregation) as HistoryAggregation]),
            minutes: String(input.windowMinutes),
          })
      : t(sourceLabels[sourceOf(input.requiredCapability)]);
  return (
    <>
      {inputs.length > 0 && (
        <Section title={t('review.inputs')}>
          <DataTable label={t('review.inputs')} variant="embedded">
            <thead>
              <tr>
                <th scope="col">{t('review.name')}</th>
                <th scope="col">{t('review.source')}</th>
                <th scope="col">{t('review.unit')}</th>
                <th scope="col">{t('flow.maximumAge')}</th>
                <th scope="col">{t('flow.inputOptional')}</th>
              </tr>
            </thead>
            <tbody>
              {inputs.map((input) => (
                <tr key={String(input.id)}>
                  <StepName name={inputName(input)} note={rules.inputNotes?.[inputName(input)]} />
                  <td>{sourceOfInput(input)}</td>
                  <td>{text(input.canonicalUnit)}</td>
                  <td>{typeof input.maximumAgeSeconds === 'number' ? input.maximumAgeSeconds : '—'}</td>
                  <td>{inputIsOptional(input) ? t('flow.inputOptional') : '—'}</td>
                </tr>
              ))}
            </tbody>
          </DataTable>
        </Section>
      )}
      {rules.parameters.length > 0 && (
        <Section title={t('flow.parametersTitle')}>
          <DataTable label={t('flow.parametersTitle')} variant="embedded">
            <thead>
              <tr>
                <th scope="col">{t('review.name')}</th>
                <th scope="col">{t('flow.parameterKind')}</th>
                <th scope="col">{t('flow.parameterDefault')}</th>
                <th scope="col">{t('review.range')}</th>
                <th scope="col">{t('flow.parameterUnit')}</th>
                <th scope="col">{t('flow.parameterAssignable')}</th>
              </tr>
            </thead>
            <tbody>
              {rules.parameters.map((item) => (
                <tr key={item.id}>
                  <StepName name={item.id} note={item.note} />
                  <td>{item.kind ?? 'number'}</td>
                  <td>
                    {item.kind === 'enum'
                      ? (item.defaultValue ?? '—')
                      : item.optional
                        ? t('flow.parameterOptional')
                        : (item.default ?? '—')}
                  </td>
                  <td>
                    {item.kind === 'enum'
                      ? (item.values ?? []).join(', ')
                      : [item.minimum, item.maximum].some((bound) => bound !== null)
                        ? (item.minimum ?? '—') + ' … ' + (item.maximum ?? '—')
                        : '—'}
                  </td>
                  <td>{item.unit ?? '—'}</td>
                  <td>{item.assignable ? t('flow.parameterAssignable') : '—'}</td>
                </tr>
              ))}
            </tbody>
          </DataTable>
        </Section>
      )}
      {(rules.tables ?? []).length > 0 && (
        <Section title={t('flow.tablesTitle')} hint={t('review.tablesHint')}>
          {(rules.tables ?? []).map((table) => (
            <div key={table.id} className="review-rules">
              <h5>
                {table.id + ' · ' + matchText(table)}
                {table.note && <small className="review-step-note">{table.note}</small>}
              </h5>
              <TableRows table={table} />
            </div>
          ))}
        </Section>
      )}
      {(rules.audits ?? []).length > 0 && (
        <Section title={t('flow.auditsTitle')}>
          <DataTable label={t('flow.auditsTitle')} variant="embedded">
            <thead>
              <tr>
                <th scope="col">{t('review.name')}</th>
                <th scope="col">{t('flow.auditForm')}</th>
                <th scope="col">{t('flow.outcomeCode')}</th>
                <th scope="col">{t('flow.reason')}</th>
                <th scope="col">{t('review.alarm')}</th>
              </tr>
            </thead>
            <tbody>
              {(rules.audits ?? []).map((item) => (
                <tr key={item.id}>
                  <StepName name={item.id} note={item.note} />
                  <td>
                    {auditFormOf(item) === 'formula'
                      ? item.check
                      : (item.elements ?? []).join(', ') + ' = ' + (item.expected ?? '')}
                  </td>
                  <td>{item.onFail.outcomeCode}</td>
                  <td>{item.onFail.reason ?? '—'}</td>
                  <td>{item.onFail.alarm ? item.onFail.alarm.action + ' ' + item.onFail.alarm.id : '—'}</td>
                </tr>
              ))}
            </tbody>
          </DataTable>
        </Section>
      )}
      {rules.calculations.length > 0 && (
        <Section title={t('review.calculations')}>
          <DataTable label={t('review.calculations')} variant="embedded">
            <thead>
              <tr>
                <th scope="col">{t('review.name')}</th>
                <th scope="col">{t('review.formula')}</th>
              </tr>
            </thead>
            <tbody>
              {rules.calculations.map((item) => (
                <tr key={item.id}>
                  <StepName name={item.id} note={item.note} />
                  <td>
                    <code>{item.expression}</code>
                    {isCondition(item) && ' · ' + t('flow.calculationYesNo')}
                  </td>
                </tr>
              ))}
            </tbody>
          </DataTable>
        </Section>
      )}
      <Section
        title={t('review.rules')}
        hint={rules.decisions?.length ? t('flow.decisionsRulesHint') : t('review.rulesHint')}
      >
        {(rules.decisions ?? [undefined]).map((decision) => (
          <div key={decision?.id ?? ''} className="review-rules">
            {decision && (
              <h5>
                {decision.title ? decision.id + ' · ' + decision.title : decision.id}
                {decision.note && <small className="review-step-note">{decision.note}</small>}
              </h5>
            )}
            <DataTable label={decision ? decision.id : t('review.rules')} variant="embedded">
              <thead>
                <tr>
                  <th scope="col">{t('review.order')}</th>
                  <th scope="col">{t('review.name')}</th>
                  <th scope="col">{t('review.when')}</th>
                  <th scope="col">{t('review.then')}</th>
                  <th scope="col">{t('review.why')}</th>
                </tr>
              </thead>
              <tbody>
                {rulesOfDecision(rules, decision?.id).map(({ rule }, place) => (
                  <tr key={rule.id}>
                    <td>{place + 1}</td>
                    <StepName name={rule.id} note={rule.note} />
                    <td>
                      <code>{rule.when}</code>
                    </td>
                    <td>
                      {rule.outcomeCode}
                      {[rule.recommend, ...(rule.group?.members ?? [])]
                        .map((recommend) => recommend?.command)
                        .filter((command): command is string => Boolean(command))
                        .map((command) => (
                          <strong key={command}>{' · ' + t('review.sendsCommand', { command })}</strong>
                        ))}
                    </td>
                    <td>{rule.reason}</td>
                  </tr>
                ))}
              </tbody>
            </DataTable>
          </div>
        ))}
      </Section>
      <Section title={t('review.runState')} hint={t('review.runStateHint')}>
        {(rules.state ?? []).length === 0 &&
        (rules.clearAlarms ?? []).length === 0 &&
        rules.rules.every((rule) => !rule.alarm && !rule.set) ? (
          <p>{t('review.noRunState')}</p>
        ) : (
          <>
            {(rules.state ?? []).length > 0 && (
              <DataTable label={t('flow.stateTitle')} variant="embedded">
                <thead>
                  <tr>
                    <th scope="col">{t('review.name')}</th>
                    <th scope="col">{t('flow.stateKind')}</th>
                  </tr>
                </thead>
                <tbody>
                  {(rules.state ?? []).map((item) => (
                    <tr key={item.name}>
                      <StepName name={item.name} note={item.note} />
                      <td>{item.kind}</td>
                    </tr>
                  ))}
                </tbody>
              </DataTable>
            )}
            {(rules.clearAlarms ?? []).length > 0 && (
              <p>
                <strong>{t('flow.clearAlarms')}</strong> {(rules.clearAlarms ?? []).join(', ')}
              </p>
            )}
            {rules.rules.some((rule) => rule.alarm || rule.set) && (
              <DataTable label={t('review.ruleEffects')} variant="embedded">
                <thead>
                  <tr>
                    <th scope="col">{t('review.name')}</th>
                    <th scope="col">{t('review.alarm')}</th>
                    <th scope="col">{t('flow.stateTitle')}</th>
                  </tr>
                </thead>
                <tbody>
                  {rules.rules
                    .filter((rule) => rule.alarm || rule.set)
                    .map((rule) => (
                      <tr key={rule.id}>
                        <th scope="row">{rule.id}</th>
                        <td>{rule.alarm ? rule.alarm.action + ' ' + rule.alarm.id : '—'}</td>
                        <td>
                          {rule.set
                            ? Object.entries(rule.set)
                                .map(([name, value]) => name + ' = ' + value)
                                .join(', ')
                            : '—'}
                        </td>
                      </tr>
                    ))}
                </tbody>
              </DataTable>
            )}
          </>
        )}
      </Section>
      <Section title={t('review.commands')} hint={t('review.commandsHint')}>
        {commands.length === 0 ? <p>{t('review.noCommands')}</p> : <p>{commands.join(', ')}</p>}
      </Section>
      <Section title={t('review.scenarios')}>
        <DataTable label={t('review.scenarios')} variant="embedded">
          <thead>
            <tr>
              <th scope="col">{t('review.scenario')}</th>
              {inputNames.map((name) => (
                <th key={name} scope="col">
                  {name}
                </th>
              ))}
              <th scope="col">{t('review.outcome')}</th>
              <th scope="col">{t('review.suggestion')}</th>
              {anyChecks && <th scope="col">{t('review.alsoChecked')}</th>}
            </tr>
          </thead>
          <tbody>
            {scenarios.map((item) => (
              <tr key={item.name}>
                <th scope="row">{item.name}</th>
                {inputNames.map((name) => (
                  <td key={name}>{item.values[name] ?? '—'}</td>
                ))}
                <td>
                  {item.decisions?.length
                    ? item.decisions
                        .map(
                          (decision) =>
                            decision.decisionId +
                            ': ' +
                            outcomeText(decision.outcomeCode) +
                            (decision.reasonCode ? ' (' + decision.reasonCode + ')' : '') +
                            (decision.groupStatus ? ' ' + decision.groupStatus : ''),
                        )
                        .join('; ')
                    : outcomeText(item.outcomeCode)}
                </td>
                <td>
                  {item.proposal
                    ? item.proposal.setpoint +
                      ' → ' +
                      item.proposal.suggestedValue +
                      (item.proposal.unit ? ' ' + item.proposal.unit : '') +
                      (item.proposal.limited ? ' (' + t('flow.testLimited') + ')' : '')
                    : '—'}
                </td>
                {anyChecks && <td>{checksText(item) || '—'}</td>}
              </tr>
            ))}
          </tbody>
        </DataTable>
      </Section>
    </>
  );
}
