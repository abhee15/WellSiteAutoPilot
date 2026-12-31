import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { describe, expect, it } from 'vitest';
import { flowGraph, flowLineage, flowNodeKey } from '../../src/views/flowGraph';
import { compactFlowMetrics, flowMetrics, flowNeighbor, layoutFlow } from '../../src/views/flowLayout';
import type { FlowLayout, FlowMetrics } from '../../src/views/flowLayout';
import type { FlowGraph } from '../../src/views/flowGraph';
import { flowDraft, flowInputs } from './flow-draft';
import { parseRules } from '../../src/views/rulesModel';
import type { RulesModel } from '../../src/views/rulesModel';

const draft = flowDraft;
const inputs = flowInputs;
const withoutDecision = (item: RulesModel['rules'][number]) => {
  const copy = { ...item };
  delete copy.decision;
  return copy;
};

const overlaps = (layout: FlowLayout, width: number, height: number) =>
  layout.boxes.some((a, i) =>
    layout.boxes.some(
      (b, j) => i < j && a.x < b.x + width && b.x < a.x + width && a.y < b.y + height && b.y < a.y + height,
    ),
  );

// The widest outline the chart draws: a chosen step's border and a linked step's lines (authoringFlow.css).
const thickest = (() => {
  const tokens = readFileSync(resolve(__dirname, '../../src/tokens.css'), 'utf8');
  const width = /--border-width-thick:\s*([\d.]+)px/.exec(tokens)?.[1];
  if (width === undefined) throw new Error('tokens.css has no --border-width-thick in px');
  return Number(width);
})();

/** A point along a cubic curve, for checking where a line actually runs rather than where its control points are. */
const cubic = (p: number[], t: number) =>
  (1 - t) ** 3 * p[0] + 3 * (1 - t) ** 2 * t * p[1] + 3 * (1 - t) * t ** 2 * p[2] + t ** 3 * p[3];

/**
 * Every place a box or line of the layout draws, with the widest outline around it, that falls outside the drawing: the
 * part the browser cuts off. A box's outline and a line's stroke are centred on their edge, so half lies outside.
 */
function clipped(layout: FlowLayout, metrics: FlowMetrics): string[] {
  const half = thickest / 2;
  const outside = (x: number, y: number) =>
    x - half < 0 || y - half < 0 || x + half > layout.width || y + half > layout.height;
  const found: string[] = [];
  for (const { node, x, y } of layout.boxes) {
    if (outside(x, y) || outside(x + metrics.nodeWidth, y + metrics.nodeHeight)) found.push(node.key);
  }
  for (const { edge, d } of layout.paths) {
    const [x0, y0, x1, y1, x2, y2, x3, y3] = (d.match(/-?[\d.]+/g) ?? []).map(Number);
    const xs = [x0, x1, x2, x3];
    const ys = [y0, y1, y2, y3];
    for (let step = 0; step <= 20; step += 1) {
      if (outside(cubic(xs, step / 20), cubic(ys, step / 20))) {
        found.push(edge.from + '>' + edge.to);
        break;
      }
    }
  }
  return found;
}

describe('the graph of a draft', () => {
  const graph = flowGraph(draft, inputs);

  it('puts each step in the column a run meets it, calculations by how deep they read', () => {
    expect(graph.columns.map((column) => column.kind + (column.level ? column.level : ''))).toEqual([
      'sources',
      'checks',
      'calculations1',
      'calculations2',
      'rules',
      'decisions',
    ]);
    const column = (kind: string, name: string) => graph.nodes.find((node) => node.key === kind + ':' + name)?.column;
    expect([column('input', 'Fill'), column('setting', 'LowFill'), column('state', 'LastSpeed')]).toEqual([0, 0, 0]);
    expect([column('check', 'Range'), column('calculation', 'Gap'), column('calculation', 'Starved')]).toEqual([
      1, 2, 3,
    ]);
    expect(graph.nodes.filter((node) => node.kind === 'rule' || node.kind === 'decision')).toHaveLength(9);
  });

  it('keeps each decision’s rules together in the order they are tried', () => {
    const lane = (index: number) =>
      graph.nodes.filter((node) => node.kind === 'rule' && node.lane === index).map((node) => node.name);
    expect([lane(0), lane(1), lane(2)]).toEqual([
      ['SlowDown', 'Hold'],
      ['Raise', 'Quiet'],
      ['Changed', 'Steady'],
    ]);
  });

  it('draws only reads the logic has, with state writes and decisions told apart', () => {
    const has = (from: string, to: string, kind = 'reads') =>
      graph.edges.some((edge) => edge.from === from && edge.to === to && edge.kind === kind);
    expect(has(flowNodeKey('input', 'Fill'), flowNodeKey('check', 'Range'))).toBe(true);
    expect(has(flowNodeKey('calculation', 'Gap'), flowNodeKey('calculation', 'Starved'))).toBe(true);
    expect(has(flowNodeKey('setting', 'MaxSpeed'), flowNodeKey('rule', 'SlowDown'))).toBe(true);
    expect(has(flowNodeKey('rule', 'SlowDown'), flowNodeKey('state', 'LastSpeed'), 'writes')).toBe(true);
    expect(has(flowNodeKey('state', 'LastSpeed'), flowNodeKey('rule', 'Changed'))).toBe(true);
    expect(has(flowNodeKey('rule', 'Quiet'), flowNodeKey('decision', 'Alarm'), 'decides')).toBe(true);
    expect(graph.edges.some((edge) => edge.from === flowNodeKey('input', 'Runtime'))).toBe(false);
    expect(graph.edges).toHaveLength(new Set(graph.edges.map((edge) => edge.from + edge.to + edge.kind)).size);
  });

  it('draws a module that makes one decision as one lane into one result, and an empty draft as just its inputs', () => {
    const single = flowGraph({ ...draft, decisions: undefined, rules: draft.rules.map(withoutDecision) }, inputs);
    expect(single.lanes).toBe(1);
    expect(
      single.edges.filter((edge) => edge.kind === 'decides').every((edge) => edge.to === flowNodeKey('decision', '')),
    ).toBe(true);
    const empty = flowGraph(parseRules('{}'), ['Fill']);
    expect(empty.columns.map((column) => column.kind)).toEqual(['sources', 'rules', 'decisions']);
    expect(empty.edges).toEqual([]);
  });
});

describe('the layout', () => {
  const graph = flowGraph(draft, inputs);

  it('fits every step without overlap, at both sizes, the same way every time', () => {
    for (const metrics of [flowMetrics, compactFlowMetrics]) {
      const layout = layoutFlow(graph, metrics);
      expect(overlaps(layout, metrics.nodeWidth, metrics.nodeHeight)).toBe(false);
      expect(layout.paths).toHaveLength(graph.edges.length);
      expect(layoutFlow(graph, metrics)).toEqual(layout);
    }
  });

  it('is as wide as its columns and its margins: 1348 px at full size and 1008 px compact for this draft', () => {
    // Measured for ADR-013 (see the plan's spike results): six columns, so the chart scrolls sideways inside its own region
    // wherever the work area is narrower, and every node stays reachable by keyboard.
    expect(layoutFlow(graph).width).toBe(1348);
    expect(layoutFlow(graph, compactFlowMetrics).width).toBe(1008);
    expect(layoutFlow(graph).height).toBe(462);
  });

  it('keeps room for the widest outline on every side, at both sizes', () => {
    for (const metrics of [flowMetrics, compactFlowMetrics]) {
      expect(metrics.margin).toBeGreaterThanOrEqual(thickest / 2);
      expect(metrics.header).toBeGreaterThanOrEqual(thickest / 2);
    }
  });

  it('draws every step and line whole, outline included, whatever the module and in its linked steps alone', () => {
    // The last column's result, the first column's inputs and the bottom row are the places an outline used to be cut off.
    const single = flowGraph({ ...draft, decisions: undefined, rules: draft.rules.map(withoutDecision) }, inputs);
    const graphs: [string, FlowGraph][] = [
      ['several decisions', graph],
      ['one result', single],
      ['no steps yet', flowGraph(parseRules('{}'), ['Fill'])],
      ['linked steps of a calculation', flowLineage(graph, flowNodeKey('calculation', 'Gap'))],
      ['linked steps of a run state', flowLineage(graph, flowNodeKey('state', 'LastSpeed'))],
    ];
    for (const metrics of [flowMetrics, compactFlowMetrics]) {
      for (const [name, of] of graphs) {
        expect([name, clipped(layoutFlow(of, metrics), metrics)]).toEqual([name, []]);
      }
    }
  });

  it('centres each decision on its own rules', () => {
    const layout = layoutFlow(graph);
    layout.lanes.forEach((lane, index) => {
      const decision = layout.boxes.find((box) => box.node.kind === 'decision' && box.node.lane === index);
      expect(decision && decision.y + flowMetrics.nodeHeight / 2).toBe((lane.top + lane.bottom) / 2);
    });
  });

  it('moves keyboard focus along columns and rows', () => {
    const layout = layoutFlow(graph);
    const fill = flowNodeKey('input', 'Fill');
    expect(flowNeighbor(layout, fill, 'down')).toBe(flowNodeKey('input', 'Speed'));
    expect(flowNeighbor(layout, fill, 'up')).toBe(fill);
    expect(flowNeighbor(layout, fill, 'right')).toBe(flowNodeKey('check', 'Range'));
    expect(flowNeighbor(layout, flowNodeKey('rule', 'Hold'), 'down')).toBe(flowNodeKey('rule', 'Raise'));
    expect(flowNeighbor(layout, flowNodeKey('rule', 'Quiet'), 'right')).toBe(flowNodeKey('decision', 'Alarm'));
    expect(flowNeighbor(layout, flowNodeKey('rule', 'Raise'), 'last')).toBe(flowNodeKey('decision', 'Report'));
    expect(flowNeighbor(layout, flowNodeKey('rule', 'Raise'), 'first')).toBe(fill);
    expect(flowNeighbor(layout, 'missing', 'down')).toBe(fill);
  });
});

describe('the lineage of a step', () => {
  const graph = flowGraph(draft, inputs);
  const keys = (of: ReturnType<typeof flowLineage>) => of.nodes.map((node) => node.key).sort();

  it('keeps the step, what it reads however far back and what reads it however far on, and nothing beside them', () => {
    const lineage = flowLineage(graph, flowNodeKey('calculation', 'Gap'));
    expect(keys(lineage)).toEqual(
      [
        'input:Fill',
        'setting:LowFill',
        'calculation:Gap',
        'calculation:Starved',
        'rule:SlowDown',
        'rule:Raise',
        'decision:Speed',
        'decision:Alarm',
      ].sort(),
    );
    // Slack feeds Starved but has nothing to do with Gap, so it is not part of Gap's lineage.
    expect(lineage.nodes.some((node) => node.key === 'calculation:Slack')).toBe(false);
    expect(lineage.edges.every((edge) => keys(lineage).includes(edge.from) && keys(lineage).includes(edge.to))).toBe(
      true,
    );
  });

  it('closes up empty columns and lanes and keeps each column in the logic’s order, so it lays out without overlap', () => {
    const lineage = flowLineage(graph, flowNodeKey('calculation', 'Gap'));
    expect(lineage.columns.map((column) => column.kind + (column.level ? column.level : ''))).toEqual([
      'sources',
      'calculations1',
      'calculations2',
      'rules',
      'decisions',
    ]);
    expect(lineage.lanes).toBe(2);
    const rules = lineage.nodes.filter((node) => node.kind === 'rule');
    expect(rules.map((node) => [node.name, node.lane, node.row])).toEqual([
      ['SlowDown', 0, 0],
      ['Raise', 1, 0],
    ]);
    const sources = lineage.nodes.filter((node) => node.column === 0).map((node) => [node.name, node.row]);
    expect(sources).toEqual([
      ['Fill', 0],
      ['LowFill', 1],
    ]);
    const layout = layoutFlow(lineage, compactFlowMetrics);
    expect(overlaps(layout, compactFlowMetrics.nodeWidth, compactFlowMetrics.nodeHeight)).toBe(false);
    expect(layout.width).toBeLessThan(layoutFlow(graph, compactFlowMetrics).width);
  });

  it('shows a run state with the rules that set it, without following those rules into other runs', () => {
    const lineage = flowLineage(graph, flowNodeKey('state', 'LastSpeed'));
    expect(keys(lineage)).toEqual(['decision:Report', 'rule:Changed', 'rule:SlowDown', 'state:LastSpeed'].sort());
  });

  it('leaves the graph as it is for a step it does not have', () => {
    expect(flowLineage(graph, 'calculation:Nowhere')).toBe(graph);
  });
});
