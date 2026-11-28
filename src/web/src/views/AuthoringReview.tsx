import { DataTable } from '../components/DataTable';
import { Section } from '../components/Section';
import { t } from '../localization';
import { emptyRules, parseRules } from './rulesModel';

interface ScenarioEvidence {
  name: string;
  values: Record<string, number>;
  outcomeCode: string;
  ruleId: string | null;
  proposal: { setpoint: string; suggestedValue: number; unit: string | null; limited: boolean } | null;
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

/** What a reviewer reads before approving a rules module: its rules, then what the author's scenarios did. */
export function RulesReview({ rulesJson, evidenceJson }: { rulesJson: string; evidenceJson?: string | null }) {
  const rules = parseRules(rulesJson) ?? emptyRules;
  const scenarios = evidenceOf(evidenceJson);
  const inputNames = [...new Set(scenarios.flatMap((item) => Object.keys(item.values)))];
  return (
    <>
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
                  <th scope="row">{item.id}</th>
                  <td>
                    <code>{item.expression}</code>
                  </td>
                </tr>
              ))}
            </tbody>
          </DataTable>
        </Section>
      )}
      <Section title={t('review.rules')} hint={t('review.rulesHint')}>
        <DataTable label={t('review.rules')} variant="embedded">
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
            {rules.rules.map((rule, index) => (
              <tr key={rule.id}>
                <td>{index + 1}</td>
                <th scope="row">{rule.id}</th>
                <td>
                  <code>{rule.when}</code>
                </td>
                <td>
                  {rule.outcomeCode}
                  {rule.recommend?.command && (
                    <strong>{' · ' + t('review.sendsCommand', { command: rule.recommend.command })}</strong>
                  )}
                </td>
                <td>{rule.reason}</td>
              </tr>
            ))}
          </tbody>
        </DataTable>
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
            </tr>
          </thead>
          <tbody>
            {scenarios.map((item) => (
              <tr key={item.name}>
                <th scope="row">{item.name}</th>
                {inputNames.map((name) => (
                  <td key={name}>{item.values[name] ?? '—'}</td>
                ))}
                <td>{item.outcomeCode === 'NO_RULE_MATCHED' ? t('flow.testNoRule') : item.outcomeCode}</td>
                <td>
                  {item.proposal
                    ? item.proposal.setpoint +
                      ' → ' +
                      item.proposal.suggestedValue +
                      (item.proposal.unit ? ' ' + item.proposal.unit : '') +
                      (item.proposal.limited ? ' (' + t('flow.testLimited') + ')' : '')
                    : '—'}
                </td>
              </tr>
            ))}
          </tbody>
        </DataTable>
      </Section>
    </>
  );
}
