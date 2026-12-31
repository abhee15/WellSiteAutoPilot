import { DataTable } from '../components/DataTable';
import './schedulesOverview.css';
import { ContextLink } from '../components/ContextLink';
import { useEffect, useMemo, useState } from 'react';
import { hashFor } from '../routing';
import type { AssetResponse, ConfiguredLogicResponse, ExecutionResponse } from '../api/generated/v1/types.gen';
import { t } from '../localization';
import { EmptyRow, PanelHeader } from '../components/common';
import { Status } from '../components/Status';
import { formatTimestamp } from '../format';
import { lastRunLabel } from './lastRun';
import { scheduleText } from './logicSummary';
import { summarizeAssetLabels } from './runContext';
import { buildScheduleOverview } from './scheduleOverview';
import type { OwnerGroup } from './assetHierarchy';

const CLOCK_REFRESH_MS = 15_000;

type Props = {
  configuredLogic: readonly ConfiguredLogicResponse[];
  assets: readonly AssetResponse[];
  owners?: readonly OwnerGroup[];
  /** Present only for people who may read runs; without it the last-run column is not shown. */
  executions?: readonly ExecutionResponse[];
  isLoaded: boolean;
  nowMs?: number;
};

/**
 * What is scheduled to run, how often, and when it runs next. Read-only: a schedule belongs to a configuration
 * revision, so changing one means saving a new revision from the configuration itself, which each row links to.
 */
export function SchedulesOverview({ configuredLogic, assets, owners = [], executions, isLoaded, nowMs }: Props) {
  // The server gives the next due time; the clock moves on even when no data changes, so one that has passed reads
  // "due now" instead of a time in the past.
  const [tick, setTick] = useState(() => Date.now());
  useEffect(() => {
    if (nowMs !== undefined) return;
    const timer = setInterval(() => setTick(Date.now()), CLOCK_REFRESH_MS);
    return () => clearInterval(timer);
  }, [nowMs]);
  const clock = nowMs ?? tick;
  const overview = useMemo(
    () => buildScheduleOverview(configuredLogic, assets, executions ?? [], owners),
    [configuredLogic, assets, executions, owners],
  );
  const showRuns = executions !== undefined;
  return (
    <div className="split-panes">
      <section className="panel split-browse" aria-label={t('logic.tabSchedules')}>
        <PanelHeader title={t('schedules.heading')} count={overview.rows.length} />
        <DataTable label={t('schedules.heading')} stack="wide" className="schedules-table">
          <thead>
            <tr>
              <th scope="col">{t('schedules.logic')}</th>
              <th scope="col">{t('schedules.frequency')}</th>
              <th scope="col">{t('schedules.nextRun')}</th>
              <th scope="col" className="run-col-secondary">
                {t('schedules.assets')}
              </th>
              <th scope="col" className="run-col-secondary">
                {t('schedules.mode')}
              </th>
              {showRuns && (
                <th scope="col" className="run-col-secondary">
                  {t('schedules.lastRun')}
                </th>
              )}
            </tr>
          </thead>
          <tbody>
            {overview.rows.map((row) => (
              <tr key={row.id}>
                <td>
                  <ContextLink appearance="record" href={hashFor('logic', row.id)} label={row.name} />
                </td>
                <td data-label={t('schedules.frequency')}>
                  {row.endAtUtc && Date.parse(row.endAtUtc) < clock ? (
                    <Status value={t('assignment.ended')} />
                  ) : row.enabled ? (
                    scheduleText({
                      enabled: true,
                      cadenceSeconds: row.cadenceSeconds,
                      timeZoneId: row.timeZoneId,
                      every: row.every,
                      unit: row.unit,
                      endAtUtc: row.endAtUtc,
                    })
                  ) : (
                    <Status value={t(row.paused ? 'schedules.paused' : 'schedules.off')} />
                  )}
                  {row.enabled && row.belowMinimum && (
                    <>
                      {' '}
                      <Status value={t('schedules.belowMinimum')} tone="warning" />
                    </>
                  )}
                  {row.changed && (
                    <>
                      {' '}
                      <small>{t('schedules.changed')}</small>
                    </>
                  )}
                </td>
                <td data-label={t('schedules.nextRun')}>
                  {row.enabled && row.nextRunAtUtc
                    ? Date.parse(row.nextRunAtUtc) <= clock
                      ? t('schedules.dueNow')
                      : formatTimestamp(row.nextRunAtUtc)
                    : '—'}
                </td>
                <td className="run-col-secondary" data-label={t('schedules.assets')}>
                  {summarizeAssetLabels(row.assetLabels) || '—'}
                </td>
                <td className="run-col-secondary" data-label={t('schedules.mode')}>
                  {row.mode ?? '—'}
                </td>
                {showRuns && (
                  <td className="run-col-secondary" data-label={t('schedules.lastRun')}>
                    {row.lastRun ? lastRunLabel(row.lastRun) : t('configured.noRecentRun')}
                  </td>
                )}
              </tr>
            ))}
            {overview.rows.length === 0 && (
              <EmptyRow columns={showRuns ? 6 : 5} loading={!isLoaded}>
                {!isLoaded ? t('views.loading') : t('schedules.none')}
              </EmptyRow>
            )}
          </tbody>
        </DataTable>
        {isLoaded && overview.unscheduledCount > 0 && (
          <p className="split-note">{t('schedules.unscheduled', { count: overview.unscheduledCount })}</p>
        )}
      </section>
    </div>
  );
}
