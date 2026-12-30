import { useState } from 'react';
import type { GuidedRulesDecisionResponse } from '../api/generated/v1/types.gen';
import { Trash2 } from 'lucide-react';
import { ActionButton } from '../components/ActionButton';
import { TextField } from '../components/FormFields';
import { Notice } from '../components/Notice';
import { t, type MessageKey } from '../localization';
import { CardHead, useStepNote } from './AuthoringCard';
import { NameField, useAuthoringNames } from './AuthoringNames';
import { ruleLimits } from './rulesContract.generated';
import {
  decisionNameProblem,
  decisionRemovable,
  renameProblem,
  rulesOfDecision,
  setDecisionNote,
  setDecisionTitle,
} from './rulesModel';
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
  const note = useStepNote(decision?.title || decision?.id || '', decision?.note, (next) =>
    onChange(setDecisionNote(rules, index, next)),
  );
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
          <>
            {note.add}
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
          </>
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
      {note.field}
    </>
  );
}

const groupWords: Record<string, MessageKey> = { proposed: 'flow.checkGroupProposed', held: 'flow.checkGroupHeld' };

/**
 * What each decision of a run did, one line each: its name, the rule that decided or that none did, the setpoint it
 * proposes, its reason and its group's status. Nothing for a run of a module that makes one decision.
 */
export function DecisionResults({
  decisions,
}: {
  decisions: readonly GuidedRulesDecisionResponse[] | null | undefined;
}) {
  const made = (decisions ?? []).filter((decision) => decision.decisionId);
  if (made.length === 0) return null;
  return (
    <ul className="authoring-decision-results">
      {made.map((decision) => {
        const proposal = decision.proposal;
        const parts = [
          decision.outcomeCode === 'NO_RULE_MATCHED' ? t('flow.testNoRule') : (decision.outcomeCode ?? ''),
          proposal
            ? proposal.setpoint +
              ' → ' +
              proposal.suggestedValue +
              (proposal.unit ? ' ' + proposal.unit : '') +
              (proposal.limited ? ' (' + t('flow.testLimited') + ' ' + proposal.requestedValue + ')' : '')
            : '',
          decision.reason ? decision.reason + (decision.reasonCode ? ' (' + decision.reasonCode + ')' : '') : '',
          decision.groupStatus && groupWords[decision.groupStatus] ? t(groupWords[decision.groupStatus]) : '',
        ].filter(Boolean);
        return (
          <li key={decision.decisionId} className="authoring-result-line">
            <strong>{decision.decisionId}</strong> {parts.join(' · ')}
          </li>
        );
      })}
    </ul>
  );
}
