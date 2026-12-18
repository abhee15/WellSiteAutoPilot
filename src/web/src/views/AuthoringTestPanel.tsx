import type { GuidedUnsavedDefinitionRequest } from '../api/generated/v1/types.gen';
import type { RulesRequestInput } from './rulesDiagnosticsApi';
import { Notice } from '../components/Notice';
import { Section } from '../components/Section';
import { t } from '../localization';
import { GuidedLivePreview } from './GuidedLivePreview';
import { TestsEditor, type Scenario } from './AuthoringTests';
import type { RulesModel } from './rulesModel';

/**
 * Testing for the module being authored: the saved test cases and the read-only try on a real asset of the draft's
 * adapter. It is not a part of the module, so it sits beside whichever view is editing the module (Workflow, Editor,
 * and later Flow) rather than in the outline, and keeps its own place on the page while the author moves between parts.
 */
export function AuthoringTestPanel({
  draft,
  saved,
  scenariosSaved,
  unsaved,
  blocked,
  locked,
  inputs,
  liveInputs,
  rules,
  scenarios,
  onChangeScenarios,
}: {
  draft: { id: string; revision: number } | null;
  /** The module definition is saved. The live try on a real asset reads the saved definition, so it waits for this. */
  saved: boolean;
  /** The test cases are saved too; the live try records into them, so it waits for both. */
  scenariosSaved: boolean;
  /** The definition on screen when it differs from the saved one; typed tries and Run all run it instead. */
  unsaved: GuidedUnsavedDefinitionRequest | null;
  /** Why the definition on screen cannot be tried yet, when it cannot. */
  blocked: string | null;
  /** The revision is in review or approved: tests can be read but not changed or run. */
  locked: boolean;
  inputs: RulesRequestInput[];
  liveInputs: { id: string; quantity: string; name: string }[];
  rules: RulesModel;
  scenarios: Scenario[];
  onChangeScenarios: (change: (previous: Scenario[]) => Scenario[]) => void;
}) {
  return (
    <aside className="authoring-test-panel" aria-label={t('flow.testsTitle')}>
      <fieldset className="authoring-workbench-editor" disabled={locked}>
        <TestsEditor
          draftId={draft?.id ?? null}
          revision={draft?.revision ?? null}
          unsaved={unsaved}
          blocked={blocked}
          inputs={inputs}
          rules={rules}
          scenarios={scenarios}
          onAddScenario={(scenario) => onChangeScenarios((previous) => [...previous, scenario])}
          onRemoveScenario={(index) => onChangeScenarios((previous) => previous.filter((_, at) => at !== index))}
          onChangeExpected={(index, expectedOutcome) =>
            onChangeScenarios((previous) =>
              previous.map((item, at) => (at === index ? { ...item, expectedOutcome } : item)),
            )
          }
          onChangeExpectedState={(index, expectedState) =>
            onChangeScenarios((previous) =>
              previous.map((item, at) => (at === index ? { ...item, expectedState } : item)),
            )
          }
          onChangeChecks={(index, checks) =>
            onChangeScenarios((previous) => previous.map((item, at) => (at === index ? { ...item, ...checks } : item)))
          }
        />
      </fieldset>
      {draft && rules.rules.length > 0 && (
        <Section title={t('flow.liveTitle')} hint={t('flow.liveReadOnly')}>
          {saved && scenariosSaved ? (
            <GuidedLivePreview
              draftId={draft.id}
              revision={draft.revision}
              inputs={liveInputs}
              onSaveScenario={(scenario) =>
                onChangeScenarios((previous) => [
                  ...previous,
                  {
                    ...scenario,
                    name:
                      scenario.name +
                      (previous.some((item) => item.name === scenario.name) ? ' (' + (previous.length + 1) + ')' : ''),
                  },
                ])
              }
            />
          ) : (
            <Notice tone="info" announce={false}>
              {t('flow.liveNeedsSaved')}
            </Notice>
          )}
        </Section>
      )}
    </aside>
  );
}
