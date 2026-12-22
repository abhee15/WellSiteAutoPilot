import { act, cleanup, fireEvent, render, screen } from '@testing-library/react';
import { useState } from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { AuthoringFlowChart, flowLinks, flowNodeLabel } from '../../src/views/AuthoringFlowChart';
import { AuthoringStepEditor } from '../../src/views/AuthoringStepEditor';
import { blankContractManifest } from '../../src/views/contractManifest';
import { flowGraph, flowNodeKey } from '../../src/views/flowGraph';
import type { FlowGraph } from '../../src/views/flowGraph';
import { addCalculation, emptyRules, parseRules } from '../../src/views/rulesModel';
import type { RulesModel } from '../../src/views/rulesModel';
import { accessibilityViolations } from './axe';
import { flowDraft, flowInputs } from './flow-draft';

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

const graph = flowGraph(flowDraft, flowInputs);
const titles = new Map([['Alarm', 'Low fillage alarm']]);

// The chart as a page uses it: the chosen step is kept outside and handed back in.
function Chart({ of = graph, onSelect }: { of?: FlowGraph; onSelect?: (key: string) => void }) {
  const [selected, setSelected] = useState<string | null>(null);
  return (
    <AuthoringFlowChart
      graph={of}
      titles={titles}
      selected={selected}
      onSelect={(node) => {
        setSelected(node.key);
        onSelect?.(node.key);
      }}
    />
  );
}

const chart = () => screen.getByRole('listbox', { name: 'Steps of the module' });
const chosen = () => screen.getAllByRole('option').filter((option) => option.getAttribute('aria-selected') === 'true');

describe('the Flow chart', () => {
  it('lists every step by its kind and name as one tab stop, with no accessibility problems', async () => {
    const { container } = render(<Chart />);
    const options = screen.getAllByRole('option');
    expect(options).toHaveLength(graph.nodes.length);
    expect(chart().getAttribute('tabindex')).toBe('0');
    expect(options.every((option) => option.getAttribute('tabindex') === null)).toBe(true);
    expect(screen.getByRole('option', { name: 'Input Fill' })).toBeTruthy();
    expect(screen.getByRole('option', { name: 'Setting LowFill' })).toBeTruthy();
    expect(screen.getByRole('option', { name: 'State LastSpeed' })).toBeTruthy();
    expect(screen.getByRole('option', { name: 'Audit Range' })).toBeTruthy();
    expect(screen.getByRole('option', { name: 'Derived Starved' })).toBeTruthy();
    expect(screen.getByRole('option', { name: 'Rule SlowDown' })).toBeTruthy();
    expect(screen.getByRole('option', { name: 'Decision Low fillage alarm' })).toBeTruthy();
    expect(await accessibilityViolations(container)).toEqual([]);
  });

  it('heads each column, numbers calculation columns only when there are several, and bands decisions', () => {
    const { container } = render(<Chart />);
    const headings = [...container.querySelectorAll('.authoring-flow-heading')].map((item) => item.textContent);
    expect(headings).toEqual([
      'Inputs and settings',
      'Audits',
      'Calculations 1',
      'Calculations 2',
      'Rules',
      'Decisions',
    ]);
    expect(container.querySelectorAll('.authoring-flow-lane')).toHaveLength(3);
    cleanup();
    const flat = render(<Chart of={flowGraph(addCalculation(emptyRules, 'Gap'), ['Fill'])} />).container;
    expect([...flat.querySelectorAll('.authoring-flow-heading')].map((item) => item.textContent)).toEqual([
      'Inputs and settings',
      'Calculations',
      'Rules',
      'Result',
    ]);
    expect(flat.querySelectorAll('.authoring-flow-lane')).toHaveLength(0);
    expect(screen.getByRole('option', { name: 'Decision Result' })).toBeTruthy();
  });

  it('chooses a step on click and lights up only the lines that touch it', () => {
    const onSelect = vi.fn();
    const { container } = render(<Chart onSelect={onSelect} />);
    expect(container.querySelectorAll('.authoring-flow-edge.is-faint')).toHaveLength(0);
    fireEvent.click(screen.getByRole('option', { name: 'Derived Gap' }));
    expect(onSelect).toHaveBeenLastCalledWith(flowNodeKey('calculation', 'Gap'));
    expect(chosen().map((option) => option.getAttribute('aria-label'))).toEqual(['Derived Gap']);
    expect(chart().getAttribute('aria-activedescendant')).toBe(chosen()[0].id);
    const touching = graph.edges.filter((edge) => edge.from === 'calculation:Gap' || edge.to === 'calculation:Gap');
    expect(container.querySelectorAll('.authoring-flow-edge.is-linked')).toHaveLength(touching.length);
    expect(container.querySelectorAll('.authoring-flow-edge.is-faint')).toHaveLength(
      graph.edges.length - touching.length,
    );
    expect(container.querySelectorAll('.authoring-flow-edge[data-kind="writes"]')).toHaveLength(1);
  });

  it('moves the choice with the arrow keys, Home and End, starting at the first step', () => {
    render(<Chart />);
    fireEvent.keyDown(chart(), { key: 'ArrowRight' });
    expect(chosen()[0].getAttribute('aria-label')).toBe('Input Fill');
    fireEvent.keyDown(chart(), { key: 'ArrowDown' });
    expect(chosen()[0].getAttribute('aria-label')).toBe('Input Speed');
    fireEvent.keyDown(chart(), { key: 'ArrowRight' });
    expect(chosen()[0].getAttribute('aria-label')).toBe('Audit Range');
    fireEvent.keyDown(chart(), { key: 'End' });
    expect(chosen()[0].getAttribute('aria-label')).toBe('Decision Report');
    fireEvent.keyDown(chart(), { key: 'Home' });
    expect(chosen()[0].getAttribute('aria-label')).toBe('Input Fill');
    const other = new KeyboardEvent('keydown', { key: 'a', bubbles: true, cancelable: true });
    chart().dispatchEvent(other);
    expect(other.defaultPrevented).toBe(false);
  });

  it('draws at full size when its region is wide enough and compact when it is not, cutting long names short', () => {
    let report: (width: number) => void = () => undefined;
    vi.stubGlobal(
      'ResizeObserver',
      class {
        constructor(callback: (entries: { contentRect: { width: number } }[]) => void) {
          report = (width) => callback([{ contentRect: { width } }]);
        }
        observe() {}
        disconnect() {}
      },
    );
    const long = parseRules(
      JSON.stringify({ calculations: [{ id: 'AverageFillageOverTheLastDay', expression: 'Fill' }] }),
    ) as RulesModel;
    render(
      <Chart
        of={flowGraph({ ...flowDraft, calculations: [...flowDraft.calculations, ...long.calculations] }, flowInputs)}
      />,
    );
    const drawing = () => chart().getAttribute('width');
    const name = () =>
      screen
        .getByRole('option', { name: 'Derived AverageFillageOverTheLastDay' })
        .querySelector('.authoring-flow-node-name')?.textContent;
    act(() => report(2000));
    expect(drawing()).toBe('1344');
    expect(name()).toBe('AverageFillageOverTh…');
    act(() => report(900));
    expect(drawing()).toBe('1004');
    expect(name()).toBe('AverageFillageO…');
    expect(
      screen.getByRole('option', { name: 'Derived AverageFillageOverTheLastDay' }).querySelector('title')?.textContent,
    ).toBe('AverageFillageOverTheLastDay');
  });
});

describe('the chart’s view', () => {
  // The chart's region reports the width a test sets, as the browser would.
  function regionOf(width: number) {
    let report: (next: number) => void = () => undefined;
    vi.stubGlobal(
      'ResizeObserver',
      class {
        constructor(callback: (entries: { contentRect: { width: number } }[]) => void) {
          report = (next) => callback([{ contentRect: { width: next } }]);
        }
        observe() {
          report(width);
        }
        disconnect() {}
      },
    );
  }
  const width = () => Number(chart().getAttribute('width'));
  const view = () => screen.getByRole('group', { name: 'Chart view' });

  it('zooms in steps with the buttons and the plus, minus and 0 keys, between 40% and 150%', () => {
    regionOf(900);
    render(<Chart />);
    expect(width()).toBe(1004);
    fireEvent.click(screen.getByRole('button', { name: 'Zoom out' }));
    expect(width()).toBe(Math.round(1004 * 0.8));
    expect(screen.getByRole('button', { name: 'Zoom 80%, reset to 100%' })).toBeTruthy();
    fireEvent.keyDown(chart(), { key: '-' });
    fireEvent.keyDown(chart(), { key: '-' });
    fireEvent.keyDown(chart(), { key: '-' });
    fireEvent.keyDown(chart(), { key: '-' });
    expect(width()).toBe(Math.round(1004 * 0.4));
    expect(screen.getByRole<HTMLButtonElement>('button', { name: 'Zoom out' }).disabled).toBe(true);
    fireEvent.keyDown(chart(), { key: '0' });
    expect(width()).toBe(1004);
    fireEvent.keyDown(chart(), { key: '+' });
    fireEvent.click(screen.getByRole('button', { name: 'Zoom in' }));
    expect(width()).toBe(Math.round(1004 * 1.5));
    expect(screen.getByRole<HTMLButtonElement>('button', { name: 'Zoom in' }).disabled).toBe(true);
    fireEvent.click(screen.getByRole('button', { name: 'Zoom 150%, reset to 100%' }));
    expect(width()).toBe(1004);
  });

  it('keeps a step a touch target tall on a touch screen, so zooming and Fit stop there', () => {
    vi.stubGlobal('matchMedia', (query: string) => ({
      matches: query === '(pointer: coarse)',
      addEventListener: () => undefined,
      removeEventListener: () => undefined,
    }));
    regionOf(300);
    render(<Chart />);
    // jsdom has no stylesheet, so the touch target falls back to 44 px; the compact steps are 52 px tall.
    const smallest = 44 / 52;
    fireEvent.click(screen.getByRole('button', { name: 'Fit width' }));
    expect(width()).toBe(Math.round(1004 * smallest));
    fireEvent.keyDown(chart(), { key: '0' });
    fireEvent.click(screen.getByRole('button', { name: 'Zoom out' }));
    expect(width()).toBe(Math.round(1004 * smallest));
    expect(screen.getByRole<HTMLButtonElement>('button', { name: 'Zoom out' }).disabled).toBe(true);
  });

  it('fits the whole width in the region, never below 40%, and at full size when the chart already fits', () => {
    regionOf(700);
    render(<Chart />);
    const fit = screen.getByRole('button', { name: 'Fit width' });
    fireEvent.click(fit);
    expect(fit.getAttribute('aria-pressed')).toBe('true');
    expect(width()).toBeLessThanOrEqual(700);
    expect(width()).toBeGreaterThan(690);
    cleanup();

    regionOf(300);
    render(<Chart />);
    fireEvent.click(screen.getByRole('button', { name: 'Fit width' }));
    expect(width()).toBe(Math.round(1004 * 0.4));
    cleanup();

    regionOf(2000);
    render(<Chart />);
    fireEvent.click(screen.getByRole('button', { name: 'Fit width' }));
    expect(width()).toBe(1344);
  });

  it('shows only the chosen step’s linked steps when asked, and the whole module again when not', () => {
    regionOf(2000);
    render(<Chart />);
    const linkedOnly = screen.getByRole<HTMLInputElement>('switch', { name: 'Linked steps only' });
    expect(linkedOnly.disabled).toBe(true);
    const all = screen.getAllByRole('option').length;
    fireEvent.click(screen.getByRole('option', { name: 'Derived Gap' }));
    expect(linkedOnly.disabled).toBe(false);
    fireEvent.click(linkedOnly);
    expect(screen.getAllByRole('option').map((option) => option.getAttribute('aria-label'))).toEqual([
      'Input Fill',
      'Setting LowFill',
      'Derived Gap',
      'Derived Starved',
      'Rule SlowDown',
      'Rule Raise',
      'Decision Speed',
      'Decision Low fillage alarm',
    ]);
    expect(screen.getByRole('option', { name: 'Derived Gap' }).getAttribute('aria-selected')).toBe('true');
    fireEvent.click(linkedOnly);
    expect(screen.getAllByRole('option')).toHaveLength(all);
    expect(view()).toBeTruthy();
  });
});

describe('a step’s links in words', () => {
  it('says what a step reads, feeds and sets, and what sets a run state', () => {
    expect(flowLinks(graph, flowNodeKey('calculation', 'Gap'), titles)).toEqual([
      'Reads Fill, LowFill',
      'Feeds Starved, Raise',
    ]);
    expect(flowLinks(graph, flowNodeKey('rule', 'SlowDown'), titles)).toEqual([
      'Reads Speed, MaxSpeed, Starved',
      'Feeds Speed',
      'Sets LastSpeed for the next run',
    ]);
    expect(flowLinks(graph, flowNodeKey('state', 'LastSpeed'), titles)).toEqual(['Feeds Changed', 'Set by SlowDown']);
    expect(flowLinks(graph, flowNodeKey('rule', 'Raise'), titles)).toContain('Feeds Low fillage alarm');
    expect(flowLinks(graph, flowNodeKey('input', 'Runtime'), titles)).toEqual(['Not linked to any other step yet']);
  });

  it('names the one decision of a module that makes one as its result', () => {
    const single = flowGraph(emptyRules, []);
    expect(flowNodeLabel(single.nodes[0], titles)).toBe('Result');
  });
});

describe('a decision as a step', () => {
  it('opens the same head the rules list shows, and renders nothing for a decision that is gone', () => {
    const onChange = vi.fn();
    const inputs = {
      manifest: blankContractManifest('M1', 'any'),
      externalSources: [],
      hints: [],
      onEdit: () => undefined,
      onHint: () => undefined,
    };
    const { container } = render(
      <AuthoringStepEditor
        step={{ kind: 'decision', index: 1 }}
        rules={flowDraft}
        inputNames={flowInputs}
        inputs={inputs}
        onChange={onChange}
      />,
    );
    expect((screen.getByLabelText('Decision name') as HTMLInputElement).value).toBe('Alarm');
    fireEvent.change(screen.getByLabelText('Decision title'), { target: { value: 'Low fillage alarm' } });
    expect((onChange.mock.calls.at(-1)?.[0] as RulesModel).decisions?.[1]?.title).toBe('Low fillage alarm');
    cleanup();
    const gone = render(
      <AuthoringStepEditor
        step={{ kind: 'decision', index: 7 }}
        rules={flowDraft}
        inputNames={flowInputs}
        inputs={inputs}
        onChange={onChange}
      />,
    );
    expect(gone.container.innerHTML).toBe('');
    expect(container).toBeTruthy();
  });
});
