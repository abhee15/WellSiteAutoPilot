import { describe, expect, it } from 'vitest';
import { flowGraph, flowLineage, flowNodeKey } from '../../src/views/flowGraph';
import { compactFlowMetrics, flowMetrics, flowNeighbor, layoutFlow } from '../../src/views/flowLayout';
import type { FlowLayout } from '../../src/views/flowLayout';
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

  it('is as wide as its columns: 1344 px at full size and 1004 px compact for this draft', () => {
    // Measured for ADR-013 (see the plan's spike results): six columns, so the chart scrolls sideways inside its own region
    // wherever the work area is narrower, and every node stays reachable by keyboard.
    expect(layoutFlow(graph).width).toBe(1344);
    expect(layoutFlow(graph, compactFlowMetrics).width).toBe(1004);
    expect(layoutFlow(graph).height).toBe(460);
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
