// The Flow tab's picture of a draft: which steps there are and what reads what. It is worked out from the logic every
// time and never stored (ADR-013), and every edge is a read a rename and the remove guard follow too (logicReads), so the
// drawing can't show a link the module doesn't have or miss one it has.
import type { RulesModel } from './rulesModel';
import { logicReads } from './rulesReferences';

export type FlowNodeKind = 'input' | 'setting' | 'table' | 'state' | 'check' | 'calculation' | 'rule' | 'decision';

/** The columns, left to right, in the order a run meets them. Calculations take one column for each level of reads. */
export type FlowColumnKind = 'sources' | 'checks' | 'calculations' | 'rules' | 'decisions';

export interface FlowNode {
  /** Unique in the graph: the kind and the name, since a state can share a name with a setting. */
  key: string;
  kind: FlowNodeKind;
  name: string;
  /** Where the step sits in its own list in the logic, or in the inputs, so selecting the node opens its editor. */
  index: number;
  column: number;
  /** The decision a rule or decision belongs to, by its place among the module's decisions; 0 when it makes one. */
  lane: number;
  /** The node's place in its column and lane, top to bottom: the logic's own order, which is the order rules are tried. */
  row: number;
}

export interface FlowEdge {
  from: string;
  to: string;
  /** reads: the target reads the source. writes: a rule sets a run state for the next run. decides: a rule's decision. */
  kind: 'reads' | 'writes' | 'decides';
}

export interface FlowColumn {
  kind: FlowColumnKind;
  /** For calculations, how many calculations deep the column's reads go, from 1. */
  level: number;
}

export interface FlowGraph {
  nodes: FlowNode[];
  edges: FlowEdge[];
  columns: FlowColumn[];
  /** How many decisions the rules column is split into: one lane each, and one when the module makes one decision. */
  lanes: number;
}

export const flowNodeKey = (kind: FlowNodeKind, name: string) => kind + ':' + name;

/**
 * How many calculations deep each calculation reads: 1 when it reads only inputs, settings and state, else one more than
 * the deepest calculation it reads. A calculation reads only those above it, so one pass in order is enough; a read of a
 * later one (which validation refuses) is ignored here rather than looping.
 */
function calculationLevels(model: RulesModel, reads: ReturnType<typeof logicReads>): Map<string, number> {
  const levels = new Map<string, number>();
  for (const item of model.calculations) {
    let level = 1;
    for (const read of reads)
      if (read.place.kind === 'calculation' && read.place.name === item.id && !read.state) {
        const before = levels.get(read.name);
        if (before !== undefined) level = Math.max(level, before + 1);
      }
    levels.set(item.id, level);
  }
  return levels;
}

/** The graph of a draft: its inputs, settings, tables, run state, checks, calculations, rules and decisions, and their reads. */
export function flowGraph(model: RulesModel, inputNames: readonly string[]): FlowGraph {
  const reads = logicReads(model);
  const levels = calculationLevels(model, reads);
  const depth = Math.max(0, ...levels.values());
  const audits = model.audits ?? [];
  const columns: FlowColumn[] = [{ kind: 'sources', level: 0 }];
  if (audits.length > 0) columns.push({ kind: 'checks', level: 0 });
  const firstCalculation = columns.length;
  for (let level = 1; level <= depth; level++) columns.push({ kind: 'calculations', level });
  const ruleColumn = columns.length;
  columns.push({ kind: 'rules', level: 0 }, { kind: 'decisions', level: 0 });
  const checkColumn = audits.length > 0 ? 1 : -1;

  const decisions = model.decisions ?? [];
  const laneOf = (decision: string | undefined) =>
    decisions.length === 0
      ? 0
      : Math.max(
          0,
          decisions.findIndex((item) => item.id === decision),
        );

  const nodes: FlowNode[] = [];
  const rows = new Map<string, number>();
  const place = (node: Omit<FlowNode, 'row'>) => {
    const slot = node.column + '/' + node.lane;
    const row = rows.get(slot) ?? 0;
    rows.set(slot, row + 1);
    nodes.push({ ...node, row });
  };
  inputNames.forEach((name, index) =>
    place({ key: flowNodeKey('input', name), kind: 'input', name, index, column: 0, lane: 0 }),
  );
  model.parameters.forEach((item, index) =>
    place({ key: flowNodeKey('setting', item.id), kind: 'setting', name: item.id, index, column: 0, lane: 0 }),
  );
  (model.tables ?? []).forEach((item, index) =>
    place({ key: flowNodeKey('table', item.id), kind: 'table', name: item.id, index, column: 0, lane: 0 }),
  );
  (model.state ?? []).forEach((item, index) =>
    place({ key: flowNodeKey('state', item.name), kind: 'state', name: item.name, index, column: 0, lane: 0 }),
  );
  audits.forEach((item, index) =>
    place({ key: flowNodeKey('check', item.id), kind: 'check', name: item.id, index, column: checkColumn, lane: 0 }),
  );
  model.calculations.forEach((item, index) =>
    place({
      key: flowNodeKey('calculation', item.id),
      kind: 'calculation',
      name: item.id,
      index,
      column: firstCalculation + (levels.get(item.id) ?? 1) - 1,
      lane: 0,
    }),
  );
  // Rules are placed lane by lane so each decision's rules stay together, in the order they are tried.
  const ruleLanes = model.rules.map((rule) => laneOf(rule.decision));
  for (let lane = 0; lane < Math.max(1, decisions.length); lane++)
    model.rules.forEach((rule, index) => {
      if (ruleLanes[index] === lane)
        place({ key: flowNodeKey('rule', rule.id), kind: 'rule', name: rule.id, index, column: ruleColumn, lane });
    });
  const outcomes = decisions.length > 0 ? decisions.map((item) => item.id) : [''];
  outcomes.forEach((name, index) =>
    place({ key: flowNodeKey('decision', name), kind: 'decision', name, index, column: ruleColumn + 1, lane: index }),
  );

  // Inputs, settings and calculations share one namespace; a run state is its own.
  const values = new Map<string, string>();
  for (const name of inputNames) values.set(name, flowNodeKey('input', name));
  for (const item of model.parameters) values.set(item.id, flowNodeKey('setting', item.id));
  for (const item of model.calculations) values.set(item.id, flowNodeKey('calculation', item.id));
  const states = new Set((model.state ?? []).map((item) => item.name));
  const tables = new Set((model.tables ?? []).map((item) => item.id));
  const keys = new Set(nodes.map((node) => node.key));

  const edges: FlowEdge[] = [];
  const link = (edge: FlowEdge) => {
    if (
      keys.has(edge.from) &&
      keys.has(edge.to) &&
      !edges.some((item) => item.from === edge.from && item.to === edge.to && item.kind === edge.kind)
    )
      edges.push(edge);
  };
  for (const read of reads) {
    // A constraint reads settings to keep them consistent; it is not a step of a run, so it has no node.
    if (read.place.kind === 'constraint') continue;
    const target =
      read.place.kind === 'audit'
        ? flowNodeKey('check', read.place.name)
        : flowNodeKey(read.place.kind as FlowNodeKind, read.place.name);
    if (read.state) {
      if (!states.has(read.name)) continue;
      const state = flowNodeKey('state', read.name);
      if (read.writes) link({ from: target, to: state, kind: 'writes' });
      else link({ from: state, to: target, kind: 'reads' });
      continue;
    }
    if (read.table) {
      if (tables.has(read.name)) link({ from: flowNodeKey('table', read.name), to: target, kind: 'reads' });
      continue;
    }
    const source = values.get(read.name);
    if (source !== undefined) link({ from: source, to: target, kind: 'reads' });
  }
  model.rules.forEach((rule) =>
    link({
      from: flowNodeKey('rule', rule.id),
      to: flowNodeKey('decision', decisions.length > 0 ? (rule.decision ?? '') : ''),
      kind: 'decides',
    }),
  );
  return { nodes, edges, columns, lanes: Math.max(1, decisions.length) };
}

/**
 * The part of the graph that bears on one step: the step, every step it reads from however far back, and every step that
 * reads it however far on, through to the decisions. A rule's write to a run state feeds the next run rather than this
 * one, so it is followed only from or to the chosen step itself. Empty columns and lanes close up, the rules and decisions
 * columns stay so the chart keeps its shape, and each column keeps the logic's own order. Keys and list places are
 * unchanged, so choosing a step and opening its editor work the same on the part as on the whole.
 */
export function flowLineage(graph: FlowGraph, key: string): FlowGraph {
  if (!graph.nodes.some((node) => node.key === key)) return graph;
  const follow = (forward: boolean) => {
    const seen = new Set([key]);
    const queue = [key];
    while (queue.length > 0) {
      const at = queue.shift()!;
      for (const edge of graph.edges) {
        if (edge.kind === 'writes' && at !== key) continue;
        const [from, to] = forward ? [edge.from, edge.to] : [edge.to, edge.from];
        if (from === at && !seen.has(to)) {
          seen.add(to);
          // A run state the chosen step writes or is written by is shown, but its own links belong to other runs.
          if (edge.kind !== 'writes') queue.push(to);
        }
      }
    }
    return seen;
  };
  const kept = new Set([...follow(true), ...follow(false)]);
  const ruleColumn = graph.columns.findIndex((column) => column.kind === 'rules');
  const nodes = graph.nodes.filter((node) => kept.has(node.key));
  const columnsKept = graph.columns
    .map((column, index) => ({ column, index }))
    .filter(
      ({ column, index }) =>
        column.kind === 'rules' || column.kind === 'decisions' || nodes.some((node) => node.column === index),
    );
  const columnOf = new Map(columnsKept.map(({ index }, at) => [index, at]));
  const lanesKept = [...new Set(nodes.filter((node) => node.column >= ruleColumn).map((node) => node.lane))].sort(
    (a, b) => a - b,
  );
  const laneOf = new Map(lanesKept.map((lane, at) => [lane, at]));
  const rows = new Map<string, number>();
  const placed = [...nodes]
    .sort((a, b) => a.column - b.column || a.lane - b.lane || a.row - b.row)
    .map((node) => {
      const column = columnOf.get(node.column) ?? 0;
      const lane = node.column >= ruleColumn ? (laneOf.get(node.lane) ?? 0) : 0;
      const slot = column + '/' + lane;
      const row = rows.get(slot) ?? 0;
      rows.set(slot, row + 1);
      return { ...node, column, lane, row };
    });
  return {
    nodes: placed,
    edges: graph.edges.filter((edge) => kept.has(edge.from) && kept.has(edge.to)),
    columns: columnsKept.map(({ column }) => column),
    lanes: Math.max(1, lanesKept.length),
  };
}
