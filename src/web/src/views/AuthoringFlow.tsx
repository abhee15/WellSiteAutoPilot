import { Suspense, lazy, useEffect, useId, useMemo, useRef, useState } from 'react';
import {
  copyGuidedModuleDraftAsNewModule,
  createGuidedModuleDraft,
  createGuidedModuleDraftVersion,
  editGuidedModuleDraft,
  submitGuidedModuleRules,
  withdrawGuidedModuleSubmission,
  getGuidedModuleDraft,
  listGuidedModuleDrafts,
  listGuidedModuleProviders,
  listConnectionAdapters,
  listLogicModules,
} from '../api/generated/v1/sdk.gen';
import type {
  AdapterCommandResponse,
  GuidedModuleDraftResponse,
  GuidedProviderResponse,
  GuidedSourceHintRequest,
} from '../api/generated/v1/types.gen';
import { FlaskConical, PanelRightClose, PanelRightOpen, SquarePen } from 'lucide-react';
import { ActionButton, ActionLink } from '../components/ActionButton';
import { ConfirmPanel, FormActions, SelectField, TextField } from '../components/FormFields';
import { PanelLoading } from '../components/LoadingIndicator';
import { HelpText } from '../components/HelpText';
import { Notice } from '../components/Notice';
import { useUnsavedChangesGuard } from '../navigationGuard';
import { PanelHeader } from '../components/common';
import { SectionTabs } from '../components/SectionTabs';
import { t } from '../localization';
import { hashFor } from '../routing';
import { CalculationsEditor, RulesEditor } from './AuthoringLogic';
import { AuditsEditor, RunStateEditor } from './AuthoringRunState';
import { text } from './inputPresentation';
import { InputsEditor } from './AuthoringInputs';
import { AuthoringOutline, outline, type AuthoringSection } from './AuthoringOutline';
import { AuthoringNamesProvider, type AuthoringNames } from './AuthoringNames';
import { AuthoringTestPanel } from './AuthoringTestPanel';
import { AuthoringFlowChartArea, AuthoringFlowStep, flowIsEmpty, useFlowPanel } from './AuthoringFlowView';
import { sidePanelEm, useStickyPanelTop, useWidthInEm } from './authoringLayout';
import { moduleOriginText } from './moduleOrigin';
import type { AuthoringStep } from './AuthoringStepEditor';
import { flowGraph } from './flowGraph';
import type { FlowNode, FlowNodeKind } from './flowGraph';
import { forgetInScenarios, renameEverywhere, usesOf } from './rulesReferences';
import { parseScenarios, type Scenario } from './AuthoringTests';
import { ParametersEditor, hasParameterProblems } from './AuthoringParameters';
import { TablesEditor } from './AuthoringTables';
import { emptyRules, logicProblems, parseRules, setInputNote } from './rulesModel';
import type { RulesModel } from './rulesModel';
import {
  inputName,
  rulesInputOf,
  blankContractManifest,
  contractIsComplete,
  inputsOf,
  parseManifest,
} from './contractManifest';
import { contentKeys, draftBody } from './authoringSavedCopy';
import type { AuthoringContent } from './authoringSavedCopy';
import { useAuthoringMode } from './useAuthoringMode';
import type { AuthoringMode } from './useAuthoringMode';
import { AuthoringCodeDraft } from './AuthoringCodeDraft';
import { AuthoringHeader } from './AuthoringHeader';
import type { AuthoringStage } from './AuthoringHeader';
import { useProviderName } from '../components/providerNames';
import './authoringFlow.css';

// The code editor brings its own libraries, so it loads only when someone opens Editor mode.
const RulesCodeEditor = lazy(() => import('./RulesCodeEditor'));

// The server explains why it refused a save (an unknown name in an expression, say); show that, not a generic line.
const detailOf = (error: unknown) =>
  typeof error === 'object' && error !== null && typeof (error as { detail?: unknown }).detail === 'string'
    ? (error as { detail: string }).detail
    : '';

/**
 * Module authoring workbench. A module is created with a name and a provider, then edited here: an outline of the
 * parts of the module, and the editor for the selected part. Parts are added to the outline as they can be run.
 */
const namePageSize = 25;
const nameKey = (value: string) => value.trim().toLowerCase();

export function AuthoringFlow({
  draftId,
  initialProvider,
  canReview = false,
}: {
  draftId?: string;
  initialProvider?: string;
  /** Whether the signed-in user can open the Reviews tab, so a submitted revision can link straight there. */
  canReview?: boolean;
}) {
  const [providers, setProviders] = useState<GuidedProviderResponse[]>([]);
  const [name, setName] = useState('');
  const [providerKey, setProviderKey] = useState(initialProvider ?? '');
  const [manifest, setManifest] = useState('');
  const [hints, setHints] = useState<GuidedSourceHintRequest[]>([]);
  const [rules, setRules] = useState<RulesModel>(emptyRules);
  const [draft, setDraft] = useState<GuidedModuleDraftResponse | null>(null);
  const [codeDraft, setCodeDraft] = useState<GuidedModuleDraftResponse | null>(null);
  // The draft as last loaded or saved; null until a draft exists on the server.
  const [saved, setSaved] = useState<AuthoringContent | null>(null);
  const [selected, setSelected] = useState<AuthoringSection>('inputs');
  // The step chosen in the Flow tab, by its kind and its place in its list, so it stays chosen while it is renamed.
  const [flowStep, setFlowStep] = useState<{ kind: FlowNodeKind; index: number } | null>(null);
  const [justSaved, setJustSaved] = useState(false);
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState<string | null>(null);
  const [scenarios, setScenarios] = useState<Scenario[]>([]);
  // The revision last submitted for review, or null while nothing has been submitted since the last edit.
  const [submitted, setSubmitted] = useState<number | null>(null);
  const [commands, setCommands] = useState<AdapterCommandResponse[]>([]);
  // Every draft's name and module, read page by page so the name field can flag a collision. Which of them count is
  // worked out below, because a new version shares its module's name on purpose.
  const [knownNames, setKnownNames] = useState<readonly { id: string; moduleId: string; key: string }[]>([]);
  const [namesOffset, setNamesOffset] = useState(0);
  // This exact version is installed, so it can no longer change; further work belongs to a new version.
  const [approved, setApproved] = useState(false);
  // The name of an approved version of this module, so a rename on a new version can say it is still that module.
  const [releasedName, setReleasedName] = useState<string | null>(null);
  const [mode, setMode] = useAuthoringMode();
  const [editorProblem, setEditorProblem] = useState<string | null>(null);
  // The code editor reads its text once, when it opens; a new key opens it again on what Revert put back.
  const [editorKey, setEditorKey] = useState(0);
  const [confirmingRevert, setConfirmingRevert] = useState(false);
  const [confirmingWithdraw, setConfirmingWithdraw] = useState(false);
  const keys = useMemo(
    () => contentKeys({ name, manifest, hints, rules, scenarios }),
    [name, manifest, hints, rules, scenarios],
  );
  const savedKeys = useMemo(() => (saved ? contentKeys(saved) : null), [saved]);
  // The module definition exactly as Save would send it, so a try on unsaved changes runs what saving would keep.
  const definition = useMemo(() => {
    const { manifestJson, sourceHints, rulesJson } = draftBody({ name, manifest, hints, rules, scenarios: [] });
    return { manifestJson, sourceHints, rulesJson };
  }, [name, manifest, hints, rules]);
  // A new module counts as changed until its first save. The definition and the scenarios are told apart because
  // Submit and the live test need the definition saved, while scenarios alone can still be changed and saved.
  const dirty = draft !== null && (savedKeys === null || keys.definition !== savedKeys.definition);
  const scenariosChanged = draft !== null && savedKeys !== null && keys.scenarios !== savedKeys.scenarios;
  // Editor text the rules model cannot read yet never reaches the model, so it counts as unsaved on its own.
  const unsaved = dirty || scenariosChanged || editorProblem !== null;
  useUnsavedChangesGuard(unsaved);
  const [leaveRefused, setLeaveRefused] = useState(false);

  useEffect(() => {
    const controller = new AbortController();
    void listGuidedModuleProviders({ signal: controller.signal })
      .then(({ data }) => {
        if (!controller.signal.aborted && data) setProviders(data);
      })
      .catch(() => undefined);
    return () => controller.abort();
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    void listGuidedModuleDrafts({ query: { offset: namesOffset, limit: namePageSize }, signal: controller.signal })
      .then(({ data }) => {
        if (controller.signal.aborted || !data) return;
        setKnownNames((current) => {
          const read = data.map((item) => {
            const parsed = parseManifest(item.manifestJson);
            return { id: item.id ?? '', moduleId: text(parsed?.moduleId), key: nameKey(text(parsed?.displayName)) };
          });
          return [...current.filter((known) => !read.some((item) => item.id === known.id)), ...read];
        });
        if (data.length === namePageSize) setNamesOffset(namesOffset + namePageSize);
      })
      .catch(() => undefined);
    return () => controller.abort();
  }, [draftId, namesOffset]);
  // The names of other modules. A draft of this same module (an earlier version, or this one) keeps the name by design.
  const ownModuleId = text(parseManifest(draft?.manifestJson ?? '')?.moduleId);
  const takenNames = useMemo(
    () =>
      new Set(
        knownNames
          .filter((item) => item.id !== draftId && !(ownModuleId !== '' && item.moduleId === ownModuleId))
          .map((item) => item.key),
      ),
    [knownNames, draftId, ownModuleId],
  );

  useEffect(() => {
    if (!draftId) return;
    setApproved(false);
    setCodeDraft(null);
    const controller = new AbortController();
    void getGuidedModuleDraft({ path: { id: draftId }, signal: controller.signal })
      .then(({ data }) => {
        if (controller.signal.aborted) return;
        if (!data?.manifestJson) {
          setFailed(t('flow.cannotOpen'));
          return;
        }
        // Code written offline has no rules to edit; it opens on its own page.
        if (data.codeRuntime) {
          setCodeDraft(data);
          return;
        }
        const loaded = parseManifest(data.manifestJson) ?? {};
        setName(text(loaded.displayName));
        setProviderKey(text(loaded.requiredAdapterKey));
        setManifest(data.manifestJson);
        setHints(data.sourceHints ?? []);
        const stored = parseRules(data.rulesJson);
        if (stored === null) {
          setFailed(t('flow.cannotOpen'));
          return;
        }
        const storedScenarios = parseScenarios(data.scenariosJson);
        setRules(stored);
        setScenarios(storedScenarios);
        setSaved({
          name: text(loaded.displayName),
          manifest: data.manifestJson,
          hints: data.sourceHints ?? [],
          rules: stored,
          scenarios: storedScenarios,
        });
        setDraft(data);
        setSubmitted(data.latestReview?.status === 'InReview' ? (data.latestReview.revision ?? null) : null);
        if (data.latestReview?.status === 'Approved') setApproved(true);
        void listLogicModules({ query: { moduleId: text(loaded.moduleId), limit: 100 }, signal: controller.signal })
          .then(({ data: installed }) => {
            if (controller.signal.aborted) return;
            if (installed?.some((item) => item.version === text(loaded.version))) setApproved(true);
            setReleasedName(installed?.find((item) => item.version !== text(loaded.version))?.displayName ?? null);
          })
          .catch(() => undefined);
      })
      .catch(() => {
        if (!controller.signal.aborted) setFailed(t('flow.cannotOpen'));
      });
    return () => controller.abort();
  }, [draftId]);

  useEffect(() => {
    if (!providerKey) return;
    const controller = new AbortController();
    void listConnectionAdapters({ signal: controller.signal })
      .then(({ data }) => {
        if (controller.signal.aborted) return;
        const adapter = data?.find((item) => item.key?.toLowerCase() === providerKey.toLowerCase());
        setCommands(adapter?.commands ?? []);
      })
      .catch(() => {
        if (!controller.signal.aborted) setCommands([]);
      });
    return () => controller.abort();
  }, [providerKey]);

  const provider = providers.find((item) => item.adapterKey === providerKey);
  const providerName = useProviderName(providers);
  const inputs = useMemo(() => (manifest ? inputsOf(manifest) : []), [manifest]);
  const inputNames = useMemo(() => inputs.map(inputName), [inputs]);
  const textInputs = useMemo(
    () => inputs.map(rulesInputOf).flatMap((input) => (input.kind === 'enum' ? [input.name] : [])),
    [inputs],
  );
  const inputUnits = useMemo(
    () =>
      new Map(
        inputs
          .map(rulesInputOf)
          .flatMap((input) => (input.kind !== 'enum' && input.unit ? [[input.name, input.unit] as const] : [])),
      ),
    [inputs],
  );
  // Renames and removals reach the whole draft: the logic, the input list's windows and the scenarios together.
  const names = useMemo<AuthoringNames>(
    () => ({
      usesOf: (kind, name) => usesOf({ rules, manifest, scenarios }, kind, name),
      rename: (kind, index, to) => {
        const next = renameEverywhere({ rules, manifest, scenarios }, inputNames, kind, index, to);
        setRules(next.rules);
        if (next.manifest !== undefined) setManifest(next.manifest);
        if (next.scenarios !== undefined) setScenarios(next.scenarios);
        setJustSaved(false);
      },
      forget: (kind, name) => {
        setScenarios((previous) => forgetInScenarios(previous, kind, name));
        // An input's note goes with the last input of its name.
        if (kind === 'input') setRules((previous) => setInputNote(previous, name, undefined));
        setJustSaved(false);
      },
      reshape: (change) => {
        const next = change({ rules, manifest, scenarios });
        setRules(next.rules);
        if (next.manifest !== undefined) setManifest(next.manifest);
        if (next.scenarios !== undefined) setScenarios(next.scenarios);
        setJustSaved(false);
      },
      textInputs,
      inputUnits,
    }),
    [rules, manifest, scenarios, inputNames, textInputs, inputUnits],
  );
  const counts: Record<AuthoringSection, number> = {
    inputs: inputs.length,
    parameters: rules.parameters.length,
    tables: rules.tables?.length ?? 0,
    audits: rules.audits?.length ?? 0,
    calculations: rules.calculations.length,
    rules: rules.rules.length,
    state: (rules.state?.length ?? 0) + (rules.clearAlarms?.length ?? 0),
  };
  const graph = useMemo(() => flowGraph(rules, inputNames), [rules, inputNames]);
  const decisionTitles = useMemo(
    () => new Map((rules.decisions ?? []).flatMap((item) => (item.title ? [[item.id, item.title] as const] : []))),
    [rules.decisions],
  );
  // A step added from the Flow tab is chosen once the chart has drawn it, so its editor opens straight away.
  const [justAdded, setJustAdded] = useState<string | null>(null);
  const addedNode = justAdded ? graph.nodes.find((node) => node.key === justAdded) : undefined;
  if (addedNode) {
    setJustAdded(null);
    setFlowStep({ kind: addedNode.kind, index: addedNode.index });
  }
  const flowNode = flowStep
    ? (graph.nodes.find((node) => node.kind === flowStep.kind && node.index === flowStep.index) ?? null)
    : null;
  // A step chosen with a tap or just added is brought into view, since on a narrow screen its editor opens below the
  // chart. Arrow keys leave the page where it is, so the chart they move through stays in sight.
  const chosenStep = useRef<HTMLElement>(null);
  const revealChosen = useRef(false);
  const flowKey = flowNode?.key ?? null;
  useEffect(() => {
    if (!revealChosen.current || flowKey === null) return;
    revealChosen.current = false;
    chosenStep.current?.scrollIntoView?.({ block: 'nearest' });
  }, [flowKey]);
  // From sidePanelEm the Flow tab's chosen step and the tests share a panel on the right, as two tabs.
  const [body, setBody] = useState<HTMLElement | null>(null);
  const [side, setSide] = useState<HTMLElement | null>(null);
  const bodyEm = useWidthInEm(body);
  const flowBeside = mode === 'flow' && bodyEm !== null && bodyEm >= sidePanelEm;
  useStickyPanelTop(side);
  const sideId = useId();
  const flowEmpty = flowIsEmpty(graph, rules);
  const logicIssues = logicProblems(rules, inputNames);
  const inReview = submitted !== null;
  const locked = approved || inReview;
  const flowPanel = useFlowPanel({ empty: flowEmpty, hasRules: rules.rules.length > 0, locked });
  // A returned or withdrawn review closes the revision it was for; submitting again always takes a newer revision.
  const closedReview =
    draft?.latestReview && (draft.revision ?? 0) <= (draft.latestReview.revision ?? 0) ? draft.latestReview : null;
  // The reviewer asked for changes, so the author makes one before submitting again.
  const needsRevisionAfterFeedback = closedReview?.status === 'ChangesRequested';
  // The author took the revision back themselves, so it may go back unchanged: Submit saves it as a new revision first.
  const resubmitAfterWithdrawal = closedReview?.status === 'Withdrawn';
  const problemSections: Partial<Record<AuthoringSection, true>> = {
    ...(!contractIsComplete(manifest) && { inputs: true }),
    ...(hasParameterProblems(rules, inputNames) && { parameters: true }),
    ...(logicIssues.tables && { tables: true }),
    ...(logicIssues.audits && { audits: true }),
    ...(logicIssues.calculations && { calculations: true }),
    ...(logicIssues.rules && { rules: true }),
    ...(logicIssues.state && { state: true }),
  };
  const canSave =
    draft !== null && !locked && Object.keys(problemSections).length === 0 && (dirty || scenariosChanged) && !busy;

  const canSubmit =
    draft !== null &&
    !dirty &&
    rules.rules.length > 0 &&
    scenarios.length > 0 &&
    !scenariosChanged &&
    !busy &&
    !inReview &&
    !needsRevisionAfterFeedback;

  const problemParts = outline
    .filter((item) => problemSections[item.id])
    .map((item) => t(item.label).toLowerCase())
    .join(', ');

  // Say why saving is unavailable instead of leaving a silently disabled button.
  const saveBlocker =
    draft === null || busy || !(dirty || scenariosChanged) || Object.keys(problemSections).length === 0
      ? null
      : t('flow.saveNeedAttention', { parts: problemParts });

  // Tests run the definition on screen. Changes Save would refuse cannot be tried either, and editor text the model
  // cannot read yet is not what would run, so both say why rather than quietly running something else.
  const testBlocker =
    editorProblem !== null
      ? t('flow.testEditorProblem')
      : dirty && Object.keys(problemSections).length > 0
        ? t('flow.testNeedAttention', { parts: problemParts })
        : null;

  // Say why submitting is unavailable instead of leaving a silently disabled button.
  const submitBlocker =
    draft === null || canSubmit || submitted !== null || busy
      ? null
      : dirty || scenariosChanged
        ? t('flow.submitSaveFirst')
        : needsRevisionAfterFeedback
          ? t('flow.submitChangeFirst')
          : rules.rules.length === 0
            ? t('flow.submitNeedRule')
            : t('flow.submitNeedScenario');

  // `sent` is what this save stores; edits made while it is under way stay unsaved, because they differ from it.
  async function persist(sent: AuthoringContent) {
    const body = draftBody(sent);
    const { data, error } =
      draft?.id && draft.revision
        ? await editGuidedModuleDraft({ path: { id: draft.id }, body: { ...body, expectedRevision: draft.revision } })
        : await createGuidedModuleDraft({ body });
    if (!data) throw new Error(detailOf(error));
    // Point the address at the saved draft so a reload or a bookmark reopens it; replaceState does not remount the editor.
    if (!draft?.id && data.id)
      window.history.replaceState(window.history.state, '', hashFor('authoring', 'draft:' + data.id));
    setDraft(data);
    setSaved(sent);
    setSubmitted(null);
    return data;
  }

  // A review decision taken elsewhere (the reviewer approved or returned it) wins over this page's stale view.
  async function refreshReviewState(id: string) {
    const { data } = await getGuidedModuleDraft({ path: { id } });
    if (!data) return;
    setDraft(data);
    setSubmitted(data.latestReview?.status === 'InReview' ? (data.latestReview.revision ?? null) : null);
    if (data.latestReview?.status === 'Approved') setApproved(true);
  }

  async function withdraw() {
    setConfirmingWithdraw(false);
    await run(async () => {
      if (!draft?.id || submitted === null) return;
      const { data, error } = await withdrawGuidedModuleSubmission({ path: { id: draft.id, revision: submitted } });
      if (!data) {
        await refreshReviewState(draft.id);
        throw new Error(detailOf(error));
      }
      setDraft({ ...draft, latestReview: data });
      setSubmitted(null);
    });
  }

  async function run(action: () => Promise<void>) {
    setBusy(true);
    setFailed(null);
    try {
      await action();
    } catch (error) {
      setFailed(error instanceof Error && error.message ? error.message : t('flow.saveFailed'));
    } finally {
      setBusy(false);
    }
  }

  function edit(next: string) {
    setManifest(next);
    setJustSaved(false);
  }

  function editScenarios(change: (previous: Scenario[]) => Scenario[]) {
    setScenarios(change);
    setJustSaved(false);
  }

  function editRules(next: RulesModel) {
    setRules(next);
    setJustSaved(false);
  }

  /** Puts every part of the page back as it was last loaded or saved. Nothing is sent to the server. */
  function revertToSaved() {
    if (!saved) return;
    setName(saved.name);
    setManifest(saved.manifest);
    setHints(saved.hints);
    setRules(saved.rules);
    setScenarios(saved.scenarios);
    setEditorProblem(null);
    setLeaveRefused(false);
    setEditorKey((key) => key + 1);
    setConfirmingRevert(false);
    setFailed(null);
    setJustSaved(false);
  }

  function modeTabs(): { id: AuthoringMode; label: string }[] {
    return [
      { id: 'workflow', label: t('flow.modeWorkflow') },
      { id: 'flow', label: t('flow.modeFlow') },
      { id: 'editor', label: t('flow.modeEditor') },
    ];
  }

  // Text the rules model cannot hold stays in the editor, so leaving would lose it; say why instead.
  function switchMode(next: AuthoringMode) {
    setLeaveRefused(next !== 'editor' && editorProblem !== null);
    if (next !== 'editor' && editorProblem !== null) return;
    setMode(next);
  }

  // The step editor for a chart node. An input is named by its id, which it keeps while the list around it changes; the
  // one decision of a module that makes one is not a step of its own, so it has no editor.
  function stepOf(node: FlowNode): AuthoringStep | null {
    switch (node.kind) {
      case 'input':
        return inputs[node.index] ? { kind: 'input', id: text(inputs[node.index].id) } : null;
      case 'setting':
        return { kind: 'parameter', index: node.index };
      case 'check':
        return { kind: 'audit', index: node.index };
      case 'decision':
        return node.name === '' ? null : { kind: 'decision', index: node.index };
      default:
        return { kind: node.kind, index: node.index };
    }
  }

  function changeHint(inputId: string, next: GuidedSourceHintRequest | null) {
    setHints((previous) => [...previous.filter((item) => item.inputId !== inputId), ...(next ? [next] : [])]);
    setJustSaved(false);
  }

  if (codeDraft) return <AuthoringCodeDraft key={codeDraft.id} draft={codeDraft} canReview={canReview} />;

  if (!draft && draftId) {
    return (
      <div className="authoring-flow">
        {failed ? (
          <Notice tone="error">{failed}</Notice>
        ) : (
          <Notice tone="info" announce={false}>
            {t('flow.opening')}
          </Notice>
        )}
      </div>
    );
  }

  if (!draft) {
    return (
      <section className="panel authoring-new" aria-label={t('flow.newModule')}>
        <PanelHeader
          title={t('flow.newModule')}
          actions={<ActionLink href={hashFor('authoring')} label={t('flow.allModules')} variant="secondary" />}
        />
        <form
          className="authoring-flow-fields"
          onSubmit={(event) => {
            event.preventDefault();
            // Nothing is stored until the author saves, so abandoning a new module leaves no empty draft behind.
            setManifest(blankContractManifest(name.trim(), providerKey));
            setDraft({});
          }}
        >
          <TextField
            label={t('flow.name')}
            maxLength={128}
            required
            value={name}
            helper={
              name.trim() !== '' && takenNames.has(nameKey(name))
                ? t('flow.nameTaken', { name: name.trim() })
                : undefined
            }
            onChange={(event) => setName(event.target.value)}
          />
          <SelectField
            label={t('flow.provider')}
            required
            value={providerKey}
            onChange={(event) => setProviderKey(event.target.value)}
          >
            <option value="">{t('flow.chooseProvider')}</option>
            {providers.map((item) => (
              <option key={item.adapterKey} value={item.adapterKey ?? ''}>
                {providerName(item.adapterKey)}
              </option>
            ))}
          </SelectField>
          <ActionButton
            type="submit"
            label={t('flow.create')}
            variant="primary"
            disabled={!name.trim() || !providerKey}
          />
        </form>
      </section>
    );
  }

  const flowEditing = flowNode ? stepOf(flowNode) : null;
  const origin = moduleOriginText(draft?.origin);
  // The reviewer asked for changes to this revision and nothing newer is in review: their reason must be read, so it
  // is a notice under the header rather than a quiet line.
  const changesRequested =
    !approved &&
    !inReview &&
    draft.latestReview?.status === 'ChangesRequested' &&
    typeof draft.latestReview.revision === 'number' &&
    Boolean(draft.latestReview.reason);
  const stage: AuthoringStage = approved
    ? 'approved'
    : inReview
      ? 'inReview'
      : changesRequested
        ? 'changesRequested'
        : 'draft';
  // What the module's state means, said once under the name; the status beside the name already names the state.
  const stageNote = approved
    ? t('flow.approvedLocked')
    : inReview
      ? t('flow.submitted', { revision: submitted ?? 0 })
      : resubmitAfterWithdrawal
        ? t('flow.withdrawn', { revision: closedReview?.revision ?? 0 })
        : null;
  const nameMessage =
    locked || name.trim() === ''
      ? undefined
      : takenNames.has(nameKey(name))
        ? t('flow.nameTaken', { name: name.trim() })
        : releasedName && nameKey(name) !== nameKey(releasedName)
          ? t('flow.renameSameModule', { name: releasedName })
          : undefined;
  // The button pressed is replaced as the side panel folds or opens, so focus moves to its counterpart once drawn.
  const focusAfterDraw = (id: string) => requestAnimationFrame(() => document.getElementById(id)?.focus());
  const testsTabLabel =
    scenarios.length > 0 ? t('flow.flowTabTestsCount', { count: scenarios.length }) : t('flow.flowTabTests');
  const flowStepArea = (
    <AuthoringFlowStep
      graph={graph}
      titles={decisionTitles}
      chosen={flowNode}
      editing={flowEditing}
      chosenRef={(element) => {
        chosenStep.current = element;
      }}
      empty={flowEmpty}
      beside={flowBeside}
      rules={rules}
      inputNames={inputNames}
      commands={commands}
      names={names}
      locked={locked}
      stepInputs={{
        manifest,
        externalSources: provider?.externalSources ?? [],
        hints,
        onEdit: edit,
        onHint: changeHint,
      }}
      addInputs={{
        providerKey,
        externalSources: provider?.externalSources ?? [],
        manifest,
        onEdit: edit,
        onHint: changeHint,
      }}
      panel={flowPanel}
      onChangeRules={editRules}
      onAdded={(key) => {
        revealChosen.current = true;
        setJustAdded(key);
      }}
    />
  );
  const testPanel = (
    <AuthoringTestPanel
      draft={draft ? { id: draft.id ?? '', revision: draft.revision ?? 0 } : null}
      saved={!dirty}
      scenariosSaved={!scenariosChanged}
      unsaved={dirty ? definition : null}
      blocked={testBlocker}
      locked={locked}
      inputs={inputs.map(rulesInputOf)}
      liveInputs={inputs.map((input) => ({
        id: text(input.id),
        quantity: text(input.quantity),
        name: inputName(input),
      }))}
      rules={rules}
      scenarios={scenarios}
      onChangeScenarios={editScenarios}
    />
  );
  return (
    <div className="authoring-workbench">
      <AuthoringHeader
        provider={providerKey ? providerName(providerKey) : ''}
        version={text(parseManifest(manifest)?.version) || undefined}
        stage={stage}
        title={
          locked ? (
            <h2 className="authoring-header-name" title={name}>
              {name.trim() || t('flow.untitled')}
            </h2>
          ) : (
            <>
              {/* The field is the page's title; this keeps a heading in the outline for screen readers. */}
              <h2 className="visually-hidden">{name.trim() || t('flow.untitled')}</h2>
              <TextField
                label={t('flow.moduleName')}
                hideLabel
                maxLength={128}
                value={name}
                aria-describedby={nameMessage ? 'authoring-name-message' : undefined}
                onChange={(event) => {
                  setName(event.target.value);
                  setJustSaved(false);
                }}
              />
            </>
          )
        }
        titleNote={nameMessage && <HelpText id="authoring-name-message">{nameMessage}</HelpText>}
        note={(origin || stageNote) && <p>{[stageNote, origin && origin + '.'].filter(Boolean).join(' ')}</p>}
        actionNote={
          (justSaved && !unsaved) || (!locked && (saveBlocker || submitBlocker)) ? (
            <>
              {justSaved && !unsaved && <HelpText announce>{t('flow.saved')}</HelpText>}
              {!locked && saveBlocker && <HelpText id="authoring-save-blocker">{saveBlocker}</HelpText>}
              {!locked && submitBlocker && <HelpText id="authoring-submit-blocker">{submitBlocker}</HelpText>}
            </>
          ) : undefined
        }
        actions={
          <>
            {approved && (
              <>
                {/* Gap 11, ADR-016: a separate module with its own id, as opposed to a new version of this one. */}
                <ActionButton
                  label={t('flow.copyAsNewModule')}
                  busy={busy}
                  onClick={() =>
                    void run(async () => {
                      if (!draft?.id) return;
                      const { data, error } = await copyGuidedModuleDraftAsNewModule({ path: { id: draft.id } });
                      if (!data?.id) throw new Error(detailOf(error));
                      window.location.hash = hashFor('authoring', 'draft:' + data.id);
                    })
                  }
                />
                <ActionButton
                  label={t('flow.newVersion')}
                  variant="primary"
                  busy={busy}
                  onClick={() =>
                    void run(async () => {
                      if (!draft?.id) return;
                      const { data, error } = await createGuidedModuleDraftVersion({ path: { id: draft.id } });
                      if (!data?.id) throw new Error(detailOf(error));
                      window.location.hash = hashFor('authoring', 'draft:' + data.id);
                    })
                  }
                />
              </>
            )}
            {!approved && submitted !== null && (
              <>
                <ActionButton
                  label={t('flow.withdraw')}
                  disabled={busy || confirmingWithdraw}
                  onClick={() => setConfirmingWithdraw(true)}
                />
                {canReview && draft?.id && (
                  <ActionLink
                    href={hashFor('authoring', `${draft.id}/${submitted}`)}
                    label={t('flow.goToReview')}
                    variant="secondary"
                  />
                )}
              </>
            )}
            {!approved && !inReview && (
              <>
                {saved && unsaved && (
                  <ActionButton
                    label={t('flow.revert')}
                    disabled={busy || confirmingRevert}
                    onClick={() => setConfirmingRevert(true)}
                  />
                )}
                <ActionButton
                  label={t('flow.submit')}
                  disabled={!canSubmit}
                  aria-describedby={submitBlocker ? 'authoring-submit-blocker' : undefined}
                  onClick={() =>
                    void run(async () => {
                      if (!draft?.id || !draft.revision) return;
                      // A withdrawn revision cannot be submitted twice, so unchanged content goes back as a new one.
                      const revision = resubmitAfterWithdrawal
                        ? (await persist({ name, manifest, hints, rules, scenarios })).revision
                        : draft.revision;
                      const { data, error } = await submitGuidedModuleRules({
                        path: { id: draft.id },
                        body: { expectedRevision: revision, cases: scenarios },
                      });
                      if (!data) throw new Error(detailOf(error));
                      setSubmitted(data.revision ?? draft.revision);
                    })
                  }
                />
                <ActionButton
                  label={t('flow.save')}
                  variant="primary"
                  busy={busy}
                  disabled={!canSave}
                  aria-describedby={saveBlocker ? 'authoring-save-blocker' : undefined}
                  onClick={() =>
                    void run(async () => {
                      await persist({ name, manifest, hints, rules, scenarios });
                      setJustSaved(true);
                    })
                  }
                />
              </>
            )}
          </>
        }
      >
        {failed && <Notice tone="error">{failed}</Notice>}
        {changesRequested && (
          <Notice tone="info">
            {t('flow.changesRequested', {
              revision: draft.latestReview?.revision ?? 0,
              reason: draft.latestReview?.reason ?? '',
            })}
          </Notice>
        )}
        {!locked && saved && unsaved && confirmingRevert && (
          <ConfirmPanel title={t('flow.revertTitle')} level={3} focusOnOpen>
            <p className="ui-section-hint">{t('flow.revertBody')}</p>
            <FormActions>
              <ActionButton label={t('flow.revertNo')} onClick={() => setConfirmingRevert(false)} />
              <ActionButton variant="primary" label={t('flow.revertYes')} onClick={revertToSaved} />
            </FormActions>
          </ConfirmPanel>
        )}
        {inReview && confirmingWithdraw && (
          <ConfirmPanel title={t('flow.withdrawTitle', { revision: submitted ?? 0 })} level={3} focusOnOpen>
            <p className="ui-section-hint">{t('flow.withdrawBody')}</p>
            <FormActions>
              <ActionButton label={t('flow.withdrawNo')} onClick={() => setConfirmingWithdraw(false)} />
              <ActionButton variant="primary" label={t('flow.withdrawYes')} onClick={() => void withdraw()} />
            </FormActions>
          </ConfirmPanel>
        )}
      </AuthoringHeader>
      <SectionTabs
        prefix="authoring-mode"
        label={t('flow.modeLabel')}
        panelId="authoring-mode-panel"
        selected={mode}
        tabs={modeTabs()}
        onSelect={switchMode}
      />
      {editorProblem && leaveRefused && (
        <Notice tone="error">{t('flow.editorStay', { problem: editorProblem })}</Notice>
      )}
      <div
        ref={setBody}
        className={
          'authoring-workbench-body authoring-workbench-body-' +
          mode +
          (flowBeside && flowPanel.folded ? ' is-side-folded' : '')
        }
        role="tabpanel"
        id="authoring-mode-panel"
        aria-labelledby={'authoring-mode-tab-' + mode}
      >
        {/* Names the open tab in the outline, so its sections (h4) sit under it rather than straight under the module. */}
        <h3 className="visually-hidden">{modeTabs().find((tab) => tab.id === mode)?.label}</h3>
        {mode === 'flow' ? (
          <div className="authoring-flow-pane">
            <AuthoringFlowChartArea
              graph={graph}
              titles={decisionTitles}
              chosen={flowNode}
              empty={flowEmpty}
              locked={locked}
              panel={flowPanel}
              onChoose={(node, how) => {
                revealChosen.current = how === 'pointer' && node.key !== flowKey;
                setFlowStep({ kind: node.kind, index: node.index });
              }}
            />
            {!flowBeside && flowStepArea}
          </div>
        ) : mode === 'editor' ? (
          <div className="authoring-code-pane">
            <Suspense fallback={<PanelLoading label={t('flow.editorLoading')} />}>
              <RulesCodeEditor
                key={editorKey}
                draftId={draft.id}
                rules={rules}
                inputs={inputs.map(rulesInputOf)}
                readOnly={locked}
                onChange={editRules}
                onProblem={setEditorProblem}
              />
            </Suspense>
          </div>
        ) : (
          <>
            <AuthoringOutline selected={selected} counts={counts} problems={problemSections} onSelect={setSelected} />
            <div className="authoring-workbench-main">
              <AuthoringNamesProvider value={names}>
                <fieldset className="authoring-workbench-editor" disabled={locked}>
                  {selected === 'parameters' && (
                    <ParametersEditor rules={rules} takenNames={inputNames} onChange={editRules} />
                  )}
                  {selected === 'tables' && <TablesEditor rules={rules} inputNames={inputNames} onChange={editRules} />}
                  {selected === 'calculations' && (
                    <CalculationsEditor rules={rules} inputNames={inputNames} onChange={editRules} />
                  )}
                  {selected === 'audits' && <AuditsEditor rules={rules} inputNames={inputNames} onChange={editRules} />}
                  {selected === 'state' && (
                    <RunStateEditor rules={rules} inputNames={inputNames} onChange={editRules} />
                  )}
                  {selected === 'rules' && (
                    <RulesEditor rules={rules} inputNames={inputNames} commands={commands} onChange={editRules} />
                  )}
                  {selected === 'inputs' && (
                    <InputsEditor
                      providerKey={providerKey}
                      externalSources={provider?.externalSources ?? []}
                      manifest={manifest}
                      hints={hints}
                      onEdit={edit}
                      onHint={changeHint}
                      notes={rules.inputNotes}
                      onNote={(name, note) => editRules(setInputNote(rules, name, note))}
                    />
                  )}
                </fieldset>
              </AuthoringNamesProvider>
            </div>
          </>
        )}
        <div
          ref={setSide}
          className="authoring-workbench-side"
          role={flowBeside ? 'region' : undefined}
          aria-label={flowBeside ? t('flow.flowSidePanel') : undefined}
        >
          {flowBeside &&
            (flowPanel.folded ? (
              // Folded: a strip that brings the panel back on either tab, so the chart has the whole width.
              <div className="authoring-side-rail">
                <ActionButton
                  icon={PanelRightOpen}
                  iconOnly
                  id={sideId + '-show'}
                  label={t('flow.flowShowPanel')}
                  onClick={() => {
                    flowPanel.setFolded(false);
                    focusAfterDraw(sideId + '-hide');
                  }}
                />
                <ActionButton
                  icon={SquarePen}
                  iconOnly
                  label={t('flow.flowTabStep')}
                  onClick={() => {
                    flowPanel.setTab('step');
                    focusAfterDraw(sideId + '-tab-step');
                  }}
                />
                <ActionButton
                  icon={FlaskConical}
                  iconOnly
                  label={testsTabLabel}
                  onClick={() => {
                    flowPanel.setTab('tests');
                    focusAfterDraw(sideId + '-tab-tests');
                  }}
                />
              </div>
            ) : (
              <div className="authoring-side-head">
                <SectionTabs
                  prefix={sideId}
                  label={t('flow.flowSidePanel')}
                  selected={flowPanel.tab}
                  tabs={[
                    { id: 'step', label: t('flow.flowTabStep') },
                    { id: 'tests', label: testsTabLabel },
                  ]}
                  onSelect={flowPanel.setTab}
                />
                <ActionButton
                  icon={PanelRightClose}
                  iconOnly
                  id={sideId + '-hide'}
                  label={t('flow.flowHidePanel')}
                  onClick={() => {
                    flowPanel.setFolded(true);
                    focusAfterDraw(sideId + '-show');
                  }}
                />
              </div>
            ))}
          {flowBeside && (
            <div
              role="tabpanel"
              className="authoring-side-step"
              id={sideId + '-step'}
              aria-labelledby={sideId + '-tab-step'}
              hidden={flowPanel.folded || flowPanel.tab !== 'step'}
            >
              {flowStepArea}
            </div>
          )}
          {/* The tests stay in one place in the page whatever the tab or layout, so a run's results and the well chosen
              for a live try are kept while the author moves between tabs and steps. */}
          <div
            role={flowBeside ? 'tabpanel' : undefined}
            id={sideId + '-tests'}
            aria-labelledby={flowBeside ? sideId + '-tab-tests' : undefined}
            hidden={flowBeside && (flowPanel.folded || flowPanel.tab !== 'tests')}
          >
            {testPanel}
          </div>
        </div>
      </div>
    </div>
  );
}
