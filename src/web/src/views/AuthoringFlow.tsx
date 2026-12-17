import { Suspense, lazy, useEffect, useMemo, useState } from 'react';
import { CircleAlert, Trash2 } from 'lucide-react';
import {
  createGuidedModuleDraft,
  createGuidedModuleDraftVersion,
  editGuidedModuleDraft,
  submitGuidedModuleRules,
  withdrawGuidedModuleSubmission,
  getGuidedModuleDraft,
  getGuidedModuleAuthoringGuidance,
  listGuidedModuleDrafts,
  listGuidedModuleProviders,
  listConnectionAdapters,
  listLogicModules,
} from '../api/generated/v1/sdk.gen';
import type {
  AdapterCommandResponse,
  GuidedAuthoringGuidanceResponse,
  GuidedModuleDraftResponse,
  GuidedProviderResponse,
  GuidedSourceHintRequest,
} from '../api/generated/v1/types.gen';
import { ActionButton, ActionLink } from '../components/ActionButton';
import { ConfirmPanel, FormActions, NumberField, RadioGroup, SelectField, TextField } from '../components/FormFields';
import { PanelLoading } from '../components/LoadingIndicator';
import { HelpText } from '../components/HelpText';
import { Notice } from '../components/Notice';
import { Section } from '../components/Section';
import { useUnsavedChangesGuard } from '../navigationGuard';
import { PanelHeader } from '../components/common';
import { SectionTabs } from '../components/SectionTabs';
import { t } from '../localization';
import type { MessageKey } from '../localization';
import { hashFor } from '../routing';
import { loadAdapterOperations } from './adapterOperations';
import { CalculationsEditor, RulesEditor } from './AuthoringLogic';
import { AuditsEditor, RunStateEditor } from './AuthoringRunState';
import { CardHead } from './AuthoringCard';
import { GuidedLivePreview } from './GuidedLivePreview';
import { TestsEditor, parseScenarios, type Scenario } from './AuthoringTests';
import { ParametersEditor, hasParameterProblems } from './AuthoringParameters';
import { emptyRules, logicProblems, parseRules } from './rulesModel';
import type { RulesModel } from './rulesModel';
import {
  addCurrentInput,
  addDailyInput,
  addHistoryInput,
  addReportedInput,
  inputName,
  inputIsOptional,
  dailyCapability,
  historyAggregations,
  historyCapability,
  rulesInputOf,
  setpointCapability,
  setpointQuantity,
  alarmCapability,
  alarmCountUnit,
  alarmQuantity,
  wellTestCapability,
  wellTestValidCapability,
  blankContractManifest,
  contractIsComplete,
  inputsOf,
  parseManifest,
  peekNextInputId,
  removeInput,
  setInputMaximumAge,
  setInputOptional,
  sourceOptionsFrom,
} from './contractManifest';
import type { HistoryAggregation, SourceOption } from './contractManifest';
import { contentKeys, draftBody } from './authoringSavedCopy';
import type { AuthoringContent } from './authoringSavedCopy';
import { useAuthoringMode } from './useAuthoringMode';
import type { AuthoringMode } from './useAuthoringMode';
import './authoringFlow.css';

// The code editor brings its own libraries, so it loads only when someone opens Editor mode.
const RulesCodeEditor = lazy(() => import('./RulesCodeEditor'));

// Where a reading can come from. Each kind is added here once its readings can be listed and run.
const inputSources = ['current', 'daily', 'wellTest', 'wellTestValid', 'setpoint', 'history'] as const;
const otherField = '__other';
// A provider's own point name, as the server accepts it (see AdapterReadRules.IsPointName).
const pointNamePattern = /^[A-Za-z][A-Za-z0-9_]{0,31}$/;

/** The provider's own point name and an optional unit, with the registered readings offered as suggestions only. */
function PointFields({
  name,
  unit,
  suggestions,
  onName,
  onUnit,
}: {
  name: string;
  unit: string;
  suggestions: readonly SourceOption[];
  onName: (name: string) => void;
  onUnit: (unit: string) => void;
}) {
  return (
    <>
      <TextField
        label={t('flow.pointName')}
        helper={t('flow.pointNameHelp')}
        list="flow-point-suggestions"
        value={name}
        maxLength={32}
        onChange={(event) => onName(event.target.value.trim())}
      />
      <datalist id="flow-point-suggestions">
        {suggestions.map((option) => (
          <option key={option.quantity} value={option.quantity} />
        ))}
      </datalist>
      <TextField
        label={t('flow.dailyUnit')}
        helper={t('flow.pointUnitHelp')}
        value={unit}
        maxLength={32}
        onChange={(event) => onUnit(event.target.value)}
      />
    </>
  );
}

/** A controller setpoint, typed directly: there is no catalogue to pick from, so the module author names the data
 * group, an optional ordinal distinguishing repeated groups, the element within it, and the unit it is stored in. */
function SetpointFields({
  group,
  ordinal,
  elementId,
  unit,
  onGroup,
  onOrdinal,
  onElement,
  onUnit,
}: {
  group: string;
  ordinal: string;
  elementId: string;
  unit: string;
  onGroup: (group: string) => void;
  onOrdinal: (ordinal: string) => void;
  onElement: (elementId: string) => void;
  onUnit: (unit: string) => void;
}) {
  return (
    <>
      <TextField
        label={t('flow.setpointGroup')}
        helper={t('flow.setpointGroupHelp')}
        value={group}
        maxLength={64}
        onChange={(event) => onGroup(event.target.value.trim())}
      />
      <NumberField
        label={t('flow.setpointOrdinal')}
        optional
        helper={t('flow.setpointOrdinalHelp')}
        min={0}
        step={1}
        value={ordinal}
        onChange={(event) => onOrdinal(event.target.value)}
      />
      <TextField
        label={t('flow.setpointElement')}
        helper={t('flow.setpointElementHelp')}
        value={elementId}
        maxLength={64}
        onChange={(event) => onElement(event.target.value.trim())}
      />
      <TextField
        label={t('flow.dailyUnit')}
        helper={t('flow.setpointUnitHelp')}
        value={unit}
        maxLength={64}
        onChange={(event) => onUnit(event.target.value)}
      />
    </>
  );
}
export const sourceLabels = {
  current: 'flow.sourceCurrent',
  daily: 'flow.sourceDaily',
  wellTest: 'flow.sourceWellTest',
  wellTestValid: 'flow.sourceWellTestValid',
  setpoint: 'flow.sourceSetpoint',
  alarm: 'flow.sourceAlarm',
  history: 'flow.sourceHistory',
  external: 'flow.sourceExternal',
} as const;
const defaultWindowMinutes = 60;
export const sourceOf = (capability: unknown): keyof typeof sourceLabels =>
  capability === dailyCapability
    ? 'daily'
    : capability === wellTestCapability
      ? 'wellTest'
      : capability === wellTestValidCapability
        ? 'wellTestValid'
        : capability === setpointCapability
          ? 'setpoint'
          : capability === alarmCapability
            ? 'alarm'
            : 'current';
export const aggregationLabels: Record<HistoryAggregation, MessageKey> = {
  last: 'flow.aggregationLast',
  min: 'flow.aggregationMin',
  max: 'flow.aggregationMax',
  average: 'flow.aggregationAverage',
  sum: 'flow.aggregationSum',
  count: 'flow.aggregationCount',
};

export const text = (value: unknown) => (typeof value === 'string' ? value : '');

// The server explains why it refused a save (an unknown name in an expression, say); show that, not a generic line.
const detailOf = (error: unknown) =>
  typeof error === 'object' && error !== null && typeof (error as { detail?: unknown }).detail === 'string'
    ? (error as { detail: string }).detail
    : '';

type Section = 'inputs' | 'parameters' | 'audits' | 'calculations' | 'rules' | 'state' | 'tests';
const outline: {
  id: Section;
  label:
    | 'flow.outlineInputs'
    | 'flow.outlineParameters'
    | 'flow.outlineAudits'
    | 'flow.outlineCalculations'
    | 'flow.outlineRules'
    | 'flow.outlineState'
    | 'flow.outlineTests';
}[] = [
  { id: 'inputs', label: 'flow.outlineInputs' },
  { id: 'parameters', label: 'flow.outlineParameters' },
  { id: 'audits', label: 'flow.outlineAudits' },
  { id: 'calculations', label: 'flow.outlineCalculations' },
  { id: 'rules', label: 'flow.outlineRules' },
  { id: 'state', label: 'flow.outlineState' },
  { id: 'tests', label: 'flow.outlineTests' },
];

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
  // The draft as last loaded or saved; null until a draft exists on the server.
  const [saved, setSaved] = useState<AuthoringContent | null>(null);
  const [selected, setSelected] = useState<Section>('inputs');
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
    const controller = new AbortController();
    void getGuidedModuleDraft({ path: { id: draftId }, signal: controller.signal })
      .then(({ data }) => {
        if (controller.signal.aborted) return;
        if (!data?.manifestJson || data.definition) {
          setFailed(t('flow.cannotOpen'));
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
            if (!controller.signal.aborted && installed?.some((item) => item.version === text(loaded.version)))
              setApproved(true);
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
  const inputs = useMemo(() => (manifest ? inputsOf(manifest) : []), [manifest]);
  const inputNames = useMemo(() => inputs.map(inputName), [inputs]);
  const counts: Record<Section, number> = {
    inputs: inputs.length,
    parameters: rules.parameters.length,
    audits: rules.audits?.length ?? 0,
    calculations: rules.calculations.length,
    rules: rules.rules.length,
    state: (rules.state?.length ?? 0) + (rules.clearAlarms?.length ?? 0),
    tests: 0,
  };
  const logicIssues = logicProblems(rules, inputNames);
  const inReview = submitted !== null;
  const locked = approved || inReview;
  // A returned or withdrawn review closes the revision it was for; submitting again always takes a newer revision.
  const closedReview =
    draft?.latestReview && (draft.revision ?? 0) <= (draft.latestReview.revision ?? 0) ? draft.latestReview : null;
  // The reviewer asked for changes, so the author makes one before submitting again.
  const needsRevisionAfterFeedback = closedReview?.status === 'ChangesRequested';
  // The author took the revision back themselves, so it may go back unchanged: Submit saves it as a new revision first.
  const resubmitAfterWithdrawal = closedReview?.status === 'Withdrawn';
  const problemSections: Partial<Record<Section, true>> = {
    ...(!contractIsComplete(manifest) && { inputs: true }),
    ...(hasParameterProblems(rules, inputNames) && { parameters: true }),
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

  // Say why saving is unavailable instead of leaving a silently disabled button.
  const saveBlocker =
    draft === null || busy || !(dirty || scenariosChanged) || Object.keys(problemSections).length === 0
      ? null
      : t('flow.saveNeedAttention', {
          parts: outline
            .filter((item) => problemSections[item.id])
            .map((item) => t(item.label).toLowerCase())
            .join(', '),
        });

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
      { id: 'editor', label: t('flow.modeEditor') },
    ];
  }

  // Text the rules model cannot hold stays in the editor, so leaving would lose it; say why instead.
  function switchMode(next: AuthoringMode) {
    setLeaveRefused(next === 'workflow' && editorProblem !== null);
    if (next === 'workflow' && editorProblem !== null) return;
    setMode(next);
  }

  function changeHint(inputId: string, next: GuidedSourceHintRequest | null) {
    setHints((previous) => [...previous.filter((item) => item.inputId !== inputId), ...(next ? [next] : [])]);
    setJustSaved(false);
  }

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
            value={providerKey}
            onChange={(event) => setProviderKey(event.target.value)}
          >
            <option value="">{t('flow.chooseProvider')}</option>
            {providers.map((item) => (
              <option key={item.adapterKey} value={item.adapterKey ?? ''}>
                {item.displayName ?? item.adapterKey}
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

  return (
    <div className="authoring-workbench">
      <header className="authoring-workbench-header">
        <div>
          <TextField
            label={t('flow.moduleName')}
            maxLength={128}
            value={name}
            disabled={locked}
            helper={
              name.trim() !== '' && takenNames.has(nameKey(name))
                ? t('flow.nameTaken', { name: name.trim() })
                : undefined
            }
            onChange={(event) => {
              setName(event.target.value);
              setJustSaved(false);
            }}
          />
          <span>{provider?.displayName ?? providerKey}</span>
        </div>
        <div className="authoring-flow-toolbar">
          <div className="authoring-flow-actions">
            <ActionLink href={hashFor('authoring')} label={t('flow.allModules')} variant="secondary" />
            {justSaved && !unsaved && <Notice tone="success">{t('flow.saved')}</Notice>}
            {failed && <Notice tone="error">{failed}</Notice>}
            {approved && (
              <>
                <Notice tone="info" announce={false}>
                  {t('flow.approvedLocked')}
                </Notice>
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
                <Notice tone="success">{t('flow.submitted', { revision: submitted })}</Notice>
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
            {!approved &&
              !inReview &&
              draft.latestReview?.status === 'ChangesRequested' &&
              typeof draft.latestReview.revision === 'number' &&
              draft.latestReview.reason && (
                <Notice tone="info">
                  {t('flow.changesRequested', {
                    revision: draft.latestReview.revision,
                    reason: draft.latestReview.reason,
                  })}
                </Notice>
              )}
            {!approved && !inReview && resubmitAfterWithdrawal && (
              <Notice tone="info">{t('flow.withdrawn', { revision: closedReview?.revision ?? 0 })}</Notice>
            )}
            {!approved && !inReview && (
              <>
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
                {saved && unsaved && (
                  <ActionButton
                    label={t('flow.revert')}
                    disabled={busy || confirmingRevert}
                    onClick={() => setConfirmingRevert(true)}
                  />
                )}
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
          </div>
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
          {!locked && saveBlocker && <HelpText id="authoring-save-blocker">{saveBlocker}</HelpText>}
          {!locked && submitBlocker && <HelpText id="authoring-submit-blocker">{submitBlocker}</HelpText>}
        </div>
      </header>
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
        className="authoring-workbench-body"
        role="tabpanel"
        id="authoring-mode-panel"
        aria-labelledby={'authoring-mode-tab-' + mode}
      >
        {mode === 'editor' ? (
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
            <nav className="authoring-outline" aria-label={t('flow.outline')}>
              {outline.map((item) => (
                <button
                  key={item.id}
                  type="button"
                  className="authoring-outline-item"
                  aria-pressed={selected === item.id}
                  onClick={() => setSelected(item.id)}
                >
                  <span>{t(item.label)}</span>
                  <span className="authoring-outline-meta">
                    {problemSections[item.id] && (
                      <>
                        <CircleAlert className="authoring-problem" size={16} aria-hidden="true" />
                        <span className="visually-hidden">{t('flow.outlineNeedsAttention')}</span>
                      </>
                    )}
                    {item.id !== 'tests' && <span className="authoring-count">{counts[item.id]}</span>}
                  </span>
                </button>
              ))}
            </nav>
            <div className="authoring-workbench-main">
              <fieldset className="authoring-workbench-editor" disabled={locked}>
                {selected === 'parameters' && (
                  <ParametersEditor rules={rules} takenNames={inputNames} onChange={editRules} />
                )}
                {selected === 'calculations' && (
                  <CalculationsEditor rules={rules} inputNames={inputNames} onChange={editRules} />
                )}
                {selected === 'tests' && (
                  <TestsEditor
                    draftId={draft?.id ?? null}
                    revision={draft?.revision ?? null}
                    saved={!dirty}
                    inputs={inputs.map(rulesInputOf)}
                    rules={rules}
                    scenarios={scenarios}
                    onAddScenario={(scenario) => editScenarios((previous) => [...previous, scenario])}
                    onRemoveScenario={(index) => editScenarios((previous) => previous.filter((_, at) => at !== index))}
                    onChangeExpected={(index, expectedOutcome) =>
                      editScenarios((previous) =>
                        previous.map((item, at) => (at === index ? { ...item, expectedOutcome } : item)),
                      )
                    }
                    onChangeExpectedState={(index, expectedState) =>
                      editScenarios((previous) =>
                        previous.map((item, at) => (at === index ? { ...item, expectedState } : item)),
                      )
                    }
                  />
                )}
                {selected === 'audits' && <AuditsEditor rules={rules} inputNames={inputNames} onChange={editRules} />}
                {selected === 'state' && <RunStateEditor rules={rules} inputNames={inputNames} onChange={editRules} />}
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
                  />
                )}
              </fieldset>
              {selected === 'tests' && draft && !dirty && rules.rules.length > 0 && (
                <Section title={t('flow.liveTitle')} hint={t('flow.liveReadOnly')}>
                  {scenariosChanged ? (
                    <Notice tone="info" announce={false}>
                      {t('flow.liveNeedsSaved')}
                    </Notice>
                  ) : (
                    <GuidedLivePreview
                      draftId={draft.id ?? ''}
                      revision={draft.revision ?? 0}
                      inputs={inputs.map((input) => ({
                        id: text(input.id),
                        quantity: text(input.quantity),
                        name: inputName(input),
                      }))}
                      onSaveScenario={(scenario) =>
                        editScenarios((previous) => [
                          ...previous,
                          {
                            ...scenario,
                            name:
                              scenario.name +
                              (previous.some((item) => item.name === scenario.name)
                                ? ' (' + (previous.length + 1) + ')'
                                : ''),
                          },
                        ])
                      }
                    />
                  )}
                </Section>
              )}
            </div>
          </>
        )}
      </div>
    </div>
  );
}

export function InputsEditor({
  providerKey,
  externalSources,
  manifest,
  hints,
  onEdit,
  onHint,
}: {
  providerKey: string;
  externalSources: NonNullable<GuidedProviderResponse['externalSources']>;
  manifest: string;
  hints: GuidedSourceHintRequest[];
  onEdit: (next: string) => void;
  onHint: (inputId: string, next: GuidedSourceHintRequest | null) => void;
}) {
  const [options, setOptions] = useState<SourceOption[] | null>(null);
  const [namedPoints, setNamedPoints] = useState(false);
  const [guidance, setGuidance] = useState<GuidedAuthoringGuidanceResponse | null>(null);
  const [expectedWellType, setExpectedWellType] = useState('');
  const [setpoints, setSetpoints] = useState(false);
  const [alarmCounts, setAlarmCounts] = useState(false);
  const [externalSourceKey, setExternalSourceKey] = useState('');
  const [pointName, setPointName] = useState('');
  const [pointUnit, setPointUnit] = useState('');
  const [sourceKind, setSourceKind] = useState('');
  const [dailyField, setDailyField] = useState('');
  const [dailyUnit, setDailyUnit] = useState('');
  const [dailyChoice, setDailyChoice] = useState('');
  const [reportedQuantity, setReportedQuantity] = useState('');
  const [setpointGroup, setSetpointGroup] = useState('');
  const [setpointOrdinal, setSetpointOrdinal] = useState('');
  const [setpointElement, setSetpointElement] = useState('');
  const [setpointUnit, setSetpointUnit] = useState('');
  const [alarmTypeId, setAlarmTypeId] = useState('');
  const [historyQuantity, setHistoryQuantity] = useState('');
  const [historyWindow, setHistoryWindow] = useState(String(defaultWindowMinutes));
  const [historyAggregation, setHistoryAggregation] = useState<HistoryAggregation>('average');
  const inputs = useMemo(() => inputsOf(manifest), [manifest]);
  // "External source" and "Active alarms" are only meaningful choices when the provider actually offers them
  // (see GuidedProviderCatalogue and AdapterReadRules.ServesAlarmCounts).
  const availableSources = useMemo(() => {
    const kinds: (typeof inputSources)[number][] = [...inputSources];
    const withAlarm = alarmCounts ? [...kinds, 'alarm' as const] : kinds;
    return externalSources.length > 0 ? [...withAlarm, 'external' as const] : withAlarm;
  }, [externalSources, alarmCounts]);
  // Advisory only (P222/P226): no asset exists yet, so this is ForeSite's published list, never a live check.
  const wellTypesByQuantity = useMemo(() => {
    const map = new Map<string, readonly string[]>();
    for (const reading of guidance?.readings ?? [])
      if (reading.quantity) map.set(reading.quantity, reading.wellTypes ?? []);
    return map;
  }, [guidance]);
  const knownWellTypes = useMemo(
    () => Array.from(new Set(Array.from(wellTypesByQuantity.values()).flat())).sort(),
    [wellTypesByQuantity],
  );
  // Only readings ForeSite publishes at all are flagged as implausible for the chosen well type; an option with no
  // catalogue entry (a custom or provider-specific point) is never second-guessed by this static advisory list.
  const implausibleFor = (quantity: string) => {
    if (!expectedWellType) return false;
    const wellTypes = wellTypesByQuantity.get(quantity);
    return wellTypes !== undefined && !wellTypes.includes(expectedWellType);
  };
  // A window can be read from any reading the provider serves as a current value, so no list of its own is kept.
  const offeredHistory = (options ?? []).filter((option) => option.capabilityId === 'engineering.current');
  const offeredFor = (capabilityId: string) =>
    (options ?? []).filter(
      (option) =>
        option.capabilityId === capabilityId &&
        !inputs.some(
          (input) =>
            input.quantity === option.quantity &&
            (input.requiredCapability === dailyCapability) === (capabilityId === dailyCapability),
        ),
    );
  const offered = offeredFor('engineering.current');
  // A suggestion fills its unit; typing past it drops that filled unit again, while a unit the author typed stays.
  const changePointName = (name: string) => {
    const known = offeredHistory.find((item) => item.quantity === name);
    const previous = offeredHistory.find((item) => item.quantity === pointName);
    if (known) setPointUnit(known.unit ?? '');
    else if (previous && pointUnit === (previous.unit ?? '')) setPointUnit('');
    setPointName(name);
  };
  const offeredDaily = offeredFor(dailyCapability);
  // Setpoints have no catalogue to offer or check against pre-authoring: the author names the group, ordinal and
  // element directly (see SetpointQuantity), and whether that group/element exists on a real controller is found
  // only at configuration time, once a real asset's data groups are read.
  const reportedCapability = sourceKind === 'wellTestValid' ? wellTestValidCapability : wellTestCapability;
  const offeredReported = (options ?? []).filter(
    (option) =>
      option.capabilityId === reportedCapability &&
      !inputs.some((input) => input.quantity === option.quantity && input.requiredCapability === reportedCapability),
  );
  const enteredSetpointQuantity = setpointQuantity(setpointGroup, setpointOrdinal, setpointElement);
  const enteredAlarmQuantity = alarmQuantity(alarmTypeId.trim());
  const optionLabel = (option: SourceOption) =>
    (option.unit ? option.quantity + ' (' + option.unit + ')' : option.quantity) +
    (implausibleFor(option.quantity)
      ? ' ' + t('flow.readingWellTypeImplausibleShort', { wellType: expectedWellType })
      : '');

  useEffect(() => {
    const controller = new AbortController();
    void getGuidedModuleAuthoringGuidance({ signal: controller.signal })
      .then(({ data }) => {
        if (!controller.signal.aborted && data) setGuidance(data);
      })
      .catch(() => undefined);
    return () => controller.abort();
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    void loadAdapterOperations(controller.signal)
      .then((adapters) => {
        if (controller.signal.aborted) return;
        const own = adapters.filter((adapter) => adapter.adapterKey?.toLowerCase() === providerKey.toLowerCase());
        setNamedPoints(own.some((adapter) => adapter.servesNamedPoints));
        setSetpoints(own.some((adapter) => adapter.servesSetpoints));
        setAlarmCounts(own.some((adapter) => adapter.servesAlarmCounts));
        setOptions(sourceOptionsFrom(own));
      })
      .catch(() => {
        if (!controller.signal.aborted) setOptions([]);
      });
    return () => controller.abort();
  }, [providerKey]);

  return (
    <Section title={t('flow.inputsTitle')}>
      {inputs.length === 0 && (
        <Notice tone="info" announce={false}>
          {t('flow.inputsGuide')}
        </Notice>
      )}
      {inputs.length > 0 && (
        <ul className="authoring-flow-inputs">
          {inputs.map((input) => {
            const id = text(input.id);
            // Inputs come from the module's own provider unless added from an external source; only those say so.
            const externalSource = hints.find((hint) => hint.inputId === id)?.externalSource ?? '';
            return (
              <li key={id} className="authoring-flow-input">
                <CardHead
                  tag={externalSource ? t('flow.tagExternal') : t('flow.tagWellData')}
                  name={inputName(input)}
                  meta={[
                    input.requiredCapability === historyCapability
                      ? input.windowMinutes == null
                        ? t(aggregationLabels[text(input.aggregation) as HistoryAggregation])
                        : t('flow.historySummary', {
                            aggregation: t(aggregationLabels[text(input.aggregation) as HistoryAggregation]),
                            minutes: String(input.windowMinutes),
                          })
                      : t(sourceLabels[sourceOf(input.requiredCapability)]),
                    text(input.alias) && text(input.quantity),
                    Array.isArray(input.values) &&
                      t('flow.inputChoices', { values: (input.values as string[]).join(', ') }),
                    text(input.windowMinutesFrom) && t('flow.inputWindowFrom', { name: text(input.windowMinutesFrom) }),
                    text(input.where) && t('flow.inputFilter', { filter: text(input.where) }),
                    text(input.canonicalUnit),
                  ]}
                  actions={
                    <ActionButton
                      label={t('flow.removeInput')}
                      icon={Trash2}
                      iconOnly
                      variant="quiet"
                      onClick={() => {
                        onEdit(removeInput(manifest, id));
                        onHint(id, null);
                      }}
                    />
                  }
                />
                <div className="authoring-card-body">
                  <NumberField
                    label={t('flow.maximumAge')}
                    helper={t('flow.maximumAgeHelp')}
                    min={1}
                    step={1}
                    value={typeof input.maximumAgeSeconds === 'number' ? input.maximumAgeSeconds : ''}
                    onChange={(event) =>
                      onEdit(
                        setInputMaximumAge(manifest, id, event.target.value === '' ? null : Number(event.target.value)),
                      )
                    }
                  />
                  <RadioGroup
                    label={t('flow.inputRequirement')}
                    name={`requirement-${id}`}
                    value={inputIsOptional(input) ? 'optional' : 'required'}
                    options={[
                      { value: 'required', label: t('flow.inputRequired') },
                      { value: 'optional', label: t('flow.inputOptional') },
                    ]}
                    onChange={(value) => onEdit(setInputOptional(manifest, id, value === 'optional'))}
                  />
                  {externalSource && (
                    <SelectField
                      label={t('flow.inputReadFrom')}
                      value={externalSource}
                      onChange={(event) => {
                        const value = event.target.value;
                        onHint(id, value ? { inputId: id, externalSource: value } : null);
                      }}
                    >
                      <option value="">{t('flow.inputReadFromProvider')}</option>
                      {externalSources.map((source) => (
                        <option key={source.key} value={source.key ?? ''}>
                          {source.displayName ?? source.key}
                        </option>
                      ))}
                    </SelectField>
                  )}
                </div>
              </li>
            );
          })}
        </ul>
      )}
      {options !== null && options.length === 0 && !namedPoints && !setpoints && !alarmCounts ? (
        <Notice tone="info" announce={false}>
          {t('flow.noInputsOffered')}
        </Notice>
      ) : (
        <div className="authoring-add">
          <SelectField
            label={t('flow.inputSource')}
            value={sourceKind}
            disabled={options === null}
            onChange={(event) => {
              setSourceKind(event.target.value);
              setPointName('');
              setPointUnit('');
              setSetpointGroup('');
              setSetpointOrdinal('');
              setSetpointElement('');
              setSetpointUnit('');
              setAlarmTypeId('');
              setExternalSourceKey('');
            }}
          >
            <option value="">{t('flow.chooseSource')}</option>
            {availableSources.map((kind) => (
              <option key={kind} value={kind}>
                {t(sourceLabels[kind])}
              </option>
            ))}
          </SelectField>
          {knownWellTypes.length > 0 &&
            (sourceKind === 'current' || sourceKind === 'daily' || sourceKind === 'history') && (
              <SelectField
                label={t('flow.expectedWellType')}
                optional
                helper={t('flow.expectedWellTypeHelp')}
                value={expectedWellType}
                onChange={(event) => setExpectedWellType(event.target.value)}
              >
                <option value="">{t('flow.anyWellType')}</option>
                {knownWellTypes.map((wellType) => (
                  <option key={wellType} value={wellType}>
                    {wellType}
                  </option>
                ))}
              </SelectField>
            )}
          {sourceKind === 'current' && namedPoints && (
            <form
              className="authoring-flow-search authoring-flow-point"
              onSubmit={(event) => {
                event.preventDefault();
                if (!pointNamePattern.test(pointName)) return;
                onEdit(
                  addCurrentInput(manifest, {
                    quantity: pointName,
                    capabilityId: 'engineering.current',
                    unit: pointUnit.trim() || null,
                    adapters: [],
                  }),
                );
                setPointName('');
                setPointUnit('');
                setSourceKind('');
              }}
            >
              <PointFields
                name={pointName}
                unit={pointUnit}
                suggestions={offeredHistory}
                onName={changePointName}
                onUnit={setPointUnit}
              />
              <ActionButton type="submit" label={t('flow.add')} disabled={!pointNamePattern.test(pointName)} />
            </form>
          )}
          {sourceKind === 'current' && !namedPoints && (
            <SelectField
              label={t('flow.addInput')}
              helper={t('flow.addInputHelp')}
              value=""
              disabled={offered.length === 0}
              onChange={(event) => {
                const option = offered.find((item) => item.quantity === event.target.value);
                if (option) {
                  onEdit(addCurrentInput(manifest, option));
                  setSourceKind('');
                }
              }}
            >
              <option value="">{t('flow.chooseInput')}</option>
              {offered.map((option) => (
                <option key={option.quantity} value={option.quantity}>
                  {optionLabel(option)}
                </option>
              ))}
            </SelectField>
          )}
          {sourceKind === 'daily' && (
            <SelectField
              label={t('flow.addDailyInput')}
              value={dailyChoice}
              onChange={(event) => {
                const choice = event.target.value;
                const option = offeredDaily.find((item) => item.quantity === choice);
                if (option) {
                  onEdit(addDailyInput(manifest, option.quantity, option.unit));
                  setDailyChoice('');
                  setSourceKind('');
                } else setDailyChoice(choice);
              }}
            >
              <option value="">{t('flow.chooseInput')}</option>
              {offeredDaily.map((option) => (
                <option key={option.quantity} value={option.quantity}>
                  {optionLabel(option)}
                </option>
              ))}
              <option value={otherField}>{t('flow.otherField')}</option>
            </SelectField>
          )}
          {(sourceKind === 'wellTest' || sourceKind === 'wellTestValid') && (
            <form
              className="authoring-flow-reported"
              onSubmit={(event) => {
                event.preventDefault();
                if (!reportedQuantity) return;
                // No unit is pinned here: the connection's provider is trusted to report well test values in the
                // expected unit system, so no unit check runs at execution. See contractManifest.ts addReportedInput.
                onEdit(addReportedInput(manifest, reportedCapability, reportedQuantity, null));
                setReportedQuantity('');
                setSourceKind('');
              }}
            >
              <SelectField
                label={t(sourceKind === 'wellTestValid' ? 'flow.wellTestValidReading' : 'flow.wellTestReading')}
                value={reportedQuantity}
                onChange={(event) => setReportedQuantity(event.target.value)}
              >
                <option value="">{t('flow.chooseInput')}</option>
                {offeredReported.map((option) => (
                  <option key={option.quantity} value={option.quantity}>
                    {option.quantity}
                  </option>
                ))}
              </SelectField>
              <ActionButton type="submit" label={t('flow.add')} disabled={!reportedQuantity} />
            </form>
          )}
          {sourceKind === 'setpoint' && (
            <form
              className="authoring-flow-setpoint"
              onSubmit={(event) => {
                event.preventDefault();
                if (!enteredSetpointQuantity || !setpointUnit.trim()) return;
                onEdit(addReportedInput(manifest, setpointCapability, enteredSetpointQuantity, setpointUnit));
                setSetpointGroup('');
                setSetpointOrdinal('');
                setSetpointElement('');
                setSetpointUnit('');
                setSourceKind('');
              }}
            >
              <SetpointFields
                group={setpointGroup}
                ordinal={setpointOrdinal}
                elementId={setpointElement}
                unit={setpointUnit}
                onGroup={setSetpointGroup}
                onOrdinal={setSetpointOrdinal}
                onElement={setSetpointElement}
                onUnit={setSetpointUnit}
              />
              <ActionButton
                type="submit"
                label={t('flow.add')}
                disabled={!enteredSetpointQuantity || !setpointUnit.trim()}
              />
            </form>
          )}
          {sourceKind === 'alarm' && (
            <form
              className="authoring-flow-reported"
              onSubmit={(event) => {
                event.preventDefault();
                if (!enteredAlarmQuantity) return;
                onEdit(addReportedInput(manifest, alarmCapability, enteredAlarmQuantity, alarmCountUnit));
                setAlarmTypeId('');
                setSourceKind('');
              }}
            >
              <NumberField
                label={t('flow.alarmTypeId')}
                optional
                helper={t('flow.alarmTypeIdHelp')}
                min={1}
                step={1}
                value={alarmTypeId}
                onChange={(event) => setAlarmTypeId(event.target.value)}
              />
              <ActionButton type="submit" label={t('flow.add')} disabled={!enteredAlarmQuantity} />
            </form>
          )}
          {sourceKind === 'history' && (
            <form
              className="authoring-flow-search authoring-flow-point"
              onSubmit={(event) => {
                event.preventDefault();
                const option = namedPoints
                  ? pointNamePattern.test(pointName)
                    ? {
                        quantity: pointName,
                        capabilityId: 'engineering.current',
                        unit: pointUnit.trim() || null,
                        adapters: [],
                      }
                    : undefined
                  : offeredHistory.find((item) => item.quantity === historyQuantity);
                const minutes = Number(historyWindow);
                if (!option || !Number.isInteger(minutes) || minutes < 1) return;
                onEdit(addHistoryInput(manifest, option, minutes, historyAggregation));
                setHistoryQuantity('');
                setPointName('');
                setPointUnit('');
                setSourceKind('');
              }}
            >
              {namedPoints ? (
                <PointFields
                  name={pointName}
                  unit={pointUnit}
                  suggestions={offeredHistory}
                  onName={changePointName}
                  onUnit={setPointUnit}
                />
              ) : (
                <SelectField
                  label={t('flow.historyReading')}
                  value={historyQuantity}
                  onChange={(event) => setHistoryQuantity(event.target.value)}
                >
                  <option value="">{t('flow.chooseInput')}</option>
                  {offeredHistory.map((option) => (
                    <option key={option.quantity} value={option.quantity}>
                      {optionLabel(option)}
                    </option>
                  ))}
                </SelectField>
              )}
              <NumberField
                label={t('flow.historyWindow')}
                min={5}
                max={10080}
                step={1}
                value={historyWindow}
                onChange={(event) => setHistoryWindow(event.target.value)}
              />
              <SelectField
                label={t('flow.historyAggregation')}
                value={historyAggregation}
                onChange={(event) => setHistoryAggregation(event.target.value as HistoryAggregation)}
              >
                {historyAggregations.map((kind) => (
                  <option key={kind} value={kind}>
                    {t(aggregationLabels[kind])}
                  </option>
                ))}
              </SelectField>
              <ActionButton
                type="submit"
                label={t('flow.add')}
                disabled={namedPoints ? !pointNamePattern.test(pointName) : !historyQuantity}
              />
            </form>
          )}
          {sourceKind === 'daily' && dailyChoice === otherField && (
            <form
              className="authoring-flow-search"
              onSubmit={(event) => {
                event.preventDefault();
                const field = dailyField.trim();
                if (!field) return;
                onEdit(addDailyInput(manifest, field, dailyUnit.trim() || null));
                setDailyField('');
                setDailyUnit('');
                setDailyChoice('');
                setSourceKind('');
              }}
            >
              <TextField
                label={t('flow.dailyField')}
                value={dailyField}
                maxLength={128}
                onChange={(event) => setDailyField(event.target.value)}
              />
              <TextField
                label={t('flow.dailyUnit')}
                value={dailyUnit}
                maxLength={64}
                onChange={(event) => setDailyUnit(event.target.value)}
              />
              <ActionButton type="submit" label={t('flow.add')} disabled={!dailyField.trim()} />
            </form>
          )}
          {sourceKind === 'external' && (
            <form
              className="authoring-flow-search authoring-flow-point"
              onSubmit={(event) => {
                event.preventDefault();
                if (!pointNamePattern.test(pointName) || !externalSourceKey) return;
                const id = peekNextInputId(manifest);
                onEdit(
                  addCurrentInput(manifest, {
                    quantity: pointName,
                    capabilityId: 'engineering.current',
                    unit: pointUnit.trim() || null,
                    adapters: [],
                  }),
                );
                onHint(id, { inputId: id, externalSource: externalSourceKey });
                setPointName('');
                setPointUnit('');
                setExternalSourceKey('');
                setSourceKind('');
              }}
            >
              <SelectField
                label={t('guided.externalSource')}
                value={externalSourceKey}
                onChange={(event) => setExternalSourceKey(event.target.value)}
              >
                <option value="">{t('flow.chooseInput')}</option>
                {externalSources.map((source) => (
                  <option key={source.key} value={source.key ?? ''}>
                    {source.displayName ?? source.key}
                  </option>
                ))}
              </SelectField>
              <PointFields
                name={pointName}
                unit={pointUnit}
                suggestions={[]}
                onName={setPointName}
                onUnit={setPointUnit}
              />
              <ActionButton
                type="submit"
                label={t('flow.add')}
                disabled={!pointNamePattern.test(pointName) || !externalSourceKey}
              />
            </form>
          )}
        </div>
      )}
    </Section>
  );
}
