import { DataTable } from '../components/DataTable';
import { PanelLoading } from '../components/LoadingIndicator';
import { useSplitPaneFocus } from '../components/useSplitPaneFocus';
import { useCallback, useEffect, useMemo, useState } from 'react';
import { useHashDetail } from '../routing';
import type {
  AssetResponse, ConfiguredLogicResponse, ExecutionResponse,
} from '../api/generated/v1/types.gen';
import { t } from '../localization';
import { EmptyRow, PanelHeader } from '../components/common';
import { Status, StatusIndicator } from '../components/Status';
import type { StatusTone } from '../components/Status';
import { formatTimestamp } from '../format';
import { outcomeLabel } from '../words';
import { assetShortLabel, describeRunContext, executionAssetLabel, runAssetIds, shortId } from './runContext';
import type { AssetLabelScope } from './runContext';
import { groupRuns } from './runGroups';
import type { RunEntry, RunFold, RunLogicSummary } from './runGroups';
import { relativeTime } from './auditPresentation';
import { useAssetIdentityDirectory } from './useAssetIdentityDirectory';
import { ExecutionDetailPanel } from './ExecutionDetailPanel';
import { OperationsViewControls } from './OperationsViewControls';
import { loadConnections } from './connections';
import { DEFAULT_OPERATIONS_VIEW, filterOperations } from './operationsViews';
import { ActionButton } from '../components/ActionButton';
import { ContextLink } from '../components/ContextLink';
import type { OperationsViewCriteria } from './operationsViews';
import './splitLayout.css';
import { parseRunHistory, runHistoryHash } from './assetActivity';
import { recommendationIsAwaiting } from './recommendationInbox';
import { RunRecommendations, useRunRecommendations } from './RunRecommendations';
import { AssetRunHistory } from './AssetRunHistory';
import { useModuleName } from '../components/moduleNames';

export function OperationsPage(props: Parameters<typeof RecentOperationsPage>[0]) {
  const [detail] = useHashDetail('operations');
  const scope = parseRunHistory(detail);
  if (scope) return <AssetRunHistory key={`${scope.assetId}:${scope.logicId}`} {...scope}
    assets={props.assets ?? []} configuredLogic={props.configuredLogic ?? []} />;
  return <RecentOperationsPage {...props} />;
}

function RecentOperationsPage({
  executions,
  userId,
  isLoaded = true,
  assets = [],
  configuredLogic = [],
  canReadConnections = false,
  canReadAssets = true,
  canReadRecommendations = false,
}: {
  executions: ExecutionResponse[];
  userId: string | null | undefined;
  isLoaded?: boolean;
  assets?: AssetResponse[];
  configuredLogic?: ConfiguredLogicResponse[];
  /** Whether this person may list saved connections, so a run can name the connection it read from. */
  canReadConnections?: boolean;
  canReadAssets?: boolean;
  canReadRecommendations?: boolean;
}) {
  const moduleName = useModuleName();
  const [connectionNames, setConnectionNames] = useState<ReadonlyMap<string, string>>(new Map());
  useEffect(() => {
    if (!canReadConnections) return;
    const controller = new AbortController();
    loadConnections(controller.signal)
      .then(list => { if (!controller.signal.aborted) setConnectionNames(new Map(list.map(item => [item.id, item.name]))); })
      .catch(() => { /* names are a convenience; a run still shows a short connection id */ });
    return () => controller.abort();
  }, [canReadConnections]);
  const [viewCriteria, setViewCriteria] = useState<OperationsViewCriteria>(DEFAULT_OPERATIONS_VIEW);
  const [selectedExecutionId, setSelectedExecutionId] = useHashDetail('operations');
  // The global snapshot is bounded: the detail endpoint remains the authorization authority
  // when a selected run ages out of that snapshot.
  const hasSelection = selectedExecutionId !== null;
  const splitFocus = useSplitPaneFocus(hasSelection ? selectedExecutionId : null);
  const lookupAssetIds = useMemo(() => [...new Set(executions.flatMap(run =>
    describeRunContext(run, configuredLogic, assets).assetIds.slice(0, 2)))].slice(0, 100),
  [executions, configuredLogic, assets]);
  const assetDirectory = useAssetIdentityDirectory(lookupAssetIds, assets, canReadAssets, userId);
  // The connection a run's assets belong to, resolved the same way an asset's label names its source.
  const assetOwnerById = useMemo(
    () => new Map(assetDirectory.assets.flatMap(asset => asset.id ? [[asset.id, asset.ownerConnectionId ?? null] as const] : [])),
    [assetDirectory.assets],
  );
  const connectionName = useMemo(() => {
    const names = new Map<string, string>();
    for (const owner of assetDirectory.owners) if (owner.connectionId) names.set(owner.connectionId, owner.name ?? shortId(owner.connectionId));
    for (const [id, name] of connectionNames) names.set(id, name);
    return names;
  }, [assetDirectory.owners, connectionNames]);
  const rowLookup = useMemo(() => (row: ExecutionResponse) => {
    const context = describeRunContext(row, configuredLogic, assetDirectory.assets, assetDirectory.owners);
    const connectionIds = [...new Set(context.assetIds.flatMap(id => {
      const owner = assetOwnerById.get(id);
      return owner ? [owner] : [];
    }))];
    // Rows name assets without their connection, so search reads the connection's name on its own.
    const ownerNames = connectionIds.map(id => connectionName.get(id));
    return { names: [context.logicName, ...context.assetLabels, ...ownerNames], assetIds: context.assetIds, connectionIds };
  }, [configuredLogic, assetDirectory.assets, assetDirectory.owners, assetOwnerById, connectionName]);
  // Only offer the connections/assets/configurations actually present among the recent runs, not the whole workspace.
  const filterOptions = useMemo(() => {
    const connections = new Map<string, string>();
    const assetOptions = new Map<string, string>();
    const configurationOptions = new Map<string, string>();
    for (const execution of executions) {
      const context = describeRunContext(execution, configuredLogic, assetDirectory.assets, assetDirectory.owners);
      if (execution.logicInstanceId) configurationOptions.set(execution.logicInstanceId, context.logicName || shortId(execution.logicInstanceId));
      context.assetIds.forEach(id => {
        // The connection is a filter of its own, so an asset choice names its connection only to tell namesakes apart.
        if (!assetOptions.has(id)) assetOptions.set(id, assetShortLabel(id, assetDirectory.assets, assetDirectory.owners));
        const owner = assetOwnerById.get(id);
        if (owner) connections.set(owner, connectionName.get(owner) ?? shortId(owner));
      });
    }
    const byName = (left: { name: string }, right: { name: string }) => left.name.localeCompare(right.name);
    return {
      connections: [...connections].map(([id, name]) => ({ id, name })).sort(byName),
      assets: [...assetOptions].map(([id, name]) => ({ id, name })).sort(byName),
      configurations: [...configurationOptions].map(([id, name]) => ({ id, name })).sort(byName),
    };
  }, [executions, configuredLogic, assetDirectory.assets, assetDirectory.owners, assetOwnerById, connectionName]);
  const visibleExecutions = useMemo(
    () => filterOperations(executions, viewCriteria, rowLookup),
    [executions, viewCriteria, rowLookup],
  );
  const recommendations = useRunRecommendations(canReadRecommendations);
  const pendingRuns = useMemo(() => new Set(recommendations.items
    .filter(item => recommendationIsAwaiting(item, Date.now())).map(item => item.executionId)), [recommendations.items]);

  const [expandedFolds, setExpandedFolds] = useState<ReadonlySet<string>>(new Set());
  const awaitingRun = useCallback((run: ExecutionResponse) => pendingRuns.has(run.executionId), [pendingRuns]);
  const runGroups = useMemo(() => groupRuns(visibleExecutions, {
    connectionOf: run => {
      const id = rowLookup(run).connectionIds[0];
      return id ? { id, name: connectionName.get(id) ?? shortId(id) } : null;
    },
    // Repeats of one logic on the same asset (or the same set, for a run that combines several) fold together;
    // each asset's runs keep their own row.
    foldKey: run => `${rowLookup(run).assetIds.join(',') || run.assetExternalId || ''}|${run.logicInstanceId ?? run.moduleId ?? ''}`,
    awaitingDecision: awaitingRun,
    // A run for one asset belongs under its logic's row when that logic ran for several assets (ADR-017).
    perAssetLogicOf: run => run.logicInstanceId && rowLookup(run).assetIds.length === 1 ? run.logicInstanceId : null,
  }), [visibleExecutions, rowLookup, connectionName, awaitingRun]);
  // A logic row starts open when an asset under it needs a person, and closed otherwise. That first state is kept: a
  // refresh never opens or closes a row the person is looking at (its summary changes instead), and their own choice
  // wins after that.
  const [logicOpen, setLogicOpen] = useState<ReadonlyMap<string, boolean>>(new Map());
  const needsPerson = (summary: RunLogicSummary) => summary.failed + summary.awaiting > 0;
  useEffect(() => {
    const fresh = runGroups.flatMap(group => group.entries)
      .flatMap(entry => entry.kind === 'logic' && !logicOpen.has(entry.key) ? [[entry.key, needsPerson(entry.summary)] as const] : []);
    if (fresh.length > 0) setLogicOpen(current => new Map([...fresh, ...current]));
  }, [runGroups, logicOpen]);
  const nowMs = Date.now();

  const renderRun = (execution: ExecutionResponse, fold: { fold: RunFold; open: boolean; earlier: number; historyHref?: string } | null,
    isEarlier: boolean, scope: AssetLabelScope, underLogic = false) => {
    const context = describeRunContext(execution, configuredLogic, assetDirectory.assets, assetDirectory.owners);
    // The group heading names the connection, so each asset carries only what tells it apart within that group.
    const assetLabel = executionAssetLabel(execution, context, assetDirectory.assets, assetDirectory.owners, scope);
    const awaiting = awaitingRun(execution);
    return (
    <tr key={execution.executionId} className={isEarlier ? 'run-earlier-row' : underLogic ? 'run-asset-row' : undefined}
      data-selected={hasSelection && selectedExecutionId === execution.executionId}
      onClick={event => {
        // The row is a convenience; the asset name button stays the keyboard and screen-reader route.
        if ((event.target as HTMLElement).closest('button, a')) return;
        if (execution.executionId) setSelectedExecutionId(execution.executionId);
      }}>
      <td>
        <Status value={execution.status} />
        <small className="run-outcome-wide">{awaiting ?
          <StatusIndicator tone="warning" label={t('operations.awaitingDecision')} /> :
          <OutcomeCell execution={execution} />}</small>
        {awaiting && <span className="run-pending-compact">
          <StatusIndicator tone="warning" label={t('operations.awaitingDecision')} />
        </span>}
      </td>
      <td>
        <button
          className="row-link"
          type="button"
          disabled={!execution.executionId}
          aria-controls={hasSelection && selectedExecutionId === execution.executionId ? 'execution-details' : undefined}
          aria-expanded={hasSelection && selectedExecutionId === execution.executionId}
          aria-label={t('execution.inspectFor', {
            asset: assetLabel,
            time: formatTimestamp(execution.requestedAtUtc),
          })}
          onClick={() => setSelectedExecutionId(current =>
            current === execution.executionId ? null : execution.executionId ?? null)}
        >
          <strong>{assetLabel}</strong>
        </button>
        {execution.quantity && <small>{execution.quantity}</small>}
        {fold?.historyHref && (
          // Under a logic row, an asset's earlier runs open its run history rather than a third level of rows.
          <ContextLink className="run-history-link" href={fold.historyHref} label={t('operations.earlierRuns', { count: fold.earlier })} />
        )}
        {fold && !fold.historyHref && (
          <button type="button" className="run-fold-toggle" aria-expanded={fold.open}
            onClick={() => setExpandedFolds(current => {
              const next = new Set(current);
              if (!next.delete(fold.fold.key)) next.add(fold.fold.key);
              return next;
            })}>
            {fold.open ? t('operations.foldHide') : t('operations.foldShow', { count: fold.earlier })}
          </button>
        )}
        <span className="run-compact-context">
          <small>{context.logicName ?? moduleName(execution.moduleId)} · v{execution.moduleVersion}</small>
          <small>{relativeTime(execution.requestedAtUtc ?? '', nowMs)}</small>
          <small><OutcomeCell execution={execution} /></small>
        </span>
      </td>
      <td className="run-col-logic">
        <strong>{context.logicName ?? moduleName(execution.moduleId)}</strong>
        <small>{[
          context.logicName
            ? `${moduleName(execution.moduleId)} v${execution.moduleVersion}${context.revisionNumber ? ' · ' + t('setup.revision', { number: context.revisionNumber }) : ''}`
            : `v${execution.moduleVersion}`,
          execution.mode,
        ].filter(Boolean).join(' · ')}</small>
      </td>
      <td className="activity-time run-col-secondary">
        <time dateTime={execution.requestedAtUtc ?? undefined} title={formatTimestamp(execution.requestedAtUtc)}>
          {relativeTime(execution.requestedAtUtc ?? '', nowMs)}
        </time>
      </td>
    </tr>
    );
  };

  const renderFold = (fold: RunFold, scope: AssetLabelScope) => {
    const open = expandedFolds.has(fold.key);
    const earlier = fold.runs.length - 1;
    const shown = open ? fold.runs : [fold.latest];
    return shown.map((execution, index) => renderRun(execution, index === 0 && earlier > 0 ? {
      fold, open, earlier } : null, index > 0, scope));
  };

  const renderEntry = (entry: RunEntry, scope: AssetLabelScope) => {
    if (entry.kind === 'fold') return renderFold(entry.fold, scope);
    const open = logicOpen.get(entry.key) ?? needsPerson(entry.summary);
    const context = describeRunContext(entry.latest, configuredLogic, assetDirectory.assets, assetDirectory.owners);
    const logic = context.logicName ?? moduleName(entry.latest.moduleId);
    const { summary } = entry;
    const parts: Array<[number, StatusTone, string]> = [
      [summary.failed, 'error', t('operations.summaryFailed', { count: summary.failed })],
      [summary.awaiting, 'warning', t('operations.summaryAwaiting', { count: summary.awaiting })],
      [summary.pending, 'neutral', t('operations.summaryPending', { count: summary.pending })],
      [summary.healthy, 'success', t('operations.summaryHealthy', { count: summary.healthy })],
    ];
    const head = (
      <tr key={entry.key}>
        <td>
          <span className="run-logic-summary">
            {parts.filter(([count]) => count > 0).map(([, tone, label]) => <StatusIndicator key={label} tone={tone} label={label} />)}
          </span>
        </td>
        <td>
          <button type="button" className="run-fold-toggle" aria-expanded={open}
            aria-label={t(open ? 'operations.logicHideAssets' : 'operations.logicShowAssets', { logic })}
            onClick={() => setLogicOpen(current => new Map(current).set(entry.key, !open))}>
            <strong>{t('operations.logicAssets', { count: entry.folds.length })}</strong>
          </button>
          <span className="run-compact-context"><small>{logic}</small></span>
        </td>
        <td className="run-col-logic">
          <strong>{logic}</strong>
          <small>{[`${moduleName(entry.latest.moduleId)} v${entry.latest.moduleVersion}`, entry.latest.mode].join(' · ')}</small>
        </td>
        <td className="activity-time run-col-secondary">
          <time dateTime={entry.latest.requestedAtUtc ?? undefined} title={formatTimestamp(entry.latest.requestedAtUtc)}>
            {relativeTime(entry.latest.requestedAtUtc ?? '', nowMs)}
          </time>
        </td>
      </tr>
    );
    if (!open) return [head];
    return [head, ...entry.folds.map(fold => {
      const asset = runAssetIds(fold.latest)[0];
      const earlier = fold.runs.length - 1;
      return renderRun(fold.latest, earlier > 0 && asset ? {
        fold, open: false, earlier, historyHref: runHistoryHash(asset, entry.logicId, fold.latest.executionId) } : null,
      false, scope, true);
    })];
  };

  return (
    <>
      <div {...splitFocus} className="split-layout runs-layout operations-layout" data-has-selection={hasSelection}>
      <div className="split-panes">
      <section className="panel split-browse">
        <PanelHeader title={t('operations.recentHeading')} count={visibleExecutions.length} />
        <OperationsViewControls
          userId={userId}
          criteria={viewCriteria}
          onChange={setViewCriteria}
          matchingCount={visibleExecutions.length}
          recentCount={executions.length}
          connections={filterOptions.connections}
          assets={filterOptions.assets}
          configurations={filterOptions.configurations}
        />
        {!isLoaded ? <PanelLoading label={t('views.loading')} /> : <DataTable label={t('operations.tableLabel')}>
            <thead>
              <tr>
                <th scope="col">{t('operations.colStatus')}</th>
                <th scope="col">{t('operations.colAsset')}</th>
                <th scope="col" className="run-col-logic">{t('operations.colLogicModule')}</th>
                <th scope="col" className="run-col-secondary">{t('operations.colRequested')}</th>
              </tr>
            </thead>
            {runGroups.map(group => (
              <tbody key={group.connectionId ?? 'unknown'}>
                <tr className="run-group-row">
                  <th scope="rowgroup" colSpan={4}>
                    <span className="run-group-heading">
                      <span>{group.name ?? t('operations.unknownConnection')}</span>
                      <span className="attention-count">{group.runCount}</span>
                    </span>
                  </th>
                </tr>
                {group.entries.flatMap(entry => renderEntry(entry, { shownConnectionId: group.connectionId }))}
              </tbody>
            ))}
            {visibleExecutions.length === 0 && (
              <tbody>
                <EmptyRow columns={4} loading={!isLoaded} hint={isLoaded && executions.length === 0 ? t('views.noActivityHint') : undefined}
                  action={isLoaded && executions.length > 0 ? <ActionButton label={t('views.clearFilters')} onClick={() => setViewCriteria(DEFAULT_OPERATIONS_VIEW)} /> : undefined}>{!isLoaded ? t('views.loading') : executions.length === 0
                  ? t('views.noActivity')
                  : t('views.noMatches')}</EmptyRow>
              </tbody>
            )}
          </DataTable>}
      </section>
      <section className="split-selected" tabIndex={-1} aria-label={t('operations.selectedPane')}>
        {/* The pane's own heading keeps heading levels in order when the list is hidden. */}
        <h2 className="visually-hidden">{t('operations.selectedPane')}</h2>
        <ActionButton label={t('execution.backToList')} className="split-back" onClick={() => setSelectedExecutionId(null)} />
        {selectedExecutionId && (
          <ExecutionDetailPanel
            key={selectedExecutionId}
            executionId={selectedExecutionId}
            // A run opened by link may be older than the loaded list; the server decides if it may be seen.
            onAccessLost={() => setSelectedExecutionId(null)}
            configuredLogic={configuredLogic}
            assets={assetDirectory.assets}
            assetOwners={assetDirectory.owners}
            connectionNames={connectionNames}
            context={canReadRecommendations && <RunRecommendations key={selectedExecutionId}
              executionId={selectedExecutionId} assets={assetDirectory.assets} userId={userId}
              canReadAssets={canReadAssets} />}
            poll
            onClose={() => setSelectedExecutionId(null)}
          />
        )}
      </section>
      </div>
      </div>
    </>
  );
}

function OutcomeCell({ execution }: { execution: ExecutionResponse }) {
  const code = execution.failureCode ?? execution.resultCode;
  if (!code) {
    return <>{execution.status === 'Requested' ? 'Queued for runtime' : 'In progress'}</>;
  }
  const outcome = outcomeLabel(code);
  return <span title={outcome.code ?? undefined}>{outcome.text}</span>;
}

