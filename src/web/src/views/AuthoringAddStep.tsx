import { useState } from 'react';
import type { GuidedProviderResponse, GuidedSourceHintRequest } from '../api/generated/v1/types.gen';
import { SelectField } from '../components/FormFields';
import { Section } from '../components/Section';
import { t } from '../localization';
import type { MessageKey } from '../localization';
import { AddDecisionForm, AddNamedStep, AddRule } from './AuthoringLogic';
import type { NamedStepKind } from './AuthoringLogic';
import { AddInput } from './AuthoringInputs';
import { text } from './AuthoringInputCard';
import { inputName, inputsOf } from './contractManifest';
import { flowNodeKey } from './flowGraph';
import type { FlowNodeKind } from './flowGraph';
import type { RulesModel } from './rulesModel';

/** A kind of step the Flow tab can add, in the order the chart reads left to right. */
type AddKind = 'input' | NamedStepKind | 'rule' | 'decision';

const addKinds: { kind: AddKind; label: MessageKey; node: FlowNodeKind }[] = [
  { kind: 'input', label: 'flow.flowTagInput', node: 'input' },
  { kind: 'setting', label: 'flow.tagSetting', node: 'setting' },
  { kind: 'state', label: 'flow.tagState', node: 'state' },
  { kind: 'audit', label: 'flow.tagAudit', node: 'check' },
  { kind: 'calculation', label: 'flow.addStepCalculation', node: 'calculation' },
  { kind: 'rule', label: 'flow.tagRule', node: 'rule' },
  { kind: 'decision', label: 'flow.tagDecision', node: 'decision' },
];

/** What adding an input needs: the draft's adapter and contract, as the Workflow inputs list has them. */
export interface AddStepInputs {
  providerKey: string;
  externalSources: NonNullable<GuidedProviderResponse['externalSources']>;
  manifest: string;
  onEdit: (next: string) => void;
  onHint: (inputId: string, next: GuidedSourceHintRequest | null) => void;
}

/**
 * Adds any kind of step from the Flow tab with the same forms the Workflow tab uses, so a name, a starter or a reading
 * is checked the same way wherever it is added. Once added, the new step's chart key is passed to `onAdded`, so the
 * chart can choose it and open its editor.
 */
export function AuthoringAddStep({
  rules,
  inputNames,
  inputs,
  preferredDecision,
  onChange,
  onAdded,
}: {
  rules: RulesModel;
  inputNames: string[];
  inputs: AddStepInputs;
  /** The decision a new rule goes to unless another is picked, such as the one chosen in the chart. */
  preferredDecision?: string;
  onChange: (next: RulesModel) => void;
  onAdded: (key: string) => void;
}) {
  const [kind, setKind] = useState<AddKind>('input');
  const [ruleDecision, setRuleDecision] = useState('');
  const decisions = rules.decisions ?? [];
  const known = (id: string | undefined) => (id && decisions.some((item) => item.id === id) ? id : undefined);
  const decision = known(ruleDecision) ?? known(preferredDecision) ?? decisions[0]?.id;
  const node = addKinds.find((item) => item.kind === kind)?.node ?? 'input';
  const added = (name: string) => onAdded(flowNodeKey(node, name));

  // The new input is the one whose id the contract did not have before, whatever source it reads.
  const editInputs = (next: string) => {
    const before = new Set(inputsOf(inputs.manifest).map((input) => text(input.id)));
    inputs.onEdit(next);
    const fresh = inputsOf(next).find((input) => !before.has(text(input.id)));
    if (fresh) onAdded(flowNodeKey('input', inputName(fresh)));
  };

  return (
    <Section title={t('flow.addStepTitle')}>
      <div className="authoring-flow-add" role="group" aria-label={t('flow.addStepTitle')}>
        <SelectField
          label={t('flow.addStepKind')}
          value={kind}
          onChange={(event) => setKind(event.target.value as AddKind)}
        >
          {addKinds.map((item) => (
            <option key={item.kind} value={item.kind}>
              {t(item.label)}
            </option>
          ))}
        </SelectField>
        {kind === 'input' && <AddInput {...inputs} onEdit={editInputs} />}
        {(kind === 'setting' || kind === 'state' || kind === 'audit' || kind === 'calculation') && (
          <AddNamedStep kind={kind} rules={rules} inputNames={inputNames} onChange={onChange} onAdded={added} />
        )}
        {kind === 'rule' && (
          <>
            {decisions.length > 1 && (
              <SelectField
                label={t('flow.ruleDecision')}
                value={decision ?? ''}
                onChange={(event) => setRuleDecision(event.target.value)}
              >
                {decisions.map((item) => (
                  <option key={item.id} value={item.id}>
                    {item.title || item.id}
                  </option>
                ))}
              </SelectField>
            )}
            <AddRule rules={rules} decision={decision} onChange={onChange} onAdded={added} />
          </>
        )}
        {kind === 'decision' && (
          <AddDecisionForm rules={rules} inputNames={inputNames} onChange={onChange} onAdded={added} />
        )}
      </div>
    </Section>
  );
}
