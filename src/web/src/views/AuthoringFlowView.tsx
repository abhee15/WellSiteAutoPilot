import { useId, useRef, useState } from 'react';
import { CircleCheck } from 'lucide-react';
import type { AdapterCommandResponse } from '../api/generated/v1/types.gen';
import { ActionButton } from '../components/ActionButton';
import { HelpText } from '../components/HelpText';
import { Notice } from '../components/Notice';
import { t } from '../localization';
import { AuthoringAddBar, AuthoringAddStep, addButtonId, addKinds } from './AuthoringAddStep';
import type { AddKind, AddStepInputs } from './AuthoringAddStep';
import { AuthoringFlowChart, flowLinks, flowNodeLabel } from './AuthoringFlowChart';
import { AuthoringNamesProvider, type AuthoringNames } from './AuthoringNames';
import { AuthoringStepEditor } from './AuthoringStepEditor';
import type { AuthoringInputContext, AuthoringStep } from './AuthoringStepEditor';
import type { FlowGraph, FlowNode } from './flowGraph';
import type { RulesModel } from './rulesModel';

export type FlowSideTab = 'step' | 'tests';

const FOLDED_KEY = 'wsa.authoring.flowPanel';

function readFolded(): boolean {
  try {
    return window.localStorage.getItem(FOLDED_KEY) === 'folded';
  } catch {
    return false;
  }
}

/** What the Flow tab's step area shows and does: which add form is open, which side tab is shown, and the moves between. */
export interface FlowPanel {
  /** The add form that is open, if any (never while the revision is locked). */
  open: AddKind | null;
  tab: FlowSideTab;
  /** Shows a tab, unfolding the side panel if it is folded away. */
  setTab: (tab: FlowSideTab) => void;
  /** The side panel is folded to a strip, so the chart has the work area's whole width. Remembered in this browser. */
  folded: boolean;
  setFolded: (folded: boolean) => void;
  openAdd: (kind: AddKind) => void;
  closeAdd: () => void;
  /** A step was chosen in the chart: the add form closes and the Step tab shows. A tap or click also unfolds the side
   * panel, since the step's editor is in it; the arrow keys leave it as it is, so a folded chart can be walked. */
  chose: (how: 'pointer' | 'keys') => void;
  /** Moves focus to the step area once React has drawn it. */
  focusStep: () => void;
  /** Records where focus goes in the step area: its add form, chosen step or first steps. */
  setStepElement: (element: HTMLElement | null) => void;
  /** The id prefix the add buttons use, so closing a form can give its button focus back. */
  addPrefix: string;
}

/**
 * The Flow tab's state. A module with no steps yet opens on adding an input, the first thing it needs; any other opens
 * on its chart, with the Tests tab showing until a step is chosen.
 */
export function useFlowPanel({
  empty,
  hasRules,
  locked,
}: {
  empty: boolean;
  hasRules: boolean;
  locked: boolean;
}): FlowPanel {
  const addPrefix = useId();
  const stepRef = useRef<HTMLElement | null>(null);
  // Undefined until the author opens or closes a form or picks a tab: until then both follow the module as it loads.
  const [adding, setAdding] = useState<AddKind | null | undefined>(undefined);
  const [picked, setTab] = useState<FlowSideTab | undefined>(undefined);
  const open = locked ? null : adding === undefined ? (empty ? 'input' : null) : adding;
  const tab = picked ?? (hasRules && !empty ? 'tests' : 'step');
  const [folded, setFoldedState] = useState(readFolded);
  const setFolded = (next: boolean) => {
    setFoldedState(next);
    try {
      window.localStorage.setItem(FOLDED_KEY, next ? 'folded' : 'open');
    } catch {
      /* the choice just is not remembered */
    }
  };
  // After React has drawn the step area, so focus lands on what was just opened.
  const focusStep = () => {
    if (folded) setFolded(false);
    requestAnimationFrame(() => stepRef.current?.focus());
  };
  return {
    open,
    tab,
    setTab: (next) => {
      setTab(next);
      if (folded) setFolded(false);
    },
    folded,
    setFolded,
    openAdd: (kind) => {
      setAdding(kind);
      setTab('step');
      // The form opens where the step's editor goes, so a folded side panel opens to show it.
      if (folded) setFolded(false);
      focusStep();
    },
    closeAdd: () => {
      const kind = open;
      setAdding(null);
      if (kind) requestAnimationFrame(() => document.getElementById(addButtonId(addPrefix, kind))?.focus());
    },
    chose: (how) => {
      setAdding(null);
      setTab('step');
      if (how === 'pointer' && folded) setFolded(false);
    },
    focusStep,
    setStepElement: (element) => {
      stepRef.current = element;
    },
    addPrefix,
  };
}

/** True while the module has no step at all: no input, setting, state, check, calculation or rule. */
export function flowIsEmpty(graph: FlowGraph, rules: RulesModel): boolean {
  return rules.rules.length === 0 && graph.nodes.every((node) => node.kind === 'decision');
}

/**
 * The Flow tab's work area: the buttons that add a step, then the chart, or where a new module's first steps go.
 *
 * From `sidePanelEm` the chart has the work area to itself and the page's side panel holds the step and the tests as two
 * tabs; the panel stays in view while the page scrolls, so the editor of a step chosen low in a tall chart opens beside
 * it rather than a screen below it. Below that width the step follows the chart here and the tests follow it.
 */
export function AuthoringFlowChartArea({
  graph,
  titles,
  chosen,
  empty,
  locked,
  panel,
  onChoose,
}: {
  graph: FlowGraph;
  titles: ReadonlyMap<string, string>;
  chosen: FlowNode | null;
  empty: boolean;
  locked: boolean;
  panel: FlowPanel;
  onChoose: (node: FlowNode, how: 'pointer' | 'keys') => void;
}) {
  return (
    <>
      <AuthoringAddBar idPrefix={panel.addPrefix} open={panel.open} disabled={locked} onOpen={panel.openAdd} />
      {empty ? (
        <FlowStart locked={locked} onOpen={panel.openAdd} />
      ) : (
        <>
          <AuthoringFlowChart
            graph={graph}
            titles={titles}
            selected={chosen?.key ?? null}
            onSelect={(node, how) => {
              panel.chose(how);
              onChoose(node, how);
            }}
            onOpen={panel.focusStep}
          />
          <HelpText>{t('flow.flowKeys')}</HelpText>
        </>
      )}
    </>
  );
}

/**
 * The Flow tab's step area: the open add form, else the chosen step's links and editor, else (until the module has a
 * rule) the three steps to a module that can be tried, ticking each off.
 */
export function AuthoringFlowStep({
  graph,
  titles,
  chosen,
  editing,
  chosenRef,
  empty,
  beside,
  rules,
  inputNames,
  commands,
  names,
  locked,
  stepInputs,
  addInputs,
  panel,
  onChangeRules,
  onAdded,
}: {
  graph: FlowGraph;
  titles: ReadonlyMap<string, string>;
  /** The step chosen in the chart, and its editor (none for the one decision of a module that makes one). */
  chosen: FlowNode | null;
  editing: AuthoringStep | null;
  /** Told the chosen step's section, which the page brings into view on a narrow screen after a tap or an add. */
  chosenRef: (element: HTMLElement | null) => void;
  empty: boolean;
  /** The step area is in the side panel: with nothing chosen it says how to choose a step there. */
  beside: boolean;
  rules: RulesModel;
  inputNames: string[];
  commands: AdapterCommandResponse[];
  names: AuthoringNames;
  /** The revision is in review or approved: steps can be read but not added or changed. */
  locked: boolean;
  stepInputs: AuthoringInputContext;
  addInputs: AddStepInputs;
  panel: FlowPanel;
  onChangeRules: (next: RulesModel) => void;
  /** A step was added; its chart key, so the page can choose it once the chart draws it. */
  onAdded: (key: string) => void;
}) {
  const { open } = panel;
  const preferredDecision =
    chosen?.kind === 'decision'
      ? chosen.name
      : chosen?.kind === 'rule'
        ? rules.rules[chosen.index]?.decision
        : undefined;
  const focusable = panel.setStepElement;

  if (open)
    return (
      <div role="group" className="authoring-flow-step" ref={focusable} tabIndex={-1} aria-label={t(addTitle(open))}>
        {empty && <StartSteps rules={rules} inputNames={inputNames} />}
        <AuthoringNamesProvider value={names}>
          <fieldset className="authoring-workbench-editor" disabled={locked}>
            <AuthoringAddStep
              key={open}
              kind={open}
              rules={rules}
              inputNames={inputNames}
              inputs={addInputs}
              preferredDecision={preferredDecision}
              onChange={onChangeRules}
              onAdded={(key) => {
                panel.chose('pointer');
                onAdded(key);
              }}
              onCancel={panel.closeAdd}
            />
          </fieldset>
        </AuthoringNamesProvider>
      </div>
    );

  if (chosen)
    return (
      <section
        ref={(element) => {
          chosenRef(element);
          focusable(element);
        }}
        tabIndex={-1}
        className="authoring-flow-selected authoring-flow-step"
        aria-label={flowNodeLabel(chosen, titles)}
      >
        <ul className="authoring-flow-links">
          {flowLinks(graph, chosen.key, titles).map((line) => (
            <li key={line}>{line}</li>
          ))}
        </ul>
        {editing ? (
          <AuthoringNamesProvider value={names}>
            <fieldset className="authoring-workbench-editor" disabled={locked}>
              <div className="authoring-flow-input">
                <AuthoringStepEditor
                  step={editing}
                  rules={rules}
                  inputNames={inputNames}
                  commands={commands}
                  inputs={stepInputs}
                  onChange={onChangeRules}
                />
              </div>
            </fieldset>
          </AuthoringNamesProvider>
        ) : (
          <Notice tone="info" announce={false}>
            {t('flow.flowOneDecision')}
          </Notice>
        )}
      </section>
    );

  if (rules.rules.length === 0)
    return (
      <div
        role="group"
        className="authoring-flow-step"
        ref={focusable}
        tabIndex={-1}
        aria-label={t('flow.flowStartTitle')}
      >
        <StartSteps rules={rules} inputNames={inputNames} />
        {!locked && (
          <div className="authoring-flow-add-actions">
            <ActionButton
              variant="primary"
              label={t(inputNames.length === 0 ? 'flow.flowAddInput' : 'flow.flowAddRule')}
              onClick={() => panel.openAdd(inputNames.length === 0 ? 'input' : 'rule')}
            />
          </div>
        )}
      </div>
    );

  return beside ? <p className="authoring-flow-idle">{t('flow.flowStepIdle')}</p> : null;
}

function addTitle(kind: AddKind) {
  return (addKinds.find((item) => item.kind === kind) ?? addKinds[0]).title;
}

/** Where a new module's first steps go, in the chart's own columns, each a button that opens its form. */
function FlowStart({ locked, onOpen }: { locked: boolean; onOpen: (kind: AddKind) => void }) {
  return (
    <div className="authoring-flow-chart authoring-flow-start" role="group" aria-label={t('flow.flowEmptyChart')}>
      <div className="authoring-flow-start-column">
        <span className="authoring-flow-start-heading">{t('flow.flowColumnSources')}</span>
        <button type="button" className="authoring-flow-slot" disabled={locked} onClick={() => onOpen('input')}>
          <span className="authoring-flow-slot-name">{t('flow.flowAddInput')}</span>
          <span className="authoring-flow-slot-hint">{t('flow.flowSlotInput')}</span>
        </button>
        <button type="button" className="authoring-flow-slot" disabled={locked} onClick={() => onOpen('setting')}>
          <span className="authoring-flow-slot-name">{t('flow.flowAddSetting')}</span>
          <span className="authoring-flow-slot-hint">{t('flow.flowSlotSetting')}</span>
        </button>
      </div>
      <div className="authoring-flow-start-column">
        <span className="authoring-flow-start-heading">{t('flow.outlineRules')}</span>
        <button type="button" className="authoring-flow-slot" disabled={locked} onClick={() => onOpen('rule')}>
          <span className="authoring-flow-slot-name">{t('flow.flowAddRule')}</span>
          <span className="authoring-flow-slot-hint">{t('flow.flowSlotRule')}</span>
        </button>
      </div>
      <div className="authoring-flow-start-column">
        <span className="authoring-flow-start-heading">{t('flow.flowResult')}</span>
        <div className="authoring-flow-start-result">
          <span className="authoring-flow-slot-name">{t('flow.flowResult')}</span>
          <span className="authoring-flow-slot-hint">{t('flow.flowSlotResult')}</span>
        </div>
      </div>
    </div>
  );
}

/** The three steps to a module that can be tried, each ticked once the module has it. */
function StartSteps({ rules, inputNames }: { rules: RulesModel; inputNames: string[] }) {
  const steps = [
    { label: t('flow.flowStartInput'), done: inputNames.length > 0 || rules.parameters.length > 0 },
    { label: t('flow.flowStartRule'), done: rules.rules.length > 0 },
    { label: t('flow.flowStartTest'), done: false },
  ];
  return (
    <div className="authoring-flow-start-steps">
      <h3 className="authoring-flow-start-title">{t('flow.flowStartTitle')}</h3>
      <ol>
        {steps.map((item) => (
          <li key={item.label} className={item.done ? 'is-done' : undefined}>
            {item.done && <CircleCheck size={16} aria-hidden="true" />}
            <span>{item.label}</span>
            {item.done && <span className="visually-hidden">{t('flow.flowStartDone')}</span>}
          </li>
        ))}
      </ol>
    </div>
  );
}
