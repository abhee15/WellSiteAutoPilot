import { ContextLink } from '../components/ContextLink';
import { ActionButton } from '../components/ActionButton';
import { useEffect, useRef, useState } from 'react';
import type { ReactNode } from 'react';
import type {
  AssetResponse,
  ConfiguredLogicResponse,
  ExecutionResponse,
  LogicModuleResponse,
  RecommendationSummaryResponse,
  SystemHealthResponse,
} from '../api/generated/v1/types.gen';
import { t, type MessageKey } from '../localization';
import { Notice } from '../components/Notice';
import { useChangeRefresh, usePollingRefresh } from '../live/LiveUpdates';
import { PanelHeader, SummaryCard } from '../components/common';
import { hashFor } from '../routing';
import {
  approvedModuleCount,
  assetsWithLogic,
  assetTotalLabel,
  atLeast,
  attentionItems,
  cappedCount,
  connectionHealth,
  failedRunsTrend,
  groupByConnection,
  groupFailures,
  groupProposals,
  latestRunPerConfiguration,
  logicCoverage,
  oldestWaitingUtc,
} from './overview';
import { loadConnections } from './connections';
import type { Connection } from './connections';
import { SNAPSHOT_ASSET_LIMIT, fetchOwners } from './assetBrowseApi';
import type { OwnerGroup } from './assetHierarchy';
import type { AttentionItem } from './overview';
import { CONTROL_ACTION_LIST_LIMIT, fetchControlActions } from './controlActions';
import type { ControlAction } from './controlActions';
import {
  RECOMMENDATION_INBOX_LIMIT,
  fetchRecommendationCounts,
  fetchRecommendationInbox,
  recommendationIsAwaiting,
  recommendationProposal,
} from './recommendationInbox';
import { SNAPSHOT_EXECUTION_LIMIT } from './workspaceSnapshot';
import './overview.css';
import { LoadingIndicator } from '../components/LoadingIndicator';
import { Status, StatusIndicator } from '../components/Status';
import type { StatusTone } from '../components/Status';
import { modeLabel } from '../words';
import { formatDetailTimestamp } from './executionDetail';
import { relativeTime } from './auditPresentation';
import {
  assetIdentityLabel,
  assetShortLabel,
  describeRunContext,
  executionAssetLabel,
  latestRunByConfiguration,
  runAssetIds,
  summarizeAssetLabels,
} from './runContext';
import { assetOutcomeLabel, worstStatus } from './lastRun';
import { useAssetIdentityDirectory } from './useAssetIdentityDirectory';
import { useModuleName } from '../components/moduleNames';

const ATTENTION_ROWS = 6;
/** Assets whose connection is looked up beyond the loaded ones, so grouping never costs an unbounded number of reads. */
const GROUPED_ASSET_LOOKUPS = 40;
const LOGIC_ASSET_ROWS = 5;
const LOGIC_ASSET_ROWS_EXPANDED = 50;

const LOGIC_STATUS: Record<string, { tone: StatusTone; key: MessageKey }> = {
  decide: { tone: 'warning', key: 'overview.logicAssetDecide' },
  failed: { tone: 'error', key: 'overview.logicAssetFailed' },
  ok: { tone: 'success', key: 'overview.logicAssetOk' },
  noRuns: { tone: 'neutral', key: 'overview.logicAssetNoRuns' },
};

function attentionText(item: AttentionItem): string {
  switch (item.kind) {
    case 'decide':
      return item.count === 1 ? t('overview.decideOne') : t('overview.decide', { count: item.count });
    case 'inDoubt': {
      const shown = cappedCount(item.count, CONTROL_ACTION_LIST_LIMIT);
      return item.count === 1 ? t('overview.inDoubtOne') : t('overview.inDoubt', { count: shown });
    }
    case 'failedRuns':
      return item.count === 1 ? t('overview.failedRunsOne') : t('overview.failedRuns', { count: item.count });
    case 'idleLogic':
      return item.count === 1 ? t('overview.idleLogicOne') : t('overview.idleLogic', { count: item.count });
    case 'noAssets':
      return t('overview.noAssets');
    default:
      return t('overview.noLogic');
  }
}

/** One kind of thing that needs a person: a titled group of rows, each saying where, what, and how to act. */
function AttentionGroup({
  title,
  count,
  all,
  children,
}: {
  title: string;
  count?: number;
  all?: { href: string; label: string };
  children: ReactNode;
}) {
  return (
    <section className="attention-group" aria-label={title}>
      <header>
        <h3>{title}</h3>
        {count !== undefined && <span className="attention-count">{count}</span>}
        {all && <ContextLink href={all.href} label={all.label} />}
      </header>
      <ul className="attention-rows">{children}</ul>
    </section>
  );
}

function AttentionRow({
  asset,
  what,
  notes,
  action,
}: {
  asset: string;
  what: ReactNode;
  notes: ReadonlyArray<string | null | undefined>;
  action?: ReactNode;
}) {
  return (
    <li className="attention-row">
      <strong className="attention-asset">{asset}</strong>
      <span className="attention-what">{what}</span>
      <small className="attention-notes">{notes.filter(Boolean).join(' · ')}</small>
      {action && <span className="attention-action">{action}</span>}
    </li>
  );
}
/** The home page: what needs a person first, then how things stand. */
export function OverviewPage({
  permissions,
  systemHealth,
  executions,
  assets,
  configuredLogic,
  modules = [],
  isLoaded,
  userId,
}: {
  permissions: readonly string[];
  userId?: string | null;
  systemHealth: SystemHealthResponse | null;
  executions: ExecutionResponse[];
  assets: AssetResponse[];
  configuredLogic: ConfiguredLogicResponse[];
  modules?: LogicModuleResponse[];
  isLoaded: boolean;
}) {
  const moduleName = useModuleName();
  const canReadRecommendations = permissions.includes('recommendations.read');
  const [recommendations, setRecommendations] = useState<RecommendationSummaryResponse[]>([]);
  // Exact number awaiting a decision from the server; null until read or when unavailable.
  const [awaitingTotal, setAwaitingTotal] = useState<number | null>(null);
  const [recommendationsLoaded, setRecommendationsLoaded] = useState(!canReadRecommendations);
  const [recommendationsUnavailable, setRecommendationsUnavailable] = useState(false);
  const reload = useRef<() => void>(() => undefined);
  const canReadAssets = permissions.includes('assets.read');
  // Status is available to connection readers and security managers, not automatically to execution readers.
  const canReadServices = permissions.includes('connections.read') || permissions.includes('security.manage');
  // The workspace list stops at SNAPSHOT_ASSET_LIMIT, so the real total comes from the owners' own counts.
  const [owners, setOwners] = useState<OwnerGroup[] | null>(null);
  const [logicExpanded, setLogicExpanded] = useState(false);
  const reloadOwners = useRef<() => void>(() => undefined);
  useEffect(() => {
    if (!canReadAssets) return;
    let controller = new AbortController();
    const load = () => {
      controller.abort();
      controller = new AbortController();
      const current = controller;
      fetchOwners(current.signal).then(
        (items) => {
          if (!current.signal.aborted) setOwners(items);
        },
        () => undefined,
      );
    };
    reloadOwners.current = load;
    load();
    return () => {
      reloadOwners.current = () => undefined;
      controller.abort();
    };
  }, [canReadAssets]);
  useChangeRefresh(['assets'], () => reloadOwners.current());

  // Connections are checked on a schedule by the server, which signals when a check changes what a person would see.
  const canReadConnections = permissions.includes('connections.read');
  const [connections, setConnections] = useState<Connection[] | null>(null);
  const reloadConnections = useRef<() => void>(() => undefined);
  useEffect(() => {
    if (!canReadConnections) return;
    let controller = new AbortController();
    const load = () => {
      controller.abort();
      controller = new AbortController();
      const current = controller;
      loadConnections(current.signal).then(
        (items) => {
          if (!current.signal.aborted) setConnections(items);
        },
        () => undefined,
      );
    };
    reloadConnections.current = load;
    load();
    return () => {
      reloadConnections.current = () => undefined;
      controller.abort();
    };
  }, [canReadConnections]);
  usePollingRefresh(() => reloadConnections.current(), canReadConnections);
  useChangeRefresh(['connections'], () => reloadConnections.current());

  useEffect(() => {
    if (!canReadRecommendations) return;
    let controller = new AbortController();
    const load = () => {
      controller.abort();
      controller = new AbortController();
      const current = controller;
      const totals = fetchRecommendationCounts(current.signal);
      fetchRecommendationInbox(current.signal)
        .then(async (items) => {
          const counts = await totals;
          if (current.signal.aborted) return;
          setAwaitingTotal(counts?.awaiting ?? null);
          setRecommendations(items);
          setRecommendationsUnavailable(false);
          setRecommendationsLoaded(true);
        })
        .catch(() => {
          if (!current.signal.aborted) {
            setRecommendations([]);
            setAwaitingTotal(null);
            setRecommendationsUnavailable(true);
            setRecommendationsLoaded(true);
          }
        });
    };
    reload.current = load;
    load();
    return () => {
      reload.current = () => undefined;
      controller.abort();
    };
  }, [canReadRecommendations]);
  usePollingRefresh(() => reload.current(), canReadRecommendations);
  useChangeRefresh(['recommendations'], () => reload.current());

  const [controlActions, setControlActions] = useState<ControlAction[] | null>(null);
  const [controlUnavailable, setControlUnavailable] = useState(false);
  const reloadControl = useRef<() => void>(() => undefined);
  useEffect(() => {
    if (!canReadRecommendations) return;
    let controller = new AbortController();
    const load = () => {
      controller.abort();
      controller = new AbortController();
      const current = controller;
      fetchControlActions(current.signal).then(
        (rows) => {
          if (current.signal.aborted) return;
          setControlActions(rows);
          setControlUnavailable(false);
        },
        () => {
          if (current.signal.aborted) return;
          setControlActions([]);
          setControlUnavailable(true);
        },
      );
    };
    reloadControl.current = load;
    load();
    return () => {
      reloadControl.current = () => undefined;
      controller.abort();
    };
  }, [canReadRecommendations]);
  usePollingRefresh(() => reloadControl.current(), canReadRecommendations);
  useChangeRefresh(['control'], () => reloadControl.current());

  const items = attentionItems({
    permissions,
    executions,
    recommendations,
    assets,
    configuredLogic,
    openControlActions: controlActions?.length,
    nowUtc: Date.now(),
  });
  const ready = isLoaded && recommendationsLoaded;
  const attentionReady = ready && (!canReadRecommendations || controlActions !== null);
  const latestRuns = latestRunPerConfiguration(executions, 5);
  // A logic that runs once per asset gets one line saying how its assets went, never one asset's status (ADR-017).
  const perAsset = latestRunByConfiguration(executions);
  const now = Date.now();
  const pending = recommendations.filter((item) => recommendationIsAwaiting(item, now));
  const proposals = groupProposals(pending, recommendationProposal);
  const failed = permissions.includes('executions.read')
    ? executions
        .filter((run) => {
          const requested = Date.parse(run.requestedAtUtc ?? '');
          return (
            run.executionId &&
            ['Failed', 'TimedOut', 'Suspended'].includes(run.status ?? '') &&
            requested <= now &&
            now - requested <= 86_400_000
          );
        })
        .sort((a, b) => Date.parse(b.requestedAtUtc ?? '') - Date.parse(a.requestedAtUtc ?? ''))
    : [];
  const action = controlActions?.[0];
  const proposalsShown = proposals.slice(0, ATTENTION_ROWS);
  const failures = groupFailures(failed, executions);
  const failuresShown = failures.slice(0, ATTENTION_ROWS);
  const logicRows = permissions.includes('configured-logic.read')
    ? assetsWithLogic({ configurations: configuredLogic, executions, recommendations, nowUtc: now })
    : [];
  const logicRowsShown = logicRows.slice(0, logicExpanded ? LOGIC_ASSET_ROWS_EXPANDED : LOGIC_ASSET_ROWS);
  const setup = items.filter((item) => ['noAssets', 'noLogic'].includes(item.kind));
  const lookupAssetIds = [
    ...new Set(
      [...latestRuns, ...failuresShown.map(({ latest }) => latest)]
        .flatMap((run) => describeRunContext(run, configuredLogic, assets).assetIds.slice(0, 2))
        .concat(
          failuresShown.flatMap(({ failedAssets }) => failedAssets.slice(0, 2).flat()),
          proposalsShown.flatMap(({ latest }) => (latest.assetId ? [latest.assetId] : [])),
          [...proposals.map(({ latest }) => latest.assetId), ...failures.map(({ latest }) => latest.assetId)]
            .flatMap((id) => (id ? [id] : []))
            .slice(0, GROUPED_ASSET_LOOKUPS),
          action?.assetId ? [action.assetId] : [],
          logicRowsShown.map((row) => row.assetId),
        ),
    ),
  ];
  const directory = useAssetIdentityDirectory(lookupAssetIds, assets, canReadAssets, userId);
  const connectionOfAsset = (assetId: string | null | undefined) => {
    const connectionId = directory.assets.find((asset) => asset.id === assetId)?.ownerConnectionId;
    if (!connectionId) return null;
    const name =
      connections?.find((connection) => connection.id === connectionId)?.name ??
      directory.owners.find((owner) => owner.connectionId === connectionId)?.name;
    return name ? { id: connectionId, name } : null;
  };
  // A failure is grouped under the connection of the asset it ran for (a combined run: its first asset).
  const runAssetOf = (run: ExecutionResponse) => runAssetIds(run)[0];
  const decisionGroups = groupByConnection(proposalsShown, ({ latest }) => connectionOfAsset(latest.assetId));
  const failureGroups = groupByConnection(failuresShown, ({ latest }) => connectionOfAsset(runAssetOf(latest)));
  const unhealthy = systemHealth?.unhealthyCount;
  const coverage = logicCoverage(configuredLogic);
  const health = connectionHealth(connections ?? []);
  const connectionDetail =
    connections === null
      ? ''
      : health.failing > 0
        ? t('overview.connectionsFailing', { count: health.failing })
        : health.unchecked > 0
          ? t('overview.connectionsUnchecked', { count: health.unchecked })
          : health.oldestCheckUtc
            ? t('overview.connectionsChecked', { time: relativeTime(health.oldestCheckUtc, Date.now()) })
            : '';
  const attentionUnavailable = recommendationsUnavailable || controlUnavailable;

  const canReadExecutions = permissions.includes('executions.read');
  const decisionsLabel =
    awaitingTotal !== null
      ? String(awaitingTotal)
      : atLeast(pending.length, recommendations.length >= RECOMMENDATION_INBOX_LIMIT);
  const failedLabel = atLeast(failed.length, executions.length >= SNAPSHOT_EXECUTION_LIMIT);
  const failedTrend = failedRunsTrend(executions, now, executions.length >= SNAPSHOT_EXECUTION_LIMIT);
  const oldestWaiting = oldestWaitingUtc(recommendations, now);
  const assetTotal = assetTotalLabel(owners, assets.length, SNAPSHOT_ASSET_LIMIT);

  return (
    <div className="overview-workspace">
      <section className="summary-grid overview-metrics" aria-label={t('overview.glance')}>
        {canReadRecommendations && (
          <SummaryCard
            label={t('overview.decisions')}
            value={attentionReady ? decisionsLabel : t('overview.unknown')}
            tone={attentionReady && pending.length > 0 ? 'info' : undefined}
            detail={
              oldestWaiting
                ? t('overview.decisionsOldest', { time: relativeTime(oldestWaiting, now) })
                : pending.length > 0
                  ? t('overview.decisionsDetail')
                  : t('overview.decisionsNone')
            }
            href={hashFor('recommendations')}
          />
        )}
        {canReadExecutions && (
          <SummaryCard
            label={t('overview.failedRunsTile')}
            value={ready ? failedLabel : t('overview.unknown')}
            tone={ready && failed.length > 0 ? 'error' : undefined}
            detail={
              failedTrend === null
                ? t('overview.failedRunsDetail')
                : failedTrend.difference === 0
                  ? t('overview.failedRunsSame')
                  : t(failedTrend.difference > 0 ? 'overview.failedRunsUp' : 'overview.failedRunsDown', {
                      count: Math.abs(failedTrend.difference),
                    })
            }
            href={hashFor('operations')}
          />
        )}
        {canReadConnections && (
          <SummaryCard
            label={t('overview.connections')}
            value={connections === null ? t('overview.unknown') : String(health.total)}
            tone={health.failing > 0 ? 'warning' : undefined}
            detail={connectionDetail}
            href={hashFor('connections')}
          />
        )}
        {canReadServices && (
          <SummaryCard
            label={t('overview.services')}
            value={
              unhealthy == null
                ? t('overview.unknown')
                : unhealthy === 0
                  ? t('overview.servicesHealthy')
                  : String(unhealthy)
            }
            tone={unhealthy != null && unhealthy > 0 ? 'warning' : undefined}
            detail={unhealthy != null && unhealthy > 0 ? t('overview.servicesNeedAttention') : ''}
            href={hashFor('status')}
          />
        )}
        {permissions.includes('configured-logic.read') && (
          <SummaryCard
            label={t('overview.assetsWithLogic')}
            value={cappedCount(coverage.assetCount, SNAPSHOT_ASSET_LIMIT)}
            detail={
              canReadAssets && owners && owners.length > 0
                ? t('overview.assetsWithLogicOf', { total: assetTotal })
                : t('overview.assetsWithLogicDetail')
            }
            href={hashFor('logic')}
          />
        )}
        {permissions.includes('logic.read') && (
          <SummaryCard
            label={t('overview.approvedModules')}
            value={String(approvedModuleCount(modules))}
            detail={t('overview.approvedModulesDetail')}
            href={hashFor('logic', 'modules')}
          />
        )}
      </section>
      <div className="overview-panels">
        {canReadRecommendations && (
          <section className="panel overview-decisions" aria-label={t('overview.groupDecisions')}>
            <PanelHeader
              title={t('overview.groupDecisions')}
              actions={
                <>
                  {attentionReady && <span className="attention-count">{decisionsLabel}</span>}
                  {proposals.length > 0 && (
                    <ContextLink href="#recommendations" label={t('overview.allRecommendations')} />
                  )}
                </>
              }
            />
            <div className="overview-panel-body">
              {!attentionReady ? (
                <LoadingIndicator size="small" label={t('overview.loading')} />
              ) : (
                <>
                  {attentionUnavailable && <Notice tone="warning">{t('overview.attentionUnavailable')}</Notice>}
                  {!attentionUnavailable && proposalsShown.length === 0 && !action && (
                    <p>{t('overview.noDecisions')}</p>
                  )}
                  {decisionGroups.map((group) => (
                    <AttentionGroup
                      key={group.connectionId ?? 'unknown'}
                      title={group.name ?? t('overview.unknownConnection')}
                      count={group.items.reduce((sum, { count }) => sum + count, 0)}
                    >
                      {group.items.map(({ latest, count }) => (
                        <AttentionRow
                          key={latest.id}
                          asset={assetShortLabel(latest.assetId, directory.assets, directory.owners, {
                            shownConnectionId: group.connectionId,
                          })}
                          what={recommendationProposal(latest)}
                          notes={[
                            configuredLogic.find((logic) => logic.id === latest.configuredLogicId)?.name ??
                              moduleName(latest.moduleId),
                            count > 1 ? t('overview.sameProposal', { count }) : null,
                            latest.createdAtUtc ? relativeTime(latest.createdAtUtc, now) : null,
                          ]}
                          action={
                            latest.canDecide ? (
                              <ContextLink
                                href={`#recommendations/${latest.id}`}
                                label={t('operations.reviewChange')}
                              />
                            ) : undefined
                          }
                        />
                      ))}
                    </AttentionGroup>
                  ))}
                  {action && (
                    <AttentionGroup title={t('overview.groupActions')} count={controlActions?.length}>
                      <AttentionRow
                        asset={assetIdentityLabel(action.assetId, directory.assets, directory.owners)}
                        what={recommendationProposal({ ...action, suggestedValue: action.value })}
                        notes={[
                          t('overview.actionUnconfirmed'),
                          action.createdAtUtc ? relativeTime(action.createdAtUtc, now) : null,
                        ]}
                        action={
                          <ContextLink
                            href={hashFor('recommendations', `actions/${action.id}`)}
                            label={t('overview.inspectActions')}
                          />
                        }
                      />
                    </AttentionGroup>
                  )}
                </>
              )}
            </div>
          </section>
        )}
        {canReadExecutions && (
          <section className="panel overview-failures" aria-label={t('overview.groupFailed')}>
            <PanelHeader
              title={t('overview.groupFailed')}
              actions={
                <>
                  {ready && <span className="attention-count">{failedLabel}</span>}
                  {failures.length > 0 && <ContextLink href="#operations" label={t('overview.allRuns')} />}
                </>
              }
            />
            <div className="overview-panel-body">
              {!ready ? (
                <LoadingIndicator size="small" label={t('overview.loading')} />
              ) : failuresShown.length === 0 ? (
                <p>{t('overview.noFailures')}</p>
              ) : (
                failureGroups.map((group) => (
                  <AttentionGroup
                    key={group.connectionId ?? 'unknown'}
                    title={group.name ?? t('overview.unknownConnection')}
                    count={group.items.reduce((sum, { count }) => sum + count, 0)}
                  >
                    {group.items.map(({ latest: run, count, failedAssets, assetTotal }) => {
                      const context = describeRunContext(run, configuredLogic, directory.assets, directory.owners);
                      if (failedAssets.length > 1)
                        return (
                          <AttentionRow
                            key={run.executionId}
                            asset={summarizeAssetLabels(
                              failedAssets.flat().map((id) =>
                                assetShortLabel(id, directory.assets, directory.owners, {
                                  shownConnectionId: group.connectionId,
                                }),
                              ),
                              2,
                            )}
                            what={<Status value={run.status} />}
                            notes={[
                              context.logicName ?? moduleName(run.moduleId),
                              t('overview.assetsFailed', { failed: failedAssets.length, count: assetTotal }),
                              run.requestedAtUtc ? relativeTime(run.requestedAtUtc, now) : null,
                            ]}
                            action={
                              run.logicInstanceId ? (
                                <ContextLink
                                  href={hashFor('logic', run.logicInstanceId)}
                                  label={t('overview.seeAssets')}
                                />
                              ) : (
                                <ContextLink href={`#operations/${run.executionId}`} label={t('overview.inspectRun')} />
                              )
                            }
                          />
                        );
                      return (
                        <AttentionRow
                          key={run.executionId}
                          asset={executionAssetLabel(run, context, directory.assets, directory.owners, {
                            shownConnectionId: group.connectionId,
                          })}
                          what={<Status value={run.status} />}
                          notes={[
                            context.logicName ?? moduleName(run.moduleId),
                            assetTotal > 1 ? t('overview.assetsFailed', { failed: 1, count: assetTotal }) : null,
                            count > 1 ? t('overview.sameFailure', { count }) : null,
                            run.requestedAtUtc ? relativeTime(run.requestedAtUtc, now) : null,
                          ]}
                          action={
                            <ContextLink href={`#operations/${run.executionId}`} label={t('overview.inspectRun')} />
                          }
                        />
                      );
                    })}
                  </AttentionGroup>
                ))
              )}
            </div>
          </section>
        )}
        {logicRowsShown.length > 0 && (
          <section className="panel overview-logic-assets" aria-label={t('overview.logicAssets')}>
            <PanelHeader
              title={t('overview.logicAssets')}
              actions={
                logicRows.length > LOGIC_ASSET_ROWS ? (
                  <ActionButton
                    variant="quiet"
                    aria-expanded={logicExpanded}
                    label={
                      logicExpanded
                        ? t('overview.logicAssetsFewer')
                        : t('overview.logicAssetsAll', { count: logicRows.length })
                    }
                    onClick={() => setLogicExpanded((value) => !value)}
                  />
                ) : undefined
              }
            />
            <ul className="overview-runs">
              {logicRowsShown.map((row) => {
                const status = LOGIC_STATUS[row.status]!;
                return (
                  <li key={row.assetId}>
                    <StatusIndicator tone={status.tone} label={t(status.key, { count: row.waiting })} />
                    <ContextLink
                      appearance="record"
                      href={hashFor('assets', row.assetId)}
                      label={assetShortLabel(row.assetId, directory.assets, directory.owners)}
                    />
                    <span className="overview-run-module">
                      {summarizeAssetLabels(row.configurations, 1)} ·{' '}
                      {row.modes.map((mode) => modeLabel(mode)).join(', ')}
                    </span>
                  </li>
                );
              })}
            </ul>
          </section>
        )}
        {permissions.includes('executions.read') && ready && latestRuns.length > 0 && (
          <section className="panel overview-latest" aria-label={t('overview.latestRuns')}>
            <PanelHeader
              title={t('overview.latestRuns')}
              actions={<ContextLink href="#operations" label={t('overview.allRuns')} />}
            />
            <ul className="overview-runs">
              {latestRuns.map((run) => {
                const context = describeRunContext(run, configuredLogic, directory.assets, directory.owners);
                const assetsRun = run.logicInstanceId ? perAsset.get(run.logicInstanceId) : undefined;
                if (assetsRun && assetsRun.assetCount > 1)
                  return (
                    <li key={run.executionId}>
                      <Status value={worstStatus(assetsRun)} />
                      <ContextLink
                        appearance="record"
                        href={hashFor('logic', run.logicInstanceId!)}
                        label={context.logicName ?? moduleName(run.moduleId)}
                      />
                      <span className="overview-run-module">{assetOutcomeLabel(assetsRun)}</span>
                      {run.requestedAtUtc && (
                        <time
                          dateTime={run.requestedAtUtc}
                          title={formatDetailTimestamp(run.requestedAtUtc)}
                          aria-label={formatDetailTimestamp(run.requestedAtUtc)}
                        >
                          {relativeTime(run.requestedAtUtc, Date.now())}
                        </time>
                      )}
                    </li>
                  );
                return (
                  <li key={run.executionId}>
                    <Status value={run.status} />
                    <ContextLink
                      appearance="record"
                      href={`#operations/${run.executionId}`}
                      label={context.logicName ?? moduleName(run.moduleId)}
                    />
                    <span className="overview-run-module">
                      {executionAssetLabel(run, context, directory.assets, directory.owners)}
                    </span>
                    {run.requestedAtUtc && (
                      <time
                        dateTime={run.requestedAtUtc}
                        title={formatDetailTimestamp(run.requestedAtUtc)}
                        aria-label={formatDetailTimestamp(run.requestedAtUtc)}
                      >
                        {relativeTime(run.requestedAtUtc, Date.now())}
                      </time>
                    )}
                  </li>
                );
              })}
            </ul>
          </section>
        )}
        {setup.length > 0 && (
          <section className="panel overview-setup-panel" aria-label={t('overview.setup')}>
            <PanelHeader title={t('overview.setup')} />
            <ul className="overview-setup">
              {setup.map((item) => (
                <li key={item.kind}>
                  <ContextLink href={item.href} label={attentionText(item)} />
                </li>
              ))}
            </ul>
          </section>
        )}
      </div>
    </div>
  );
}
