import { formatTimestamp } from '../format';
import { t } from '../localization';
import { statusLabel } from '../words';
import type { LatestConfigurationRun } from './runContext';

/**
 * "Last run" for a configuration: its run's status when it runs for one asset, else how its assets' latest runs went
 * ("1 of 3 failed"), so one asset's outcome never stands for the others (ADR-017).
 */
export function lastRunLabel(run: LatestConfigurationRun): string {
  const time = formatTimestamp(run.requestedAtUtc);
  if (run.assetCount <= 1) return `${time} · ${statusLabel(run.status)}`;
  const outcome =
    run.failed > 0
      ? t('configured.lastRunFailed', { failed: run.failed, count: run.assetCount })
      : run.pending > 0
        ? t('configured.lastRunPending', { pending: run.pending, count: run.assetCount })
        : t('configured.lastRunHealthy', { count: run.assetCount });
  return `${time} · ${outcome}`;
}
