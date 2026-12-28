import type {
  RuleAudit,
  RuleCalculation,
  RuleInvariant,
  RuleItem,
  RuleParameter,
  RuleRecommendation,
  RuleStateItem,
  RuleTable,
} from './rulesModel';

/**
 * Which fields of each kind of step must be filled before the logic can be saved, written down once (P220, gap 9).
 *
 * Both sides read these descriptions. The editors put the shared asterisk on a field when `required` says so, and the
 * completeness checks in rulesModel.ts count a required field left blank as a problem. So a field can never stop Save
 * without its mark, and a mark never shows on a field that Save lets through blank. Whether a field is required can
 * hang on the step's own choices: a setpoint change needs its current value once a change limit is set, and an audit
 * needs a formula or a list of inputs depending on how it is written.
 *
 * Only blankness lives here. What a filled field must hold (a valid name, a code pattern, a positive limit) is checked
 * where it always was, and shows as the field's error.
 */
type Value = string | number | null | undefined | readonly unknown[];

export interface FieldRequirement<Item, Context> {
  /** What the field holds now. */
  value: (item: Item) => Value;
  /** Whether Save needs it filled, given the step's other choices. */
  required: (item: Item, context: Context) => boolean;
}

export type FieldDescription<Item, Context = void> = Readonly<Record<string, FieldRequirement<Item, Context>>>;

const always = () => true;
const blank = (value: Value) =>
  value === null ||
  value === undefined ||
  (typeof value === 'string' && value.trim() === '') ||
  (Array.isArray(value) && value.length === 0);

/** Whether the description marks `field` required for this item. */
export function isRequired<Item, Context, D extends FieldDescription<Item, Context>>(
  description: D,
  field: keyof D & string,
  item: Item,
  context: Context,
): boolean {
  return description[field].required(item, context);
}

/** The required fields this item leaves blank, in the description's order. */
export function missingFields<Item, Context>(
  description: FieldDescription<Item, Context>,
  item: Item,
  context: Context,
): string[] {
  return Object.keys(description).filter(
    (field) => description[field].required(item, context) && blank(description[field].value(item)),
  );
}

export const calculationFields = {
  id: { value: (item: RuleCalculation) => item.id, required: always },
  expression: { value: (item: RuleCalculation) => item.expression, required: always },
} satisfies FieldDescription<RuleCalculation>;

/** A rule names its decision only in a module that makes several. */
export interface RuleContext {
  decisions: boolean;
}

export const ruleFields = {
  id: { value: (rule: RuleItem) => rule.id, required: always },
  decision: {
    value: (rule: RuleItem) => rule.decision,
    required: (_: RuleItem, context: RuleContext) => context.decisions,
  },
  when: { value: (rule: RuleItem) => rule.when, required: always },
  reason: { value: (rule: RuleItem) => rule.reason, required: always },
  outcomeCode: { value: (rule: RuleItem) => rule.outcomeCode, required: always },
  alarmId: { value: (rule: RuleItem) => rule.alarm?.id, required: (rule: RuleItem) => rule.alarm !== undefined },
} satisfies FieldDescription<RuleItem, RuleContext>;

/** Every member of a group of setpoints names its current value, so a held group can say what to restore. */
export interface RecommendationContext {
  inGroup: boolean;
}

/** A change limit or an ignore-small-moves threshold is measured from the current value, so then it must be chosen. */
const measuredFromCurrent = (recommend: RuleRecommendation) =>
  recommend.maximumChange != null || !!recommend.maximumChangeFrom || recommend.deadband != null;

export const recommendationFields = {
  setpoint: { value: (recommend: RuleRecommendation) => recommend.setpoint, required: always },
  valueExpression: { value: (recommend: RuleRecommendation) => recommend.valueExpression, required: always },
  currentValue: {
    value: (recommend: RuleRecommendation) => recommend.currentValue,
    required: (recommend: RuleRecommendation, context: RecommendationContext) =>
      context.inGroup || measuredFromCurrent(recommend),
  },
} satisfies FieldDescription<RuleRecommendation, RecommendationContext>;

export const invariantFields = {
  id: { value: (item: RuleInvariant) => item.id, required: always },
  expression: { value: (item: RuleInvariant) => item.expression, required: always },
  reason: { value: (item: RuleInvariant) => item.reason, required: always },
  outcomeCode: { value: (item: RuleInvariant) => item.outcomeCode, required: always },
} satisfies FieldDescription<RuleInvariant>;

const formula = (audit: RuleAudit) => audit.check !== undefined;

/** An audit written as a formula needs the formula; one written as a list needs its inputs and the value they equal. */
export const auditFields = {
  id: { value: (audit: RuleAudit) => audit.id, required: always },
  elements: { value: (audit: RuleAudit) => audit.elements ?? [], required: (audit: RuleAudit) => !formula(audit) },
  expected: { value: (audit: RuleAudit) => audit.expected, required: (audit: RuleAudit) => !formula(audit) },
  check: { value: (audit: RuleAudit) => audit.check, required: formula },
  outcomeCode: { value: (audit: RuleAudit) => audit.onFail.outcomeCode, required: always },
  alarmId: {
    value: (audit: RuleAudit) => audit.onFail.alarm?.id,
    required: (audit: RuleAudit) => audit.onFail.alarm !== undefined,
  },
} satisfies FieldDescription<RuleAudit>;

export const stateFields = {
  name: { value: (item: RuleStateItem) => item.name, required: always },
} satisfies FieldDescription<RuleStateItem>;

/** A number setting has a default unless it may be left unset; a list of choices needs its choices. */
export const parameterFields = {
  id: { value: (item: RuleParameter) => item.id, required: always },
  values: {
    value: (item: RuleParameter) => item.values ?? [],
    required: (item: RuleParameter) => item.kind === 'enum',
  },
  default: {
    value: (item: RuleParameter) => (item.kind === 'enum' || item.kind === 'bool' ? 0 : item.default),
    required: (item: RuleParameter) => item.kind !== 'enum' && item.kind !== 'bool' && !item.optional,
  },
} satisfies FieldDescription<RuleParameter>;

/** A lookup table's name and its key column's name are read by formulas, so neither can be left blank. */
export const tableFields = {
  id: { value: (table: RuleTable) => table.id, required: always },
  keyColumn: { value: (table: RuleTable) => table.keyColumn.id, required: always },
} satisfies FieldDescription<RuleTable>;
