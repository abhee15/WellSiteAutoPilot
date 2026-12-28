import { useState } from 'react';
import { Plus } from 'lucide-react';
import type { GuidedProviderResponse, GuidedSourceHintRequest } from '../api/generated/v1/types.gen';
import { ActionButton } from '../components/ActionButton';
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
export type AddKind = 'input' | NamedStepKind | 'rule' | 'decision';

/** Each kind's button above the chart, the heading of its form and the chart node a new one becomes. */
export const addKinds: { kind: AddKind; label: MessageKey; title: MessageKey; node: FlowNodeKind }[] = [
  { kind: 'input', label: 'flow.flowTagInput', title: 'flow.flowAddInput', node: 'input' },
  { kind: 'setting', label: 'flow.tagSetting', title: 'flow.flowAddSetting', node: 'setting' },
  { kind: 'table', label: 'flow.tagTable', title: 'flow.flowAddTable', node: 'table' },
  { kind: 'state', label: 'flow.tagState', title: 'flow.flowAddState', node: 'state' },
  { kind: 'audit', label: 'flow.tagAudit', title: 'flow.flowAddAudit', node: 'check' },
  { kind: 'calculation', label: 'flow.addStepCalculation', title: 'flow.flowAddCalculation', node: 'calculation' },
  { kind: 'rule', label: 'flow.tagRule', title: 'flow.flowAddRule', node: 'rule' },
  { kind: 'decision', label: 'flow.tagDecision', title: 'flow.flowAddDecision', node: 'decision' },
];

/** The button's element id for a kind, so closing its form can give the button focus back. */
export const addButtonId = (prefix: string, kind: AddKind) => prefix + '-add-' + kind;

/**
 * One button for each kind of step, above the chart in the order the chart reads. Pressing one opens that kind's form
 * where the step editor goes; the button of the form that is open reads as pressed.
 */
export function AuthoringAddBar({
  idPrefix,
  open,
  disabled = false,
  onOpen,
}: {
  idPrefix: string;
  /** The kind whose form is open, if any. */
  open: AddKind | null;
  disabled?: boolean;
  onOpen: (kind: AddKind) => void;
}) {
  return (
    <div className="authoring-add-bar" role="group" aria-label={t('flow.addStepTitle')}>
      {addKinds.map((item) => (
        <ActionButton
          key={item.kind}
          id={addButtonId(idPrefix, item.kind)}
          className="authoring-add-kind"
          icon={Plus}
          label={t(item.label)}
          aria-label={t(item.title)}
          aria-pressed={open === item.kind}
          disabled={disabled}
          onClick={() => onOpen(item.kind)}
        />
      ))}
    </div>
  );
}

/** What adding an input needs: the draft's adapter and contract, as the Workflow inputs list has them. */
export interface AddStepInputs {
  providerKey: string;
  externalSources: NonNullable<GuidedProviderResponse['externalSources']>;
  manifest: string;
  onEdit: (next: string) => void;
  onHint: (inputId: string, next: GuidedSourceHintRequest | null) => void;
}

/**
 * The form for adding one kind of step from the Flow tab, the same form the Workflow tab uses for that kind, so a name, a
 * starter or a reading is checked the same way wherever it is added. Once added, the new step's chart key is passed to
 * `onAdded`, so the chart can choose it and open its editor.
 */
export function AuthoringAddStep({
  kind,
  rules,
  inputNames,
  inputs,
  preferredDecision,
  onChange,
  onAdded,
  onCancel,
}: {
  kind: AddKind;
  rules: RulesModel;
  inputNames: string[];
  inputs: AddStepInputs;
  /** The decision a new rule goes to unless another is picked, such as the one chosen in the chart. */
  preferredDecision?: string;
  onChange: (next: RulesModel) => void;
  onAdded: (key: string) => void;
  onCancel: () => void;
}) {
  const [ruleDecision, setRuleDecision] = useState('');
  const decisions = rules.decisions ?? [];
  const known = (id: string | undefined) => (id && decisions.some((item) => item.id === id) ? id : undefined);
  const decision = known(ruleDecision) ?? known(preferredDecision) ?? decisions[0]?.id;
  const kindOf = addKinds.find((item) => item.kind === kind) ?? addKinds[0];
  const added = (name: string) => onAdded(flowNodeKey(kindOf.node, name));

  // The new input is the one whose id the contract did not have before, whatever source it reads.
  const editInputs = (next: string) => {
    const before = new Set(inputsOf(inputs.manifest).map((input) => text(input.id)));
    inputs.onEdit(next);
    const fresh = inputsOf(next).find((input) => !before.has(text(input.id)));
    if (fresh) onAdded(flowNodeKey('input', inputName(fresh)));
  };

  return (
    <Section title={t(kindOf.title)}>
      <div className="authoring-flow-add">
        {kind === 'input' && <AddInput {...inputs} onEdit={editInputs} />}
        {(kind === 'setting' || kind === 'table' || kind === 'state' || kind === 'audit' || kind === 'calculation') && (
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
        <div className="authoring-flow-add-actions">
          <ActionButton label={t('flow.flowAddClose')} onClick={onCancel} />
        </div>
      </div>
    </Section>
  );
}
