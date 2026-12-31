import { ContextLink } from '../components/ContextLink';
import type {
  AssetResponse,
  ConfiguredLogicActivityResponse,
  ConfiguredLogicResponse,
} from '../api/generated/v1/types.gen';
import { t } from '../localization';
import { Notice } from '../components/Notice';
import { formatTimestamp } from '../format';
import type { OwnerGroup } from './assetHierarchy';
import { assetShortLabel, runAssetIds } from './runContext';
import { runHistoryHash } from './assetActivity';
import { revisionInputNames } from './revisionBindings';
import { hashFor } from '../routing';
import { Status } from '../components/Status';
import { ActionButton } from '../components/ActionButton';
import { LoadingIndicator } from '../components/LoadingIndicator';
import { scheduleText } from './logicSummary';
import { orderedRevisions } from './configuredLogicViews';
import '../components/detailFacts.css';
import './logicSummary.css';
import { useModuleName } from '../components/moduleNames';

/** Operational observations do not replace the immutable revision snapshot being reviewed. */
export function ConfiguredLogicRevisionOverview({
  logic,
  assets = [],
  activity,
  loading = false,
  failed = false,
  canReadRuns = false,
  onHistory,
  onRetry,
  owners = [],
  moduleCatalogId,
}: {
  logic: ConfiguredLogicResponse;
  assets?: readonly AssetResponse[];
  owners?: readonly OwnerGroup[];
  activity?: ConfiguredLogicActivityResponse;
  moduleCatalogId?: string | null;
  loading?: boolean;
  failed?: boolean;
  canReadRuns?: boolean;
  onHistory?: () => void;
  onRetry?: () => void;
}) {
  const moduleName = useModuleName();
  const revisions = orderedRevisions(logic);
  const active = revisions.find((revision) => revision.id === logic.activeRevisionId);
  const shown = active ?? revisions[0];
  if (!shown) return <p>{t('configured.noRevisions')}</p>;
  const targets = [
    ...new Set((shown.assetBindings ?? []).flatMap((binding) => (binding.assetId ? [binding.assetId] : []))),
  ];
  const inputs = revisionInputNames(shown);
  let purpose: string | null = null;
  try {
    const description: unknown = (JSON.parse(shown.moduleManifestJson ?? '{}') as { description?: unknown })
      .description;
    if (typeof description === 'string' && description.trim()) purpose = description;
  } catch {
    /* A missing description does not imply a purpose or a readiness verdict. */
  }
  const matching = activity && activity.activeRevisionId === logic.activeRevisionId;
  return (
    <section role="region" aria-label={t('logicDetail.overview')}>
      {purpose && (
        <>
          <h4 className="detail-section-title">{t('logicDetail.purpose')}</h4>
          <p>{purpose}</p>
        </>
      )}
      <dl className="detail-facts">
        <div>
          <dt>{t(activity && !matching ? 'logicDetail.reviewedRevision' : 'configured.liveRevision')}</dt>
          <dd>{active ? t('setup.revision', { number: active.revisionNumber ?? '—' }) : t('configured.noLive')}</dd>
        </div>
        <div>
          <dt>{t('configured.module')}</dt>
          <dd>
            {moduleCatalogId ? (
              <ContextLink
                appearance="record"
                href={hashFor('logic', 'modules:' + moduleCatalogId)}
                label={`${moduleName(shown.moduleId)} v${shown.moduleVersion}`}
              />
            ) : (
              <>
                {moduleName(shown.moduleId)} v{shown.moduleVersion}
              </>
            )}
          </dd>
        </div>
        <div>
          <dt>{t('logicDetail.mode')}</dt>
          <dd>{shown.mode}</dd>
        </div>
        <div>
          <dt>{t('logicDetail.targetLabel')}</dt>
          <dd>
            {targets
              .slice(0, 2)
              .map((id) => assetShortLabel(id, assets, owners))
              .join(', ') || '—'}
            {targets.length > 2 && <> · {t('logicDetail.moreInConfiguration', { count: targets.length - 2 })}</>}
          </dd>
        </div>
        <div>
          <dt>{t('logicDetail.inputLabel')}</dt>
          <dd>
            {inputs.slice(0, 3).join(', ') || t('logicDetail.noInputsDeclared')}
            {inputs.length > 3 && <> · {t('logicDetail.moreInConfiguration', { count: inputs.length - 3 })}</>}
          </dd>
        </div>
        <div>
          <dt>{t('logicDetail.savedSchedule')}</dt>
          <dd>{scheduleText(shown.schedule)}</dd>
        </div>
      </dl>
      {shown.view && <p className="logic-detail-note">{t('assetDetail.viewSchedule')}</p>}
      {matching && activity?.fanOut && (
        <section className="logic-detail-section" aria-label={t('logicDetail.fanOutSummary')}>
          <p>
            {t('logicDetail.fanOutSummary', {
              count: activity.fanOut.memberCount ?? 0,
              healthy: activity.fanOut.healthyCount ?? 0,
              failed: activity.fanOut.failedCount ?? 0,
              pending: activity.fanOut.pendingCount ?? 0,
            })}
          </p>
          {!!activity.fanOut.addedSinceLastRunAssetIds?.length && (
            <p>{t('logicDetail.fanOutAdded', { count: activity.fanOut.addedSinceLastRunAssetIds.length })}</p>
          )}
          {!!activity.fanOut.removedSinceLastRunAssetIds?.length && (
            <p>{t('logicDetail.fanOutRemoved', { count: activity.fanOut.removedSinceLastRunAssetIds.length })}</p>
          )}
          {canReadRuns && !!activity.fanOut.assets?.length && (
            <>
              <h4 className="detail-section-title">{t('logicDetail.assets')}</h4>
              <ul className="asset-page-list">
                {activity.fanOut.assets.map((asset) => (
                  <li key={asset.assetId}>
                    <Status value={asset.status ?? t('logicDetail.noRunYet')} />
                    {logic.id && asset.assetId ? (
                      <ContextLink
                        appearance="record"
                        href={runHistoryHash(asset.assetId, logic.id, asset.executionId ?? undefined)}
                        label={assetShortLabel(asset.assetId, assets, owners)}
                      />
                    ) : (
                      assetShortLabel(asset.assetId, assets, owners)
                    )}
                    {asset.requestedAtUtc && <small>{formatTimestamp(asset.requestedAtUtc)}</small>}
                  </li>
                ))}
              </ul>
              {(activity.fanOut.memberCount ?? 0) > activity.fanOut.assets.length && (
                <p>
                  {t('logicDetail.moreAssets', {
                    count: (activity.fanOut.memberCount ?? 0) - activity.fanOut.assets.length,
                  })}
                </p>
              )}
            </>
          )}
        </section>
      )}
      {loading && <LoadingIndicator size="small" label={t('assetPage.loading')} />}
      {failed && (
        <Notice tone="warning">
          {t('logicDetail.activityUnavailable')}{' '}
          <ActionButton variant="quiet" label={t('assetDetail.retry')} onClick={onRetry} />
        </Notice>
      )}
      {canReadRuns && (
        <section className="logic-detail-section">
          <div className="logic-detail-row">
            <h4 className="detail-section-title">{t('assetDetail.latestRuns')}</h4>
            <ActionButton variant="quiet" label={t('assetDetail.history')} onClick={onHistory} />
          </div>
          {activity?.recentRuns?.length === 0 && <p>{t('logicSummary.noRuns')}</p>}
          <ul className="asset-page-list">
            {activity?.recentRuns?.map((run) => (
              <li key={run.executionId}>
                <Status value={run.status} />
                <ContextLink
                  appearance="record"
                  href={hashFor('operations', run.executionId)}
                  label={formatTimestamp(run.requestedAtUtc)}
                />
                {targets.length > 1 && runAssetIds(run).length > 0 && (
                  <small>
                    {runAssetIds(run)
                      .map((id) => assetShortLabel(id, assets, owners))
                      .join(', ')}
                  </small>
                )}
              </li>
            ))}
          </ul>
        </section>
      )}
    </section>
  );
}
