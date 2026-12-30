import { useState } from 'react';
import type { ReactNode } from 'react';
import { ArrowDown, ArrowUp, Trash2 } from 'lucide-react';
import { ActionButton } from '../components/ActionButton';
import { CheckboxField, NumberField, SelectField, TextField } from '../components/FormFields';
import { Notice } from '../components/Notice';
import { SearchInput } from '../components/SearchInput';
import { CardHead, PlaceholderText, useStepNote } from './AuthoringCard';
import '../components/detailFacts.css';
import { CollapsibleSection, Section } from '../components/Section';
import { t } from '../localization';
import {
  addAudit,
  addCalculation,
  addInvariant,
  addParameter,
  addRule,
  addState,
  addTable,
  blankGroup,
  blankRecommendation,
  functionNames,
  groupNames,
  isCatchAllRule,
  maxGroupMembers,
  moveRule,
  namesBefore,
  outcomeCodeValid,
  removeCalculation,
  removeInvariant,
  removeRule,
  ruleKind,
  setRuleState,
  stateKindsOf,
  updateCalculation,
  updateInvariant,
  ruleNameProblem,
  renameProblem,
  newNameProblem,
  newInvariantNameProblem,
  alarmIdValid,
  updateRule,
  ruleStarters,
  decisionClashes,
  ruleIncomplete,
  rulesOfDecision,
  setRuleDecision,
  isCondition,
  nameKinds,
  nameUnits,
  expressionTables,
  groupUnits,
  groupSetpointProblem,
} from './rulesModel';
import type {
  NameProblem,
  RuleAlarm,
  RuleGroup,
  RuleItem,
  RuleRecommendation,
  RuleStarterId,
  RulesModel,
} from './rulesModel';
import type { AdapterCommandResponse } from '../api/generated/v1/types.gen';
import { ruleLimits } from './rulesContract.generated';
import { checkExpression } from './expressionCheck';
import { NameField, nameError, useAuthoringNames, useGuardedRemove } from './AuthoringNames';
import { DecisionHead } from './AuthoringDecisions';
import { addDecisionEverywhere, setCalculationKindEverywhere, updateGroupMember } from './rulesReferences';
import type { DecisionClash } from './rulesModel';
import type { ExpressionCheck, ExpressionIssue, ExpressionKind, ExpressionTable } from './expressionCheck';
import type { MessageKey } from '../localization';
import {
  calculationFields,
  invariantFields,
  isRequired,
  missingFields,
  recommendationFields,
  ruleFields,
} from './fieldRequirements';

const numberOf = (value: string) => (value === '' ? null : Number(value));

type StateKinds = ReturnType<typeof stateKindsOf>;
const noState: StateKinds = new Map();
/** The kind of each name a formula may read that is not a number; the rest are numbers. */
type NameKinds = ReadonlyMap<string, ExpressionKind>;
const noKinds: NameKinds = new Map();
/** The unit of each number a formula may read that has one. */
type NameUnits = ReadonlyMap<string, string>;
const noUnits: NameUnits = new Map();
/** The module's lookup tables, which a formula reads with lookup and inTable. */
type NameTables = ReadonlyMap<string, ExpressionTable>;
const noTables: NameTables = new Map();

const kindKey: Record<ExpressionKind, MessageKey> = {
  number: 'flow.exprGivesNumber',
  boolean: 'flow.exprGivesBoolean',
  text: 'flow.exprGivesText',
};

/** The refusal in words, with the place it was found so a long expression is easy to fix. */
/**
 * Where a formula puts together different units, or works out in another unit than the one declared for it. Units are
 * labels a run never converts, so this is a warning to look again, never a reason to refuse the formula.
 */
function unitText(checked: ExpressionCheck, text: string, declared: string | null | undefined): string | undefined {
  if (!('kind' in checked)) return undefined;
  const [mismatch] = checked.warnings;
  if (mismatch) {
    const at = t('flow.exprAt', {
      position: mismatch.position + 1,
      text: text.slice(mismatch.position, mismatch.position + 12),
    });
    return t('flow.unitMismatch', { left: mismatch.left, right: mismatch.right }) + ' ' + at;
  }
  if (checked.unit !== null && declared && declared.trim() !== '' && checked.unit !== declared)
    return t('flow.unitDeclared', { found: checked.unit, declared });
  return undefined;
}

function issueText(issue: ExpressionIssue, text: string): string {
  const [first, second] = issue.detail.split('|');
  const at = t('flow.exprAt', { position: issue.position + 1, text: text.slice(issue.position, issue.position + 12) });
  const message = (() => {
    switch (issue.code) {
      case 'unknownName':
        return t('flow.exprUnknownName', { name: first });
      case 'unknownState':
        return t('flow.exprUnknownState', { name: first });
      case 'unknownFunction':
        return t('flow.exprUnknownFunction', { name: first });
      case 'arguments':
        return t('flow.exprArguments', { name: first, count: second });
      case 'needs':
        return t('flow.exprNeeds', {
          what: first,
          kind: second === 'number' ? t('flow.kindNumber') : t('flow.kindBoolean'),
        });
      case 'char':
        return t('flow.exprChar', { text: first });
      case 'unexpected':
        return t('flow.exprUnexpected', { text: first });
      case 'number':
        return t('flow.exprNumber', { text: first });
      case 'textOpen':
        return t('flow.exprTextOpen');
      case 'ends':
        return t('flow.exprEnds');
      case 'bracket':
        return t('flow.exprBracket');
      case 'call':
        return t('flow.exprCall');
      case 'chain':
        return t('flow.exprChain');
      case 'sameKind':
        return t('flow.exprSameKind');
      case 'unknownTable':
        return t('flow.exprUnknownTable', { name: first });
      case 'unknownColumn':
        return t('flow.exprUnknownColumn', { table: first, columns: second });
      case 'tableKey':
        return t('flow.exprTableKey', {
          table: first,
          kind: second === 'text' ? t('flow.kindText') : t('flow.kindNumber'),
        });
      case 'tableValue':
        return t('flow.exprTableValue', { name: first });
      default:
        return t('flow.exprIfKind');
    }
  })();
  return message + ' ' + at;
}

/** An expression with the values and functions it may use, one click away, checked as it is typed. */
export function ExpressionField({
  label,
  value,
  names,
  state = noState,
  kinds = noKinds,
  units = noUnits,
  tables = noTables,
  unit,
  expect,
  error,
  required,
  onChange,
}: {
  label: string;
  value: string;
  names: string[];
  state?: StateKinds;
  kinds?: NameKinds;
  units?: NameUnits;
  tables?: NameTables;
  /** The unit declared for what the formula works out, such as a calculation's or a suggested value's. */
  unit?: string | null;
  expect: ExpressionKind;
  error?: string;
  required?: boolean;
  onChange: (next: string) => void;
}) {
  const insert = (word: string) => onChange(value + (value === '' || value.endsWith(' ') ? '' : ' ') + word);
  const checked = checkExpression(value, names, state, kinds, units, tables);
  const problem = checked
    ? 'issue' in checked
      ? issueText(checked.issue, value)
      : checked.kind !== expect
        ? t(expect === 'number' ? 'flow.exprMustBeNumber' : 'flow.exprMustBeBoolean')
        : undefined
    : undefined;
  return (
    <div className="authoring-expression">
      <TextField
        label={label}
        value={value}
        maxLength={ruleLimits.maximumExpressionLength}
        required={required}
        error={problem ?? error}
        helper={checked && 'kind' in checked && !problem ? t(kindKey[checked.kind]) : undefined}
        onChange={(event) => onChange(event.target.value)}
      />
      {!problem && checked && unitText(checked, value, unit) && (
        <Notice tone="warning" announce={false}>
          {unitText(checked, value, unit)}
        </Notice>
      )}
      <ExpressionPalette names={names} tables={tables} onInsert={insert} />
    </div>
  );
}

/**
 * The values and functions a formula may use, folded away until wanted: a large module offers dozens, and laid out in
 * full they pushed the step's other fields a screen down. Opened, a box narrows them to the ones whose names hold what
 * is typed, and a click puts one at the end of the formula.
 */
function ExpressionPalette({
  names,
  tables,
  onInsert,
}: {
  names: string[];
  tables: NameTables;
  onInsert: (word: string) => void;
}) {
  const [find, setFind] = useState('');
  const wanted = find.trim().toLowerCase();
  const matches = (name: string) => wanted === '' || name.toLowerCase().includes(wanted);
  const values = names.filter(matches);
  const functions = functionNames.filter(matches);
  // Each value column of a table, offered as the start of the lookup that reads it.
  const columns = [...tables].flatMap(([table, shape]) => shape.columns.map((column) => ({ table, column })));
  const lookups = columns.filter(({ table, column }) => matches(table + '.' + column));
  return (
    <CollapsibleSection
      title={t('flow.palette')}
      meta={names.length + functionNames.length + columns.length}
      quiet
      className="authoring-palette-fold"
    >
      <SearchInput
        aria-label={t('flow.paletteFind')}
        placeholder={t('flow.paletteFind')}
        value={find}
        maxLength={ruleLimits.maximumIdentifierLength}
        onChange={(event) => setFind(event.target.value)}
      />
      {values.length + functions.length + lookups.length === 0 ? (
        <p className="authoring-palette-none">{t('flow.paletteNone', { text: find.trim() })}</p>
      ) : (
        <div className="authoring-palette" role="group" aria-label={t('flow.palette')}>
          {values.map((name) => (
            <button key={name} type="button" className="authoring-chip" onClick={() => onInsert(name)}>
              {name}
            </button>
          ))}
          {functions.map((name) => (
            <button
              key={name}
              type="button"
              className="authoring-chip"
              data-function
              onClick={() => onInsert(name + '(')}
            >
              {name}()
            </button>
          ))}
          {lookups.map(({ table, column }) => (
            <button
              key={table + '.' + column}
              type="button"
              className="authoring-chip"
              data-function
              aria-label={t('flow.tableChip', { table, column })}
              onClick={() => onInsert('lookup(' + table + ', ' + column + ', ')}
            >
              {table}.{column}
            </button>
          ))}
        </div>
      )}
    </CollapsibleSection>
  );
}

export { nameError, nameProblemCopy } from './AuthoringNames';

/**
 * The one box for naming a new item. The name is checked as it is typed: a name the logic can't use shows why beside the
 * field and keeps Add disabled, so it is caught at entry rather than later in the item's editor. Typing is never blocked,
 * so a half-typed name is kept. `children` holds any other choice made when adding, such as a rule's starter.
 */
export function AddByName({
  label,
  action,
  problem,
  onAdd,
  children,
}: {
  label: string;
  action: string;
  problem: (name: string) => NameProblem | undefined;
  onAdd: (name: string) => void;
  children?: ReactNode;
}) {
  const [name, setName] = useState('');
  const next = name.trim();
  const found = next ? problem(next) : undefined;
  return (
    <div className="authoring-add">
      <form
        className="authoring-flow-search"
        onSubmit={(event) => {
          event.preventDefault();
          if (!next || found) return;
          onAdd(next);
          setName('');
        }}
      >
        <TextField
          label={label}
          value={name}
          maxLength={ruleLimits.maximumIdentifierLength}
          error={nameError(found)}
          onChange={(event) => setName(event.target.value)}
        />
        {children}
        <ActionButton type="submit" label={action} disabled={!next || found !== undefined} />
      </form>
    </div>
  );
}

const starterLabel: Record<RuleStarterId, MessageKey> = {
  report: 'flow.ruleStarterReport',
  hold: 'flow.ruleStarterHold',
  setpoint: 'flow.ruleStarterSetpoint',
  catchAll: 'flow.ruleStarterCatchAll',
};

/** Adding a rule offers a starter shape (report, hold, a setpoint change, or the usual catch-all), so a new rule
 * never begins as a fully blank card. */
export function AddRule({
  rules,
  decision,
  onChange,
  onAdded,
}: {
  rules: RulesModel;
  /** The decision the new rule helps make, in a module that makes several. */
  decision?: string;
  onChange: (next: RulesModel) => void;
  /** Told the new rule's name once it is added, such as to choose it in the Flow tab. */
  onAdded?: (name: string) => void;
}) {
  const [starter, setStarter] = useState<RuleStarterId | ''>('');
  return (
    <AddByName
      label={t('flow.parameterName')}
      action={t('flow.addRule')}
      problem={(name) => newNameProblem(rules, 'rule', [], name)}
      onAdd={(name) => {
        onChange(addRule(rules, name, starter || undefined, decision));
        setStarter('');
        onAdded?.(name);
      }}
    >
      <SelectField
        label={t('flow.ruleStarter')}
        value={starter}
        onChange={(event) => setStarter(event.target.value as RuleStarterId | '')}
      >
        <option value="">{t('flow.ruleStarterBlank')}</option>
        {ruleStarters.map((item) => (
          <option key={item.id} value={item.id}>
            {t(starterLabel[item.id])}
          </option>
        ))}
      </SelectField>
    </AddByName>
  );
}

/**
 * Adds a decision. The first one names the decision the module's rules already make, so the module does what it did
 * until another is added; the scenarios' expectations move to that decision with it.
 */
function AddDecision({
  rules,
  inputNames,
  onChange,
}: {
  rules: RulesModel;
  inputNames: string[];
  onChange: (next: RulesModel) => void;
}) {
  const first = !rules.decisions;
  return (
    <Section
      title={t('flow.decisionsTitle')}
      hint={
        first ? t('flow.decisionsGuide') + (rules.rules.length > 0 ? ' ' + t('flow.decisionFirstHint') : '') : undefined
      }
    >
      <AddDecisionForm rules={rules} inputNames={inputNames} onChange={onChange} />
    </Section>
  );
}

/** The name box for a new decision, or why no more can be added. Shared by the rules list and the Flow tab. */
export function AddDecisionForm({
  rules,
  inputNames,
  onChange,
  onAdded,
}: {
  rules: RulesModel;
  inputNames: string[];
  onChange: (next: RulesModel) => void;
  /** Told the new decision's name once it is added. */
  onAdded?: (name: string) => void;
}) {
  const named = useAuthoringNames(rules, inputNames, onChange);
  return (rules.decisions?.length ?? 0) < ruleLimits.maximumDecisions ? (
    <AddByName
      label={t('flow.decisionName')}
      action={t('flow.addDecision')}
      problem={(name) => newNameProblem(rules, 'decision', inputNames, name)}
      onAdd={(name) => {
        named.reshape((content) => addDecisionEverywhere(content, name));
        onAdded?.(name);
      }}
    />
  ) : (
    <Notice tone="info" announce={false}>
      {t('flow.decisionsFull', { count: ruleLimits.maximumDecisions })}
    </Notice>
  );
}

/** A step that is added by its name alone. */
export type NamedStepKind = 'setting' | 'table' | 'audit' | 'calculation' | 'state';

const namedStepAdd: Record<
  NamedStepKind,
  { action: MessageKey; add: (rules: RulesModel, name: string) => RulesModel }
> = {
  setting: { action: 'flow.addParameter', add: addParameter },
  table: { action: 'flow.addTable', add: addTable },
  audit: { action: 'flow.addAudit', add: addAudit },
  calculation: { action: 'flow.addCalculation', add: addCalculation },
  state: { action: 'flow.addState', add: addState },
};

/**
 * The name box for a new setting, audit, calculation or value kept between runs. Shared by each list in the Workflow
 * tab and the Flow tab, so a name is checked the same way wherever a step is added.
 */
export function AddNamedStep({
  kind,
  rules,
  inputNames,
  onChange,
  onAdded,
}: {
  kind: NamedStepKind;
  rules: RulesModel;
  inputNames: string[];
  onChange: (next: RulesModel) => void;
  /** Told the new step's name once it is added. */
  onAdded?: (name: string) => void;
}) {
  const { action, add } = namedStepAdd[kind];
  return (
    <AddByName
      label={t('flow.parameterName')}
      action={t(action)}
      problem={(name) => newNameProblem(rules, kind, inputNames, name)}
      onAdd={(name) => {
        onChange(add(rules, name));
        onAdded?.(name);
      }}
    />
  );
}

const clashCopy: Record<DecisionClash['kind'], MessageKey> = {
  setpoint: 'flow.decisionClashSetpoint',
  state: 'flow.decisionClashState',
  alarm: 'flow.decisionClashAlarm',
};

/** Values worked out from inputs, settings and the calculations before them. */
/**
 * One calculation: its card head, unit and formula. Shared by the Workflow section list and any view that edits a
 * single step. The caller supplies the card's container.
 */
export function CalculationCard({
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
  const names = useAuthoringNames(rules, inputNames, onChange);
  const guard = useGuardedRemove(names);
  const item = rules.calculations[index];
  const note = useStepNote(item?.id ?? '', item?.note, (next) =>
    onChange(updateCalculation(rules, index, { note: next })),
  );
  if (!item) return null;
  const condition = isCondition(item);
  return (
    <>
      <CardHead
        tag={t('flow.tagDerived')}
        name={item.id}
        meta={[condition && t('flow.calculationYesNo'), item.expression && '= ' + item.expression]}
        actions={
          <>
            {note.add}
            <ActionButton
              label={t('flow.removeCalculation')}
              icon={Trash2}
              iconOnly
              variant="quiet"
              onClick={() => guard.remove('calculation', item.id, () => onChange(removeCalculation(rules, index)))}
            />
          </>
        }
      />
      {guard.notice}
      <div className="authoring-card-body">
        <NameField
          label={t('flow.parameterName')}
          name={item.id}
          problem={renameProblem(rules, 'calculation', inputNames, index, item.id)}
          check={(name) => renameProblem(rules, 'calculation', inputNames, index, name)}
          onRename={(name) => names.rename('calculation', index, name)}
        />
        <SelectField
          label={t('flow.calculationKind')}
          helper={condition ? t('flow.calculationYesNoHelp') : undefined}
          value={condition ? 'bool' : 'number'}
          onChange={(event) =>
            names.reshape((content) =>
              setCalculationKindEverywhere(content, index, event.target.value === 'bool' ? 'bool' : 'number'),
            )
          }
        >
          <option value="number">{t('flow.calculationNumber')}</option>
          <option value="bool">{t('flow.calculationYesNo')}</option>
        </SelectField>
        {!condition && (
          <TextField
            label={t('flow.parameterUnit')}
            value={item.unit ?? ''}
            maxLength={32}
            onChange={(event) => onChange(updateCalculation(rules, index, { unit: event.target.value || null }))}
          />
        )}
      </div>
      <ExpressionField
        label={t('flow.expression')}
        value={item.expression}
        names={namesBefore(rules, inputNames, index)}
        state={stateKindsOf(rules)}
        kinds={nameKinds(rules, names.textInputs)}
        units={nameUnits(rules, names.inputUnits)}
        tables={expressionTables(rules)}
        unit={condition ? null : item.unit}
        expect={condition ? 'boolean' : 'number'}
        required={isRequired(calculationFields, 'expression', item, undefined)}
        onChange={(next) => onChange(updateCalculation(rules, index, { expression: next }))}
      />
      {note.field}
    </>
  );
}

export function CalculationsEditor({
  rules,
  inputNames,
  onChange,
}: {
  rules: RulesModel;
  inputNames: string[];
  onChange: (next: RulesModel) => void;
}) {
  return (
    <Section title={t('flow.calculationsTitle')}>
      {rules.calculations.length > 0 && (
        <ul className="authoring-flow-inputs">
          {rules.calculations.map((_, index) => (
            <li key={index} className="authoring-flow-input">
              <CalculationCard rules={rules} index={index} inputNames={inputNames} onChange={onChange} />
            </li>
          ))}
        </ul>
      )}
      <AddNamedStep kind="calculation" rules={rules} inputNames={inputNames} onChange={onChange} />
    </Section>
  );
}

function RecommendationFields({
  recommend,
  names,
  state,
  kinds,
  units,
  tables,
  commands,
  setpointProblem,
  onChange,
}: {
  recommend: RuleRecommendation;
  names: string[];
  state: StateKinds;
  kinds: NameKinds;
  units: NameUnits;
  tables: NameTables;
  commands: AdapterCommandResponse[];
  /** In a group, invariants read the setpoint by name, so it is renamed like a name; elsewhere it is plain text. */
  setpointProblem?: (name: string) => NameProblem | undefined;
  onChange: (next: RuleRecommendation) => void;
}) {
  const set = (patch: Partial<RuleRecommendation>) => onChange({ ...recommend, ...patch });
  const fields = { inGroup: setpointProblem !== undefined };
  const required = (field: keyof typeof recommendationFields) =>
    isRequired(recommendationFields, field, recommend, fields);
  const currentMissing = missingFields(recommendationFields, recommend, fields).includes('currentValue');
  // A current value and a limit are numbers, so a yes or no or a list value is never offered for them.
  const numbers = names.filter((name) => !kinds.has(name));
  const sends = recommend.command !== null;
  const known = commands.some((item) => item.name === recommend.command);
  // A command fixes the setpoint and unit, so the control gate and the provider see the same quantity.
  const choose = (name: string) => {
    const command = commands.find((item) => item.name === name);
    set(
      command
        ? { command: name, setpoint: command.quantity ?? recommend.setpoint, unit: command.unit ?? null }
        : { command: null },
    );
  };
  return (
    <>
      {(commands.length > 0 || sends) && (
        <SelectField
          label={t('flow.sendCommand')}
          value={recommend.command ?? ''}
          onChange={(event) => choose(event.target.value)}
        >
          <option value="">{t('flow.sendCommandAdvice')}</option>
          {sends && !known && (
            <option value={recommend.command ?? ''}>
              {t('flow.sendCommandMissing', { command: recommend.command ?? '' })}
            </option>
          )}
          {commands.map((item) => (
            <option key={item.name} value={item.name ?? ''}>
              {item.displayName ?? item.name}
            </option>
          ))}
        </SelectField>
      )}
      <p className="authoring-result-line">
        {commands.length === 0 && !sends ? t('flow.sendCommandNone') : t('flow.sendCommandHint')}
      </p>
      <div className="authoring-card-body">
        {setpointProblem && !sends ? (
          <NameField
            label={t('flow.setpoint')}
            name={recommend.setpoint}
            problem={recommend.setpoint === '' ? undefined : setpointProblem(recommend.setpoint)}
            check={setpointProblem}
            onRename={(setpoint) => set({ setpoint })}
          />
        ) : (
          <TextField
            label={t('flow.setpoint')}
            value={recommend.setpoint}
            maxLength={ruleLimits.maximumSetpointLength}
            required={required('setpoint')}
            disabled={sends}
            onChange={(event) => set({ setpoint: event.target.value })}
          />
        )}
        <TextField
          label={t('flow.parameterUnit')}
          value={recommend.unit ?? ''}
          maxLength={32}
          disabled={sends}
          onChange={(event) => set({ unit: event.target.value || null })}
        />
      </div>
      <ExpressionField
        label={t('flow.suggestedValue')}
        value={recommend.valueExpression}
        names={names}
        state={state}
        kinds={kinds}
        units={units}
        tables={tables}
        unit={recommend.unit}
        expect="number"
        required={required('valueExpression')}
        onChange={(next) => set({ valueExpression: next })}
      />
      <Section title={t('flow.limitsTitle')} hint={t('flow.limitsHint')}>
        <div className="authoring-card-body">
          <SelectField
            label={t('flow.currentValue')}
            helper={t('flow.currentValueHelp')}
            required={required('currentValue')}
            error={currentMissing ? t('flow.currentValueNeeded') : undefined}
            value={recommend.currentValue ?? ''}
            onChange={(event) => set({ currentValue: event.target.value || null })}
          >
            <option value="">{t('flow.noneChosen')}</option>
            {numbers.map((name) => (
              <option key={name} value={name}>
                {name}
              </option>
            ))}
          </SelectField>
          <NumberField
            label={t('flow.limitMinimum')}
            value={recommend.minimum ?? ''}
            step="any"
            onChange={(event) => set({ minimum: numberOf(event.target.value) })}
          />
          <NumberField
            label={t('flow.limitMaximum')}
            value={recommend.maximum ?? ''}
            step="any"
            onChange={(event) => set({ maximum: numberOf(event.target.value) })}
          />
          <NumberField
            label={t('flow.limitChange')}
            value={recommend.maximumChange ?? ''}
            step="any"
            min={0}
            onChange={(event) => set({ maximumChange: numberOf(event.target.value) })}
          />
          <NumberField
            label={t('flow.limitDeadband')}
            value={recommend.deadband ?? ''}
            step="any"
            min={0}
            onChange={(event) => set({ deadband: numberOf(event.target.value) })}
          />
          <NumberField
            label={t('flow.limitIncrement')}
            value={recommend.increment ?? ''}
            step="any"
            min={0}
            onChange={(event) => set({ increment: numberOf(event.target.value) })}
          />
        </div>
      </Section>
      <Section title={t('flow.limitSourcesTitle')} hint={t('flow.limitSourcesHint')}>
        <div className="authoring-card-body">
          {(
            [
              ['minimumFrom', t('flow.minimumFrom'), t('flow.minimumFromHelp')],
              ['maximumFrom', t('flow.maximumFrom'), t('flow.maximumFromHelp')],
              ['maximumChangeFrom', t('flow.maximumChangeFrom'), t('flow.maximumChangeFromHelp')],
            ] as const
          ).map(([key, label, helper]) => (
            <SelectField
              key={key}
              label={label}
              helper={helper}
              value={recommend[key] ?? ''}
              onChange={(event) => set({ [key]: event.target.value || null })}
            >
              <option value="">{t('flow.limitFixed')}</option>
              {numbers.map((name) => (
                <option key={name} value={name}>
                  {name}
                </option>
              ))}
            </SelectField>
          ))}
        </div>
      </Section>
    </>
  );
}

/** The alarm a failure or rule asks for: none, or set or clear one by id. The run only records the request. */
export function AlarmFields({
  alarm,
  onChange,
}: {
  alarm?: RuleAlarm;
  onChange: (next: RuleAlarm | undefined) => void;
}) {
  return (
    <div className="authoring-card-body">
      <SelectField
        label={t('flow.alarmAction')}
        value={alarm?.action ?? ''}
        onChange={(event) =>
          onChange(
            event.target.value === ''
              ? undefined
              : { id: alarm?.id ?? '', action: event.target.value as RuleAlarm['action'] },
          )
        }
      >
        <option value="">{t('flow.alarmNone')}</option>
        <option value="set">{t('flow.alarmSet')}</option>
        <option value="clear">{t('flow.alarmClear')}</option>
      </SelectField>
      {alarm && (
        <TextField
          label={t('flow.alarmId')}
          // Shown only once an alarm is chosen, which is when ruleFields and auditFields both make the id required.
          required
          error={alarmIdValid(alarm.id) ? undefined : t('flow.alarmIdInvalid')}
          value={alarm.id}
          maxLength={ruleLimits.maximumAlarmIdLength}
          onChange={(event) => onChange({ ...alarm, id: event.target.value.trim() })}
        />
      )}
    </div>
  );
}

/** Setpoints applied together: every member is recommended, or none is when an invariant on the proposed values fails. */
function GroupFields({
  group,
  names,
  state,
  kinds,
  units,
  tables,
  commands,
  onMember,
  onChange,
}: {
  group: RuleGroup;
  names: string[];
  state: StateKinds;
  kinds: NameKinds;
  units: NameUnits;
  tables: NameTables;
  commands: AdapterCommandResponse[];
  /** One member changed; its setpoint is read by the invariants, so a new name follows into them. */
  onMember: (index: number, next: RuleRecommendation) => void;
  onChange: (next: RuleGroup) => void;
}) {
  const invariantNames = groupNames(names, group);
  const invariantUnits = groupUnits(units, group);
  const members = group.members;
  const code = (value: string) => value.toUpperCase().replace(/ /g, '_');
  return (
    <>
      <p className="authoring-result-line">{t('flow.groupGuide')}</p>
      <ul className="authoring-flow-inputs">
        {members.map((member, index) => (
          <li key={index} className="authoring-flow-input">
            <CardHead
              tag={t('flow.tagGroupMember')}
              name={member.setpoint}
              actions={
                <ActionButton
                  label={t('flow.removeGroupMember')}
                  icon={Trash2}
                  iconOnly
                  variant="quiet"
                  disabled={members.length <= 2}
                  onClick={() => onChange({ ...group, members: members.filter((_, at) => at !== index) })}
                />
              }
            />
            <RecommendationFields
              recommend={member}
              names={names}
              state={state}
              kinds={kinds}
              units={units}
              tables={tables}
              commands={commands}
              setpointProblem={(name) => groupSetpointProblem(names, group, index, name)}
              onChange={(next) => onMember(index, next)}
            />
          </li>
        ))}
      </ul>
      <ActionButton
        label={t('flow.addGroupMember')}
        variant="quiet"
        disabled={members.length >= maxGroupMembers}
        onClick={() => onChange({ ...group, members: [...members, blankRecommendation] })}
      />
      {(group.invariants ?? []).length > 0 && (
        <ul className="authoring-flow-inputs">
          {(group.invariants ?? []).map((item, index) => (
            <li key={index} className="authoring-flow-input">
              <CardHead
                tag={t('flow.tagInvariant')}
                name={item.id}
                actions={
                  <ActionButton
                    label={t('flow.removeInvariant')}
                    icon={Trash2}
                    iconOnly
                    variant="quiet"
                    onClick={() => onChange(removeInvariant(group, index))}
                  />
                }
              />
              <ExpressionField
                label={t('flow.invariantMustHold')}
                value={item.expression}
                names={invariantNames}
                state={state}
                kinds={kinds}
                units={invariantUnits}
                tables={tables}
                expect="boolean"
                required={isRequired(invariantFields, 'expression', item, undefined)}
                onChange={(next) => onChange(updateInvariant(group, index, { expression: next }))}
              />
              <div className="authoring-card-body">
                <TextField
                  label={t('flow.reason')}
                  helper={t('flow.reasonHelp')}
                  required={isRequired(invariantFields, 'reason', item, undefined)}
                  value={item.reason}
                  maxLength={ruleLimits.maximumReasonLength}
                  onChange={(event) => onChange(updateInvariant(group, index, { reason: event.target.value }))}
                />
                <TextField
                  label={t('flow.reasonCode')}
                  value={item.reasonCode ?? ''}
                  maxLength={ruleLimits.maximumCodeLength}
                  onChange={(event) =>
                    onChange(updateInvariant(group, index, { reasonCode: code(event.target.value) || undefined }))
                  }
                />
                <TextField
                  label={t('flow.outcomeCode')}
                  required={isRequired(invariantFields, 'outcomeCode', item, undefined)}
                  error={
                    item.outcomeCode !== '' && !outcomeCodeValid(item.outcomeCode)
                      ? t('flow.outcomeCodeInvalid')
                      : undefined
                  }
                  value={item.outcomeCode}
                  maxLength={ruleLimits.maximumCodeLength}
                  onChange={(event) =>
                    onChange(updateInvariant(group, index, { outcomeCode: code(event.target.value) }))
                  }
                />
              </div>
            </li>
          ))}
        </ul>
      )}
      <AddByName
        label={t('flow.parameterName')}
        action={t('flow.addInvariant')}
        problem={(name) => newInvariantNameProblem(group, name)}
        onAdd={(name) => onChange(addInvariant(group, name))}
      />
      <p className="authoring-result-line">{t('flow.groupRollbackNote')}</p>
    </>
  );
}

/** What a rule does, in the one word a user would use: a setpoint change (single or group) or none at all. */
function ruleKindText(item: RuleItem): string {
  switch (ruleKind(item)) {
    case 'group':
      return t('flow.ruleKindGroup');
    case 'single':
      return t('flow.ruleKindSingle');
    default:
      return t('flow.ruleKindNone');
  }
}

/** "Rule 3 of 5, checked after rules 1 and 2" (or "checked first" / "checked last"), so order reads as the logic it is. */
function rulePositionHint(index: number, total: number, item: RuleItem): string {
  const position = index + 1;
  if (total === 1) return t('flow.rulePositionOnly');
  const base =
    index === 0
      ? t('flow.rulePositionFirst', { total })
      : index === total - 1
        ? t('flow.rulePositionLast', { position, total })
        : t('flow.rulePositionMiddle', { position, total });
  return isCatchAllRule(item) ? base + ' ' + t('flow.rulePositionCatchAll') : base;
}

/** Ordered rules: the first whose condition is true decides, with its reason and an optional setpoint proposal. */
/**
 * One rule: its card head, condition, action and wording. Shared by the Workflow section list and any view that edits a
 * single step. The caller supplies the card's container and keeps the report-or-hold choice (see RulesEditor), because
 * that choice is not in the model and must follow the rule when the list is reordered.
 */
export function RuleCard({
  rules,
  index,
  inputNames,
  commands = [],
  intent,
  onIntent,
  onChange,
}: {
  rules: RulesModel;
  index: number;
  inputNames: string[];
  commands?: AdapterCommandResponse[];
  intent: 'report' | 'hold' | undefined;
  onIntent: (intent: 'report' | 'hold') => void;
  onChange: (next: RulesModel) => void;
}) {
  const named = useAuthoringNames(rules, inputNames, onChange);
  const guard = useGuardedRemove(named);
  const item = rules.rules[index];
  const note = useStepNote(item?.id ?? '', item?.note, (next) => onChange(updateRule(rules, index, { note: next })));
  if (!item) return null;
  const names = namesBefore(rules, inputNames, null);
  const state = stateKindsOf(rules);
  const kinds = nameKinds(rules, named.textInputs);
  const units = nameUnits(rules, named.inputUnits);
  const tables = expressionTables(rules);
  const outcome: 'report' | 'hold' | 'single' | 'group' =
    item.group !== undefined ? 'group' : item.recommend !== null ? 'single' : (intent ?? 'report');
  // Each decision tries only its own rules, so a rule's place is among the rules of its decision.
  const mates = rules.decisions
    ? rules.rules.flatMap((rule, at) => (rule.decision === item.decision ? [{ rule, index: at }] : []))
    : rulesOfDecision(rules, undefined);
  const position = mates.findIndex((mate) => mate.index === index);
  const clash = decisionClashes(rules).get(index);
  const decisions = rules.decisions ?? [];
  const known = decisions.some((decision) => decision.id === item.decision);
  const ruleContext = { decisions: rules.decisions !== undefined };
  return (
    <>
      <CardHead
        tag={t('flow.tagRule') + ' ' + (position + 1)}
        name={item.id}
        meta={[
          ruleKindText(item),
          rulePositionHint(position, mates.length, item),
          item.outcomeCode,
          ruleIncomplete(rules, index, inputNames) && t('flow.ruleNeedsWork'),
        ]}
        actions={
          <>
            {note.add}
            <ActionButton
              label={t('flow.moveUp')}
              icon={ArrowUp}
              iconOnly
              variant="quiet"
              disabled={position === 0}
              onClick={() => onChange(moveRule(rules, index, -1))}
            />
            <ActionButton
              label={t('flow.moveDown')}
              icon={ArrowDown}
              iconOnly
              variant="quiet"
              disabled={position === mates.length - 1}
              onClick={() => onChange(moveRule(rules, index, 1))}
            />
            <ActionButton
              label={t('flow.removeRule')}
              icon={Trash2}
              iconOnly
              variant="quiet"
              onClick={() => guard.remove('rule', item.id, () => onChange(removeRule(rules, index)))}
            />
          </>
        }
      />
      {guard.notice}
      {clash && (
        <Notice tone="warning" announce={false}>
          {t(clashCopy[clash.kind], { name: clash.name, owner: clash.owner })}
        </Notice>
      )}
      <dl className="detail-facts authoring-rule-facts">
        {item.when ? (
          <>
            <div>
              <dt>{t('flow.when')}</dt>
              <dd>{item.when}</dd>
            </div>
            {item.reason && (
              <div>
                <dt>{t('flow.reason')}</dt>
                <dd>
                  <PlaceholderText text={item.reason} />
                </dd>
              </div>
            )}
          </>
        ) : (
          <div>
            <dd>{t('flow.ruleIncomplete')}</dd>
          </div>
        )}
      </dl>
      <CollapsibleSection
        title={t('flow.ruleEdit')}
        open={item.when === '' || ruleNameProblem(rules, index) !== undefined || (decisions.length > 0 && !known)}
      >
        <NameField
          label={t('flow.parameterName')}
          name={item.id}
          problem={ruleNameProblem(rules, index)}
          check={(name) => renameProblem(rules, 'rule', inputNames, index, name)}
          onRename={(name) => named.rename('rule', index, name)}
        />
        {decisions.length > 0 && (
          <SelectField
            label={t('flow.ruleDecision')}
            helper={t('flow.ruleDecisionHelp')}
            required={isRequired(ruleFields, 'decision', item, ruleContext)}
            error={known ? undefined : t('flow.ruleDecisionMissing')}
            value={known ? item.decision : ''}
            onChange={(event) => onChange(setRuleDecision(rules, index, event.target.value))}
          >
            {!known && <option value="" />}
            {decisions.map((decision) => (
              <option key={decision.id} value={decision.id}>
                {decision.title || decision.id}
              </option>
            ))}
          </SelectField>
        )}
        <ExpressionField
          label={t('flow.when')}
          value={item.when}
          names={names}
          state={state}
          kinds={kinds}
          units={units}
          tables={tables}
          expect="boolean"
          required={isRequired(ruleFields, 'when', item, ruleContext)}
          error={item.when.trim() === '' ? t('flow.whenRequired') : undefined}
          onChange={(next) => onChange(updateRule(rules, index, { when: next }))}
        />
        <Section title={t('flow.ruleAction')} hint={t('flow.ruleActionHint')}>
          <SelectField
            label={t('flow.ruleOutcome')}
            helper={
              outcome === 'report'
                ? t('flow.outcomeReportHelp')
                : outcome === 'hold'
                  ? t('flow.outcomeHoldHelp')
                  : undefined
            }
            value={outcome}
            onChange={(event) => {
              const value = event.target.value as 'report' | 'hold' | 'single' | 'group';
              if (value === 'report' || value === 'hold') {
                onIntent(value);
                onChange(updateRule(rules, index, { recommend: null, group: undefined }));
                return;
              }
              onChange(
                updateRule(rules, index, {
                  recommend: value === 'single' ? blankRecommendation : null,
                  group: value === 'group' ? blankGroup() : undefined,
                }),
              );
            }}
          >
            <optgroup label={t('flow.outcomeGroupReport')}>
              <option value="report">{t('flow.outcomeReport')}</option>
              <option value="hold">{t('flow.outcomeHold')}</option>
            </optgroup>
            <optgroup label={t('flow.outcomeGroupSetpoint')}>
              <option value="single">{t('flow.recommendSetpoint')}</option>
              <option value="group">{t('flow.recommendGroup')}</option>
            </optgroup>
          </SelectField>
          {item.group && (
            <GroupFields
              group={item.group}
              names={names}
              state={state}
              kinds={kinds}
              units={units}
              tables={tables}
              commands={commands}
              onMember={(member, next) =>
                named.reshape((content) => updateGroupMember(content, index, member, next, names))
              }
              onChange={(next) => onChange(updateRule(rules, index, { group: next }))}
            />
          )}
          {item.recommend && (
            <RecommendationFields
              recommend={item.recommend}
              names={names}
              state={state}
              kinds={kinds}
              units={units}
              tables={tables}
              commands={commands}
              onChange={(next) => onChange(updateRule(rules, index, { recommend: next }))}
            />
          )}
          <AlarmFields alarm={item.alarm} onChange={(alarm) => onChange(updateRule(rules, index, { alarm }))} />
          {(rules.state ?? []).map((declared) => (
            <ExpressionField
              key={declared.name}
              label={t('flow.setState', { name: declared.name })}
              value={item.set?.[declared.name] ?? ''}
              names={names}
              state={state}
              kinds={kinds}
              units={units}
              tables={tables}
              expect={declared.kind === 'bool' ? 'boolean' : 'number'}
              onChange={(next) => onChange(setRuleState(rules, index, declared.name, next))}
            />
          ))}
          <CheckboxField
            label={t('flow.oncePerDay')}
            checked={item.oncePer === 'day'}
            onChange={(event) =>
              onChange(updateRule(rules, index, { oncePer: event.target.checked ? 'day' : undefined }))
            }
          />
        </Section>
        <CollapsibleSection
          title={t('flow.ruleWording')}
          open={item.reason.trim() === '' || !outcomeCodeValid(item.outcomeCode)}
        >
          <div className="authoring-card-body">
            <TextField
              label={t('flow.reason')}
              helper={t('flow.reasonHelp')}
              required={isRequired(ruleFields, 'reason', item, ruleContext)}
              value={item.reason}
              maxLength={ruleLimits.maximumReasonLength}
              onChange={(event) => onChange(updateRule(rules, index, { reason: event.target.value }))}
            />
            <TextField
              label={t('flow.reasonCode')}
              helper={t('flow.reasonCodeHelp')}
              value={item.reasonCode ?? ''}
              maxLength={ruleLimits.maximumCodeLength}
              onChange={(event) =>
                onChange(
                  updateRule(rules, index, {
                    reasonCode: event.target.value.toUpperCase().replace(/ /g, '_') || undefined,
                  }),
                )
              }
            />
            <TextField
              label={t('flow.outcomeCode')}
              helper={t('flow.outcomeCodeHelp')}
              required={isRequired(ruleFields, 'outcomeCode', item, ruleContext)}
              error={
                item.outcomeCode !== '' && !outcomeCodeValid(item.outcomeCode)
                  ? t('flow.outcomeCodeInvalid')
                  : undefined
              }
              value={item.outcomeCode}
              maxLength={ruleLimits.maximumCodeLength}
              onChange={(event) =>
                onChange(
                  updateRule(rules, index, {
                    outcomeCode: event.target.value.toUpperCase().replace(/ /g, '_'),
                  }),
                )
              }
            />
            <TextField
              label={t('flow.ruleTitle')}
              value={item.title ?? ''}
              maxLength={ruleLimits.maximumTitleLength}
              onChange={(event) => onChange(updateRule(rules, index, { title: event.target.value || null }))}
            />
          </div>
        </CollapsibleSection>
      </CollapsibleSection>
      {note.field}
    </>
  );
}

export function RulesEditor({
  rules,
  inputNames,
  commands = [],
  onChange,
}: {
  rules: RulesModel;
  inputNames: string[];
  commands?: AdapterCommandResponse[];
  onChange: (next: RulesModel) => void;
}) {
  // Report and hold both leave recommend/group empty; nothing in the model says which the author meant, so this
  // remembers the choice for the current editing session only, keyed by rule id (not sent to the server).
  const [outcomeIntent, setOutcomeIntent] = useState<Record<string, 'report' | 'hold'>>({});
  const list = (indexes: number[]) => (
    <ul className="authoring-flow-inputs">
      {indexes.map((index) => {
        const id = rules.rules[index].id;
        return (
          <li key={index} className="authoring-flow-input">
            <RuleCard
              rules={rules}
              index={index}
              inputNames={inputNames}
              commands={commands}
              intent={outcomeIntent[id]}
              onIntent={(intent) => setOutcomeIntent((prev) => ({ ...prev, [id]: intent }))}
              onChange={onChange}
            />
          </li>
        );
      })}
    </ul>
  );
  const decisions = rules.decisions;
  // Rules that name no decision of the module, such as after an edit in the Editor tab, are shown apart until moved.
  const homeless = decisions
    ? rules.rules.flatMap((rule, index) => (decisions.some((item) => item.id === rule.decision) ? [] : [index]))
    : [];
  return (
    <Section title={t('flow.rulesTitle')} hint={decisions ? t('flow.decisionsRulesHint') : undefined}>
      {rules.rules.length === 0 && !decisions && (
        <Notice tone="info" announce={false}>
          {inputNames.length === 0 ? t('flow.rulesNeedInputs') : t('flow.rulesGuide')}
        </Notice>
      )}
      {decisions ? (
        <>
          {decisions.map((decision, at) => (
            <section
              key={at}
              className="authoring-decision"
              aria-label={t('flow.tagDecision') + ' ' + (decision.title || decision.id)}
            >
              <DecisionHead rules={rules} index={at} inputNames={inputNames} onChange={onChange} />
              {list(rulesOfDecision(rules, decision.id).map((mate) => mate.index))}
              <AddRule rules={rules} decision={decision.id} onChange={onChange} />
            </section>
          ))}
          {homeless.length > 0 && (
            <section className="authoring-decision" aria-label={t('flow.rulesWithoutDecision')}>
              <Notice tone="warning" announce={false}>
                {t('flow.rulesWithoutDecision')}
              </Notice>
              {list(homeless)}
            </section>
          )}
        </>
      ) : (
        <>
          {rules.rules.length > 0 && list(rules.rules.map((_, index) => index))}
          <AddRule rules={rules} onChange={onChange} />
        </>
      )}
      <AddDecision rules={rules} inputNames={inputNames} onChange={onChange} />
    </Section>
  );
}
