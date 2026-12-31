import { DataTable } from '../components/DataTable';
import { TabBar, TabStrip } from '../components/TabStrip';
import { Notice } from '../components/Notice';
import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { hashFor, useHashDetail } from '../routing';
import { useChangeRefresh, usePollingRefresh } from '../live/LiveUpdates';
import type { AssetResponse, ConfiguredLogicResponse, RecommendationSummaryResponse } from '../api/generated/v1/types.gen';
import { t } from '../localization';
import { formatDetailTimestamp } from './executionDetail';
import { RecommendationInboxControls } from './RecommendationInboxControls';
import { RecommendationDecisionReviewPanel } from './RecommendationDecisionReviewPanel';
import { ControlExecutionPanel } from './ControlExecutionPanel';
import { KillSwitchPanel } from './KillSwitchPanel';
import { ControlActionsPanel } from './ControlActionsPanel';
import { CONTROL_MANAGE_PERMISSION, outcomeMessageKey, readbackSummary, recommendationIsExecutable } from './controlExecution';
import {
  DEFAULT_RECOMMENDATION_INBOX_CRITERIA,
  fetchRecommendationCounts,
  fetchRecommendationInbox,
  fetchRecommendationById,
  filterRecommendationInbox,
  inboxCounts,
  recommendationIsAwaiting,
  recommendationIsExpired,
  recommendationIsReadyToExecute,
  proposalCommand,
  RECOMMENDATION_INBOX_FILTERS,
} from './recommendationInbox';
import type { RecommendationCounts, RecommendationInboxCriteria } from './recommendationInbox';
import { PanelLoading } from '../components/LoadingIndicator';
import { Status } from '../components/Status';
import { ActionButton } from '../components/ActionButton';
import { EmptyRow, SummaryCard } from '../components/common';
import { humanize, relativeTime } from './auditPresentation';
import { PageRefresh } from '../components/PageRefresh';
import { useSplitPaneFocus } from '../components/useSplitPaneFocus';
import { useAssetIdentityDirectory } from './useAssetIdentityDirectory';
import { assetIdentityLabel } from './runContext';
import { groupProposalsByLogic } from './recommendationGroups';
import type { ProposalConnectionGroup, ProposalLogicGroup } from './recommendationGroups';
import { LogicRowSummary, LogicRowToggle } from './LogicRow';
import type { LogicRowCounts } from './LogicRow';
import './recommendationRuns.css';
import './operatorItems.css';
import './splitLayout.css';
import { useModuleName } from '../components/moduleNames';

type InboxError = 'accessDenied' | 'invalidResponse' | 'unavailable';

function formatSuggestedValue(value?: number | null, unit?: string | null): string {
  if (typeof value !== 'number' || !Number.isFinite(value)) return '—';
  return new Intl.NumberFormat().format(value) + (unit ? ' ' + unit : '');
}

/** How a logic's proposals stand: awaiting a decision, approved and ready to execute, expired unanswered, or decided. */
function proposalCounts(items: readonly RecommendationSummaryResponse[], nowUtc: number): LogicRowCounts {
  const awaiting = items.filter((item) => recommendationIsAwaiting(item, nowUtc)).length;
  const ready = items.filter((item) => recommendationIsReadyToExecute(item, nowUtc)).length;
  const expired = items.filter((item) => recommendationIsExpired(item, nowUtc)).length;
  return { awaiting, ready, expired, decided: items.length - awaiting - ready - expired };
}

/** Which logic rows are open, and how to open or close one; the page keeps it so a refresh never moves rows. */
export type LogicRowState = {
  isOpen: (group: ProposalLogicGroup) => boolean;
  toggle: (group: ProposalLogicGroup) => void;
};

export function RecommendationInboxTable({
  items,
  groups,
  logicRows,
  logicName,
  nowUtc,
  onReview,
  onExecute,
  selectedId,
  assetNames,
  onClearFilters,
}: {
  /** Offered in the empty state when filters are what hid the rows. */
  onClearFilters?: () => void;
  items: readonly RecommendationSummaryResponse[];
  /**
   * The same proposals under their connection and logic (ADR-017). A logic with proposals for two or more assets gets
   * one row that opens to a row per proposal; without groups the proposals are one flat list.
   */
  groups?: readonly ProposalConnectionGroup[];
  logicRows?: LogicRowState;
  /** The customer's name for the proposal's logic, when it is known. */
  logicName?: (item: Pick<RecommendationSummaryResponse, 'configuredLogicId'>) => string | null;
  nowUtc: number;
  onReview?: (recommendationId: string) => void;
  /** Offered for approved recommendations a person may send through the control gate. */
  onExecute?: (recommendationId: string) => void;
  /** The recommendation open for review beside the table, marked in its row. */
  selectedId?: string | null;
  /** Asset names by id, when the assets are loaded; the id alone is shown otherwise. */
  assetNames?: ReadonlyMap<string, string>;
}) {
  const moduleName = useModuleName();
  const columns = onReview || onExecute ? 8 : 7;
  const renderRow = (item: RecommendationSummaryResponse, assetRow = false) => {
            const reviewable = Boolean(onReview && item.id && item.canDecide === true && recommendationIsAwaiting(item, nowUtc));
            const executable = Boolean(onExecute && item.id && recommendationIsExecutable(item, nowUtc, true));
            return (
            <tr key={item.id} className={assetRow ? 'run-asset-row' : undefined}
              data-selected={Boolean(selectedId) && selectedId === item.id}
              data-reviewable={reviewable || executable || undefined}
              onClick={event => {
                // The row is a convenience; the Review button stays the keyboard and screen-reader route.
                if ((!reviewable && !executable) || (event.target as HTMLElement).closest('button, a')) return;
                if (reviewable) onReview?.(item.id!);
                else onExecute?.(item.id!);
              }}>
              <td>
                {item.status ? <Status value={recommendationIsExpired(item, nowUtc) ? 'Expired' : item.status}
                  label={recommendationIsAwaiting(item, nowUtc) ? t('operations.awaitingDecision')
                    : recommendationIsReadyToExecute(item, nowUtc) ? t('inbox.ready') : undefined}
                  tone={recommendationIsAwaiting(item, nowUtc) || recommendationIsReadyToExecute(item, nowUtc) ? 'warning' : undefined} /> : '—'}
                {recommendationIsExpired(item, nowUtc) && (
                  <small>{t('inbox.expiredNote')}</small>
                )}
              </td>
              <td>{assetNames?.get(item.assetId ?? '')
                ? <strong title={item.assetId}>{assetNames.get(item.assetId ?? '')}</strong>
                : item.assetId ?? '—'}</td>
              <td className="run-col-secondary">
                <strong>{logicName?.(item) ?? moduleName(item.moduleId)}</strong>
                <small>{logicName?.(item) ? `${moduleName(item.moduleId)} v${item.moduleVersion ?? '—'}` : item.moduleVersion ?? '—'}</small>
              </td>
              <td>
                <strong>{proposalCommand(item.command ?? item.code) || '—'}</strong>
                <span className="recommendation-proposal-value">{formatSuggestedValue(item.suggestedValue, item.unit)}</span>
                {item.quantity && <small>{humanize(item.quantity)}</small>}
                <small>{t('inbox.expires')} {formatDetailTimestamp(item.expiresAtUtc)}</small>
              </td>
              <td className="run-col-secondary">{item.reasonCode ? humanize(item.reasonCode) : '—'}</td>
              <td className="run-col-secondary">
                <strong title={formatDetailTimestamp(item.createdAtUtc)}>{item.createdAtUtc ? relativeTime(item.createdAtUtc, nowUtc) : '—'}</strong>
              </td>
              <td className="run-col-secondary">
                <strong>{item.decisionBy ?? '—'}</strong>
                <small>{formatDetailTimestamp(item.decisionAtUtc)}</small>
              </td>
              {(onReview || onExecute) && (
                <td>
                  {reviewable ? (
                    <ActionButton label={t('decision.open')} onClick={() => onReview?.(item.id!)} />
                  ) : executable ? (
                    <ActionButton label={t('control.execute.open')} onClick={() => onExecute?.(item.id!)} />
                  ) : '—'}
                </td>
              )}
            </tr>
            );
  };
  const renderLogic = (group: ProposalLogicGroup) => {
    if (group.assetCount < 2 || !logicRows) return group.items.map(item => renderRow(item));
    const first = group.items[0]!;
    const name = logicName?.(first) ?? moduleName(group.moduleId);
    const open = logicRows.isOpen(group);
    const head = (
      <tr key={group.key}>
        <td>
          <LogicRowSummary counts={proposalCounts(group.items, nowUtc)} />
        </td>
        <td>
          <LogicRowToggle open={open} assetCount={group.assetCount}
            label={t(open ? 'inbox.logicHideAssets' : 'inbox.logicShowAssets', { logic: name })}
            onToggle={() => logicRows.toggle(group)} />
          <small>{name}</small>
        </td>
        <td className="run-col-secondary">
          <strong>{moduleName(first.moduleId)}</strong>
          <small>{first.moduleVersion ?? '—'}</small>
        </td>
        <td />
        <td className="run-col-secondary" />
        <td className="run-col-secondary">
          <strong title={formatDetailTimestamp(group.latestAtUtc)}>{group.latestAtUtc ? relativeTime(group.latestAtUtc, nowUtc) : '—'}</strong>
        </td>
        <td className="run-col-secondary" />
        {(onReview || onExecute) && <td />}
      </tr>
    );
    return open ? [head, ...group.items.map(item => renderRow(item, true))] : [head];
  };
  return (
    <DataTable label={t('inbox.tableLabel')} className="recommendation-proposals">
        <thead>
          <tr>
            <th scope="col">{t('inbox.status')}</th>
            <th scope="col">{t('inbox.asset')}</th>
            <th scope="col" className="run-col-secondary">{t('inbox.module')}</th>
            <th scope="col">{t('inbox.proposal')}</th>
            <th scope="col" className="run-col-secondary">{t('inbox.reason')}</th>
            <th scope="col" className="run-col-secondary">{t('inbox.timing')}</th>
            <th scope="col" className="run-col-secondary">{t('inbox.review')}</th>
            {(onReview || onExecute) && <th scope="col">{t('decision.action')}</th>}
          </tr>
        </thead>
        {groups && items.length > 0
          ? groups.map(group => (
              <tbody key={group.connectionId ?? 'unknown'}>
                <tr className="run-group-row">
                  <th scope="rowgroup" colSpan={columns}>
                    <span className="run-group-heading">
                      <span>{group.name ?? t('inbox.unknownConnection')}</span>
                      <span className="attention-count">{group.proposalCount}</span>
                    </span>
                  </th>
                </tr>
                {group.logics.flatMap(renderLogic)}
              </tbody>
            ))
          : <tbody>
          {items.map(item => renderRow(item))}
          {items.length === 0 && (
            <EmptyRow columns={columns}
              action={onClearFilters ? <ActionButton label={t('views.clearFilters')} onClick={onClearFilters} /> : undefined}>
              {t('inbox.noMatches')}
            </EmptyRow>
          )}
        </tbody>}
      </DataTable>
  );
}

const cardLabels = { awaiting: 'workspace.awaiting', ready: 'workspace.ready', expired: 'workspace.expired', decided: 'workspace.decided' } as const;

export function RecommendationsPage({
  userId, permissions, assets = [], configuredLogic = [],
}: {
  userId: string | null | undefined;
  permissions?: readonly string[] | null;
  assets?: readonly AssetResponse[];
  configuredLogic?: readonly ConfiguredLogicResponse[];
}) {
  const [items, setItems] = useState<RecommendationSummaryResponse[]>([]);
  const [criteria, setCriteria] = useState<RecommendationInboxCriteria>(
    DEFAULT_RECOMMENDATION_INBOX_CRITERIA,
  );
  const [isLoading, setIsLoading] = useState(true);
  const [error, setError] = useState<InboxError | null>(null);
  const [lastUpdated, setLastUpdated] = useState<Date | null>(null);
  // Exact totals from the server; null until read or when unavailable, when the cards count the loaded list.
  const [serverCounts, setServerCounts] = useState<RecommendationCounts | null>(null);
  const [detail, setSelectedReviewId] = useHashDetail('recommendations');
  const controlSelected = detail === 'actions' || detail?.startsWith('actions/');
  const selectedActionId = detail?.startsWith('actions/') ? detail.slice('actions/'.length) : null;
  const settingsSelected = detail === 'settings';
  const queueSelected = !controlSelected && !settingsSelected;
  const selectedReviewId = queueSelected ? detail : null;
  const [reviewNotice, setReviewNotice] = useState<string | null>(null);
  const canDecide = Boolean(userId && permissions?.includes('recommendations.decide'));
  const canExecute = Boolean(userId && permissions?.includes(CONTROL_MANAGE_PERMISSION));
  const activeRefresh = useRef<AbortController | null>(null);

  const refresh = useCallback(async () => {
    activeRefresh.current?.abort();
    const controller = new AbortController();
    activeRefresh.current = controller;
    setIsLoading(true);

    try {
      const totals = fetchRecommendationCounts(controller.signal);
      const data = await fetchRecommendationInbox(controller.signal);
      if (controller.signal.aborted) return;
      setItems(data);
      setServerCounts(await totals);
      setLastUpdated(new Date());
      setError(null);
    } catch (reason) {
      if (controller.signal.aborted) return;
      // Never retain a previously authorized inbox after errors or revocation.
      setItems([]);
      setServerCounts(null);
      setLastUpdated(null);
      setError(reason instanceof Error &&
        reason.message === 'RECOMMENDATION_INBOX_ACCESS_DENIED' ? 'accessDenied'
        : reason instanceof Error &&
          reason.message === 'RECOMMENDATION_INBOX_INVALID_RESPONSE'
          ? 'invalidResponse' : 'unavailable');
    } finally {
      if (activeRefresh.current === controller) {
        activeRefresh.current = null;
        setIsLoading(false);
      }
    }
  }, []);

  useEffect(() => {
    if (!userId) {
      setItems([]);
      setLastUpdated(null);
      setError('accessDenied');
      setIsLoading(false);
      return;
    }

    void refresh();
    return () => {
      activeRefresh.current?.abort();
      activeRefresh.current = null;
    };
  }, [userId, refresh]);
  usePollingRefresh(() => void refresh(), Boolean(userId));
  useChangeRefresh(['recommendations'], () => { if (userId) void refresh(); });

  const nowUtc = Date.now();
  const inboxSelection = items.find(item => item.id === selectedReviewId);
  const [linkedSelection, setLinkedSelection] = useState<{
    id: string; item: RecommendationSummaryResponse | null;
  } | null>(null);
  const fetchLinked = Boolean(userId && selectedReviewId && !inboxSelection);
  useEffect(() => {
    if (!fetchLinked || !selectedReviewId) return;
    const controller = new AbortController();
    const id = selectedReviewId;
    void fetchRecommendationById(id, controller.signal).then(
      item => { if (!controller.signal.aborted) setLinkedSelection({ id, item }); },
      () => { if (!controller.signal.aborted) setLinkedSelection({ id, item: null }); },
    );
    return () => controller.abort();
  }, [fetchLinked, selectedReviewId, lastUpdated]);
  const candidate = inboxSelection ?? (linkedSelection?.id === selectedReviewId ? linkedSelection?.item : null);
  const selectedRecommendation = candidate?.canDecide === true ? candidate : undefined;
  const selectionLoading = fetchLinked && linkedSelection?.id !== selectedReviewId;
  useEffect(() => {
    // A recommendation open beside the list closes once it can no longer be reviewed or executed by this person.
    const stillActionable = Boolean(selectedRecommendation && (
      (canDecide && recommendationIsAwaiting(selectedRecommendation, Date.now())) ||
      recommendationIsExecutable(selectedRecommendation, Date.now(), canExecute)));
    if (lastUpdated && selectedReviewId && !selectionLoading && !stillActionable) {
      setSelectedReviewId(null);
      setReviewNotice(t(canDecide || canExecute ? 'decision.outdated' : 'decision.accessDenied'));
    }
  }, [lastUpdated, selectedReviewId, selectedRecommendation, selectionLoading, canDecide, canExecute, setSelectedReviewId]);
  const reviewing = Boolean(canDecide && selectedRecommendation && recommendationIsAwaiting(selectedRecommendation, nowUtc));
  const executing = Boolean(selectedRecommendation && recommendationIsExecutable(selectedRecommendation, nowUtc, canExecute));
  const reviewOpen = reviewing || executing;
  const splitFocus = useSplitPaneFocus(reviewOpen ? selectedRecommendation?.id ?? null : null);
  const counts = serverCounts ?? inboxCounts(items, nowUtc);
  const visible = useMemo(
    () => filterRecommendationInbox(items, criteria, nowUtc),
    [items, criteria, nowUtc],
  );
  const targetIds = useMemo(() => [...new Set([...visible, ...(selectedRecommendation ? [selectedRecommendation] : [])]
    .flatMap(item => item.assetId ? [item.assetId] : []))], [visible, selectedRecommendation]);
  const assetDirectory = useAssetIdentityDirectory(targetIds, assets,
    Boolean(permissions?.includes('assets.read')), userId);
  const assetNames = new Map(assetDirectory.assets.flatMap(asset =>
    asset.id && asset.name
      ? [[asset.id, assetIdentityLabel(asset.id, assetDirectory.assets, assetDirectory.owners)] as const] : []));
  const connectionOf = (item: RecommendationSummaryResponse) => {
    const connectionId = assetDirectory.assets.find(asset => asset.id === item.assetId)?.ownerConnectionId;
    const name = connectionId ? assetDirectory.owners.find(owner => owner.connectionId === connectionId)?.name : null;
    return connectionId && name ? { id: connectionId, name } : null;
  };
  // Every proposal in view, under its connection and logic: a logic that runs once per asset reads as one list (ADR-017).
  const proposalGroups = groupProposalsByLogic(visible, connectionOf, nowUtc);
  const logicName = (item: Pick<RecommendationSummaryResponse, 'configuredLogicId'>) =>
    configuredLogic.find(logic => logic.id === item.configuredLogicId)?.name ?? null;
  // A logic row opens the first time it appears when it holds a proposal that waits for a person (a decision, or the
  // execution of an approval), then keeps its state, so
  // a refresh never opens or closes rows under the person's eyes. The proposal open for review always shows.
  const [logicOpen, setLogicOpen] = useState<ReadonlyMap<string, boolean>>(new Map());
  useEffect(() => {
    const fresh = proposalGroups.flatMap(group => group.logics)
      .flatMap(logic => logic.assetCount > 1 && !logicOpen.has(logic.key) ? [[logic.key, logic.awaiting + logic.ready > 0] as const] : []);
    if (fresh.length > 0) setLogicOpen(current => new Map([...fresh, ...current]));
  }, [proposalGroups, logicOpen]);
  const logicRows: LogicRowState = {
    isOpen: group => (logicOpen.get(group.key) ?? group.awaiting + group.ready > 0)
      || (reviewOpen && group.items.some(item => item.id === selectedRecommendation?.id)),
    toggle: group => setLogicOpen(current => new Map(current).set(group.key, !logicRows.isOpen(group))),
  };
  const errorMessages: Record<InboxError, string> = {
    accessDenied: t('inbox.accessDenied'),
    invalidResponse: t('inbox.invalidResponse'),
    unavailable: t('inbox.unavailable'),
  };

  return (
    <div className="recommendations-workspace" data-task={queueSelected ? 'review' : 'control'}>
      <TabBar><TabStrip mode="navigation" label={t('workspace.navigation')}>
        <a className="tab-strip-item" href={hashFor('recommendations')} aria-current={queueSelected ? 'page' : undefined}>{t('workspace.review')}</a>
        <a className="tab-strip-item" href={hashFor('recommendations', 'actions')} aria-current={controlSelected ? 'page' : undefined}>{t('controlActions.heading')}</a>
        <a className="tab-strip-item" href={hashFor('recommendations', 'settings')} aria-current={settingsSelected ? 'page' : undefined}>{t('workspace.commandControls')}</a>
      </TabStrip></TabBar>
      <div className="recommendations-control-context">
        <KillSwitchPanel userId={userId} canManage={canExecute} compact={!settingsSelected} />
        <ControlActionsPanel userId={userId} canManage={canExecute} selectedActionId={selectedActionId}
          compact={!controlSelected} showEmpty={Boolean(controlSelected)} assets={assetDirectory.assets}
          canReadAssets={Boolean(permissions?.includes('assets.read'))} canReadRuns={Boolean(permissions?.includes('executions.read'))} />
      </div>
      {queueSelected && <>
      <PageRefresh label={t('inbox.reload')} updatedAt={lastUpdated} busy={isLoading} disabled={!userId}
        onRefresh={() => void refresh()} />
      <div {...splitFocus} className="split-layout runs-layout recs-layout" data-has-selection={reviewOpen}>
      <div className="split-panes">
      <section className="panel split-browse">
        <div className="panel-header">
          <h2>{t('inbox.proposalsHeading')}</h2>
        </div>
      <section className="summary-grid recommendation-summary" data-detail-open={reviewOpen} aria-label={t('inbox.summary')}>
        {RECOMMENDATION_INBOX_FILTERS.map(kind => (
          <SummaryCard density="compact" key={kind} label={t(cardLabels[kind])} value={String(counts[kind])}
            detail=""
            selected={criteria.filters.length === 1 && criteria.filters[0] === kind}
            onSelect={() => setCriteria(current => ({ ...current,
              filters: current.filters.length === 1 && current.filters[0] === kind ? [] : [kind] }))} />
        ))}
      </section>
        {canExecute && <p className="recommendation-readonly-note">{t('control.execute.pageNotice')}</p>}
        {!canExecute && !canDecide && <p className="recommendation-readonly-note">{t('inbox.readOnly')}</p>}
        <RecommendationInboxControls
          criteria={criteria}
          onChange={setCriteria}
          matchingCount={visible.length}
          loadedCount={items.length}
        />
        {reviewNotice && <div className="recommendation-readonly-note">
          <Notice>{reviewNotice}</Notice>
        </div>}
        {isLoading && !lastUpdated && <PanelLoading label={t('inbox.loading')} />}
        {error && <Notice tone="error">{errorMessages[error]}</Notice>}
        {(!isLoading || lastUpdated) && !error && <>
          <RecommendationInboxTable items={visible} groups={proposalGroups} logicRows={logicRows} logicName={logicName}
            nowUtc={nowUtc} assetNames={assetNames}
            onClearFilters={items.length > 0 ? () => setCriteria(DEFAULT_RECOMMENDATION_INBOX_CRITERIA) : undefined}
            selectedId={reviewOpen ? selectedRecommendation?.id : null}
            onReview={canDecide ? recommendationId => {
              setSelectedReviewId(recommendationId);
              setReviewNotice(null);
            } : undefined}
            onExecute={canExecute ? recommendationId => {
              setSelectedReviewId(recommendationId);
              setReviewNotice(null);
            } : undefined} />
        </>}
      </section>
      <div className="split-selected" tabIndex={-1}>
        <ActionButton label={t('inbox.backToList')} className="split-back" onClick={() => setSelectedReviewId(null)} />
        {reviewing && selectedRecommendation && (
            <RecommendationDecisionReviewPanel
              key={JSON.stringify(selectedRecommendation)}
              item={selectedRecommendation}
              assetName={assetNames.get(selectedRecommendation.assetId ?? '')}
              configuredLogic={configuredLogic}
              onCancel={() => setSelectedReviewId(null)}
              onSaved={() => {
                setSelectedReviewId(null);
                setReviewNotice(t('decision.saved'));
                void refresh();
              }}
              onConflict={() => {
                setSelectedReviewId(null);
                setReviewNotice(t('decision.conflict'));
                void refresh();
              }}
            />
          )}
        {executing && selectedRecommendation && (
            <ControlExecutionPanel
              key={JSON.stringify(selectedRecommendation)}
              item={selectedRecommendation}
              assetName={assetNames.get(selectedRecommendation.assetId ?? '')}
              configuredLogic={configuredLogic}
              onCancel={() => setSelectedReviewId(null)}
              onExecuted={action => {
                const outcome = outcomeMessageKey(action.status);
                const observed = readbackSummary(action);
                setSelectedReviewId(null);
                setReviewNotice(t(observed ? 'control.execute.doneReadback' : 'control.execute.done',
                  { outcome: outcome ? t(outcome) : action.status ?? '', value: observed ?? '' }));
                void refresh();
              }}
              onConflict={() => {
                setSelectedReviewId(null);
                setReviewNotice(t('control.execute.conflict'));
                void refresh();
              }}
            />
          )}
      </div>
      </div>
      </div>
      </>}
    </div>
  );
}
