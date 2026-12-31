import { formatTimestamp } from '../format';
import { t } from '../localization';
import { statusLabel } from '../words';
import type { LatestConfigurationRun } from './runContext';

/** How a configuration's assets' latest runs went, as "1 of 3 assets failed" (ADR-017). */
export function assetOutcomeLabel(run: LatestConfigurationRun): string {
  return run.failed > 0
    ? t('configured.lastRunFailed', { failed: run.failed, count: run.assetCount })
    : run.pending > 0
      ? t('configured.lastRunPending', { pending: run.pending, count: run.assetCount })
      : t('configured.lastRunHealthy', { count: run.assetCount });
}

/** The state that stands for all of a configuration's assets: failed if any failed, else running if any is. */
export function worstStatus(run: LatestConfigurationRun): string {
  return run.failed > 0 ? 'Failed' : run.pending > 0 ? 'Running' : 'Completed';
}

/**
 * "Last run" for a configuration: its run's status when it runs for one asset, else how its assets' latest runs went,
 * so one asset's outcome never stands for the others (ADR-017).
 */
export function lastRunLabel(run: LatestConfigurationRun): string {
  const time = formatTimestamp(run.requestedAtUtc);
  return run.assetCount <= 1 ? `${time} · ${statusLabel(run.status)}` : `${time} · ${assetOutcomeLabel(run)}`;
}
