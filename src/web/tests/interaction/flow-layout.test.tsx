import { describe, expect, it } from 'vitest';
import { flowGraph, flowNodeKey } from '../../src/views/flowGraph';
import { compactFlowMetrics, flowMetrics, flowNeighbor, layoutFlow } from '../../src/views/flowLayout';
import type { FlowLayout } from '../../src/views/flowLayout';
import { parseRules } from '../../src/views/rulesModel';
import type { RulesModel } from '../../src/views/rulesModel';

// The draft the Flow drawing is sized on (ADR-013's spike): 12 steps (2 settings, a check, 3 calculations two levels
// deep, 6 rules) making 3 decisions, with a run state one rule writes and another reads.
const rule = (id: string, when: string, decision: string, extra: object = {}) => ({
  id,
  when,
  reason: id + '.',
  outcomeCode: id.toUpperCase(),
  title: null,
  recommend: null,
  decision,
  ...extra,
});
const draft = parseRules(
  JSON.stringify({
    parameters: [
      { id: 'LowFill', unit: '%', default: 70, minimum: 0, maximum: 100, assignable: true },
      { id: 'MaxSpeed', unit: 'spm', default: 9, minimum: 1, maximum: 12, assignable: true },
    ],
    state: [{ name: 'LastSpeed', kind: 'number' }],
    audits: [{ id: 'Range', onFail: { outcomeCode: 'HOLD' }, check: 'Fill >= 0 and Fill <= 100' }],
    calculations: [
      { id: 'Gap', expression: 'LowFill - Fill', unit: '%' },
      { id: 'Slack', expression: 'MaxSpeed - Speed', unit: 'spm' },
      { id: 'Starved', expression: 'Gap > 10 and Slack < 1', unit: null, kind: 'bool' },
    ],
    decisions: [{ id: 'Speed' }, { id: 'Alarm' }, { id: 'Report' }],
    rules: [
      rule('SlowDown', 'Starved', 'Speed', {
        recommend: {
          setpoint: 'PumpSpeed',
          valueExpression: 'Speed - 1',
          unit: 'spm',
          currentValue: 'Speed',
          minimum: 2,
          maximum: null,
          maximumChange: null,
          maximumFrom: 'MaxSpeed',
        },
        set: { LastSpeed: 'Speed' },
      }),
      rule('Raise', 'Gap > 20', 'Alarm'),
      rule('Changed', 'hasPrevious(LastSpeed) and Speed != previous(LastSpeed)', 'Report'),
      rule('Hold', 'true', 'Speed'),
      rule('Quiet', 'true', 'Alarm'),
      rule('Steady', 'true', 'Report'),
    ],
  }),
) as RulesModel;
const inputs = ['Fill', 'Speed', 'Runtime'];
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
