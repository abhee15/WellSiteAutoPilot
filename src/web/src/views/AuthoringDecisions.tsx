import { useState } from 'react';
import { Trash2 } from 'lucide-react';
import { ActionButton } from '../components/ActionButton';
import { TextField } from '../components/FormFields';
import { Notice } from '../components/Notice';
import { t } from '../localization';
import { CardHead } from './AuthoringCard';
import { NameField, useAuthoringNames } from './AuthoringNames';
import { ruleLimits } from './rulesContract.generated';
import { decisionNameProblem, decisionRemovable, renameProblem, rulesOfDecision, setDecisionTitle } from './rulesModel';
import type { RulesModel } from './rulesModel';
import { removeDecisionEverywhere } from './rulesReferences';

/**
 * The head of one decision's block of rules: its name, the title a recommendation carries when its rule has none, and
 * how many rules make it. Removing it is refused while it has rules and other decisions exist, since its rules would
 * have nowhere to go; removing the only decision keeps its rules as the rules of a module that makes one decision.
 */
export function DecisionHead({
  rules,
  index,
  inputNames,
  onChange,
}: {
  rules: RulesModel;
  index: number;
  inputNames: string[];
  onChange: (next: RulesModel) => void;
}) {
  const named = useAuthoringNames(rules, inputNames, onChange);
  const [refused, setRefused] = useState(false);
  const decision = rules.decisions?.[index];
  if (!decision) return null;
  const count = rulesOfDecision(rules, decision.id).length;
  const only = rules.decisions?.length === 1;
  return (
    <>
      <CardHead
        tag={t('flow.tagDecision')}
        name={decision.title || decision.id}
        meta={[
          decision.title ? decision.id : null,
          t('flow.decisionRuleCount', { count }),
          (count === 0 || count > ruleLimits.maximumItems) && t('flow.ruleNeedsWork'),
        ]}
        actions={
          <ActionButton
            label={only ? t('flow.joinDecisions') : t('flow.removeDecision')}
            icon={Trash2}
            iconOnly
            variant="quiet"
            onClick={() => {
              if (!decisionRemovable(rules, index)) {
                setRefused(true);
                return;
              }
              setRefused(false);
              named.reshape((content) => removeDecisionEverywhere(content, index));
            }}
          />
        }
      />
      {refused && (
        <Notice tone="warning" onDismiss={() => setRefused(false)}>
          {t('flow.decisionRemoveBlocked', { name: decision.id })}
        </Notice>
      )}
      {count === 0 && (
        <Notice tone="info" announce={false}>
          {t('flow.decisionEmpty')}
        </Notice>
      )}
      <div className="authoring-card-body">
        <NameField
          label={t('flow.decisionName')}
          name={decision.id}
          problem={decisionNameProblem(rules, index)}
          check={(name) => renameProblem(rules, 'decision', inputNames, index, name)}
          onRename={(name) => named.rename('decision', index, name)}
        />
        <TextField
          label={t('flow.decisionTitle')}
          helper={t('flow.decisionTitleHelp')}
          value={decision.title ?? ''}
          maxLength={ruleLimits.maximumTitleLength}
          onChange={(event) => onChange(setDecisionTitle(rules, index, event.target.value))}
        />
      </div>
    </>
  );
}
