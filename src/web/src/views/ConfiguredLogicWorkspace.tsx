import { ActionButton } from '../components/ActionButton';
import { CheckboxField, ConfirmPanel, FormActions, SelectField } from '../components/FormFields';
import { Notice } from '../components/Notice';
import { RefreshCw } from 'lucide-react';
import { useCallback, useEffect, useId, useRef, useState } from 'react';
import type { AssetResponse, AssetTypeResponse, ConfiguredLogicResponse, ConfiguredLogicRevisionResponse, ExecutionMode, ExecutionResponse,
  LogicModuleResponse } from '../api/generated/v1/types.gen';
import { t } from '../localization';
import type { MessageKey } from '../localization';
import { statusLabel } from '../words';
import { ConfiguredShadowPanel } from './ConfiguredShadowPanel';
import { ConfiguredLogicSetupPanel } from './ConfiguredLogicSetupPanel';
import { AutonomyPolicyPanel } from './AutonomyPolicyPanel';
import { orderedRevisions } from './configuredLogicViews';
import { ConfiguredLogicRevisionOverview } from './ConfiguredLogicRevisionOverview';
import { ConfiguredLogicSchedulePanel } from './ConfiguredLogicSchedulePanel';
import { readConfiguration, setupManifest, setupResponse, SetupApiError, SETUP_REFUSALS } from './configuredLogicSetup';
import { activeModuleOverlaps } from './configurationOverlap';
import type { VerifiedConfiguration } from './configuredLogicSetup';
import { PanelLoading } from '../components/LoadingIndicator';
import { CloseButton } from '../components/CloseButton';
import type { OwnerGroup } from './assetHierarchy';
import { Status } from '../components/Status';
import { SectionTabs } from '../components/SectionTabs';
import { ConfiguredRevisionDetails } from './ConfiguredRevisionDetails';
import { ExecutionHistory } from './ExecutionHistory';
import { fetchConfigurationActivity } from './configuredLogicActivity';
import { useLiveResource } from './useLiveResource';
import './configuredLogicDetail.css';

type VerifiedRevision = VerifiedConfiguration['revisions'][number];
/** Activation copy follows the revision's own mode, so the last cue before going live names what it will do. */
const ACTIVATION_COPY: Record<ExecutionMode, { question: MessageKey; meaning: MessageKey; done: MessageKey }> = {
  Shadow: { question: 'setup.confirmShadow', meaning: 'setup.confirmShadowMeaning', done: 'setup.activatedShadow' },
  Recommendation: { question: 'setup.confirmRecommendation', meaning: 'setup.confirmRecommendationMeaning',
    done: 'setup.activatedRecommendation' },
  Autonomous: { question: 'setup.confirmAutonomous', meaning: 'setup.confirmAutonomousMeaning', done: 'setup.activatedAutonomous' },
};
// An unrecognised mode gets the most cautious copy and the Autonomous acknowledgment.
const activationCopy = (mode?: string | null) => ACTIVATION_COPY[mode as ExecutionMode] ?? ACTIVATION_COPY.Autonomous;
const needsAcknowledgment = (mode?: string | null) => mode !== 'Shadow' && mode !== 'Recommendation';
type Props = {
  selectedId: string | null; canManage: boolean; userId?: string | null; canRequestShadow?: boolean; modules: LogicModuleResponse[];
  assets: AssetResponse[]; assetTypes: AssetTypeResponse[]; owners?: readonly OwnerGroup[]; executions?: readonly ExecutionResponse[];
  /** Every configuration this user can see, so the setup form can warn about an Asset overlap before activation. */
  existingConfigurations?: readonly ConfiguredLogicResponse[];
  onClose: () => void; onChanged: () => Promise<void>;
  onActivityFocusedChange?: (focused: boolean) => void;
  initialAssetId?: string | null; initialViewId?: string | null; canReadViews?: boolean;
  /** recommendations.read: may see the autonomy policy. control.manage: may change it. */
  canReadControl?: boolean; canManageControl?: boolean;
};
/** A fresh authorized detail is the mutation boundary. Polling list metadata
 * cannot silently replace the revision a user is reviewing. */
export function ConfiguredLogicWorkspace({ selectedId, canManage, userId, canRequestShadow, modules,
  assets, assetTypes, owners = [], executions, existingConfigurations = [], onClose, onChanged, initialAssetId, initialViewId, canReadViews = false, canReadControl = false,
  canManageControl = false, onActivityFocusedChange }: Props) {
  const [detail, setDetail] = useState<VerifiedConfiguration | null>(null);
  const [editing, setEditing] = useState(!selectedId);
  const [tab, setTab] = useState<'overview' | 'configuration' | 'activity'>('overview');
  const [revisionId, setRevisionId] = useState<string | null>(null);
  const [showShadow, setShowShadow] = useState(false);
  const [activityOpened, setActivityOpened] = useState(false);
  const prefix = useId();
  const [editDraft, setEditDraft] = useState(false);
  const [source, setSource] = useState<ConfiguredLogicRevisionResponse | undefined>();
  const [busy, setBusy] = useState(false);
  const [blocked, setBlocked] = useState(false);
  const [denied, setDenied] = useState(false);
  const [confirmId, setConfirmId] = useState<string | null>(null);
  const [deleteId, setDeleteId] = useState<string | null>(null);
  const [acknowledged, setAcknowledged] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const mayManage = canManage && (!selectedId || detail?.canManage === true);
  const request = useRef<AbortController | null>(null);
  const pending = useRef(false);
  useEffect(() => {
    if (!selectedId) return;
    const c = new AbortController(); request.current = c;
    void readConfiguration(selectedId, c.signal).then(value => {
      if (!c.signal.aborted) setDetail(value);
    }).catch(reason => {
      if (!c.signal.aborted) {
        setDenied(reason instanceof SetupApiError && reason.kind === 'denied');
        setError(t('setup.unavailable')); setBlocked(true);
      }
    });
    return () => c.abort();
  }, [selectedId]);
  useEffect(() => () => request.current?.abort(), []);

  const loadActivity = useCallback((signal: AbortSignal) => fetchConfigurationActivity(detail?.id ?? '', signal), [detail?.id]);
  const activity = useLiveResource(`${detail?.id}:${detail?.activeRevisionId}`, loadActivity,
    ['executions', 'configured-logic'], detail !== null && !denied);
  const changedElsewhere = Boolean(detail && activity.data && activity.data.activeRevisionId !== detail.activeRevisionId);
  const mutationBlocked = busy || blocked || changedElsewhere;
  const ordered = detail ? orderedRevisions(detail) : [];
  const active = ordered.find(r => r.id === detail?.activeRevisionId);
  const overviewRevision = active ?? ordered[0];
  const overviewModuleId = modules.find(module => module.moduleId === overviewRevision?.moduleId &&
    module.version === overviewRevision?.moduleVersion)?.id;
  const selected = ordered.find(r => r.id === revisionId) ?? active ?? ordered[0];
  // Activation in Recommendation or Autonomous mode is refused while another active configuration runs the same module
  // on one of these assets (gap 78); say so in the activation panel instead of after a refused press.
  const activationOverlaps = selected ? activeModuleOverlaps(existingConfigurations, {
    configurationId: detail?.id, moduleId: selected.moduleId, mode: selected.mode,
    assetIds: (selected.assetBindings ?? []).flatMap(binding => binding.assetId ? [binding.assetId] : []),
  }) : [];
  // Nothing an autonomy policy could authorize when the module declares no commands at all.
  const selectedModule = modules.find(m => m.moduleId === selected?.moduleId && m.version === selected?.moduleVersion);
  const selectedManifest = selectedModule ? setupManifest(selectedModule) : null;
  const selectedDeclaresCommands = selectedManifest ? (selectedManifest.commandRequirements ?? []).length > 0 : true;
  const waiting = ordered.filter(r => r.id !== detail?.activeRevisionId && (r.status === 'Draft' || r.status === 'Validated'));
  const earlier = ordered.filter(r => r.id !== detail?.activeRevisionId && !waiting.includes(r));
  const activeAssetCount = new Set(active?.assetBindings?.map(binding => binding.assetId) ?? []).size;
  const contextKey = changedElsewhere
    ? activeAssetCount === 1 ? 'logicDetail.reviewedContextOne' : 'logicDetail.reviewedContext'
    : activeAssetCount === 1 ? 'logicDetail.activeContextOne' : 'logicDetail.activeContext';
  const canReadRuns = executions !== undefined;
  useEffect(() => {
    onActivityFocusedChange?.(tab === 'activity' && !editing && !denied && canReadRuns);
    return () => onActivityFocusedChange?.(false);
  }, [tab, editing, denied, canReadRuns, onActivityFocusedChange]);
  useEffect(() => {
    if (!activity.denied) return;
    request.current?.abort(); setDetail(null); setDenied(true); setEditing(false); setSource(undefined);
    setBlocked(true); setBusy(false); setError(t('setup.denied'));
  }, [activity.denied]);
  useEffect(() => {
    if (detail && editing && !mayManage) { setEditing(false); setSource(undefined); }
  }, [detail, editing, mayManage]);
  useEffect(() => { if (!canReadRuns && tab === 'activity') setTab('overview'); }, [canReadRuns, tab]);
  function selectTab(next: typeof tab) {
    setTab(next); setConfirmId(null); setDeleteId(null);
    if (next === 'activity') setActivityOpened(true);
  }
  function copyRevision(revision: VerifiedRevision) {
    if (mutationBlocked) return;
    setEditDraft(false); setSource(revision); setEditing(true); setTab('configuration'); setConfirmId(null); setDeleteId(null); setShowShadow(false);
  }

  function editRevision(revision: VerifiedRevision) {
    if (mutationBlocked || revision.status !== 'Draft') return;
    setEditDraft(true); setSource(revision); setEditing(true); setTab('configuration'); setConfirmId(null); setDeleteId(null); setShowShadow(false);
  }

  async function reload() {
    if (pending.current || !detail && !selectedId) return;
    pending.current = true; setBusy(true);
    const c = new AbortController(); request.current?.abort(); request.current = c;
    try {
      const fresh = await readConfiguration(detail?.id ?? selectedId!, c.signal);
      if (c.signal.aborted) return;
      setDetail(fresh); setBlocked(false); setDenied(false); setError(null);
      setConfirmId(null); setDeleteId(null); setNotice(t('setup.refreshed'));
    } catch (reason) {
      if (c.signal.aborted) return;
      if (reason instanceof SetupApiError && reason.kind === 'denied') {
        setDetail(null); setDenied(true); setEditing(false); setSource(undefined);
      }
      setBlocked(true); setError(t('setup.unavailable'));
    } finally { pending.current = false; if (!c.signal.aborted) setBusy(false); }
  }
  async function transition(revision: ConfiguredLogicRevisionResponse, action: 'validate' | 'activate') {
    if (!detail || !revision.id || !mayManage || mutationBlocked || pending.current) return;
    const snapshot = detail;
    pending.current = true; setBusy(true); setError(null); setNotice(null);
    const c = new AbortController(); request.current?.abort(); request.current = c;
    let committed = false;
    try {
      const result = await setupResponse(await fetch('/api/v1/configured-logic/' + snapshot.id +
        '/revisions/' + revision.id + '/' + action, { method: 'POST', credentials: 'same-origin',
        signal: c.signal, headers: action === 'activate'
          ? { 'If-Match': '"' + (snapshot.activeRevisionId ?? 'none') + '"' }
          : { 'If-Match': '"' + (revision.draftVersion ?? 0) + '"' } }), 200, true);
      committed = true;
      const receipt = result as ConfiguredLogicRevisionResponse;
      if (receipt.id !== revision.id || receipt.status !== (action === 'activate' ? 'Active' : 'Validated'))
        throw new SetupApiError('uncertain');
      const fresh = await readConfiguration(snapshot.id, c.signal);
      const persisted = fresh.revisions.find(r => r.id === revision.id);
      if (persisted?.status !== receipt.status ||
        (action === 'activate' && fresh.activeRevisionId !== revision.id))
        throw new SetupApiError('conflict');
      if (c.signal.aborted) return;
      setDetail(fresh); setConfirmId(null); setNotice(t(action === 'activate' ? activationCopy(revision.mode).done : 'setup.validated'));
      void onChanged();
    } catch (reason) {
      if (c.signal.aborted) return;
      const e = reason instanceof SetupApiError ? reason : new SetupApiError('uncertain');
      // A refusal with a known cause changed nothing, so it says why and leaves the page usable.
      const refusal = !committed && e.code ? SETUP_REFUSALS[e.code] : undefined;
      setBlocked(!refusal && (committed || e.kind !== 'invalid')); setConfirmId(null);
      if (e.kind === 'denied') { setDetail(null); setDenied(true); setSource(undefined); setEditing(false); }
      setError(refusal ? t(refusal)
        : t(committed ? 'setup.committed' : `setup.${e.kind}`) + (e.code ? ` (${e.code})` : ''));
    } finally { pending.current = false; if (!c.signal.aborted) setBusy(false); }
  }
  /** Deleting the sole remaining Draft revision removes the whole never-activated
   * configuration; the verifying re-read then legitimately 404s, which is success here. */
  async function removeRevision(revision: ConfiguredLogicRevisionResponse) {
    if (!detail || !revision.id || !mayManage || revision.status !== 'Draft' || mutationBlocked || pending.current) return;
    const snapshot = detail;
    const sole = snapshot.revisions.length === 1;
    pending.current = true; setBusy(true); setError(null); setNotice(null);
    const c = new AbortController(); request.current?.abort(); request.current = c;
    let committed = false;
    try {
      await setupResponse(await fetch('/api/v1/configured-logic/' + snapshot.id + '/revisions/' + revision.id,
        { method: 'DELETE', credentials: 'same-origin', signal: c.signal,
          headers: { 'If-Match': '"' + (revision.draftVersion ?? 0) + '"' } }), 204, true);
      committed = true;
      if (c.signal.aborted) return;
      try {
        const fresh = await readConfiguration(snapshot.id, c.signal);
        if (c.signal.aborted) return;
        setDetail(fresh); setRevisionId(fresh.activeRevisionId ?? orderedRevisions(fresh)[0]?.id ?? null);
        setConfirmId(null); setDeleteId(null); setNotice(t('setup.revisionDeleted'));
        void onChanged();
      } catch (readReason) {
        if (c.signal.aborted) return;
        if (sole && readReason instanceof SetupApiError && readReason.kind === 'denied') {
          void onChanged(); onClose(); return;
        }
        throw readReason;
      }
    } catch (reason) {
      if (c.signal.aborted) return;
      const e = reason instanceof SetupApiError ? reason : new SetupApiError('uncertain');
      setBlocked(committed || e.kind !== 'invalid'); setConfirmId(null); setDeleteId(null);
      if (e.kind === 'denied') { setDetail(null); setDenied(true); setSource(undefined); setEditing(false); }
      setError(t(committed ? 'setup.committed' : `setup.${e.kind}`) + (e.code ? ` (${e.code})` : ''));
    } finally { pending.current = false; if (!c.signal.aborted) setBusy(false); }
  }
  const editor = (editing && mayManage && !denied && (!selectedId || detail) && <ConfiguredLogicSetupPanel
      modules={modules} assets={assets} owners={owners} assetTypes={assetTypes} canReadViews={canReadViews} showHeading={Boolean(detail)}
      configuration={detail ?? undefined} revision={source} editDraft={editDraft} initialAssetId={initialAssetId} initialViewId={initialViewId}
      existingConfigurations={existingConfigurations}
      onSaved={(value, savedRevisionId) => { setDetail(value); setRevisionId(savedRevisionId ?? orderedRevisions(value)[0]?.id ?? null); setTab('configuration');
        setEditing(false); setSource(undefined); setNotice(t('setup.saved')); void onChanged(); }}
      onDenied={committed => { setDetail(null); setEditing(false); setSource(undefined);
        setDenied(true); setBlocked(true); setError(t(committed ? 'setup.committed' : 'setup.denied')); }}
      onCancel={() => { setEditing(false); setSource(undefined); if (!detail) onClose(); }} />);
  return <section className="setup-panel configured-detail" aria-label={t('setup.workspace')}>
    <header className="logic-detail-header">
      <div>
        <h3>{detail?.name ?? t(selectedId ? 'setup.workspace' : 'setup.heading')}</h3>
        {detail && <p className="logic-status-sentence">{active
          ? t(contextKey, { number: active.revisionNumber ?? '—', mode: active.mode ?? '—', count: activeAssetCount })
          : t('configured.noLive')}</p>}
        {detail && waiting.length > 0 && <p className="logic-detail-note">{t(waiting.length === 1 ? 'logicDetail.savedDraftOne' : 'logicDetail.savedDrafts', { count: waiting.length })}</p>}
      </div>
      <div className="logic-detail-header-actions">
        {!editing && selectedId && <ActionButton icon={RefreshCw} iconOnly label={t('setup.reload')} disabled={busy}
          onClick={() => void reload()} />}
        <CloseButton label={t('configured.close')} onClick={onClose} />
      </div>
    </header>
    {notice && <Notice tone="success">{notice}</Notice>}
    {error && <Notice tone="error">{error}</Notice>}
    {!detail && selectedId && !error && <PanelLoading label={t('setup.loading')} />}
    {detail && <>
      {changedElsewhere && <Notice tone="warning">{t('logicDetail.changedElsewhere')}</Notice>}
      <div className="setup-actions">
        {mayManage && (active ?? ordered[0]) && <ActionButton label={t('logicDetail.createRevision')}
          disabled={mutationBlocked || editing} onClick={() => copyRevision((active ?? ordered[0])!)} />}
        {active?.mode === 'Shadow' && userId && canRequestShadow && detail.canRequestShadow && <ActionButton
          label={t('logicDetail.runActive', { number: active.revisionNumber ?? '—' })} disabled={mutationBlocked || editing}
          onClick={() => { selectTab('overview'); setShowShadow(true); }} />}
      </div>
      <SectionTabs prefix={prefix} label={t('logicDetail.sections')}
        tabs={[{ id: 'overview', label: t('logicDetail.overview') }, { id: 'configuration', label: t('logicDetail.configuration') },
          ...(canReadRuns ? [{ id: 'activity' as const, label: t('logicDetail.activity') }] : [])]}
        selected={tab} disabled={editing || busy} onSelect={selectTab} />
      <div id={`${prefix}-overview`} role="tabpanel" aria-labelledby={`${prefix}-tab-overview`} hidden={tab !== 'overview'}>
        <ConfiguredLogicRevisionOverview logic={detail} moduleCatalogId={overviewModuleId} assets={assets} owners={owners} activity={activity.data}
          loading={activity.loading} failed={activity.failed} canReadRuns={canReadRuns}
          onHistory={() => selectTab('activity')} onRetry={activity.refresh} />
        <ConfiguredLogicSchedulePanel configuredLogicId={detail.id} activeRevisionId={detail.activeRevisionId}
          mayManage={mayManage} disabled={mutationBlocked || editing} />
        {active?.mode === 'Shadow' && userId && <div hidden={!showShadow || editing}>
          <h4 className="detail-section-title">{t('logicDetail.runActive', { number: active.revisionNumber ?? '—' })}</h4>
          <ConfiguredShadowPanel key={active.id} userId={userId} configurationId={detail.id} revision={active}
            canRequest={canRequestShadow === true && detail.canRequestShadow === true} disabled={mutationBlocked || editing}
            configuration={detail} assets={assets} owners={owners} />
        </div>}
      </div>
      <div id={`${prefix}-configuration`} role="tabpanel" aria-labelledby={`${prefix}-tab-configuration`} hidden={tab !== 'configuration'}>
        <p className="logic-detail-note">{t('setup.immutable')}</p>
        {editing && <Notice>{t('logicDetail.editingNotice')}</Notice>}
        {!editing && selected && <>
          <div className="logic-revision-select">
            <SelectField label={t('logicDetail.selectRevision')} value={selected.id} disabled={busy} onChange={event => { setRevisionId(event.target.value); setConfirmId(null); }}>
              <optgroup label={t('logicDetail.activeAndDrafts')}>
                {active && <option value={active.id}>{t('setup.revision', { number: active.revisionNumber ?? '—' })} · {statusLabel(active.status)}</option>}
                {waiting.map(r => <option key={r.id} value={r.id}>{t('setup.revision', { number: r.revisionNumber ?? '—' })} · {statusLabel(r.status)}</option>)}
              </optgroup>
              {earlier.length > 0 && <optgroup label={t('configured.earlier', { count: earlier.length })}>
                {earlier.map(r => <option key={r.id} value={r.id}>{t('setup.revision', { number: r.revisionNumber ?? '—' })} · {statusLabel(r.status)}</option>)}
              </optgroup>}
            </SelectField>
          </div>
          <section className="logic-detail-section" aria-label={t('logicDetail.selectedRevision')}>
            <div className="logic-detail-row"><h4 className="detail-section-title">{t('setup.revision', { number: selected.revisionNumber ?? '—' })} · {statusLabel(selected.status)}</h4>
              <Status value={selected.status} /></div>
            {mayManage && <div className="setup-actions">
              {selected.status === 'Draft' && <ActionButton variant="primary" label={t('setup.validate', { number: selected.revisionNumber ?? '—' })}
                disabled={mutationBlocked} onClick={() => void transition(selected, 'validate')} />}
              {selected.status === 'Validated' && <ActionButton variant="primary" label={t('setup.reviewActivation', { number: selected.revisionNumber ?? '—' })}
                disabled={mutationBlocked} onClick={() => { setAcknowledged(false); setConfirmId(selected.id); }} />}
              {selected.status === 'Draft' && <ActionButton label={t('draftEditor.edit', { number: selected.revisionNumber ?? '—' })}
                disabled={mutationBlocked} onClick={() => editRevision(selected)} />}
              {/* The editor authors every mode and starts from the copied revision's own (gap 65). */}
              <ActionButton label={t('setup.copyRevision', { number: selected.revisionNumber ?? '—' })}
                disabled={mutationBlocked} onClick={() => copyRevision(selected)} />
              {selected.status === 'Draft' && <ActionButton variant="danger" label={t('setup.deleteRevision', { number: selected.revisionNumber ?? '—' })}
                disabled={mutationBlocked} onClick={() => setDeleteId(selected.id)} />}
            </div>}
            {mayManage && confirmId === selected.id && <ConfirmPanel title={t(activationCopy(selected.mode).question,
              { number: selected.revisionNumber ?? '—' })} focusOnOpen>
              <p>{t(activationCopy(selected.mode).meaning)}</p>
              <p>{t('setup.confirmScope', { count: new Set(selected.assetBindings?.map(binding => binding.assetId) ?? []).size })}</p>
              <p>{t('setup.confirmSupersedes')}</p>
              {activationOverlaps.length > 0 && <Notice tone="warning">
                {t('setup.activationOverlap', { name: activationOverlaps[0] })}
                {activationOverlaps.length > 1 && ' ' + t('setup.assetOverlapWarningMore', { count: activationOverlaps.length - 1 })}
                {' '}{t('setup.activationOverlapHint')}
              </Notice>}
              {needsAcknowledgment(selected.mode) && <CheckboxField label={t('setup.confirmAutonomousAck')} checked={acknowledged}
                disabled={busy} required onChange={event => setAcknowledged(event.target.checked)} />}
              <FormActions>
                <ActionButton label={t('setup.cancelActivation')} disabled={busy} onClick={() => setConfirmId(null)} />
                <ActionButton label={t('setup.confirm')} variant="primary"
                  disabled={mutationBlocked || activationOverlaps.length > 0 || (needsAcknowledgment(selected.mode) && !acknowledged)}
                  onClick={() => void transition(selected, 'activate')} />
              </FormActions>
            </ConfirmPanel>}
            {mayManage && deleteId === selected.id && <ConfirmPanel title={t('setup.confirmDelete',
              { number: selected.revisionNumber ?? '—' })} focusOnOpen>
              <p>{t('setup.confirmDeleteMeaning')}</p>
              {detail.revisions.length === 1 && <p>{t('setup.confirmDeleteSole')}</p>}
              <FormActions>
                <ActionButton label={t('setup.cancelDelete')} disabled={busy} onClick={() => setDeleteId(null)} />
                <ActionButton label={t('setup.confirmDeleteAction')} variant="danger"
                  disabled={mutationBlocked} onClick={() => void removeRevision(selected)} />
              </FormActions>
            </ConfirmPanel>}
            <ConfiguredRevisionDetails revision={selected} assets={assets} owners={owners} />
          </section>
          {canReadControl && selected.mode !== 'Shadow' && <AutonomyPolicyPanel key={detail.id} configuredLogicId={detail.id}
            canManage={canManageControl} disabled={mutationBlocked} declaresCommands={selectedDeclaresCommands} />}
        </>}
        {editor}
      </div>
      {canReadRuns && <div id={`${prefix}-activity`} role="tabpanel" aria-labelledby={`${prefix}-tab-activity`} hidden={tab !== 'activity'}>
        <h4 className="detail-section-title">{t('logicDetail.historyHeading')}</h4>
        {activityOpened && <ExecutionHistory logicId={detail.id} assets={assets} owners={owners} configuredLogic={[detail]}
          enabled={tab === 'activity'} focused />}
      </div>}
    </>}
    {!detail && editor}
  </section>;
}
