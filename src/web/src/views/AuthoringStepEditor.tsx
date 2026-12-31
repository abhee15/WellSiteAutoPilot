import { useState } from 'react';
import type {
  AdapterCommandResponse,
  GuidedProviderResponse,
  GuidedSourceHintRequest,
} from '../api/generated/v1/types.gen';
import { DecisionHead } from './AuthoringDecisions';
import { AuditCard, StateCard } from './AuthoringRunState';
import { CalculationCard, RuleCard } from './AuthoringLogic';
import { InputCard } from './AuthoringInputCard';
import { text } from './inputPresentation';
import { ParameterCard } from './AuthoringParameters';
import { TableCard } from './AuthoringTables';
import { inputName, inputsOf } from './contractManifest';
import { parameterProblems, setInputNote } from './rulesModel';
import type { RulesModel } from './rulesModel';

/**
 * One step of a module, as a view other than the Workflow lists points at it. Inputs are named by their id, because
 * an input keeps its id while the list around it changes; the other steps are named by their place in their list,
 * which is how the rules model addresses them.
 */
type InputStep = { kind: 'input'; id: string };
type ListStep = {
  kind: 'parameter' | 'table' | 'audit' | 'calculation' | 'rule' | 'state' | 'decision';
  index: number;
};
export type AuthoringStep = InputStep | ListStep;

/** What the input card needs: the draft's contract, the provider's external sources and where each input reads. Its
 * note is part of the logic, so it comes from `rules`. */
export type AuthoringInputContext = {
  manifest: string;
  externalSources: NonNullable<GuidedProviderResponse['externalSources']>;
  hints: GuidedSourceHintRequest[];
  onEdit: (next: string) => void;
  onHint: (inputId: string, next: GuidedSourceHintRequest | null) => void;
};

/**
 * The editor for a single step, built from the same cards the Workflow lists use, so a step reads and edits the same
 * way wherever it is opened. It renders nothing when the step no longer exists (removed, or the model was replaced),
 * which lets a caller keep a stale selection without a crash.
 */
export function AuthoringStepEditor({
  step,
  rules,
  inputNames,
  commands = [],
  inputs,
  onChange,
}: {
  step: AuthoringStep;
  rules: RulesModel;
  inputNames: string[];
  commands?: AdapterCommandResponse[];
  inputs: AuthoringInputContext;
  onChange: (next: RulesModel) => void;
}) {
  // A rule that neither recommends nor groups can be meant as a report or a hold; that choice is not in the model
  // until the author fills it in, so it is kept here by rule id for as long as this editor is open.
  const [intent, setIntent] = useState<Record<string, 'report' | 'hold'>>({});
  switch (step.kind) {
    case 'input': {
      const input = inputsOf(inputs.manifest).find((item) => text(item.id) === step.id);
      if (!input) return null;
      return (
        <InputCard
          input={input}
          manifest={inputs.manifest}
          externalSources={inputs.externalSources}
          hints={inputs.hints}
          onEdit={inputs.onEdit}
          onHint={inputs.onHint}
          note={rules.inputNotes?.[inputName(input)]}
          onNote={(note) => onChange(setInputNote(rules, inputName(input), note))}
        />
      );
    }
    case 'parameter':
      return (
        <ParameterCard
          rules={rules}
          index={step.index}
          inputNames={inputNames}
          problem={parameterProblems(rules, inputNames).get(step.index)}
          onChange={onChange}
        />
      );
    case 'table':
      return <TableCard rules={rules} index={step.index} inputNames={inputNames} onChange={onChange} />;
    case 'audit':
      return <AuditCard rules={rules} index={step.index} inputNames={inputNames} onChange={onChange} />;
    case 'calculation':
      return <CalculationCard rules={rules} index={step.index} inputNames={inputNames} onChange={onChange} />;
    case 'rule': {
      const id = rules.rules[step.index]?.id ?? '';
      return (
        <RuleCard
          rules={rules}
          index={step.index}
          inputNames={inputNames}
          commands={commands}
          intent={intent[id]}
          onIntent={(next) => setIntent((previous) => ({ ...previous, [id]: next }))}
          onChange={onChange}
        />
      );
    }
    case 'state':
      return <StateCard rules={rules} index={step.index} inputNames={inputNames} onChange={onChange} />;
    case 'decision':
      return <DecisionHead rules={rules} index={step.index} inputNames={inputNames} onChange={onChange} />;
  }
}
