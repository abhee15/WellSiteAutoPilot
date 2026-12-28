// Where a module reads each of its names, and how a rename follows them. The expression names come from the same
// tokens the server's RuleExpressionParser reads (see tokenize in expressionCheck.ts); the shared cases in
// tests/fixtures/rules-expression-names.json hold the two sides to the same answer.
import { tokenize, type Token } from './expressionCheck';
import { inputsWindowedBy, renameWindowSetting } from './contractManifest';
import { addDecision, decisionsOutcome, removeDecision, renameDecision, setCalculationKind } from './rulesModel';
import type { CalculationKind } from './rulesModel';
import { groupSetpointProblem } from './rulesModel';
import type { RuleAudit, RuleGroup, RuleItem, RuleRecommendation, RulesModel } from './rulesModel';
import type { Scenario } from './AuthoringTests';
import type { DecisionExpectation } from './ScenarioChecks';

/**
 * A name an expression reads and where: a run state when it is the whole argument of previous or hasPrevious, a table
 * when it is the first argument of lookup or inTable.
 */
export interface ExpressionName {
  name: string;
  start: number;
  end: number;
  state: boolean;
  table: boolean;
}

/** A column of a table that a lookup names, and where; a column is no name of the module, only of its table. */
export interface ColumnName {
  table: string;
  column: string;
  start: number;
  end: number;
}

/**
 * A placeholder in a reason, by the position of the name inside the braces: {Name} for a value, or {previous(Name)} for
 * the value a run state kept from the last run, which is a state read.
 */
export interface TemplateName {
  name: string;
  start: number;
  end: number;
  state: boolean;
}

const keywords = new Set(['true', 'false', 'and', 'or', 'not']);
const stateFunctions = new Set(['previous', 'hasprevious']);
const tableFunctions = new Set(['lookup', 'intable']);
const isSymbol = (token: Token | undefined, symbol: string) => token?.type === 'symbol' && token.text === symbol;

/**
 * The token index of the one name that is a call's whole first argument, however bracketed, which the server reads as
 * the state item. An argument that is anything else, such as a sum, names no state. A call still being typed counts up
 * to the end of the text.
 */
function soleName(tokens: Token[], from: number): number | null {
  let depth = 0;
  const names: number[] = [];
  let other = false;
  for (let index = from; index < tokens.length; index++) {
    const token = tokens[index];
    if (token.type === 'end') break;
    if (isSymbol(token, '(')) depth++;
    else if (isSymbol(token, ')')) {
      if (depth === 0) break;
      depth--;
    } else if (isSymbol(token, ',') && depth === 0) break;
    else if (token.type === 'name') names.push(index);
    else other = true;
  }
  return names.length === 1 && !other ? names[0] : null;
}

/** The token index where the argument after the next top-level comma starts, or null when the call ends first. */
function nextArgument(tokens: Token[], from: number): number | null {
  let depth = 0;
  for (let index = from; index < tokens.length; index++) {
    const token = tokens[index];
    if (token.type === 'end') return null;
    if (isSymbol(token, '(')) depth++;
    else if (isSymbol(token, ')')) {
      if (depth === 0) return null;
      depth--;
    } else if (isSymbol(token, ',') && depth === 0) return index + 1;
  }
  return null;
}

/** The token indexes of the run states, tables and lookup columns an expression names by its calls. */
function calledNames(tokens: Token[]): { states: Set<number>; tables: Set<number>; columns: Map<number, number> } {
  const states = new Set<number>();
  const tables = new Set<number>();
  const columns = new Map<number, number>();
  tokens.forEach((token, index) => {
    if (token.type !== 'name' || !isSymbol(tokens[index + 1], '(')) return;
    const fn = token.text.toLowerCase();
    if (!stateFunctions.has(fn) && !tableFunctions.has(fn)) return;
    const argument = soleName(tokens, index + 2);
    if (stateFunctions.has(fn)) {
      if (argument !== null) states.add(argument);
      return;
    }
    if (argument !== null) tables.add(argument);
    if (fn !== 'lookup') return;
    const second = nextArgument(tokens, index + 2);
    const column = second === null ? null : soleName(tokens, second);
    if (column !== null) columns.set(column, argument ?? -1);
  });
  return { states, tables, columns };
}

/**
 * Every name an expression reads, in order. Keywords and function names are not names, text in quotes is a value, and
 * the column a lookup names belongs to its table, not to the module.
 */
export function expressionNames(expression: string): ExpressionName[] {
  const tokens = tokenize(expression, true);
  const { states, tables, columns } = calledNames(tokens);
  return tokens.flatMap((token, index) =>
    token.type !== 'name' ||
    keywords.has(token.text.toLowerCase()) ||
    isSymbol(tokens[index + 1], '(') ||
    columns.has(index)
      ? []
      : [
          {
            name: token.text,
            start: token.position,
            end: token.position + token.text.length,
            state: states.has(index),
            table: tables.has(index),
          },
        ],
  );
}

/** Every column a lookup in the expression names, with the table it names beside it. */
export function columnNames(expression: string): ColumnName[] {
  const tokens = tokenize(expression, true);
  const { columns } = calledNames(tokens);
  return [...columns].flatMap(([column, table]) =>
    table < 0
      ? []
      : [
          {
            table: tokens[table].text,
            column: tokens[column].text,
            start: tokens[column].position,
            end: tokens[column].position + tokens[column].text.length,
          },
        ],
  );
}

const placeholderName = /^[A-Za-z][A-Za-z0-9_]*$/;
// "previous" in any case of its ASCII letters, as the server reads it; non-ASCII letters never fold to ASCII under /i.
const previousPlaceholder = /^(previous\()([A-Za-z][A-Za-z0-9_]*)\)$/i;

/**
 * Every placeholder a reason writes, as the server's RuleTemplate reads it: {Name}, and {previous(Name)} as a state read.
 * {{ and }} are braces, not placeholders.
 */
export function templateNames(template: string): TemplateName[] {
  const found: TemplateName[] = [];
  for (let index = 0; index < template.length; index++) {
    const c = template[index];
    if ((c === '{' || c === '}') && template[index + 1] === c) {
      index++;
      continue;
    }
    if (c !== '{') continue;
    const end = template.indexOf('}', index + 1);
    if (end < 0) break;
    const text = template.slice(index + 1, end);
    const previous = previousPlaceholder.exec(text);
    if (placeholderName.test(text)) found.push({ name: text, start: index + 1, end, state: false });
    else if (previous) {
      const start = index + 1 + previous[1].length;
      found.push({ name: previous[2], start, end: start + previous[2].length, state: true });
    }
    index = end;
  }
  return found;
}

/** Replaces the given ranges of a text, which must not overlap. */
function replaceRanges(text: string, ranges: { start: number; end: number }[], to: string): string {
  return [...ranges]
    .sort((a, b) => b.start - a.start)
    .reduce((result, range) => result.slice(0, range.start) + to + result.slice(range.end), text);
}

/** The items a module names and other parts read by that name. */
export type NamedItemKind = 'input' | 'setting' | 'calculation' | 'state' | 'table';

/**
 * Where a name is looked for: inputs, settings and calculations share one namespace in expressions, run state is read
 * through previous, and a table through lookup and inTable.
 */
type Namespace = 'value' | 'state' | 'table';

const namespaceOf = (kind: NamedItemKind): Namespace =>
  kind === 'state' ? 'state' : kind === 'table' ? 'table' : 'value';

const namespaceOfName = (item: ExpressionName): Namespace => (item.state ? 'state' : item.table ? 'table' : 'value');

/** A part of the module that reads a name. */
export type UsePlace =
  | { kind: 'calculation' | 'rule' | 'audit' | 'input' | 'scenario'; name: string }
  | { kind: 'constraint'; number: number };

/** How a piece of text reads names: an expression, a reason with {Name} placeholders, or a whole field that is one name. */
type TextRole = 'expression' | 'template' | 'valueName' | 'stateName';

/** Called for each piece of text in a definition that can read a name; returns the text to keep. */
type Visit = (text: string, role: TextRole, place: UsePlace) => string;

const visitText = <T extends string | null | undefined>(value: T, role: TextRole, place: UsePlace, visit: Visit): T =>
  (typeof value === 'string' && value !== '' ? visit(value, role, place) : value) as T;

function visitRecommendation(item: RuleRecommendation, place: UsePlace, visit: Visit): RuleRecommendation {
  return {
    ...item,
    valueExpression: visit(item.valueExpression, 'expression', place),
    currentValue: visitText(item.currentValue, 'valueName', place, visit),
    minimumFrom: visitText(item.minimumFrom, 'valueName', place, visit),
    maximumFrom: visitText(item.maximumFrom, 'valueName', place, visit),
    maximumChangeFrom: visitText(item.maximumChangeFrom, 'valueName', place, visit),
  };
}

function visitGroup(group: RuleGroup, place: UsePlace, visit: Visit): RuleGroup {
  return {
    ...group,
    members: group.members.map((member) => visitRecommendation(member, place, visit)),
    ...(group.invariants
      ? {
          invariants: group.invariants.map((invariant) => ({
            ...invariant,
            expression: visit(invariant.expression, 'expression', place),
            reason: visit(invariant.reason, 'template', place),
          })),
        }
      : {}),
  };
}

function visitRule(rule: RuleItem, visit: Visit): RuleItem {
  const place: UsePlace = { kind: 'rule', name: rule.id };
  const next: RuleItem = {
    ...rule,
    when: visit(rule.when, 'expression', place),
    reason: visit(rule.reason, 'template', place),
    recommend: rule.recommend ? visitRecommendation(rule.recommend, place, visit) : rule.recommend,
  };
  if (rule.group) next.group = visitGroup(rule.group, place, visit);
  if (rule.set)
    next.set = Object.fromEntries(
      Object.entries(rule.set).map(([name, expression]) => [
        visit(name, 'stateName', place),
        visit(expression, 'expression', place),
      ]),
    );
  return next;
}

function visitAudit(audit: RuleAudit, visit: Visit): RuleAudit {
  const place: UsePlace = { kind: 'audit', name: audit.id };
  return {
    ...audit,
    ...(audit.elements ? { elements: audit.elements.map((element) => visit(element, 'valueName', place)) } : {}),
    ...(audit.check !== undefined ? { check: visit(audit.check, 'expression', place) } : {}),
    onFail:
      audit.onFail.reason === undefined
        ? audit.onFail
        : { ...audit.onFail, reason: visit(audit.onFail.reason, 'template', place) },
  };
}

/** Walks every piece of text in the logic that can read a name, in the order a reader meets them. */
function visitRules(model: RulesModel, visit: Visit): RulesModel {
  const next: RulesModel = {
    ...model,
    calculations: model.calculations.map((item) => ({
      ...item,
      expression: visit(item.expression, 'expression', { kind: 'calculation', name: item.id }),
    })),
    rules: model.rules.map((rule) => visitRule(rule, visit)),
  };
  if (model.constraints)
    next.constraints = model.constraints.map((item, index) =>
      visit(item, 'expression', { kind: 'constraint', number: index + 1 }),
    );
  if (model.audits) next.audits = model.audits.map((audit) => visitAudit(audit, visit));
  return next;
}

/** The ranges of a text that read this name in this namespace. */
function rangesOf(text: string, role: TextRole, name: string, space: Namespace): { start: number; end: number }[] {
  switch (role) {
    case 'expression':
      return expressionNames(text).filter((item) => item.name === name && namespaceOfName(item) === space);
    case 'template':
      return space === 'table'
        ? []
        : templateNames(text).filter((item) => item.name === name && (item.state ? 'state' : 'value') === space);
    case 'valueName':
      return space === 'value' && text === name ? [{ start: 0, end: text.length }] : [];
    case 'stateName':
      return space === 'state' && text === name ? [{ start: 0, end: text.length }] : [];
  }
}

const samePlace = (a: UsePlace, b: UsePlace) =>
  a.kind === b.kind &&
  (a.kind === 'constraint' ? a.number === (b as typeof a).number : a.name === (b as typeof a).name);

/** What a module holds that can read a name: its logic, and optionally its input list and its scenarios. */
export interface NamedContent {
  rules: RulesModel;
  manifest?: string;
  scenarios?: Scenario[];
}

/**
 * Every part of the module that reads this item, each once. An item in this list can't be removed without breaking
 * what reads it. A scenario's recorded value is not a use, since removing the item removes the value too; a scenario
 * that checks a calculation's or a state's result is.
 */
export function usesOf(content: NamedContent, kind: NamedItemKind, name: string): UsePlace[] {
  const found: UsePlace[] = [];
  const add = (place: UsePlace) => {
    if (!found.some((item) => samePlace(item, place))) found.push(place);
  };
  visitRules(content.rules, (text, role, place) => {
    if (rangesOf(text, role, name, namespaceOf(kind)).length > 0) add(place);
    return text;
  });
  if (kind === 'setting' && content.manifest)
    for (const input of inputsWindowedBy(content.manifest, name)) add({ kind: 'input', name: input });
  for (const scenario of content.scenarios ?? []) {
    const checks =
      kind === 'calculation'
        ? { ...scenario.expectedCalculations, ...scenario.expectedConditions }
        : kind === 'state'
          ? scenario.expectedState
          : undefined;
    if (checks && name in checks) add({ kind: 'scenario', name: scenario.name });
  }
  return found;
}

/** One name a part of the logic reads, or a run state a rule writes. */
export interface LogicRead {
  place: UsePlace;
  name: string;
  /** The name is a run state: read through previous or hasPrevious, or written by a rule's state update. */
  state: boolean;
  writes: boolean;
  /** The name is a table, read through lookup or inTable. */
  table?: boolean;
}

/**
 * Every name each part of the logic reads, and each run state a rule writes, in the order a reader meets them, each once
 * per place. It walks the same text a rename and the remove guard walk, so a drawing of the logic shows exactly the reads
 * they follow. A reason's placeholders count as reads; a name the module doesn't hold is left for the caller to drop.
 */
export function logicReads(model: RulesModel): LogicRead[] {
  const found: LogicRead[] = [];
  const add = (read: LogicRead) => {
    if (
      !found.some(
        (item) =>
          samePlace(item.place, read.place) &&
          item.name === read.name &&
          item.state === read.state &&
          item.writes === read.writes &&
          !!item.table === !!read.table,
      )
    )
      found.push(read);
  };
  visitRules(model, (text, role, place) => {
    switch (role) {
      case 'expression':
        for (const item of expressionNames(text))
          add({ place, name: item.name, state: item.state, writes: false, ...(item.table ? { table: true } : {}) });
        break;
      case 'template':
        for (const item of templateNames(text)) add({ place, name: item.name, state: item.state, writes: false });
        break;
      case 'valueName':
        add({ place, name: text, state: false, writes: false });
        break;
      case 'stateName':
        add({ place, name: text, state: true, writes: true });
        break;
    }
    return text;
  });
  return found;
}

/** The logic with every read of `from` in this namespace pointed at `to`. The item itself keeps its name. */
export function renameReads(model: RulesModel, kind: NamedItemKind, from: string, to: string): RulesModel {
  return visitRules(model, (text, role) => replaceRanges(text, rangesOf(text, role, from, namespaceOf(kind)), to));
}

/**
 * Renames the table at `index` and every lookup and inTable that reads it. When another table or value shares the old
 * name, which the module can't save, only the table itself is renamed.
 */
export function renameTable(model: RulesModel, inputNames: string[], index: number, to: string): RulesModel {
  const tables = model.tables ?? [];
  const from = tables[index]?.id;
  if (from === undefined || from === to) return model;
  const shared =
    tables.filter((item) => item.id === from).length > 1 || declared(model, inputNames, 'setting', from) > 0;
  const read = shared ? model : renameReads(model, 'table', from, to);
  return { ...read, tables: renameAt(read.tables ?? [], index, (item) => ({ ...item, id: to })) };
}

/** Renames a value column of a table and every lookup that names it. */
export function renameTableColumn(model: RulesModel, tableIndex: number, columnIndex: number, to: string): RulesModel {
  const table = model.tables?.[tableIndex];
  const from = table?.columns[columnIndex]?.id;
  if (!table || from === undefined || from === to) return model;
  const read = visitRules(model, (text, role) =>
    role === 'expression'
      ? replaceRanges(
          text,
          columnNames(text).filter((item) => item.table === table.id && item.column === from),
          to,
        )
      : text,
  );
  return {
    ...read,
    tables: renameAt(read.tables ?? [], tableIndex, (item) => ({
      ...item,
      columns: renameAt(item.columns, columnIndex, (column) => ({ ...column, id: to })),
    })),
  };
}

/** The lookups that read a value column of a table, so it can't be removed while any do. */
export function columnUses(model: RulesModel, table: string, column: string): UsePlace[] {
  const found: UsePlace[] = [];
  visitRules(model, (text, role, place) => {
    if (
      role === 'expression' &&
      columnNames(text).some((item) => item.table === table && item.column === column) &&
      !found.some((item) => samePlace(item, place))
    )
      found.push(place);
    return text;
  });
  return found;
}

/** The items an author renames in place, each at its position in its own list. */
export type RenameKind = 'setting' | 'calculation' | 'state' | 'rule' | 'decision';

const renameAt = <T>(list: T[], index: number, rename: (item: T) => T) =>
  list.map((item, at) => (at === index ? rename(item) : item));

/** How many items of the module answer to this name where the kind's reads look for it. */
function declared(model: RulesModel, inputNames: string[], kind: RenameKind, name: string): number {
  const names =
    kind === 'decision'
      ? (model.decisions ?? []).map((item) => item.id)
      : kind === 'rule'
        ? model.rules.map((item) => item.id)
        : kind === 'state'
          ? (model.state ?? []).map((item) => item.name)
          : [...inputNames, ...model.parameters.map((item) => item.id), ...model.calculations.map((item) => item.id)];
  return names.filter((item) => item === name).length;
}

/**
 * Renames the item at `index` of its list and everything that reads it: the logic, the input windows read from a
 * setting, and the scenarios' recorded values and checks. When another item shares the old name, which the module can't
 * save, nothing can tell whose reads are whose, so only the item itself is renamed.
 */
export function renameEverywhere(
  content: NamedContent,
  inputNames: string[],
  kind: RenameKind,
  index: number,
  to: string,
): NamedContent {
  const { rules } = content;
  const from =
    kind === 'setting'
      ? rules.parameters[index]?.id
      : kind === 'calculation'
        ? rules.calculations[index]?.id
        : kind === 'state'
          ? rules.state?.[index]?.name
          : kind === 'decision'
            ? rules.decisions?.[index]?.id
            : rules.rules[index]?.id;
  if (from === undefined || from === to) return content;
  const follow = declared(rules, inputNames, kind, from) === 1;
  if (kind === 'decision')
    return {
      ...content,
      rules: renameDecision(rules, index, to),
      ...(content.scenarios !== undefined
        ? { scenarios: follow ? renameInScenarios(content.scenarios, kind, from, to) : content.scenarios }
        : {}),
    };
  const read = follow && kind !== 'rule' ? renameReads(rules, kind, from, to) : rules;
  const next: RulesModel =
    kind === 'setting'
      ? { ...read, parameters: renameAt(read.parameters, index, (item) => ({ ...item, id: to })) }
      : kind === 'calculation'
        ? { ...read, calculations: renameAt(read.calculations, index, (item) => ({ ...item, id: to })) }
        : kind === 'state'
          ? { ...read, state: renameAt(read.state ?? [], index, (item) => ({ ...item, name: to })) }
          : { ...read, rules: renameAt(read.rules, index, (item) => ({ ...item, id: to })) };
  return {
    rules: next,
    ...(content.manifest !== undefined
      ? { manifest: follow ? renameInManifest(content.manifest, kind, from, to) : content.manifest }
      : {}),
    ...(content.scenarios !== undefined
      ? { scenarios: follow ? renameInScenarios(content.scenarios, kind, from, to) : content.scenarios }
      : {}),
  };
}

/** The input list with every history window read from a renamed setting following it. */
export function renameInManifest(
  manifest: string,
  kind: NamedItemKind | 'rule' | 'decision',
  from: string,
  to: string,
): string {
  return kind === 'setting' ? renameWindowSetting(manifest, from, to) : manifest;
}

const renameKey = <T>(record: Record<string, T> | undefined, from: string, to: string) =>
  record && from in record
    ? Object.fromEntries(Object.entries(record).map(([key, value]) => [key === from ? to : key, value]))
    : record;

const renamePairs = <T extends { name: string }>(pairs: T[] | undefined, from: string, to: string) =>
  pairs?.map((pair) => (pair.name === from ? { ...pair, name: to } : pair));

/** Where the run state of a rule that runs once per day is kept between runs, as the server names it. */
export const oncePerKey = (ruleId: string) => 'oncePer:' + ruleId;

/** The scenarios with their recorded values and checks for a renamed item, or rule, under its new name. */
export function renameInScenarios(
  scenarios: Scenario[],
  kind: NamedItemKind | 'rule' | 'decision',
  from: string,
  to: string,
): Scenario[] {
  return scenarios.map((scenario) => {
    switch (kind) {
      case 'decision':
        return scenario.expectedDecisions
          ? { ...scenario, expectedDecisions: renameKey(scenario.expectedDecisions, from, to) }
          : scenario;
      case 'input':
        return {
          ...scenario,
          values: renamePairs(scenario.values, from, to) ?? scenario.values,
          ...(scenario.textValues ? { textValues: renamePairs(scenario.textValues, from, to) } : {}),
        };
      case 'setting':
        return {
          ...scenario,
          settings: renamePairs(scenario.settings, from, to) ?? scenario.settings,
          ...(scenario.textSettings ? { textSettings: renamePairs(scenario.textSettings, from, to) } : {}),
        };
      case 'calculation':
        return {
          ...scenario,
          ...(scenario.expectedCalculations
            ? { expectedCalculations: renameKey(scenario.expectedCalculations, from, to) }
            : {}),
          ...(scenario.expectedConditions
            ? { expectedConditions: renameKey(scenario.expectedConditions, from, to) }
            : {}),
        };
      case 'table':
        return scenario;
      case 'state':
      case 'rule': {
        const [old, now] = kind === 'rule' ? [oncePerKey(from), oncePerKey(to)] : [from, to];
        return {
          ...scenario,
          ...(scenario.previousState ? { previousState: renameKey(scenario.previousState, old, now) } : {}),
          ...(scenario.expectedState ? { expectedState: renameKey(scenario.expectedState, old, now) } : {}),
        };
      }
    }
  });
}

/** A record without one key; none at all once nothing is left, which is how a scenario says it has none. */
function dropKey<T>(record: Record<string, T> | undefined, name: string): Record<string, T> | undefined {
  if (!record || !(name in record)) return record;
  const rest = Object.entries(record).filter(([key]) => key !== name);
  return rest.length === 0 ? undefined : Object.fromEntries(rest);
}

const dropPairs = <T extends { name: string }>(pairs: T[] | undefined, name: string) =>
  pairs?.filter((pair) => pair.name !== name);

/**
 * The scenarios without the values they recorded for a removed item, so Run all still gives a value for each input and
 * setting the module has, and no others. Checks on an item are uses and stop its removal, so none are dropped here.
 */
export function forgetInScenarios(
  scenarios: Scenario[],
  kind: NamedItemKind | 'rule' | 'decision',
  name: string,
): Scenario[] {
  return scenarios.map((scenario) => {
    switch (kind) {
      case 'decision': {
        if (!scenario.expectedDecisions || !(name in scenario.expectedDecisions)) return scenario;
        const { expectedDecisions, ...rest } = scenario;
        const left = dropKey(expectedDecisions, name);
        return left ? { ...rest, expectedDecisions: left } : rest;
      }
      case 'input':
        return {
          ...scenario,
          values: dropPairs(scenario.values, name) ?? scenario.values,
          ...(scenario.textValues ? { textValues: dropPairs(scenario.textValues, name) } : {}),
        };
      case 'setting':
        return {
          ...scenario,
          settings: dropPairs(scenario.settings, name) ?? scenario.settings,
          ...(scenario.textSettings ? { textSettings: dropPairs(scenario.textSettings, name) } : {}),
        };
      case 'state':
      case 'rule': {
        const key = kind === 'rule' ? oncePerKey(name) : name;
        if (!scenario.previousState || !(key in scenario.previousState)) return scenario;
        const { previousState, ...rest } = scenario;
        const left = dropKey(previousState, key);
        return left ? { ...rest, previousState: left } : rest;
      }
      case 'calculation':
      case 'table':
        return scenario;
    }
  });
}

/** Every setpoint the logic proposes, in single changes and groups alike. */
const setpointsOf = (model: RulesModel) =>
  model.rules.flatMap((rule) => [
    ...(rule.recommend ? [rule.recommend.setpoint] : []),
    ...(rule.group?.members.map((member) => member.setpoint) ?? []),
  ]);

/**
 * Changes one member of the group of the rule at `ruleIndex`. The group's invariants read each member's setpoint by name,
 * so when the author renames a setpoint, or a command chosen for the member names another, the invariants' conditions and
 * {Name} reasons read the new name, and so do the values scenarios expect of the group, unless another rule still
 * proposes the old setpoint. A new name an invariant can't read, such as one an input already has (`names`), is set
 * without following, so a read never silently turns into a read of something else.
 */
export function updateGroupMember(
  content: NamedContent,
  ruleIndex: number,
  memberIndex: number,
  next: RuleRecommendation,
  names: readonly string[],
): NamedContent {
  const rule = content.rules.rules[ruleIndex];
  const group = rule?.group;
  const from = group?.members[memberIndex]?.setpoint;
  if (!rule || !group || from === undefined) return content;
  const to = next.setpoint;
  const follow =
    from !== '' &&
    from !== to &&
    group.members.filter((member) => member.setpoint === from).length === 1 &&
    groupSetpointProblem(names, group, memberIndex, from) === undefined &&
    groupSetpointProblem(names, group, memberIndex, to) === undefined;
  const reads = (text: string, role: TextRole) =>
    follow ? replaceRanges(text, rangesOf(text, role, from, 'value'), to) : text;
  const changed: RuleGroup = {
    ...group,
    members: group.members.map((member, at) => (at === memberIndex ? next : member)),
    ...(group.invariants
      ? {
          invariants: group.invariants.map((item) => ({
            ...item,
            expression: reads(item.expression, 'expression'),
            reason: reads(item.reason, 'template'),
          })),
        }
      : {}),
  };
  const rules: RulesModel = {
    ...content.rules,
    rules: content.rules.rules.map((item, at) => (at === ruleIndex ? { ...item, group: changed } : item)),
  };
  if (!follow || !content.scenarios || setpointsOf(rules).includes(from)) return { ...content, rules };
  return {
    ...content,
    rules,
    scenarios: content.scenarios.map((scenario) =>
      scenario.expectedGroup ? { ...scenario, expectedGroup: renameKey(scenario.expectedGroup, from, to) } : scenario,
    ),
  };
}

/**
 * Makes the calculation at `index` a number or a yes or no. What a scenario expected of it was a value of the old kind,
 * which the new kind can't match, so those checks go and the author records new ones; nothing else reads its kind.
 */
export function setCalculationKindEverywhere(
  content: NamedContent,
  index: number,
  kind: CalculationKind,
): NamedContent {
  const id = content.rules.calculations[index]?.id;
  if (id === undefined) return content;
  const rules = setCalculationKind(content.rules, index, kind);
  if (!content.scenarios) return { ...content, rules };
  return {
    ...content,
    rules,
    scenarios: content.scenarios.map((scenario) => {
      const { expectedCalculations, expectedConditions, ...rest } = scenario;
      const numbers = dropKey(expectedCalculations, id);
      const conditions = dropKey(expectedConditions, id);
      return {
        ...rest,
        ...(numbers ? { expectedCalculations: numbers } : {}),
        ...(conditions ? { expectedConditions: conditions } : {}),
      };
    }),
  };
}

/** Whether a scenario expects an outcome one of the module's rules gives, or none, rather than an audit's hold. */
const expectsRuleOutcome = (rules: RulesModel, scenario: Scenario) =>
  scenario.expectedOutcome === 'NONE' || rules.rules.some((rule) => rule.outcomeCode === scenario.expectedOutcome);

/**
 * Adds a decision to the module. The first one takes the rules the module has, so it decides what the module decided:
 * each scenario's outcome, reason code and group status become what it expects of that decision, and the run's own
 * outcome becomes the one a module that makes several decisions gives. A scenario held by an audit stays as it was.
 */
export function addDecisionEverywhere(content: NamedContent, id: string): NamedContent {
  const rules = addDecision(content.rules, id);
  if (content.rules.decisions || content.scenarios === undefined) return { ...content, rules };
  const scenarios = content.scenarios.map((scenario): Scenario => {
    if (!expectsRuleOutcome(content.rules, scenario)) return scenario;
    const { expectedGroupStatus, expectedReasonCode, ...rest } = scenario;
    const expected: DecisionExpectation = {
      outcome: scenario.expectedOutcome,
      ...(expectedReasonCode !== undefined ? { reasonCode: expectedReasonCode } : {}),
      ...(expectedGroupStatus !== undefined ? { groupStatus: expectedGroupStatus } : {}),
    };
    return {
      ...rest,
      expectedOutcome: decisionsOutcome,
      ...(expectedReasonCode !== undefined ? { expectedReasonCode: 'NONE' } : {}),
      expectedDecisions: { [id]: expected },
    };
  });
  return { ...content, rules, scenarios };
}

/**
 * Removes a decision. Removing the only one makes the module make one decision again, with its rules, so each scenario's
 * expectations of that decision become its outcome, reason code and group status. Removing an empty decision among
 * several drops what the scenarios expect of it.
 */
export function removeDecisionEverywhere(content: NamedContent, index: number): NamedContent {
  const decisions = content.rules.decisions ?? [];
  const id = decisions[index]?.id;
  const rules = removeDecision(content.rules, index);
  if (id === undefined || rules === content.rules || content.scenarios === undefined) return { ...content, rules };
  if (decisions.length > 1)
    return { ...content, rules, scenarios: forgetInScenarios(content.scenarios, 'decision', id) };
  const scenarios = content.scenarios.map((scenario): Scenario => {
    const { expectedDecisions, expectedReasonCode, ...rest } = scenario;
    if (scenario.expectedOutcome !== decisionsOutcome)
      return expectedDecisions
        ? { ...rest, ...(expectedReasonCode !== undefined ? { expectedReasonCode } : {}) }
        : scenario;
    const expected = expectedDecisions?.[id];
    return {
      ...rest,
      expectedOutcome: expected?.outcome ?? 'NONE',
      ...(expected?.reasonCode !== undefined ? { expectedReasonCode: expected.reasonCode } : {}),
      ...(expected?.groupStatus !== undefined ? { expectedGroupStatus: expected.groupStatus } : {}),
    };
  });
  return { ...content, rules, scenarios };
}
