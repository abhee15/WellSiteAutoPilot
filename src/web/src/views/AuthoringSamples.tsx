import { useEffect, useState } from 'react';
import { listGuidedModuleSamples, startGuidedModuleSample } from '../api/generated/v1';
import type { GuidedModuleSampleResponse } from '../api/generated/v1';
import { ActionButton } from '../components/ActionButton';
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

/**
 * Working example modules to start from. Starting one makes the author's own draft of it, so the example stays
 * untouched and can be started again. Without any samples (or if they cannot be loaded) nothing is shown.
 */
export function AuthoringSamples({ providerName }: { providerName: (adapterKey: string | undefined) => string }) {
  const [samples, setSamples] = useState<GuidedModuleSampleResponse[]>([]);
  const [startingId, setStartingId] = useState<string | null>(null);
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    const controller = new AbortController();
    void listGuidedModuleSamples({ signal: controller.signal })
      .then(({ data }) => {
        if (data && !controller.signal.aborted) setSamples(data);
      })
      .catch(() => undefined);
    return () => controller.abort();
  }, []);

  const start = async (sample: GuidedModuleSampleResponse) => {
    setStartingId(sample.id ?? '');
    setFailed(false);
    try {
      const { data } = await startGuidedModuleSample({ path: { sampleId: sample.id ?? '' } });
      if (data?.id) {
        openDraft(data.id);
        return;
      }
      setFailed(true);
    } catch {
      setFailed(true);
    }
    setStartingId(null);
  };

  if (samples.length === 0) return null;
  return (
    <section className="panel" aria-label={t('flow.samplesTitle')}>
      <PanelHeader title={t('flow.samplesTitle')} />
      <p className="authoring-samples-hint">{t('flow.samplesHint')}</p>
      {failed && <Notice tone="error">{t('flow.sampleStartFailed')}</Notice>}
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
    </section>
  );
}
