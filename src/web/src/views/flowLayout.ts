// Where the Flow tab draws each step, worked out from the graph alone. Columns follow the order a run meets the steps and
// rows keep the logic's own order, so the rules of a decision read top to bottom in the order they are tried. A general
// graph layout (dagre and the like) reorders nodes to cross fewer lines, which would hide that order, so the layout is
// ours: no dependency, a few dozen lines, and the same answer every time for the same logic.
import type { FlowEdge, FlowGraph, FlowNode } from './flowGraph';

export interface FlowMetrics {
  nodeWidth: number;
  nodeHeight: number;
  columnGap: number;
  rowGap: number;
  /** Space between two decisions' lanes in the rules and decisions columns. */
  laneGap: number;
  /** Room above the nodes for the column headings. */
  header: number;
  /**
   * Room kept clear on the drawing's left, right and bottom. A box's outline, and a line's stroke, are drawn centred on
   * their edge, so half of each falls outside the box; without this room the outline of every step in the first and last
   * columns and along the bottom is cut off where the drawing ends. It is at least half the chosen step's outline
   * (`--border-width-thick`), and it scales with the drawing, so it holds at every zoom and with Fit width.
   */
  margin: number;
}

/** The size the Flow tab draws at; a column is wide enough for a 24-character name at the app's body size. */
export const flowMetrics: FlowMetrics = {
  nodeWidth: 184,
  nodeHeight: 56,
  columnGap: 48,
  rowGap: 12,
  laneGap: 28,
  header: 32,
  margin: 2,
};

/** A tighter size for a narrow work area, so a typical draft fits a tablet held upright without scrolling sideways. */
export const compactFlowMetrics: FlowMetrics = {
  nodeWidth: 144,
  nodeHeight: 52,
  columnGap: 28,
  rowGap: 10,
  laneGap: 24,
  header: 32,
  margin: 2,
};

export interface FlowBox {
  node: FlowNode;
  x: number;
  y: number;
}

export interface FlowPath {
  edge: FlowEdge;
  /** An SVG path from the source's right edge to the target's left edge; a state write loops back under both. */
  d: string;
}

export interface FlowLayout {
  boxes: FlowBox[];
  paths: FlowPath[];
  /** Where each column starts, for its heading. */
  columnX: number[];
  /** Where each decision's lane starts and ends, top to bottom, so the rules and decision columns can band it. */
  lanes: { top: number; bottom: number }[];
  /** The drawing's size, with `margin` on every side the header doesn't already clear, so nothing drawn is cut off. */
  width: number;
  height: number;
}

/** Lays out the graph. Columns other than the rules and decisions are one lane; those two are split by decision. */
export function layoutFlow(graph: FlowGraph, metrics: FlowMetrics = flowMetrics): FlowLayout {
  const { nodeWidth, nodeHeight, columnGap, rowGap, laneGap, header, margin } = metrics;
  const columnX = graph.columns.map((_, index) => margin + index * (nodeWidth + columnGap));
  const pitch = nodeHeight + rowGap;
  const ruleColumn = graph.columns.findIndex((column) => column.kind === 'rules');
  const laned = (node: FlowNode) => node.column >= ruleColumn;

  // A lane is as tall as the most rules any decision has there, and at least one row for its decision.
  const laneRows = Array.from({ length: graph.lanes }, (_, lane) =>
    Math.max(1, ...graph.nodes.filter((node) => laned(node) && node.lane === lane).map((node) => node.row + 1)),
  );
  const lanes: FlowLayout['lanes'] = [];
  let top = header;
  for (const rows of laneRows) {
    const bottom = top + rows * pitch - rowGap;
    lanes.push({ top, bottom });
    top = bottom + laneGap;
  }

  const boxes = graph.nodes.map((node): FlowBox => {
    const x = columnX[node.column] ?? margin;
    if (!laned(node)) return { node, x, y: header + node.row * pitch };
    const lane = lanes[node.lane] ?? lanes[0];
    // A decision sits level with the middle of its rules; a rule keeps its place in the order its decision tries them.
    if (node.kind === 'decision') return { node, x, y: Math.round((lane.top + lane.bottom - nodeHeight) / 2) };
    return { node, x, y: lane.top + node.row * pitch };
  });

  const at = new Map(boxes.map((box) => [box.node.key, box]));
  const paths: FlowPath[] = [];
  let lowest = 0;
  for (const edge of graph.edges) {
    const from = at.get(edge.from);
    const to = at.get(edge.to);
    if (!from || !to) continue;
    if (edge.kind !== 'writes') {
      paths.push({ edge, d: curve(from, to, metrics) });
      continue;
    }
    const loop = loopBack(from, to, metrics);
    lowest = Math.max(lowest, loop.low);
    paths.push({ edge, d: loop.d });
  }

  const width = Math.max(...columnX) + nodeWidth + margin;
  const height = Math.max(lanes.at(-1)?.bottom ?? header, lowest, ...boxes.map((box) => box.y + nodeHeight)) + margin;
  return { boxes, paths, columnX, lanes, width, height };
}

/** A smooth curve from the right middle of one box to the left middle of the next column's box. */
function curve(from: FlowBox, to: FlowBox, metrics: FlowMetrics): string {
  const x1 = from.x + metrics.nodeWidth;
  const y1 = from.y + metrics.nodeHeight / 2;
  const x2 = to.x;
  const y2 = to.y + metrics.nodeHeight / 2;
  const bend = Math.max(metrics.columnGap / 2, (x2 - x1) / 2);
  return `M ${x1} ${y1} C ${x1 + bend} ${y1}, ${x2 - bend} ${y2}, ${x2} ${y2}`;
}

/** A rule's write to a run state goes back to a column on the left: down from the rule, along the bottom, up into the state. */
function loopBack(from: FlowBox, to: FlowBox, metrics: FlowMetrics): { d: string; low: number } {
  const x1 = from.x + metrics.nodeWidth / 2;
  const y1 = from.y + metrics.nodeHeight;
  const x2 = to.x + metrics.nodeWidth / 2;
  const y2 = to.y + metrics.nodeHeight;
  // A cubic curve reaches three quarters of the way to its control points, so the drawing keeps that much room below.
  const low = Math.max(y1, y2) + metrics.rowGap * 2;
  return {
    d: `M ${x1} ${y1} C ${x1} ${low}, ${x2} ${low}, ${x2} ${y2}`,
    low: Math.ceil(Math.max(y1, y2) + (low - Math.max(y1, y2)) * 0.75),
  };
}

export type FlowDirection = 'up' | 'down' | 'left' | 'right' | 'first' | 'last';

/**
 * The node keyboard focus moves to from `key`: up and down within its column (across lanes, in drawing order), left and
 * right to the nearest node in the next column that has one, Home and End to the first and last node in reading order.
 * The chart is one tab stop and arrows move within it, the way a grid is navigated, so it is usable without a pointer.
 */
export function flowNeighbor(layout: FlowLayout, key: string, direction: FlowDirection): string {
  const order = [...layout.boxes].sort((a, b) => a.x - b.x || a.y - b.y);
  const here = order.find((box) => box.node.key === key);
  if (!here || order.length === 0) return order[0]?.node.key ?? key;
  if (direction === 'first') return order[0].node.key;
  if (direction === 'last') return order[order.length - 1].node.key;
  const column = order.filter((box) => box.x === here.x);
  const place = column.indexOf(here);
  if (direction === 'up') return (column[place - 1] ?? here).node.key;
  if (direction === 'down') return (column[place + 1] ?? here).node.key;
  const xs = [...new Set(order.map((box) => box.x))];
  const next = xs[xs.indexOf(here.x) + (direction === 'right' ? 1 : -1)];
  if (next === undefined) return here.node.key;
  const middle = here.y;
  const nearest = order
    .filter((box) => box.x === next)
    .reduce((best, box) => (Math.abs(box.y - middle) < Math.abs(best.y - middle) ? box : best));
  return nearest.node.key;
}
