import { useEffect, useState } from 'react';
import { listGuidedModuleProviders, listGuidedModuleSamples, startGuidedModuleSample } from '../api/generated/v1';
import type { GuidedModuleSampleResponse, GuidedProviderResponse } from '../api/generated/v1';
import { ActionButton } from '../components/ActionButton';
import { PanelLoading } from '../components/LoadingIndicator';
import { Notice } from '../components/Notice';
import { CollapsibleSection } from '../components/Section';
import { PanelHeader } from '../components/common';
import { t } from '../localization';
import { hashFor } from '../routing';
import './authoringSamples.css';

const openDraft = (id: string) => {
  window.location.hash = hashFor('authoring', `draft:${id}`);
};

const items = (values: readonly string[] | null | undefined) => (
  <ul className="authoring-sample-list">
    {(values ?? []).map((value) => (
      <li key={value}>{value}</li>
    ))}
  </ul>
);

/** The addressable starter-kit page. Provider names are presentation data; samples still work if that lookup fails. */
export function AuthoringStarterKits() {
  const [providers, setProviders] = useState<GuidedProviderResponse[]>([]);

  useEffect(() => {
    const controller = new AbortController();
    void listGuidedModuleProviders({ signal: controller.signal })
      .then(({ data }) => {
        if (data && !controller.signal.aborted) setProviders(data);
      })
      .catch(() => undefined);
    return () => controller.abort();
  }, []);

  const providerName = (adapterKey: string | undefined) =>
    providers.find((provider) => provider.adapterKey === adapterKey)?.displayName ?? adapterKey ?? '—';

  return <AuthoringSamples providerName={providerName} />;
}

/**
 * Working example modules to start from. Starting one makes the author's own draft of it, so the example stays
 * untouched and can be started again.
 */
export function AuthoringSamples({ providerName }: { providerName: (adapterKey: string | undefined) => string }) {
  const [samples, setSamples] = useState<GuidedModuleSampleResponse[] | null>(null);
  const [loadFailed, setLoadFailed] = useState(false);
  const [attempt, setAttempt] = useState(0);
  const [startingId, setStartingId] = useState<string | null>(null);
  const [startFailed, setStartFailed] = useState(false);

  useEffect(() => {
    const controller = new AbortController();
    void listGuidedModuleSamples({ signal: controller.signal })
      .then(({ data }) => {
        if (controller.signal.aborted) return;
        if (data) setSamples(data);
        else setLoadFailed(true);
      })
      .catch(() => {
        if (!controller.signal.aborted) setLoadFailed(true);
      });
    return () => controller.abort();
  }, [attempt]);

  const start = async (sample: GuidedModuleSampleResponse) => {
    setStartingId(sample.id ?? '');
    setStartFailed(false);
    try {
      const { data } = await startGuidedModuleSample({ path: { sampleId: sample.id ?? '' } });
      if (data?.id) {
        openDraft(data.id);
        return;
      }
      setStartFailed(true);
    } catch {
      setStartFailed(true);
    }
    setStartingId(null);
  };

  return (
    <section className="panel" aria-label={t('flow.samplesTitle')}>
      <PanelHeader title={t('flow.samplesTitle')} />
      <p className="authoring-samples-hint">{t('flow.samplesHint')}</p>
      {loadFailed && (
        <>
          <Notice tone="error">{t('flow.samplesFailed')}</Notice>
          <ActionButton
            label={t('flow.samplesRetry')}
            onClick={() => {
              setLoadFailed(false);
              setSamples(null);
              setAttempt((value) => value + 1);
            }}
          />
        </>
      )}
      {!loadFailed && samples === null && <PanelLoading label={t('flow.samplesLoading')} />}
      {samples?.length === 0 && <Notice>{t('flow.samplesEmpty')}</Notice>}
      {startFailed && <Notice tone="error">{t('flow.sampleStartFailed')}</Notice>}
      {samples && samples.length > 0 && (
        <ul className="authoring-sample-grid" aria-label={t('flow.samplesTitle')}>
          {samples.map((sample) => (
            <li key={sample.id} className="authoring-sample-card">
              <header className="authoring-sample-head">
                <div className="authoring-sample-id">
                  <h3 className="authoring-sample-title">{sample.title}</h3>
                  <span className="authoring-sample-provider">{providerName(sample.adapterKey ?? undefined)}</span>
                </div>
                <ActionButton
                  label={t('flow.useSample')}
                  aria-label={t('flow.useSampleNamed', { name: sample.title ?? '' })}
                  variant="primary"
                  disabled={startingId !== null}
                  onClick={() => void start(sample)}
                />
              </header>
              <p className="authoring-sample-summary">{sample.summary}</p>
              <CollapsibleSection title={t('flow.sampleMore')}>
                <div className="authoring-sample-columns">
                  <div>
                    <h4 className="authoring-sample-label">{t('flow.sampleColShows')}</h4>
                    {items(sample.showcases)}
                  </div>
                  <div>
                    <h4 className="authoring-sample-label">{t('flow.sampleColLimits')}</h4>
                    {items(sample.limitations)}
                  </div>
                </div>
              </CollapsibleSection>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
