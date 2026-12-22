import { useEffect, useId, useMemo, useRef, useState } from 'react';
import type { KeyboardEvent, RefObject } from 'react';
import { t, type MessageKey } from '../localization';
import type { FlowColumn, FlowGraph, FlowNode, FlowNodeKind } from './flowGraph';
import { compactFlowMetrics, flowMetrics, flowNeighbor, layoutFlow } from './flowLayout';
import type { FlowDirection, FlowMetrics } from './flowLayout';

const kindTags: Record<FlowNodeKind, MessageKey> = {
  input: 'flow.flowTagInput',
  setting: 'flow.tagSetting',
  table: 'flow.tagTable',
  state: 'flow.tagState',
  check: 'flow.tagAudit',
  calculation: 'flow.tagDerived',
  rule: 'flow.tagRule',
  decision: 'flow.tagDecision',
};

const keyDirections: Record<string, FlowDirection> = {
  ArrowUp: 'up',
  ArrowDown: 'down',
  ArrowLeft: 'left',
  ArrowRight: 'right',
  Home: 'first',
  End: 'last',
};

// Names are drawn at the body-small size; this is a little over its average character width, so a name that is cut
// short is cut before it reaches the box's edge rather than after.
const characterWidth = 7.4;
const namePadding = 12;

/** The element id of a step's option, made of the chart's own id and the step's key. */
const optionIdOf = (chart: string, key: string) => chart + '-' + key.replace(/[^\w-]/g, '_');

/** What a node is called in the chart: its name, or for the one decision of a module that makes one, the word for it. */
export function flowNodeLabel(node: FlowNode, titles: ReadonlyMap<string, string>): string {
  if (node.kind === 'decision') return node.name === '' ? t('flow.flowResult') : (titles.get(node.name) ?? node.name);
  return node.name;
}

function columnHeading(column: FlowColumn, depth: number, decisions: boolean): string {
  switch (column.kind) {
    case 'sources':
      return t('flow.flowColumnSources');
    case 'checks':
      return t('flow.outlineAudits');
    case 'calculations':
      return depth > 1 ? t('flow.flowColumnLevel', { level: column.level }) : t('flow.outlineCalculations');
    case 'rules':
      return t('flow.outlineRules');
    case 'decisions':
      return decisions ? t('flow.flowColumnDecisions') : t('flow.flowResult');
  }
}

function shortened(name: string, width: number): string {
  const room = Math.max(4, Math.floor((width - namePadding * 2) / characterWidth));
  return name.length <= room ? name : name.slice(0, room - 1) + '…';
}

/** How wide the region holding the chart is, so the chart can draw at the size that fits; null until measured. */
function useRegionWidth(region: RefObject<HTMLDivElement | null>): number | null {
  const [width, setWidth] = useState<number | null>(null);
  useEffect(() => {
    const element = region.current;
    if (!element || typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(([entry]) => setWidth(entry.contentRect.width));
    observer.observe(element);
    return () => observer.disconnect();
  }, [region]);
  return width;
}

/**
 * The Flow tab's chart: every step of the draft in the columns a run meets them, with a line for every read. It is one
 * tab stop, a list of steps whose choice follows the arrow keys, so it works without a pointer and a screen reader hears
 * each step's kind and name. Choosing a step only reports it; the page opens its editor, and Enter takes focus there.
 * The chart draws at full size when its region is wide enough and at the compact size otherwise, and scrolls sideways
 * inside its region when even that is too wide, so the page itself never scrolls sideways.
 */
export function AuthoringFlowChart({
  graph,
  titles,
  selected,
  onSelect,
  onOpen,
}: {
  graph: FlowGraph;
  /** Each decision's title by its name, drawn in place of the name when it has one. */
  titles: ReadonlyMap<string, string>;
  /** The chosen step's key, or null when none is chosen. */
  selected: string | null;
  /** Called with the step chosen, and whether a tap or click chose it or the arrow keys moved to it. */
  onSelect: (node: FlowNode, how: 'pointer' | 'keys') => void;
  /** Enter on the chosen step: the page moves focus to its editor, so the keyboard goes from choosing to changing. */
  onOpen?: (node: FlowNode) => void;
}) {
  const id = useId();
  const region = useRef<HTMLDivElement>(null);
  const regionWidth = useRegionWidth(region);
  const full = useMemo(() => layoutFlow(graph, flowMetrics), [graph]);
  const compact = useMemo(() => layoutFlow(graph, compactFlowMetrics), [graph]);
  const fits = regionWidth === null || regionWidth >= full.width;
  const layout = fits ? full : compact;
  const metrics: FlowMetrics = fits ? flowMetrics : compactFlowMetrics;
  const depth = graph.columns.filter((column) => column.kind === 'calculations').length;
  const decided = graph.nodes.some((node) => node.kind === 'decision' && node.name !== '');
  const optionId = (key: string) => optionIdOf(id, key);

  // A selected step is kept in view when the arrow keys move it out of the region's sideways scroll.
  useEffect(() => {
    if (selected === null) return;
    document.getElementById(optionIdOf(id, selected))?.scrollIntoView?.({ block: 'nearest', inline: 'nearest' });
  }, [id, selected]);

  function move(event: KeyboardEvent<SVGSVGElement>) {
    if (event.key === 'Enter' && selected !== null && onOpen) {
      const node = graph.nodes.find((item) => item.key === selected);
      if (node) {
        event.preventDefault();
        onOpen(node);
      }
      return;
    }
    const direction = keyDirections[event.key];
    if (!direction || layout.boxes.length === 0) return;
    event.preventDefault();
    const from = selected ?? layout.boxes[0].node.key;
    const to = selected === null ? from : flowNeighbor(layout, from, direction);
    const node = graph.nodes.find((item) => item.key === to);
    if (node) onSelect(node, 'keys');
  }

  const linked = (from: string, to: string) => selected !== null && (from === selected || to === selected);
  const ruleColumn = graph.columns.findIndex((column) => column.kind === 'rules');
  const markerId = id + '-arrow';
  return (
    <div className="authoring-flow-chart" ref={region}>
      <svg
        className="authoring-flow-chart-drawing"
        role="listbox"
        tabIndex={0}
        aria-label={t('flow.flowChart')}
        aria-activedescendant={selected === null ? undefined : optionId(selected)}
        width={layout.width}
        height={layout.height}
        viewBox={`0 0 ${layout.width} ${layout.height}`}
        onKeyDown={move}
      >
        <defs>
          <marker id={markerId} viewBox="0 0 8 8" refX="8" refY="4" markerWidth="8" markerHeight="8" orient="auto">
            <path className="authoring-flow-arrow" d="M 0 0 L 8 4 L 0 8 z" />
          </marker>
        </defs>
        {graph.lanes > 1 &&
          layout.lanes.map((lane, index) => (
            <rect
              key={'lane' + index}
              className="authoring-flow-lane"
              aria-hidden="true"
              x={(layout.columnX[ruleColumn] ?? 0) - metrics.columnGap / 4}
              y={lane.top - metrics.rowGap / 2}
              width={layout.width - (layout.columnX[ruleColumn] ?? 0) + metrics.columnGap / 4}
              height={lane.bottom - lane.top + metrics.rowGap}
              rx="8"
            />
          ))}
        {graph.columns.map((column, index) => (
          <text
            key={'heading' + index}
            className="authoring-flow-heading"
            aria-hidden="true"
            x={layout.columnX[index]}
            y={metrics.header / 2}
            dominantBaseline="middle"
          >
            {columnHeading(column, depth, decided)}
          </text>
        ))}
        {layout.paths.map(({ edge, d }) => (
          <path
            key={edge.kind + edge.from + '>' + edge.to}
            className={
              'authoring-flow-edge' + (linked(edge.from, edge.to) ? ' is-linked' : selected !== null ? ' is-faint' : '')
            }
            data-kind={edge.kind}
            aria-hidden="true"
            d={d}
            markerEnd={`url(#${markerId})`}
          />
        ))}
        {layout.boxes.map(({ node, x, y }) => {
          const label = flowNodeLabel(node, titles);
          const tag = t(kindTags[node.kind]);
          return (
            <g
              key={node.key}
              id={optionId(node.key)}
              className="authoring-flow-node"
              data-kind={node.kind}
              role="option"
              aria-selected={node.key === selected}
              aria-label={tag + ' ' + label}
              onClick={() => onSelect(node, 'pointer')}
            >
              <title>{label}</title>
              <rect x={x} y={y} width={metrics.nodeWidth} height={metrics.nodeHeight} rx="8" />
              <text className="authoring-flow-node-tag" x={x + namePadding} y={y + metrics.nodeHeight * 0.36}>
                {tag}
              </text>
              <text className="authoring-flow-node-name" x={x + namePadding} y={y + metrics.nodeHeight * 0.74}>
                {shortened(label, metrics.nodeWidth)}
              </text>
            </g>
          );
        })}
      </svg>
    </div>
  );
}

/**
 * The chosen step's links in words, so what the lines show can also be read: what it reads, what it feeds and which
 * run states it sets or is set by. Names are joined in the order the chart draws them.
 */
export function flowLinks(graph: FlowGraph, key: string, titles: ReadonlyMap<string, string>): string[] {
  const label = (other: string) => {
    const node = graph.nodes.find((item) => item.key === other);
    return node ? flowNodeLabel(node, titles) : other;
  };
  const place = new Map(graph.nodes.map((node) => [node.key, node]));
  const before = (a: string, b: string) => {
    const x = place.get(a);
    const y = place.get(b);
    return !x || !y ? 0 : x.column - y.column || x.lane - y.lane || x.row - y.row;
  };
  const join = (keys: string[]) => [...keys].sort(before).map(label).join(', ');
  const reads = graph.edges.filter((edge) => edge.to === key && edge.kind === 'reads').map((edge) => edge.from);
  const feeds = graph.edges.filter((edge) => edge.from === key && edge.kind !== 'writes').map((edge) => edge.to);
  const sets = graph.edges.filter((edge) => edge.from === key && edge.kind === 'writes').map((edge) => edge.to);
  const setBy = graph.edges.filter((edge) => edge.to === key && edge.kind === 'writes').map((edge) => edge.from);
  const lines = [
    reads.length > 0 && t('flow.flowReads', { names: join(reads) }),
    feeds.length > 0 && t('flow.flowFeeds', { names: join(feeds) }),
    sets.length > 0 && t('flow.flowSets', { names: join(sets) }),
    setBy.length > 0 && t('flow.flowSetBy', { names: join(setBy) }),
  ].filter((line): line is string => typeof line === 'string');
  return lines.length > 0 ? lines : [t('flow.flowUnlinked')];
}
