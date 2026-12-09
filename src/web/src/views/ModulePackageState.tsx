import { RefreshCw } from 'lucide-react';
import { ActionButton } from '../components/ActionButton';
import { useEffect, useState } from 'react';
import { getLogicModulePackageState } from '../api/generated/v1/sdk.gen';
import type { LogicModuleResponse, LogicModulePackageStateResponse } from '../api/generated/v1/types.gen';
import { t } from '../localization';
import { Notice } from '../components/Notice';
import { formatDetailTimestamp } from './executionDetail';

export function ModulePackageState({ module }: { module: LogicModuleResponse }) {
  const [state, setState] = useState<LogicModulePackageStateResponse | null>(null);
  const [failed, setFailed] = useState(false);
  const [refresh, setRefresh] = useState(0);
  useEffect(() => {
    const controller = new AbortController();
    setState(null);
    setFailed(false);
    if (!module.moduleId || !module.version) return () => controller.abort();
    void getLogicModulePackageState({
      path: { moduleId: module.moduleId, moduleVersion: module.version },
      credentials: 'same-origin',
      cache: 'no-store',
      signal: controller.signal,
    })
      .then((result) => {
        if (controller.signal.aborted) return;
        const value = result.data;
        if (
          result.response?.status !== 200 ||
          !value ||
          ![
            'isStored',
            'publicationRecorded',
            'objectAvailable',
            'publicationPending',
            'runtimeCompatible',
            'workerHealthy',
            'gatewayHealthy',
            'preflightReady',
          ].every((key) => typeof value[key as keyof LogicModulePackageStateResponse] === 'boolean') ||
          !Number.isSafeInteger(value.attemptCount) ||
          (value.attemptCount ?? -1) < 0 ||
          !Number.isFinite(Date.parse(value.observedAtUtc ?? ''))
        ) {
          setFailed(true);
          return;
        }
        setState(value);
      })
      .catch(() => {
        if (!controller.signal.aborted) setFailed(true);
      });
    return () => controller.abort();
  }, [module.moduleId, module.version, module.isEnabled, refresh]);
  useEffect(() => {
    if (!state?.publicationPending) return;
    const timer = window.setTimeout(() => setRefresh((value) => value + 1), 5000);
    return () => window.clearTimeout(timer);
  }, [state]);
  if (state?.preflightReady) return null;
  const problems = state
    ? [
        [state.isStored, t('packageState.stored')],
        [state.publicationRecorded, t('packageState.published')],
        [state.objectAvailable, t('packageState.available')],
        [state.workerHealthy, t('packageState.worker')],
        [state.gatewayHealthy, t('packageState.gateway')],
        [state.runtimeCompatible, t('packageState.compatible')],
      ]
        .filter(([ok]) => !ok)
        .map(([, line]) => String(line))
    : [];
  return (
    <section aria-label={t('packageState.heading')}>
      {failed && <Notice tone="error">{t('packageState.failed')}</Notice>}
      {state && (
        <>
          <Notice tone="warning">{t('packageState.notReady')}</Notice>
          {problems.length > 0 && (
            <ul>
              {problems.map((line) => (
                <li key={line}>{line}</li>
              ))}
            </ul>
          )}
          {state.publicationPending && <p>{t('packageState.pending', { count: state.attemptCount ?? 0 })}</p>}
          {state.lastFailureCode && (
            <p>
              {state.lastFailureCode} · {formatDetailTimestamp(state.nextAttemptAtUtc)}
            </p>
          )}
          {state.compatibilityFailureCode && <p>{state.compatibilityFailureCode}</p>}
        </>
      )}
      {(state || failed) && (
        <ActionButton
          icon={RefreshCw}
          iconOnly
          label={t('packageState.refresh')}
          onClick={() => setRefresh((value) => value + 1)}
        />
      )}
    </section>
  );
}
