// The settings, calculations and rules of a module, as the editor holds them. The shape, kinds, function list, keywords,
// patterns and limits come from rulesContract.generated.ts, which is generated from the C# rules code; the checks at the
// end of the type declarations fail the build when this model and the server's definition stop having the same fields.
import {
  reservedOutcomeCodes,
  ruleFunctions,
  ruleKeywords,
  ruleKinds,
  ruleLimits,
  rulePatterns,
} from './rulesContract.generated';
import type { ExpressionTable } from './expressionCheck';
import {
  auditFields,
  calculationFields,
  invariantFields,
  isRequired,
  missingFields,
  parameterFields,
  recommendationFields,
  ruleFields,
  tableFields,
} from './fieldRequirements';
import type {
  RulesActionGroup,
  RulesAlarm,
  RulesAudit,
  RulesAuditFailure,
  RulesCalculation,
  RulesDecision,
  RulesDefinition,
  RulesInvariant,
  RulesParameter,
  RulesRecommendation,
  RulesRule,
  RulesStateItem,
  RulesTable,
  RulesTableColumn,
  RulesTableRow,
} from './rulesContract.generated';

export interface RuleParameter {
  id: string;
  unit: string | null;
  default: number | null;
  minimum: number | null;
  maximum: number | null;
  assignable: boolean;
  /** Absent for a number; the server defaults it. */
  kind?: ParameterKind;
  values?: string[];
  defaultValue?: string;
  /** A number setting with no default; rules test it with hasValue. */
  optional?: boolean;
  /** Why the step is there, for the people who write and review the module; a run never reads it. */
  note?: string;
}

export type ParameterKind = (typeof ruleKinds.parameter)[number];
export const parameterKinds: readonly ParameterKind[] = ruleKinds.parameter;

export type CalculationKind = (typeof ruleKinds.calculation)[number];

export interface RuleCalculation {
  id: string;
  expression: string;
  unit: string | null;
  /** Absent for a number; bool is a yes or no calculation, a condition rules read by name. It has no unit. */
  kind?: CalculationKind;
  /** Why the step is there, for the people who write and review the module; a run never reads it. */
  note?: string;
}

export interface RuleRecommendation {
  setpoint: string;
  valueExpression: string;
  unit: string | null;
  currentValue: string | null;
  minimum: number | null;
  maximum: number | null;
  maximumChange: number | null;
  minimumFrom: string | null;
  maximumFrom: string | null;
  maximumChangeFrom: string | null;
  command: string | null;
  deadband: number | null;
  increment: number | null;
}

export interface RuleInvariant {
  id: string;
  expression: string;
  reason: string;
  outcomeCode: string;
  reasonCode?: string;
}

/** Setpoints recommended to be applied together; a violated invariant holds the whole group. */
export interface RuleGroup {
  members: RuleRecommendation[];
  invariants?: RuleInvariant[];
}

export interface RuleAlarm {
  id: string;
  action: (typeof ruleKinds.alarmAction)[number];
}

export interface RuleItem {
  id: string;
  when: string;
  reason: string;
  reasonCode?: string;
  outcomeCode: string;
  title: string | null;
  recommend: RuleRecommendation | null;
  group?: RuleGroup;
  alarm?: RuleAlarm;
  /** Run state to store when this rule decides, by state name. */
  set?: Record<string, string>;
  oncePer?: (typeof ruleKinds.oncePer)[number];
  /** The decision this rule helps make, in a module that makes several; absent when the module makes one. */
  decision?: string;
  /** Why the step is there, for the people who write and review the module; a run never reads it. */
  note?: string;
}

/**
 * One of several decisions a module makes, such as the pump speed and whether to raise an alarm. Each decision's rules
 * are tried in order on their own, and the first that matches makes that decision.
 */
export interface RuleDecision {
  id: string;
  title?: string;
  /** Why the step is there, for the people who write and review the module; a run never reads it. */
  note?: string;
}

export type StateKind = (typeof ruleKinds.state)[number];
export const stateKinds: readonly StateKind[] = ruleKinds.state;

export interface RuleStateItem {
  name: string;
  kind: StateKind;
  /** Why the step is there, for the people who write and review the module; a run never reads it. */
  note?: string;
}

/**
 * A check that runs before the rules, in one of two forms: elements and expected (every listed input equals the value),
 * or check (one yes or no formula over the inputs, settings and previous values). A check holds only the fields of its
 * form, so it is written exactly as the server reads it.
 */
export interface RuleAudit {
  id: string;
  elements?: string[];
  expected?: string;
  onFail: RuleAuditFailure;
  /** How the elements are compared; "all", the only mode, when present. */
  mode?: (typeof ruleKinds.auditElementMode)[number];
  /** The formula that must be true, for a check written as a formula. */
  check?: string;
  /** Why the step is there, for the people who write and review the module; a run never reads it. */
  note?: string;
}

/** How a check is written: inputs that must equal a value, or a formula that must be true. */
export type AuditForm = 'listed' | 'formula';

export const auditFormOf = (audit: RuleAudit): AuditForm => (audit.check === undefined ? 'listed' : 'formula');

export interface RuleAuditFailure {
  outcomeCode: string;
  reasonCode?: string;
  reason?: string;
  alarm?: RuleAlarm;
}

export type AuditMode = (typeof ruleKinds.auditMode)[number];

export type TableMatch = (typeof ruleKinds.tableMatch)[number];
export const tableMatches: readonly TableMatch[] = ruleKinds.tableMatch;
export type TableKeyKind = (typeof ruleKinds.tableKey)[number];

/** A column of a lookup table: a name read only inside lookup, and a unit. Only the key column says it holds text. */
export interface RuleTableColumn {
  id: string;
  unit?: string;
  kind?: TableKeyKind;
}

/** One row of a lookup table: a number key or a text key, and one number for each value column. */
export interface RuleTableRow {
  key?: number;
  keyText?: string;
  values: number[];
}

/**
 * A lookup table the formulas read with lookup(Table, Column, key) and inTable(Table, key): engineering data the module
 * holds, such as a pumping unit's speed table. Absent match means exact.
 */
export interface RuleTable {
  id: string;
  keyColumn: RuleTableColumn;
  columns: RuleTableColumn[];
  match?: TableMatch;
  rows: RuleTableRow[];
  /** Why the step is there, for the people who write and review the module; a run never reads it. */
  note?: string;
}

export interface RulesModel {
  parameters: RuleParameter[];
  calculations: RuleCalculation[];
  rules: RuleItem[];
  constraints?: string[];
  audits?: RuleAudit[];
  auditMode?: AuditMode;
  state?: RuleStateItem[];
  clearAlarms?: string[];
  /** Absent when the module makes one decision; otherwise every rule names one of these. */
  decisions?: RuleDecision[];
  /** A note for each input that has one, by input name. Inputs live in the module's contract, so their notes live here. */
  inputNotes?: Record<string, string>;
  /** The lookup tables the formulas read. */
  tables?: RuleTable[];
}

/** True only when the editor's type has exactly the server type's fields and every value it holds is one the server reads. */
type Mirrors<Editor, Server> = [Exclude<keyof Editor, keyof Server>, Exclude<keyof Server, keyof Editor>] extends [
  never,
  never,
]
  ? Editor extends Server
    ? true
    : false
  : false;
type Holds<Check extends true> = Check;

/**
 * Fails the build when a field is added to, renamed in or removed from the C# rules records and this model has not
 * followed: regenerate rulesContract.generated.ts, then give the field its place here and in the readers below (the
 * round-trip test of tests/fixtures/rules-definition-complete.json checks the readers keep it).
 */
export type RulesModelMirrorsServer = [
  Holds<Mirrors<RulesModel, RulesDefinition>>,
  Holds<Mirrors<RuleParameter, RulesParameter>>,
  Holds<Mirrors<RuleCalculation, RulesCalculation>>,
  Holds<Mirrors<RuleRecommendation, RulesRecommendation>>,
  Holds<Mirrors<RuleItem, RulesRule>>,
  Holds<Mirrors<RuleInvariant, RulesInvariant>>,
  Holds<Mirrors<RuleGroup, RulesActionGroup>>,
  Holds<Mirrors<RuleAlarm, RulesAlarm>>,
  Holds<Mirrors<RuleStateItem, RulesStateItem>>,
  Holds<Mirrors<RuleAudit, RulesAudit>>,
  Holds<Mirrors<RuleAuditFailure, RulesAuditFailure>>,
  Holds<Mirrors<RuleDecision, RulesDecision>>,
  Holds<Mirrors<RuleTable, RulesTable>>,
  Holds<Mirrors<RuleTableColumn, RulesTableColumn>>,
  Holds<Mirrors<RuleTableRow, RulesTableRow>>,
];

/** The outcome of a run of a module that makes several decisions once it has made them; each decision has its own. */
export const decisionsOutcome: (typeof reservedOutcomeCodes)[number] = 'DECISIONS_EVALUATED';

export const emptyRules: RulesModel = { parameters: [], calculations: [], rules: [] };

/** Every function an expression may call, as the server lists them. */
export const functionNames: readonly string[] = ruleFunctions.map((item) => item.name);

/** Words an expression reads as itself rather than as a name: its keywords and every function. */
const reservedNames: ReadonlySet<string> = new Set(
  [...ruleKeywords, ...functionNames].map((name) => name.toLowerCase()),
);
const identifier = rulePatterns.identifier;

/** What is wrong with a name an author typed: it is not an identifier, or it is already used. */
export type NameProblem = 'name' | 'duplicate';

/** The items an author names in the logic. */
export type NamedKind = 'setting' | 'calculation' | 'state' | 'table' | 'rule' | 'audit' | 'decision';

/** Settings, calculations, run state and tables are read by expressions, so a function name or keyword can't be one of
 * them. Rules, audits and invariants are labels that only need to be unique among their own kind. */
const readByExpressions: ReadonlySet<NamedKind> = new Set(['setting', 'calculation', 'state', 'table']);

/**
 * The one name check: letters, digits and underscores, starting with a letter, at most 64 characters, and not already in
 * `taken`. It mirrors the server's `RulesEngine.IsIdentifier`; the shared cases in `tests/fixtures/logic-names.json` keep
 * the two in step. Every add box and every edit check goes through here, so a name is judged the same way when it is
 * typed and when the logic is saved.
 */
export function nameProblem(
  name: string,
  taken: ReadonlySet<string>,
  readByExpression: boolean,
): NameProblem | undefined {
  if (!identifier.test(name) || (readByExpression && reservedNames.has(name.toLowerCase()))) return 'name';
  return taken.has(name) ? 'duplicate' : undefined;
}

/** Names a new value read by expressions may not reuse: the inputs, settings, calculations and tables share one namespace. */
const valueNames = (model: RulesModel, inputNames: string[]) =>
  new Set([
    ...inputNames,
    ...model.parameters.map((item) => item.id),
    ...model.calculations.map((item) => item.id),
    ...(model.tables ?? []).map((item) => item.id),
  ]);

/** Names a new item of this kind may not reuse, as the save-time checks below judge them. */
function namesInUse(model: RulesModel, kind: NamedKind, inputNames: string[]): Set<string> {
  switch (kind) {
    case 'rule':
      return new Set(model.rules.map((item) => item.id));
    case 'audit':
      return new Set((model.audits ?? []).map((item) => item.id));
    case 'decision':
      return new Set((model.decisions ?? []).map((item) => item.id));
    case 'state':
    case 'table':
      return new Set([...valueNames(model, inputNames), ...(model.state ?? []).map((item) => item.name)]);
    default:
      return valueNames(model, inputNames);
  }
}

/** Why a new item of this kind can't take `name`, checked before it is added rather than after. */
export const newNameProblem = (
  model: RulesModel,
  kind: NamedKind,
  inputNames: string[],
  name: string,
): NameProblem | undefined => nameProblem(name, namesInUse(model, kind, inputNames), readByExpressions.has(kind));

/** The module without the item at `index` of its kind's list, so the item's own name is not counted as taken. */
function withoutItem(model: RulesModel, kind: NamedKind, index: number): RulesModel {
  const keep = <T>(list: T[]) => list.filter((_, at) => at !== index);
  switch (kind) {
    case 'setting':
      return { ...model, parameters: keep(model.parameters) };
    case 'calculation':
      return { ...model, calculations: keep(model.calculations) };
    case 'state':
      return { ...model, state: keep(model.state ?? []) };
    case 'table':
      return { ...model, tables: keep(model.tables ?? []) };
    case 'rule':
      return { ...model, rules: keep(model.rules) };
    case 'audit':
      return { ...model, audits: keep(model.audits ?? []) };
    case 'decision':
      return { ...model, decisions: keep(model.decisions ?? []) };
  }
}

/** Why the item at `index` can't be renamed to `name`: the same check as adding, with the item's own name free. */
export const renameProblem = (
  model: RulesModel,
  kind: NamedKind,
  inputNames: string[],
  index: number,
  name: string,
): NameProblem | undefined => newNameProblem(withoutItem(model, kind, index), kind, inputNames, name);

/** Why a new invariant in this group can't take `name`: invariant names are unique within their group. */
export const newInvariantNameProblem = (group: RuleGroup, name: string): NameProblem | undefined =>
  nameProblem(name, new Set((group.invariants ?? []).map((item) => item.id)), false);

const numberOrNull = (value: unknown) => (typeof value === 'number' ? value : null);
const textOrNull = (value: unknown) => (typeof value === 'string' && value !== '' ? value : null);
const textOf = (value: unknown) => (typeof value === 'string' ? value : '');
const listOf = (value: unknown) => (Array.isArray(value) ? (value as Record<string, unknown>[]) : []);
const noteOf = (value: unknown) => (typeof value === 'string' ? { note: value } : {});

function recommendationOf(value: unknown): RuleRecommendation | null {
  if (typeof value !== 'object' || value === null) return null;
  const item = value as Record<string, unknown>;
  return {
    setpoint: textOf(item.setpoint),
    valueExpression: textOf(item.valueExpression),
    unit: textOrNull(item.unit),
    currentValue: textOrNull(item.currentValue),
    minimum: numberOrNull(item.minimum),
    maximum: numberOrNull(item.maximum),
    maximumChange: numberOrNull(item.maximumChange),
    minimumFrom: textOrNull(item.minimumFrom),
    maximumFrom: textOrNull(item.maximumFrom),
    maximumChangeFrom: textOrNull(item.maximumChangeFrom),
    command: textOrNull(item.command),
    deadband: numberOrNull(item.deadband),
    increment: numberOrNull(item.increment),
  };
}

function invariantOf(item: Record<string, unknown>): RuleInvariant {
  return {
    id: textOf(item.id),
    expression: textOf(item.expression),
    reason: textOf(item.reason),
    outcomeCode: textOf(item.outcomeCode),
    ...(typeof item.reasonCode === 'string' ? { reasonCode: item.reasonCode } : {}),
  };
}

function groupOf(value: unknown): RuleGroup | undefined {
  if (typeof value !== 'object' || value === null) return undefined;
  const item = value as Record<string, unknown>;
  const members = listOf(item.members)
    .map(recommendationOf)
    .filter((member) => member !== null);
  return {
    members,
    ...(Array.isArray(item.invariants) ? { invariants: listOf(item.invariants).map(invariantOf) } : {}),
  };
}

function parameterOf(item: Record<string, unknown>): RuleParameter {
  const kind = parameterKinds.find((known) => known === item.kind);
  return {
    id: textOf(item.id),
    unit: typeof item.unit === 'string' ? item.unit : null,
    default: numberOrNull(item.default),
    minimum: numberOrNull(item.minimum),
    maximum: numberOrNull(item.maximum),
    assignable: item.assignable === true,
    ...(kind && kind !== 'number' ? { kind } : {}),
    ...(Array.isArray(item.values)
      ? { values: item.values.filter((entry): entry is string => typeof entry === 'string') }
      : {}),
    ...(typeof item.defaultValue === 'string' ? { defaultValue: item.defaultValue } : {}),
    ...(item.optional === true ? { optional: true } : {}),
    ...noteOf(item.note),
  };
}

function alarmOf(value: unknown): RuleAlarm | undefined {
  if (typeof value !== 'object' || value === null) return undefined;
  const item = value as Record<string, unknown>;
  return typeof item.id === 'string' && (item.action === 'set' || item.action === 'clear')
    ? { id: item.id, action: item.action }
    : undefined;
}

const stringsOf = (value: unknown) =>
  Array.isArray(value) ? value.filter((item): item is string => typeof item === 'string') : undefined;

function auditOf(item: Record<string, unknown>): RuleAudit {
  const fail = (typeof item.onFail === 'object' && item.onFail !== null ? item.onFail : {}) as Record<string, unknown>;
  const alarm = alarmOf(fail.alarm);
  const mode = ruleKinds.auditElementMode.find((known) => known === item.mode);
  const form =
    typeof item.check === 'string'
      ? { check: item.check }
      : { elements: stringsOf(item.elements) ?? [], expected: textOf(item.expected), ...(mode ? { mode } : {}) };
  return {
    id: textOf(item.id),
    ...form,
    onFail: {
      outcomeCode: textOf(fail.outcomeCode),
      ...(typeof fail.reasonCode === 'string' ? { reasonCode: fail.reasonCode } : {}),
      ...(typeof fail.reason === 'string' ? { reason: fail.reason } : {}),
      ...(alarm ? { alarm } : {}),
    },
    ...noteOf(item.note),
  };
}

function ruleOf(item: Record<string, unknown>): RuleItem {
  const alarm = alarmOf(item.alarm);
  const group = groupOf(item.group);
  const set =
    typeof item.set === 'object' && item.set !== null && !Array.isArray(item.set)
      ? Object.fromEntries(
          Object.entries(item.set).filter((entry): entry is [string, string] => typeof entry[1] === 'string'),
        )
      : undefined;
  return {
    id: textOf(item.id),
    when: textOf(item.when),
    reason: textOf(item.reason),
    ...(typeof item.reasonCode === 'string' ? { reasonCode: item.reasonCode } : {}),
    outcomeCode: textOf(item.outcomeCode),
    title: textOrNull(item.title),
    recommend: recommendationOf(item.recommend),
    ...(group ? { group } : {}),
    ...(alarm ? { alarm } : {}),
    ...(set ? { set } : {}),
    ...(item.oncePer === 'day' ? { oncePer: 'day' as const } : {}),
    ...(typeof item.decision === 'string' ? { decision: item.decision } : {}),
    ...noteOf(item.note),
  };
}

function columnOf(value: unknown, key: boolean): RuleTableColumn {
  const item = (typeof value === 'object' && value !== null ? value : {}) as Record<string, unknown>;
  const kind = ruleKinds.tableKey.find((known) => known === item.kind);
  return {
    id: textOf(item.id),
    ...(typeof item.unit === 'string' ? { unit: item.unit } : {}),
    ...(kind && (key || kind === 'number') ? { kind } : {}),
  };
}

function tableOf(item: Record<string, unknown>): RuleTable {
  const match = tableMatches.find((known) => known === item.match);
  return {
    id: textOf(item.id),
    keyColumn: columnOf(item.keyColumn, true),
    columns: listOf(item.columns).map((column) => columnOf(column, false)),
    ...(match ? { match } : {}),
    rows: listOf(item.rows).map((row) => ({
      ...(typeof row.key === 'number' ? { key: row.key } : {}),
      ...(typeof row.keyText === 'string' ? { keyText: row.keyText } : {}),
      values: Array.isArray(row.values) ? row.values.filter((value): value is number => typeof value === 'number') : [],
    })),
    ...noteOf(item.note),
  };
}

function decisionOf(item: Record<string, unknown>): RuleDecision {
  return {
    id: textOf(item.id),
    ...(typeof item.title === 'string' ? { title: item.title } : {}),
    ...noteOf(item.note),
  };
}

/** Null when stored text is not a rules definition, so a caller can refuse it rather than save an empty one over it. */
export function parseRules(json: string | null | undefined): RulesModel | null {
  if (!json) return emptyRules;
  try {
    const value = JSON.parse(json) as Record<string, unknown> | null;
    if (typeof value !== 'object' || value === null || Array.isArray(value)) return null;
    const parameters = Array.isArray(value.parameters) ? (value.parameters as Record<string, unknown>[]) : [];
    const constraints = stringsOf(value.constraints);
    const clearAlarms = stringsOf(value.clearAlarms);
    const inputNotes =
      typeof value.inputNotes === 'object' && value.inputNotes !== null && !Array.isArray(value.inputNotes)
        ? Object.fromEntries(
            Object.entries(value.inputNotes).filter((entry): entry is [string, string] => typeof entry[1] === 'string'),
          )
        : undefined;
    const state = Array.isArray(value.state)
      ? listOf(value.state).flatMap((item) => {
          const kind = stateKinds.find((known) => known === item.kind);
          return kind ? [{ name: textOf(item.name), kind, ...noteOf(item.note) }] : [];
        })
      : undefined;
    return {
      parameters: parameters.map(parameterOf),
      calculations: listOf(value.calculations).map((item) => ({
        id: textOf(item.id),
        expression: textOf(item.expression),
        unit: textOrNull(item.unit),
        ...(item.kind === 'bool' ? { kind: 'bool' as const } : {}),
        ...noteOf(item.note),
      })),
      rules: listOf(value.rules).map(ruleOf),
      ...(constraints ? { constraints } : {}),
      ...(Array.isArray(value.audits) ? { audits: listOf(value.audits).map(auditOf) } : {}),
      ...(value.auditMode === 'first' || value.auditMode === 'all' ? { auditMode: value.auditMode } : {}),
      ...(state ? { state } : {}),
      ...(clearAlarms ? { clearAlarms } : {}),
      ...(Array.isArray(value.decisions) ? { decisions: listOf(value.decisions).map(decisionOf) } : {}),
      ...(inputNotes ? { inputNotes } : {}),
      ...(Array.isArray(value.tables) ? { tables: listOf(value.tables).map(tableOf) } : {}),
    };
  } catch {
    return null;
  }
}

/** Nothing authored means nothing to store. */
export function serializeRules(model: RulesModel): string | null {
  if (
    model.parameters.length === 0 &&
    model.calculations.length === 0 &&
    model.rules.length === 0 &&
    !model.audits?.length
  )
    return null;
  return JSON.stringify(model);
}

export function addParameter(model: RulesModel, id: string): RulesModel {
  const parameter: RuleParameter = { id, unit: null, default: null, minimum: null, maximum: null, assignable: false };
  return { ...model, parameters: [...model.parameters, parameter] };
}

export function updateParameter(model: RulesModel, index: number, patch: Partial<RuleParameter>): RulesModel {
  return { ...model, parameters: model.parameters.map((item, at) => (at === index ? { ...item, ...patch } : item)) };
}

export function removeParameter(model: RulesModel, index: number): RulesModel {
  return { ...model, parameters: model.parameters.filter((_, at) => at !== index) };
}

export type ParameterProblem = NameProblem | 'default' | 'range' | 'outside' | 'values';

/** What stops a setting from being saved, by position. Settings that are fine are absent. */
export function parameterProblems(model: RulesModel, takenNames: string[]): Map<number, ParameterProblem> {
  const problems = new Map<number, ParameterProblem>();
  const seen = new Set(takenNames);
  model.parameters.forEach((item, index) => {
    const name = nameProblem(item.id, seen, true);
    if (name) problems.set(index, name);
    else if (item.kind === 'bool') {
      if (item.default !== 0 && item.default !== 1) problems.set(index, 'default');
    } else if (item.kind === 'enum') {
      const values = item.values ?? [];
      if (
        missingFields(parameterFields, item, undefined).includes('values') ||
        values.length > ruleLimits.maximumEnumValues ||
        values.some((value) => value.trim() === '' || value.length > ruleLimits.maximumEnumValueLength) ||
        new Set(values).size !== values.length
      )
        problems.set(index, 'values');
      else if (item.defaultValue !== undefined && !values.includes(item.defaultValue)) problems.set(index, 'default');
    } else if (item.default === null) {
      if (isRequired(parameterFields, 'default', item, undefined)) problems.set(index, 'default');
    } else if (item.minimum !== null && item.maximum !== null && item.minimum > item.maximum)
      problems.set(index, 'range');
    else if (
      (item.minimum !== null && item.default < item.minimum) ||
      (item.maximum !== null && item.default > item.maximum)
    )
      problems.set(index, 'outside');
    seen.add(item.id);
  });
  return problems;
}

/** Switching kind drops what the new kind does not use, so a stale range or value list is never saved. */
export function setParameterKind(model: RulesModel, index: number, kind: ParameterKind): RulesModel {
  const base = { ...model.parameters[index], default: kind === 'number' ? null : 0, minimum: null, maximum: null };
  delete base.kind;
  delete base.values;
  delete base.defaultValue;
  delete base.optional;
  const next: RuleParameter = kind === 'number' ? base : { ...base, kind, ...(kind === 'enum' ? { values: [] } : {}) };
  return { ...model, parameters: model.parameters.map((item, at) => (at === index ? next : item)) };
}

export function addCalculation(model: RulesModel, id: string): RulesModel {
  return { ...model, calculations: [...model.calculations, { id, expression: '', unit: null }] };
}

export function updateCalculation(model: RulesModel, index: number, patch: Partial<RuleCalculation>): RulesModel {
  return {
    ...model,
    calculations: model.calculations.map((item, at) => (at === index ? { ...item, ...patch } : item)),
  };
}

/** A yes or no calculation has no unit, so choosing it drops the unit; a number is the default and writes no kind. */
export function setCalculationKind(model: RulesModel, index: number, kind: CalculationKind): RulesModel {
  return {
    ...model,
    calculations: model.calculations.map((item, at) =>
      at !== index ? item : kind === 'bool' ? { ...item, kind, unit: null } : omit(item, 'kind'),
    ),
  };
}

/** Whether a calculation is a yes or no (a condition) rather than a number. */
export const isCondition = (item: Pick<RuleCalculation, 'kind'>) => item.kind === 'bool';

export function removeCalculation(model: RulesModel, index: number): RulesModel {
  return { ...model, calculations: model.calculations.filter((_, at) => at !== index) };
}

/** A starter pre-fills the shape seen most often in the sample modules, so a new rule never begins fully blank. */
export type RuleStarterId = 'report' | 'hold' | 'setpoint' | 'catchAll';

/**
 * Adds a rule last among the rules of `decision`, or of the first decision when none is named; in a module that makes one
 * decision, last of all.
 */
export function addRule(model: RulesModel, id: string, starter?: RuleStarterId, decision?: string): RulesModel {
  const found = starter ? ruleStarters.find((item) => item.id === starter) : undefined;
  const rule: RuleItem = found
    ? {
        id,
        when: found.when,
        reason: found.reason,
        outcomeCode: found.outcomeCode,
        title: null,
        recommend: found.recommend,
      }
    : { id, when: '', reason: '', outcomeCode: '', title: null, recommend: null };
  const owner = model.decisions ? (decision ?? model.decisions[0]?.id) : undefined;
  return owner === undefined
    ? { ...model, rules: [...model.rules, rule] }
    : placeInDecision(model, { ...rule, decision: owner });
}

/** The module with `rule` placed after the last rule of its decision, so each decision's rules stay together. */
function placeInDecision(model: RulesModel, rule: RuleItem): RulesModel {
  const last = model.rules.reduce((found, item, index) => (item.decision === rule.decision ? index : found), -1);
  const at = last === -1 ? model.rules.length : last + 1;
  return { ...model, rules: [...model.rules.slice(0, at), rule, ...model.rules.slice(at)] };
}

export function updateRule(model: RulesModel, index: number, patch: Partial<RuleItem>): RulesModel {
  return { ...model, rules: model.rules.map((item, at) => (at === index ? { ...item, ...patch } : item)) };
}

export function ruleNameProblem(model: RulesModel, index: number): NameProblem | undefined {
  const others = new Set(model.rules.filter((_, at) => at !== index).map((rule) => rule.id));
  return nameProblem(model.rules[index].id, others, false);
}

export function removeRule(model: RulesModel, index: number): RulesModel {
  return { ...model, rules: model.rules.filter((_, at) => at !== index) };
}

/**
 * Moves a rule one place earlier or later in the order it is tried. In a module that makes several decisions, the place
 * is among the rules of its own decision, since each decision tries only its own rules.
 */
export function moveRule(model: RulesModel, index: number, by: -1 | 1): RulesModel {
  const decision = model.rules[index]?.decision;
  let target = index + by;
  while (model.decisions && target >= 0 && target < model.rules.length && model.rules[target].decision !== decision)
    target += by;
  if (target < 0 || target >= model.rules.length) return model;
  const rules = [...model.rules];
  [rules[index], rules[target]] = [rules[target], rules[index]];
  return { ...model, rules };
}

export type RuleKind = 'group' | 'single' | 'none';

/** What a rule does, from what is already modelled: a group setpoint change, one setpoint change, or neither. */
export function ruleKind(item: RuleItem): RuleKind {
  if (item.group !== undefined) return 'group';
  if (item.recommend !== null) return 'single';
  return 'none';
}

/** Whether a rule's condition always matches once reached, the shape samples use for a final catch-all rule. */
export function isCatchAllRule(item: RuleItem): boolean {
  return item.when.trim() === 'true';
}

export const blankRecommendation: RuleRecommendation = {
  setpoint: '',
  valueExpression: '',
  unit: null,
  currentValue: null,
  minimum: null,
  maximum: null,
  maximumChange: null,
  minimumFrom: null,
  maximumFrom: null,
  maximumChangeFrom: null,
  command: null,
  deadband: null,
  increment: null,
};

interface RuleStarter {
  id: RuleStarterId;
  when: string;
  reason: string;
  outcomeCode: string;
  recommend: RuleRecommendation | null;
}

/** The common rule shapes found across the sample modules: a plain report, a hold that blocks later action, a single
 * setpoint change, and the catch-all last rule that most samples end with. */
export const ruleStarters: RuleStarter[] = [
  {
    id: 'report',
    when: '',
    reason: 'Explain what this value or condition means; nothing changes.',
    outcomeCode: 'REPORT_ONLY',
    recommend: null,
  },
  {
    id: 'hold',
    when: '',
    reason: 'Explain why this run must not act yet, such as missing data.',
    outcomeCode: 'HOLD',
    recommend: null,
  },
  {
    id: 'setpoint',
    when: '',
    reason: 'Explain why the setpoint should change.',
    outcomeCode: 'CHANGE_SETPOINT',
    recommend: blankRecommendation,
  },
  {
    id: 'catchAll',
    when: 'true',
    reason: 'No earlier rule matched; nothing changes.',
    outcomeCode: 'NO_CHANGE',
    recommend: null,
  },
];

export const maxGroupMembers = ruleLimits.maximumGroupMembers;

/** Two blank setpoints, the smallest group the server accepts. */
export const blankGroup = (): RuleGroup => ({ members: [blankRecommendation, blankRecommendation] });

/** An outcome code: upper case letters, digits and underscores, and not one the engine keeps for itself. */
export const outcomeCodeValid = (code: string) =>
  rulePatterns.code.test(code) && !(reservedOutcomeCodes as readonly string[]).includes(code);
export const alarmIdValid = (id: string) => rulePatterns.alarmId.test(id);

export function addAudit(model: RulesModel, id: string): RulesModel {
  const audit: RuleAudit = { id, elements: [], expected: '', onFail: { outcomeCode: '' } };
  return { ...model, audits: [...(model.audits ?? []), audit] };
}

export function updateAudit(model: RulesModel, index: number, patch: Partial<RuleAudit>): RulesModel {
  const item = model.audits?.[index];
  return item ? updateAudits(model, index, { ...item, ...patch }) : model;
}

const updateAudits = (model: RulesModel, index: number, next: RuleAudit): RulesModel => ({
  ...model,
  audits: (model.audits ?? []).map((item, at) => (at === index ? next : item)),
});

/**
 * Writes a check the other way: a formula keeps its name and what happens when it fails and starts blank, and a list
 * of inputs starts with none, so nothing of the old form is left behind.
 */
export function setAuditForm(model: RulesModel, index: number, form: AuditForm): RulesModel {
  const item = model.audits?.[index];
  if (!item || auditFormOf(item) === form) return model;
  // The other form starts empty; the name, what happens on failure and the note stay.
  const kept = { id: item.id, onFail: item.onFail, ...(item.note !== undefined ? { note: item.note } : {}) };
  const next: RuleAudit = form === 'formula' ? { ...kept, check: '' } : { ...kept, elements: [], expected: '' };
  return updateAudits(model, index, next);
}

export function removeAudit(model: RulesModel, index: number): RulesModel {
  const audits = (model.audits ?? []).filter((_, at) => at !== index);
  return audits.length === 0 ? omit(omit(model, 'audits'), 'auditMode') : { ...model, audits };
}

const omit = <T extends object, K extends keyof T>(value: T, key: K): Omit<T, K> => {
  const { [key]: dropped, ...rest } = value;
  void dropped;
  return rest;
};

export function addInvariant(rule: RuleGroup, id: string): RuleGroup {
  return { ...rule, invariants: [...(rule.invariants ?? []), { id, expression: '', reason: '', outcomeCode: '' }] };
}

export function updateInvariant(group: RuleGroup, index: number, patch: Partial<RuleInvariant>): RuleGroup {
  return {
    ...group,
    invariants: (group.invariants ?? []).map((item, at) => (at === index ? { ...item, ...patch } : item)),
  };
}

export function removeInvariant(group: RuleGroup, index: number): RuleGroup {
  const invariants = (group.invariants ?? []).filter((_, at) => at !== index);
  return invariants.length === 0 ? omit(group, 'invariants') : { ...group, invariants };
}

/** Names an invariant or its reason may read: everything a rule reads plus each member's proposed value. */
export const groupNames = (names: string[], group: RuleGroup): string[] => [
  ...names,
  ...group.members.map((member) => member.setpoint).filter((name) => name !== ''),
];

/**
 * Why a member of a group can't take this setpoint name. The group's invariants read each setpoint by name, so it must be
 * a name no input, setting or calculation in `names` has, and no other member of the group.
 */
export function groupSetpointProblem(
  names: readonly string[],
  group: RuleGroup,
  memberIndex: number,
  name: string,
): NameProblem | undefined {
  const others = group.members.flatMap((member, at) =>
    at !== memberIndex && member.setpoint !== '' ? [member.setpoint] : [],
  );
  return nameProblem(name, new Set([...names, ...others]), true);
}

const updateRuleAt = (model: RulesModel, index: number, rule: RuleItem): RulesModel => ({
  ...model,
  rules: model.rules.map((item, at) => (at === index ? rule : item)),
});

/** Declared run state with the kind an expression sees: a true or false state is boolean. */
export function stateKindsOf(model: RulesModel): Map<string, 'number' | 'boolean' | 'text'> {
  return new Map((model.state ?? []).map((item) => [item.name, item.kind === 'bool' ? 'boolean' : item.kind]));
}

export function addState(model: RulesModel, name: string): RulesModel {
  return { ...model, state: [...(model.state ?? []), { name, kind: 'number' }] };
}

export function updateState(model: RulesModel, index: number, patch: Partial<RuleStateItem>): RulesModel {
  return { ...model, state: (model.state ?? []).map((item, at) => (at === index ? { ...item, ...patch } : item)) };
}

/** Removing a state also drops what rules set on it, so a saved definition never names a state that is gone. */
export function removeState(model: RulesModel, index: number): RulesModel {
  const name = model.state?.[index]?.name;
  const state = (model.state ?? []).filter((_, at) => at !== index);
  const rules = model.rules.map((rule) => {
    if (!rule.set || name === undefined || !(name in rule.set)) return rule;
    const remaining = Object.fromEntries(Object.entries(rule.set).filter(([key]) => key !== name));
    return Object.keys(remaining).length === 0 ? omit(rule, 'set') : { ...rule, set: remaining };
  });
  return state.length === 0 ? { ...omit(model, 'state'), rules } : { ...model, state, rules };
}

/** An empty expression means the rule leaves that state as it was. */
export function setRuleState(model: RulesModel, index: number, name: string, expression: string): RulesModel {
  const rule = model.rules[index];
  const set = { ...rule.set, [name]: expression };
  if (expression === '') delete set[name];
  const next = omit(rule, 'set');
  return updateRuleAt(model, index, Object.keys(set).length === 0 ? next : { ...next, set });
}

/** The note of an input, by its name; no note removes it. */
export function setInputNote(model: RulesModel, name: string, note: string | undefined): RulesModel {
  const notes = { ...model.inputNotes };
  if (note === undefined) delete notes[name];
  else notes[name] = note;
  return Object.keys(notes).length === 0 ? omit(model, 'inputNotes') : { ...model, inputNotes: notes };
}

export function setClearAlarms(model: RulesModel, ids: string[]): RulesModel {
  return ids.length === 0 ? omit(model, 'clearAlarms') : { ...model, clearAlarms: ids };
}

/** The rules of one decision, each with its place in the module's rule list; all of them when the module makes one. */
export function rulesOfDecision(model: RulesModel, decision: string | undefined): { rule: RuleItem; index: number }[] {
  return model.rules.flatMap((rule, index) =>
    decision === undefined || rule.decision === decision ? [{ rule, index }] : [],
  );
}

/**
 * Adds a decision. The first one turns a module that makes one decision into one that makes several: the rules it has
 * become the rules of that first decision, so nothing the module did changes until the author adds another.
 */
export function addDecision(model: RulesModel, id: string): RulesModel {
  if (!model.decisions)
    return { ...model, decisions: [{ id }], rules: model.rules.map((rule) => ({ ...rule, decision: id })) };
  return { ...model, decisions: [...model.decisions, { id }] };
}

/** A blank note is no note, so the decision writes none. */
export function setDecisionNote(model: RulesModel, index: number, note: string | undefined): RulesModel {
  const decisions = (model.decisions ?? []).map((item, at) =>
    at !== index ? item : note === undefined ? omit(item, 'note') : { ...item, note },
  );
  return { ...model, decisions };
}

/** An empty title means the decision is shown by its name. */
export function setDecisionTitle(model: RulesModel, index: number, title: string): RulesModel {
  const decisions = (model.decisions ?? []).map((item, at) =>
    at !== index ? item : title.trim() === '' ? omit(item, 'title') : { ...item, title },
  );
  return { ...model, decisions };
}

/** Renames a decision and points its rules at the new name. A name another decision shares is renamed in place only. */
export function renameDecision(model: RulesModel, index: number, to: string): RulesModel {
  const from = model.decisions?.[index]?.id;
  if (from === undefined || from === to) return model;
  const follow = model.decisions!.filter((item) => item.id === from).length === 1;
  return {
    ...model,
    decisions: model.decisions!.map((item, at) => (at === index ? { ...item, id: to } : item)),
    rules: follow
      ? model.rules.map((rule) => (rule.decision === from ? { ...rule, decision: to } : rule))
      : model.rules,
  };
}

/**
 * Whether a decision can be removed: one that has no rules, or the only decision, whose rules then stay as the rules of
 * a module that makes one decision. A decision among several keeps its rules until they are moved or removed.
 */
export function decisionRemovable(model: RulesModel, index: number): boolean {
  const decision = model.decisions?.[index];
  if (!decision) return false;
  return model.decisions!.length === 1 || !model.rules.some((rule) => rule.decision === decision.id);
}

export function removeDecision(model: RulesModel, index: number): RulesModel {
  if (!decisionRemovable(model, index)) return model;
  if (model.decisions!.length === 1)
    return { ...omit(model, 'decisions'), rules: model.rules.map((rule) => omit(rule, 'decision')) };
  return { ...model, decisions: model.decisions!.filter((_, at) => at !== index) };
}

/** Moves a rule to another decision, where it is tried last. */
export function setRuleDecision(model: RulesModel, index: number, decision: string): RulesModel {
  const rule = model.rules[index];
  if (!rule || !model.decisions || rule.decision === decision) return model;
  return placeInDecision({ ...model, rules: model.rules.filter((_, at) => at !== index) }, { ...rule, decision });
}

/** What a rule changes: setpoints it recommends, run state it sets and the alarm it asks for, as the server names them. */
function changesOf(rule: RuleItem): string[] {
  const setpoints = [...(rule.recommend ? [rule.recommend] : []), ...(rule.group?.members ?? [])].map(
    (item) => 'setpoint:' + item.setpoint.trim(),
  );
  return [
    ...setpoints,
    ...Object.keys(rule.set ?? {}).map((name) => 'state:' + name),
    ...(rule.alarm ? ['alarm:' + rule.alarm.id] : []),
  ];
}

/** A setpoint, run state item or alarm that two decisions change. */
export interface DecisionClash {
  kind: 'setpoint' | 'state' | 'alarm';
  name: string;
  /** The decision that changes it first, in rule order. */
  owner: string;
}

/**
 * Rules that change something another decision already changes, by position. Each setpoint, state item and alarm belongs
 * to one decision, so two decisions never pull the same thing two ways in one run; the server refuses such a module.
 */
export function decisionClashes(model: RulesModel): Map<number, DecisionClash> {
  const clashes = new Map<number, DecisionClash>();
  if (!model.decisions) return clashes;
  const owners = new Map<string, string>();
  model.rules.forEach((rule, index) => {
    if (rule.decision === undefined) return;
    for (const change of changesOf(rule)) {
      const owner = owners.get(change);
      if (owner === undefined) owners.set(change, rule.decision);
      else if (owner !== rule.decision && !clashes.has(index)) {
        const [kind, ...name] = change.split(':');
        clashes.set(index, { kind: kind as DecisionClash['kind'], name: name.join(':'), owner });
      }
    }
  });
  return clashes;
}

/** What stops the module's decisions from being saved: their number, names, titles and rule counts, and every rule's. */
function decisionsIncomplete(model: RulesModel): boolean {
  const decisions = model.decisions;
  if (!decisions) {
    return model.rules.some((rule) => rule.decision !== undefined) || model.rules.length > ruleLimits.maximumItems;
  }
  if (decisions.length < 1 || decisions.length > ruleLimits.maximumDecisions) return true;
  if (model.rules.length > ruleLimits.maximumDecisionRules) return true;
  const ids = new Set<string>();
  for (const decision of decisions) {
    if (nameProblem(decision.id, ids, false)) return true;
    ids.add(decision.id);
    if ((decision.title?.length ?? 0) > ruleLimits.maximumTitleLength) return true;
    const count = model.rules.filter((rule) => rule.decision === decision.id).length;
    if (count === 0 || count > ruleLimits.maximumItems) return true;
  }
  return (
    model.rules.some((rule) => rule.decision === undefined || !ids.has(rule.decision)) ||
    decisionClashes(model).size > 0
  );
}

/** Names a calculation or rule may read, in the order they are worked out. */
export function namesBefore(model: RulesModel, inputNames: string[], calculationIndex: number | null): string[] {
  const calculations = model.calculations
    .slice(0, calculationIndex ?? model.calculations.length)
    .map((item) => item.id);
  return [...inputNames, ...model.parameters.map((item) => item.id), ...calculations].filter((name) => name !== '');
}

/**
 * The kind of every name an expression may read that is not a number: yes or no settings and calculations, and enum
 * settings and inputs (`textInputs`), so a formula is checked as it is typed the way the server checks it.
 */
export function nameKinds(model: RulesModel, textInputs: readonly string[] = []): Map<string, 'boolean' | 'text'> {
  const kinds = new Map<string, 'boolean' | 'text'>(textInputs.map((name) => [name, 'text']));
  for (const item of model.parameters) {
    if (item.kind === 'bool') kinds.set(item.id, 'boolean');
    else if (item.kind === 'enum') kinds.set(item.id, 'text');
  }
  for (const item of model.calculations) if (isCondition(item)) kinds.set(item.id, 'boolean');
  return kinds;
}

/**
 * The unit of every number an expression may read that has one: number inputs (`inputUnits`), then number settings, then
 * number calculations, the first declaration of a name winning, the way the server's RulesUnits reads them. Units are
 * labels, so a blank one is none and two are the same only when they are written the same.
 */
export function nameUnits(model: RulesModel, inputUnits: ReadonlyMap<string, string> = new Map()): Map<string, string> {
  const units = new Map<string, string>();
  const declare = (name: string, unit: string | null | undefined) => {
    if (unit && unit.trim() !== '' && !units.has(name)) units.set(name, unit);
  };
  for (const [name, unit] of inputUnits) declare(name, unit);
  for (const item of model.parameters) if ((item.kind ?? 'number') === 'number') declare(item.id, item.unit);
  for (const item of model.calculations) if (!isCondition(item)) declare(item.id, item.unit);
  return units;
}

/** The units an action group's invariants read: the module's, and each member's setpoint in that member's unit. */
export function groupUnits(units: ReadonlyMap<string, string>, group: RuleGroup): Map<string, string> {
  const proposed = new Map(units);
  for (const member of group.members) {
    const setpoint = member.setpoint.trim();
    if (setpoint !== '' && !units.has(setpoint) && member.unit && member.unit.trim() !== '' && !proposed.has(setpoint))
      proposed.set(setpoint, member.unit);
  }
  return proposed;
}

/** A change limit or an ignore-small-moves threshold is measured from the current value, so it must be chosen. */
export function currentValueMissing(recommend: RuleRecommendation): boolean {
  return missingFields(recommendationFields, recommend, { inGroup: false }).includes('currentValue');
}

function recommendationIncomplete(recommend: RuleRecommendation, inGroup: boolean): boolean {
  if (missingFields(recommendationFields, recommend, { inGroup }).length > 0) return true;
  if (recommend.maximumChange != null && recommend.maximumChange <= 0 && !recommend.maximumChangeFrom) return true;
  if (recommend.deadband != null && recommend.deadband <= 0) return true;
  return recommend.increment != null && recommend.increment <= 0;
}

/** Every member needs its current value, so the group can say what to restore. */
function groupIncomplete(group: RuleGroup, names: Set<string>): boolean {
  if (group.members.length < ruleLimits.minimumGroupMembers || group.members.length > maxGroupMembers) return true;
  const setpoints = new Set<string>();
  for (const member of group.members) {
    const setpoint = member.setpoint;
    if (nameProblem(setpoint, names, true)) return true;
    if (setpoints.has(setpoint) || recommendationIncomplete(member, true)) return true;
    setpoints.add(setpoint);
  }
  const ids = new Set<string>();
  for (const item of group.invariants ?? []) {
    if (nameProblem(item.id, ids, false)) return true;
    ids.add(item.id);
    if (missingFields(invariantFields, item, undefined).length > 0 || !outcomeCodeValid(item.outcomeCode)) return true;
  }
  return false;
}

/**
 * What a rule itself still needs: its required fields, a valid outcome, and a complete setpoint change, group and alarm.
 * Its name and its decision are judged against the other rules, in `ruleIncomplete` and `logicProblems`.
 */
function ruleFieldsIncomplete(rule: RuleItem, names: Set<string>): boolean {
  return (
    missingFields(ruleFields, rule, { decisions: false }).some((field) => field !== 'id') ||
    !outcomeCodeValid(rule.outcomeCode) ||
    (rule.recommend !== null && recommendationIncomplete(rule.recommend, false)) ||
    (rule.group !== undefined && groupIncomplete(rule.group, names)) ||
    (rule.alarm !== undefined && !alarmIdValid(rule.alarm.id))
  );
}

/**
 * Whether the rule at `index` stops the logic from being saved: its name, its own fields, and in a module that makes
 * several decisions, the decision it names and what it changes that another decision already does.
 */
export function ruleIncomplete(model: RulesModel, index: number, takenNames: string[]): boolean {
  const rule = model.rules[index];
  if (!rule) return false;
  const names = new Set([
    ...takenNames,
    ...model.parameters.map((item) => item.id),
    ...model.calculations.map((item) => item.id),
  ]);
  const decided = model.decisions
    ? rule.decision === undefined ||
      !model.decisions.some((item) => item.id === rule.decision) ||
      decisionClashes(model).has(index)
    : rule.decision !== undefined;
  return ruleNameProblem(model, index) !== undefined || ruleFieldsIncomplete(rule, names) || decided;
}

/** Why the decision at `index` can't keep its name: not a name, or another decision has it. */
export function decisionNameProblem(model: RulesModel, index: number): NameProblem | undefined {
  const decisions = model.decisions ?? [];
  const others = new Set(decisions.filter((_, at) => at !== index).map((item) => item.id));
  return decisions[index] ? nameProblem(decisions[index].id, others, false) : undefined;
}

/** Which parts of the logic still need work, so each can be marked where the author edits it. */
export function logicProblems(
  model: RulesModel,
  takenNames: string[],
): Record<'calculations' | 'rules' | 'state' | 'audits' | 'tables', boolean> {
  const names = new Set([...takenNames, ...model.parameters.map((item) => item.id)]);
  const problems = { calculations: false, rules: false, state: false, audits: false, tables: false };
  for (const item of model.calculations) {
    if (
      nameProblem(item.id, names, true) ||
      missingFields(calculationFields, item, undefined).length > 0 ||
      (isCondition(item) && item.unit !== null)
    )
      problems.calculations = true;
    names.add(item.id);
  }
  const ruleIds = new Set<string>();
  for (const rule of model.rules) {
    if (nameProblem(rule.id, ruleIds, false)) problems.rules = true;
    ruleIds.add(rule.id);
    if (ruleFieldsIncomplete(rule, names)) problems.rules = true;
  }
  if (decisionsIncomplete(model)) problems.rules = true;
  const stateNames = new Set<string>();
  for (const item of model.state ?? []) {
    if (nameProblem(item.name, names, true) || stateNames.has(item.name)) problems.state = true;
    stateNames.add(item.name);
  }
  const auditIds = new Set<string>();
  for (const audit of model.audits ?? []) {
    if (nameProblem(audit.id, auditIds, false)) problems.audits = true;
    auditIds.add(audit.id);
    if (missingFields(auditFields, audit, undefined).length > 0 || !outcomeCodeValid(audit.onFail.outcomeCode))
      problems.audits = true;
    if (audit.onFail.alarm && !alarmIdValid(audit.onFail.alarm.id)) problems.audits = true;
  }
  if (
    new Set(model.clearAlarms ?? []).size !== (model.clearAlarms ?? []).length ||
    (model.clearAlarms ?? []).some((id) => !alarmIdValid(id))
  )
    problems.state = true;
  if (tableProblems(model, takenNames).size > 0) problems.tables = true;
  return problems;
}

/** What is missing before the logic can be saved. The server checks the expressions themselves. */
export function logicIncomplete(model: RulesModel, takenNames: string[]): boolean {
  return Object.values(logicProblems(model, takenNames)).some(Boolean);
}

/** A new table: keyed by a number, with one value column and one row to fill in. */
export function addTable(model: RulesModel, id: string): RulesModel {
  const table: RuleTable = {
    id,
    keyColumn: { id: 'Key' },
    columns: [{ id: 'Value' }],
    rows: [{ key: 0, values: [0] }],
  };
  return { ...model, tables: [...(model.tables ?? []), table] };
}

export function updateTable(model: RulesModel, index: number, patch: Partial<RuleTable>): RulesModel {
  return { ...model, tables: (model.tables ?? []).map((item, at) => (at === index ? { ...item, ...patch } : item)) };
}

export function removeTable(model: RulesModel, index: number): RulesModel {
  const tables = (model.tables ?? []).filter((_, at) => at !== index);
  return tables.length === 0 ? omit(model, 'tables') : { ...model, tables };
}

/** Whether a table is keyed by text rather than by a number. */
export const tableKeyedByText = (table: RuleTable) => table.keyColumn.kind === 'text';

/**
 * Switches what a table is keyed by. Every row keeps its place: a number key becomes its text and a text key the number it
 * spells, or none. A text key matches exactly, so the match goes back to exact.
 */
export function setTableKeyKind(table: RuleTable, kind: TableKeyKind): RuleTable {
  if ((kind === 'text') === tableKeyedByText(table)) return table;
  const keyColumn: RuleTableColumn =
    kind === 'text' ? { id: table.keyColumn.id, kind: 'text' } : omit({ ...table.keyColumn }, 'kind');
  const rows = table.rows.map((row) => {
    const values = row.values;
    if (kind === 'text') return { keyText: row.key === undefined ? '' : String(row.key), values };
    const number = Number(row.keyText);
    return row.keyText !== undefined && row.keyText.trim() !== '' && Number.isFinite(number)
      ? { key: number, values }
      : { values };
  });
  return { ...omit(table, 'match'), keyColumn, rows };
}

/** Adds a value column at the end, with a value of 0 in every row. */
export function addTableColumn(table: RuleTable, id: string): RuleTable {
  return {
    ...table,
    columns: [...table.columns, { id }],
    rows: table.rows.map((row) => ({ ...row, values: [...row.values, 0] })),
  };
}

/** Removes a value column and its value from every row. */
export function removeTableColumn(table: RuleTable, column: number): RuleTable {
  return {
    ...table,
    columns: table.columns.filter((_, at) => at !== column),
    rows: table.rows.map((row) => ({ ...row, values: row.values.filter((_, at) => at !== column) })),
  };
}

/** Adds a row after the last, keyed one past the last number key, or blank for text keys. */
export function addTableRow(table: RuleTable): RuleTable {
  const values = table.columns.map(() => 0);
  const last = table.rows.at(-1)?.key;
  const row: RuleTableRow = tableKeyedByText(table) ? { keyText: '', values } : { key: (last ?? -1) + 1, values };
  return { ...table, rows: [...table.rows, row] };
}

export function updateTableRow(table: RuleTable, index: number, row: RuleTableRow): RuleTable {
  return { ...table, rows: table.rows.map((item, at) => (at === index ? row : item)) };
}

export function removeTableRow(table: RuleTable, index: number): RuleTable {
  return { ...table, rows: table.rows.filter((_, at) => at !== index) };
}

/** Where pasted rows could not be read, by line from 1; empty when every line was read. */
export interface PastedRows {
  rows: RuleTableRow[];
  unread: number[];
}

/**
 * Rows pasted from a spreadsheet or typed one to a line: the key, then one value for each column, separated by tabs,
 * commas or semicolons. A first line that is not a row, such as a header, is passed over. A line with the wrong number
 * of values, or a value that is no number, is not read.
 */
export function readPastedRows(table: RuleTable, text: string): PastedRows {
  const rows: RuleTableRow[] = [];
  const unread: number[] = [];
  const textKeys = tableKeyedByText(table);
  const number = (cell: string) => {
    const trimmed = cell.trim();
    return /^[-+]?(\d+\.?\d*|\.\d+)([eE][-+]?\d+)?$/.test(trimmed) ? Number(trimmed) : null;
  };
  text.split(/\r?\n/).forEach((line, at) => {
    if (line.trim() === '') return;
    const cells = line.split(line.includes('\t') ? '\t' : /[;,]/);
    const values = cells.slice(1).map(number);
    const key = textKeys ? cells[0].trim() : number(cells[0]);
    const read =
      cells.length === table.columns.length + 1 &&
      key !== null &&
      key !== '' &&
      values.every((value): value is number => value !== null);
    if (read)
      rows.push(
        textKeys
          ? { keyText: key as string, values: values as number[] }
          : { key: key as number, values: values as number[] },
      );
    else if (!(at === 0 && rows.length === 0)) unread.push(at + 1);
  });
  return { rows, unread };
}

export type TableProblem = NameProblem | 'columns' | 'rows' | 'keys' | 'values' | 'match';

/**
 * What stops a table from being saved, by position, as the server's checks judge it: its name, its columns (one to eight,
 * named once in the table), its match (a text key matches exactly), its rows (one to 128, each with its key and one
 * value for each column) and its keys (numbers rising from row to row, or text used once). Tables that are fine are absent.
 */
export function tableProblems(model: RulesModel, takenNames: string[]): Map<number, TableProblem> {
  const problems = new Map<number, TableProblem>();
  const taken = new Set([
    ...takenNames,
    ...model.parameters.map((item) => item.id),
    ...model.calculations.map((item) => item.id),
    ...(model.state ?? []).map((item) => item.name),
  ]);
  (model.tables ?? []).forEach((table, index) => {
    const name = nameProblem(table.id, taken, true);
    taken.add(table.id);
    if (name) return problems.set(index, name);
    if (missingFields(tableFields, table, undefined).length > 0) return problems.set(index, 'columns');
    const columns = new Set<string>();
    for (const column of [table.keyColumn, ...table.columns]) {
      if (!identifier.test(column.id) || reservedNames.has(column.id.toLowerCase()) || columns.has(column.id))
        return problems.set(index, 'columns');
      columns.add(column.id);
    }
    if (table.columns.length < 1 || table.columns.length > ruleLimits.maximumTableColumns)
      return problems.set(index, 'columns');
    const text = tableKeyedByText(table);
    if (text && (table.match ?? 'exact') !== 'exact') return problems.set(index, 'match');
    if (table.rows.length < 1 || table.rows.length > ruleLimits.maximumTableRows) return problems.set(index, 'rows');
    if (
      table.rows.some(
        (row) => row.values.length !== table.columns.length || row.values.some((value) => !Number.isFinite(value)),
      )
    )
      return problems.set(index, 'values');
    const texts = new Set<string>();
    let last: number | null = null;
    for (const row of table.rows) {
      if (text) {
        const key = row.keyText ?? '';
        if (
          row.key !== undefined ||
          key.trim() === '' ||
          key.length > ruleLimits.maximumEnumValueLength ||
          texts.has(key)
        )
          return problems.set(index, 'keys');
        texts.add(key);
      } else {
        if (
          row.keyText !== undefined ||
          row.key === undefined ||
          !Number.isFinite(row.key) ||
          (last !== null && row.key <= last)
        )
          return problems.set(index, 'keys');
        last = row.key;
      }
    }
    return undefined;
  });
  return problems;
}

/** The module's tables as a formula reads them, by name, with the units of their key and value columns. */
export function expressionTables(model: RulesModel): Map<string, ExpressionTable> {
  const unitOf = (column: RuleTableColumn) => (column.unit && column.unit.trim() !== '' ? column.unit : null);
  return new Map(
    (model.tables ?? []).map((table) => [
      table.id,
      {
        columns: table.columns.map((column) => column.id),
        textKeys: tableKeyedByText(table),
        keyUnit: tableKeyedByText(table) ? null : unitOf(table.keyColumn),
        units: new Map(table.columns.flatMap((column) => (unitOf(column) ? [[column.id, unitOf(column)!]] : []))),
      },
    ]),
  );
}
